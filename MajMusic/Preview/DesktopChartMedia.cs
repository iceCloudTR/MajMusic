#nullable enable

using System.Diagnostics;
using Avalonia.Media;
using LibVLCSharp.Shared;
using MajMusic.Audio.Desktop;
using MajMusic.Core.Models;
using MajMusicView;

namespace MajMusic.Preview
{
    /// <summary>Plays the chart's isolated soundtrack with the same native codec stack as the desktop library.</summary>
    internal sealed class DesktopChartMedia(string? deviceId = null) : INativeChartMedia
    {
        // LibVLC 3 discards audio below a quarter speed, so use a pre-stretched source for that part of the range.
        private const double MinimumNativeAudioRate = .25;
        private readonly CancellationTokenSource _lifetime = new();
        private readonly SemaphoreSlim _commands = new(1, 1);
        private readonly object _clockGate = new();
        private readonly object _disposeGate = new();
        private LibVLC? _engine;
        private Media? _audio;
        private Media? _slowAudio;
        private MediaPlayer? _player;
        private DesktopChartVideo? _video;
        private volatile bool _videoActive = true;
        private Task _videoOpening = Task.CompletedTask;
        private Task<string>? _slowPreparation;
        private Task? _disposal;
        private string? _audioPath;
        private double _duration;
        private double _position;
        private double _rate = 1;
        private double _gain = 1;
        private bool _masterMuted;
        private long _sampleTime = Stopwatch.GetTimestamp();
        private bool _playing;
        private bool _started;
        private bool _usingSlowTrack;
        private double? _pendingPosition;
        private long _seekClock;
        private DesktopChartEffects? _effects;

        /// <inheritdoc />
        public double Duration => Volatile.Read(ref _duration);

        /// <inheritdoc />
        public double Position
        {
            get
            {
                lock (_clockGate)
                {
                    return ProjectPosition();
                }
            }
        }

        /// <inheritdoc />
        public (double Position, double Rate) ReadClock(double requestedRate) => ReadPlaybackClock();

        /// <inheritdoc />
        public (double Position, double Rate)? ReadVisualClock() => ReadPlaybackClock();

        /// <inheritdoc />
        public bool Playing
        {
            get
            {
                lock (_clockGate)
                {
                    return _playing;
                }
            }
        }

        /// <inheritdoc />
        public IImage? VideoFrame => _video?.Frame;

        /// <inheritdoc />
        public Task<int[]?> ReadWaveformAsync(CancellationToken cancellationToken) =>
            DesktopChartWaveform.ReadAsync(_engine!, _audioPath!, Duration, cancellationToken);

        /// <inheritdoc />
        public event EventHandler? VideoFrameChanged;

        /// <inheritdoc />
        public event EventHandler? VideoUnavailable;

        /// <inheritdoc />
        public Task OpenAsync(ChartPreviewAssets assets, CancellationToken cancellationToken) => RunAsync(async token =>
        {
            if (_player is not null)
            {
                throw new InvalidOperationException("A chart media session already has an audio track.");
            }
            if (!Path.IsPathFullyQualified(assets.AudioPath) || !File.Exists(assets.AudioPath))
            {
                throw new FileNotFoundException("无法打开谱面音轨。", assets.AudioPath);
            }

            LibVLCSharp.Shared.Core.Initialize();
            _engine = new LibVLC("--ignore-config", "--audio-time-stretch", "--no-spu", "--no-osd",
                "--no-lua", "--no-metadata-network-access", "--no-auto-preparse", "--no-media-library", "--quiet");
            _audio = LocalAudioMedia.Create(_engine, assets.AudioPath);
            if (await LocalAudioMedia.ParseAudioTrackAsync(_audio, token).ConfigureAwait(false) is null
                || _audio.Duration <= 0)
            {
                throw new InvalidDataException("无法读取谱面音轨或时长。");
            }

            Volatile.Write(ref _duration, _audio.Duration / 1000d);
            _audioPath = assets.AudioPath;
            _player = new MediaPlayer(_audio);
            if (deviceId is not null)
            {
                _player.SetOutputDevice(deviceId);
            }
            _player.TimeChanged += OnTimeChanged;
            _player.EndReached += OnEnded;
            _player.EncounteredError += OnFailed;
            if (assets.VideoPath is { } pv)
            {
                StartVideo(pv);
            }
        }, cancellationToken);

        /// <inheritdoc />
        public void StartVideo(string path)
        {
            var video = new DesktopChartVideo(_engine!, () => Position, () => Volatile.Read(ref _rate), () => Playing,
                () => _videoActive);
            _video = video;
            video.FrameChanged += OnVideoFrameChanged;
            _videoOpening = OpenVideoAsync(video, path, _lifetime.Token);
        }

        /// <inheritdoc />
        public void SetVideoActive(bool active)
        {
            if (_videoActive != active)
            {
                _videoActive = active;
                _video?.Refresh(seek: active);
            }
        }

        private async Task OpenVideoAsync(DesktopChartVideo video, string path, CancellationToken token)
        {
            var hasVideo = File.Exists(path) && await video.OpenAsync(path, token).ConfigureAwait(false);
            if (!hasVideo && !token.IsCancellationRequested)
            {
                VideoUnavailable?.Invoke(this, EventArgs.Empty);
            }
        }

        /// <inheritdoc />
        public Task ConfigureAsync(ChartPracticeOptions options, double gain, CancellationToken cancellationToken) => RunAsync(async token =>
        {
            var nextGain = Math.Clamp(options.BgmVolume * gain, 0, 1);
            var nextMasterMute = gain <= 0;
            var levelChanged = _gain != nextGain || _masterMuted != nextMasterMute;
            var rateChanged = _rate != options.Speed;
            _gain = nextGain;
            _masterMuted = nextMasterMute;
            if (_masterMuted || options.Effects <= 0)
            {
                _effects?.StopAll();
            }
            else if (_engine is { } engine)
            {
                _effects ??= new DesktopChartEffects(engine, deviceId);
                _effects.ApplyMix(options, gain);
            }
            var useSlowTrack = options.Speed < MinimumNativeAudioRate;
            if (useSlowTrack)
            {
                StartPreparingSlowTrack();
            }
            var currentPlayer = _player;
            var keepPlaying = Playing && useSlowTrack != _usingSlowTrack && currentPlayer is not null;
            if (keepPlaying)
            {
                // The old stream runs until the replacement is ready. Sample its latest position before switching.
                await SwitchTrackAsync(currentPlayer!, useSlowTrack, token).ConfigureAwait(false);
            }
            if (rateChanged)
            {
                lock (_clockGate)
                {
                    _position = ProjectPosition();
                    _sampleTime = Stopwatch.GetTimestamp();
                    Volatile.Write(ref _rate, options.Speed);
                }
            }
            if (keepPlaying)
            {
                await StartPlayerAsync(currentPlayer!, Position, token).ConfigureAwait(false);
            }
            else if (currentPlayer is { } player)
            {
                if (levelChanged)
                {
                    ApplyOutputLevel(player);
                }
                if (_started && rateChanged && useSlowTrack == _usingSlowTrack)
                {
                    ApplyNativeRate(player);
                }
            }
            if (rateChanged)
            {
                _video?.Refresh();
            }
        }, cancellationToken);

        /// <inheritdoc />
        public Task SeekAsync(double seconds, CancellationToken cancellationToken) => RunAsync(_ =>
        {
            var position = ResetClock(seconds);
            if (_started && _player is { IsSeekable: true } player)
            {
                player.Time = ToNativeMilliseconds(position);
            }
            _effects?.StopAll();
            _video?.Refresh(seek: true);
            return Task.CompletedTask;
        }, cancellationToken);

        /// <inheritdoc />
        public Task SetPlayingAsync(bool playing, CancellationToken cancellationToken) => RunAsync(async token =>
        {
            var player = _player ?? throw new InvalidOperationException("谱面音轨尚未准备好。");
            if (playing == Playing)
            {
                return;
            }

            if (playing)
            {
                var useSlowTrack = _rate < MinimumNativeAudioRate;
                if (useSlowTrack != _usingSlowTrack)
                {
                    await SwitchTrackAsync(player, useSlowTrack, token).ConfigureAwait(false);
                }
                await StartPlayerAsync(player, Position, token).ConfigureAwait(false);
                _video?.Refresh(seek: true);
                return;
            }

            var position = Position;
            if (player.CanPause)
            {
                player.SetPause(true);
            }
            _effects?.StopAll();
            lock (_clockGate)
            {
                _playing = false;
                ResetClock(position);
            }
            _video?.Refresh(seek: true);
        }, cancellationToken);

        /// <inheritdoc />
        public void PlayEffect(ChartPracticeEffect effect, double gain)
        {
            _effects?.Play(effect, gain);
        }

        /// <inheritdoc />
        public void StopEffect(ChartPracticeEffect effect)
        {
            _effects?.Stop(effect);
        }

        /// <inheritdoc />
        public ValueTask DisposeAsync()
        {
            lock (_disposeGate)
            {
                return new ValueTask(_disposal ??= DisposeCoreAsync());
            }
        }

        private void StartPreparingSlowTrack()
        {
            if (_slowPreparation is null && _engine is { } engine && _audioPath is { } path)
            {
                _slowPreparation = Task.Run(() => DesktopChartPcm.PrepareSlowTrackAsync(engine, path, _lifetime.Token));
            }
        }

        private async Task SwitchTrackAsync(MediaPlayer player, bool useSlowTrack, CancellationToken token)
        {
            if (useSlowTrack && _slowAudio is null)
            {
                StartPreparingSlowTrack();
                var path = await _slowPreparation!.WaitAsync(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                _slowAudio = new Media(_engine!, path, FromType.FromPath, ":no-video", ":no-spu");
            }
            lock (_clockGate)
            {
                var position = ProjectPosition();
                _playing = false;
                _usingSlowTrack = useSlowTrack;
                ResetClock(position);
            }
            if (_started)
            {
                player.Stop();
            }
            player.Media = useSlowTrack ? _slowAudio! : _audio!;
            _started = false;
        }

        private async Task StartPlayerAsync(MediaPlayer player, double position, CancellationToken token)
        {
            var state = player.State;
            if (!_started || state is VLCState.Ended or VLCState.Stopped)
            {
                if (state == VLCState.Ended)
                {
                    // The demuxer remains at EOF until playback is explicitly stopped.
                    player.Stop();
                }
                player.Volume = 0;
                if (!player.Play())
                {
                    throw new IOException("无法启动谱面音轨。");
                }
                await WaitUntilPlayingAsync(player, token).ConfigureAwait(false);
                _started = true;
                ApplyNativeRate(player);
                if (position > 0 && player.IsSeekable)
                {
                    player.Time = ToNativeMilliseconds(position);
                }
            }
            else
            {
                player.SetPause(false);
            }
            ApplyOutputLevel(player);
            lock (_clockGate)
            {
                _playing = true;
                ResetClock(position);
            }
        }

        private double NativeTrackRate => _usingSlowTrack ? DesktopChartPcm.SlowTrackRate : 1;

        private long ToNativeMilliseconds(double position) => ToMilliseconds(position / NativeTrackRate);

        private void ApplyOutputLevel(MediaPlayer player)
        {
            // Windows can retain VLC's shared mute state after an earlier preview is closed.
            player.Mute = _masterMuted;
            player.Volume = (int)Math.Round(_gain * 100);
        }

        private void ApplyNativeRate(MediaPlayer player)
        {
            if (player.SetRate((float)(_rate / NativeTrackRate)) == -1)
            {
                throw new NotSupportedException("当前音频解码器无法应用此播放倍速。");
            }
        }

        private Task RunAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken)
        {
            var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
            return Task.Run(async () =>
            {
                using (request)
                {
                    await _commands.WaitAsync(request.Token).ConfigureAwait(false);
                    try
                    {
                        request.Token.ThrowIfCancellationRequested();
                        await work(request.Token).ConfigureAwait(false);
                    }
                    finally
                    {
                        _commands.Release();
                    }
                }
            });
        }

        private async Task DisposeCoreAsync()
        {
            _lifetime.Cancel();
            await _commands.WaitAsync().ConfigureAwait(false);
            try
            {
                await _videoOpening.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                if (_video is { } video)
                {
                    video.FrameChanged -= OnVideoFrameChanged;
                    await video.DisposeAsync().ConfigureAwait(false);
                }
                if (_effects is { } effects)
                {
                    await effects.DisposeAsync().ConfigureAwait(false);
                }
                if (_player is { } player)
                {
                    player.TimeChanged -= OnTimeChanged;
                    player.EndReached -= OnEnded;
                    player.EncounteredError -= OnFailed;
                    player.Stop();
                    player.Dispose();
                }
                _audio?.Dispose();
                _slowAudio?.Dispose();
                if (_slowPreparation is { } preparation)
                {
                    await ((Task)preparation).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    if (preparation.IsCompletedSuccessfully)
                    {
                        try
                        {
                            File.Delete(preparation.Result);
                        }
                        catch (IOException exception)
                        {
                            Trace.TraceWarning("MajMusic practice track could not be released: {0}", exception.Message);
                        }
                    }
                }
                _engine?.Dispose();
            }
            finally
            {
                _commands.Release();
                _lifetime.Dispose();
            }
        }

        private void OnVideoFrameChanged(object? sender, EventArgs e) => VideoFrameChanged?.Invoke(this, EventArgs.Empty);

        private void OnTimeChanged(object? sender, MediaPlayerTimeChangedEventArgs e)
        {
            lock (_clockGate)
            {
                if (!_playing || e.Time < 0)
                {
                    return;
                }
                var seconds = e.Time / 1000d * NativeTrackRate;
                var projected = ProjectPosition();
                if (_pendingPosition is not null)
                {
                    if (Math.Abs(seconds - projected) > .20 && Stopwatch.GetElapsedTime(_seekClock).TotalSeconds < .65)
                    {
                        return;
                    }
                    _pendingPosition = null;
                }
                // Retain a smooth clock between the infrequent native reports and correct larger discontinuities.
                _position = Math.Abs(seconds - projected) > .10
                    ? seconds
                    : projected + (seconds - projected) * .25;
                _sampleTime = Stopwatch.GetTimestamp();
            }
        }

        private void OnEnded(object? sender, EventArgs e)
        {
            lock (_clockGate)
            {
                _playing = false;
                _position = Duration;
                _pendingPosition = null;
            }
            _video?.Refresh();
        }

        private void OnFailed(object? sender, EventArgs e)
        {
            lock (_clockGate)
            {
                _position = ProjectPosition();
                _playing = false;
                _pendingPosition = null;
            }
            _video?.Refresh();
        }

        private double ProjectPosition() =>
            Math.Clamp(_position + (_playing ? Stopwatch.GetElapsedTime(_sampleTime).TotalSeconds * _rate : 0), 0, Duration);

        private (double Position, double Rate) ReadPlaybackClock()
        {
            lock (_clockGate)
            {
                return (ProjectPosition(), _playing ? _rate : 0);
            }
        }

        private double ResetClock(double seconds)
        {
            lock (_clockGate)
            {
                _position = Math.Clamp(seconds, 0, Duration);
                _sampleTime = _seekClock = Stopwatch.GetTimestamp();
                _pendingPosition = _position;
                return _position;
            }
        }

        internal static long ToMilliseconds(double seconds) => (long)Math.Round(seconds * 1000);

        internal static async Task WaitUntilPlayingAsync(MediaPlayer player, CancellationToken token)
        {
            var start = Stopwatch.GetTimestamp();
            while (player.State != VLCState.Playing)
            {
                if (player.State == VLCState.Error || Stopwatch.GetElapsedTime(start).TotalSeconds >= 4)
                {
                    throw new IOException("音视频解码器未能开始播放。");
                }
                await Task.Delay(10, token).ConfigureAwait(false);
            }
        }
    }
}
