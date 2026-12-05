#nullable enable

using System.Diagnostics;
using Avalonia.Media.Imaging;
using MajMusic.Core.Abstractions;
using MajMusic.Core.Models;

namespace MajMusicView
{
    /// <summary>Runs native chart practice over one set of resolved media.</summary>
    public sealed partial class MajMusicPreviewSession : IMajViewPreviewSession
    {
        private static readonly TimeSpan PlaybackTick = TimeSpan.FromMilliseconds(10);
        private static readonly TimeSpan PositionReportInterval = TimeSpan.FromMilliseconds(100);
        private readonly Lock _gate = new();
        private readonly Lock _clockGate = new();
        private readonly CancellationTokenSource _lifetime = new();
        private readonly SemaphoreSlim _wake = new(0, 1);
        private readonly Func<INativeChartMedia> _createMedia;
        private readonly Func<string, CancellationToken, Task<Stream>> _open;
        private readonly Dictionary<int, Scene> _originalScenes = new();
        private ChartIntent? _intent;
        private Scene? _scene;
        private (int Revision, ChartPreviewAssets Assets)? _draft;
        private SimaiSourceDocument? _originalSource;
        private SimaiSourceDocument? _source;
        private CancellationTokenSource? _load;
        private Task? _parse;
        private Task? _worker;
        private Task? _coverWork;
        private Task? _disposal;
        private INativeChartMedia? _media;
        private PlaybackSample _playbackSample;
        private int[]? _waveform;
        private Bitmap? _cover;
        private bool _closed;
        private volatile bool _mediaFailed;

        /// <summary>Prepares a native session before the initial difficulty and playback intent are known.</summary>
        public MajMusicPreviewSession(ChartPreviewAssets assets, Func<INativeChartMedia> createMedia,
            Func<string, CancellationToken, Task<Stream>> open)
        {
            Assets = assets;
            _createMedia = createMedia;
            _open = open;
        }

        /// <inheritdoc />
        public Uri Address { get; } = new($"majmusic-view://preview/{Guid.NewGuid():N}/");

        /// <inheritdoc />
        public ChartPreviewAssets Assets { get; }

        /// <summary>Gets the last chart prepared for display.</summary>
        public MajMusicChart? Chart => Volatile.Read(ref _scene)?.Chart;

        /// <summary>Gets the indexed source when a fully local preparation supplied it.</summary>
        public SimaiSourceDocument? SourceDocument => Volatile.Read(ref _source);

        /// <summary>Builds the initial difficulty on a worker before transport is requested.</summary>
        /// <param name="cancellationToken">Cancels preparation if the selection has changed.</param>
        public void PrepareInitialVisual(CancellationToken cancellationToken)
        {
            var difficulty = Assets.Difficulties[^1].Number;
            SimaiSourceDocument? source;
            lock (_gate)
            {
                if (_closed || _originalScenes.ContainsKey(difficulty))
                {
                    return;
                }
                cancellationToken.ThrowIfCancellationRequested();
                PrepareStillBackground();
                source = _originalSource;
            }
            source ??= SimaiSourceDocument.Parse(Assets.ChartText, cancellationToken);
            var scene = BuildScene(0, MajMusicChart.Create(source, difficulty, cancellationToken));
            lock (_gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_closed)
                {
                    return;
                }
                _originalSource ??= source;
                _source ??= _originalSource;
                _originalScenes.TryAdd(difficulty, scene);
            }
        }

        /// <summary>Displays the worker-prepared chart and visibility index together.</summary>
        /// <param name="playfield">The attached native surface.</param>
        public void ApplyChartTo(MajMusicPlayfield playfield)
        {
            var scene = Volatile.Read(ref _scene);
            playfield.SetChart(scene?.Chart, scene?.Schedule);
        }

        /// <summary>Gets the decoded cover owned by this session.</summary>
        public Bitmap? Cover => Volatile.Read(ref _cover);

        /// <summary>Gets the composited image produced by the platform decoder.</summary>
        public Avalonia.Media.IImage? VideoFrame => Volatile.Read(ref _media)?.VideoFrame;

        /// <summary>Gets whether the media worker stopped before or during playback.</summary>
        public bool MediaFailed => _mediaFailed;

        /// <summary>Gets the playfield time from the same audio sample used to schedule feedback.</summary>
        /// <param name="seekRevision">The seek identity currently shown by the host.</param>
        /// <param name="seconds">The live audio position, projected up to one playback tick past the sample.</param>
        /// <returns>Whether the session has a playing sample for the current chart and seek.</returns>
        public bool TryGetLivePosition(int seekRevision, out double seconds)
        {
            PlaybackSample sample;
            lock (_clockGate)
            {
                sample = _playbackSample;
            }
            var intent = Volatile.Read(ref _intent);
            if (intent is not { Playing: true } || _mediaFailed || _lifetime.IsCancellationRequested
                || sample.Rate <= 0 || sample.Rate != intent.Options.Speed || sample.Generation != intent.Generation
                || sample.SeekRevision != seekRevision || intent.SeekRevision != seekRevision)
            {
                seconds = 0;
                return false;
            }

            var elapsed = Math.Clamp(Stopwatch.GetElapsedTime(sample.Timestamp).TotalSeconds, 0, PlaybackTick.TotalSeconds);
            seconds = Math.Min(sample.Position + elapsed * sample.Rate, sample.End);
            return true;
        }

        /// <summary>Notifies the host when the visible chart, cover or video image changes.</summary>
        public event EventHandler? VisualChanged;

        /// <inheritdoc />
        public event Action<ChartFrame>? FrameReceived;

        /// <summary>Reuses an immutable source index already prepared for the text viewer.</summary>
        public void UseSource(SimaiSourceDocument document)
        {
            lock (_gate)
            {
                if (!_closed)
                {
                    _source = document;
                    if (document.Text == Assets.ChartText)
                    {
                        _originalSource = document;
                    }
                }
            }
        }

        /// <inheritdoc />
        public bool TryStageChartDraft(ChartPreviewAssets assets, int revision)
        {
            lock (_gate)
            {
                if (_closed || revision <= (_draft?.Revision ?? 0)
                    || (assets.AudioPath, assets.CoverPath, assets.VideoPath) != (Assets.AudioPath, Assets.CoverPath, Assets.VideoPath))
                {
                    return false;
                }
                _draft = (revision, assets);
                return true;
            }
        }

        /// <inheritdoc />
        public void SetIntent(ChartIntent intent)
        {
            var publishVisual = false;
            lock (_gate)
            {
                if (_closed || _intent is { } previous && previous.Revision >= intent.Revision)
                {
                    return;
                }
                var changedChart = _intent?.Generation != intent.Generation;
                Volatile.Write(ref _intent, intent);
                if (changedChart)
                {
                    _load?.Cancel();
                    if (intent.DraftRevision == 0 && _originalScenes.TryGetValue(intent.Difficulty, out var cached))
                    {
                        _source = _originalSource;
                        Volatile.Write(ref _scene, cached with { Generation = intent.Generation });
                        publishVisual = true;
                    }
                    else
                    {
                        var assets = intent.DraftRevision > 0 && _draft is { } draft && draft.Revision == intent.DraftRevision
                            ? draft.Assets : Assets;
                        var source = ReferenceEquals(assets, Assets) ? _originalSource
                            : _source?.Text == assets.ChartText ? _source : null;
                        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                        _load = cancellation;
                        _parse = Task.Run(() => ParseScene(assets, intent, source, cancellation));
                    }
                }
                if (_worker is null)
                {
                    _worker = Task.Run(RunMediaAsync);
                    PrepareStillBackground();
                }
                Wake();
            }
            if (publishVisual)
            {
                VisualChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        private static Scene BuildScene(int generation, MajMusicChart chart) =>
            new(generation, chart, new PlayfieldSchedule(chart), NativeChartEffects.Build(chart));

        private void ParseScene(ChartPreviewAssets assets, ChartIntent intent, SimaiSourceDocument? source, CancellationTokenSource request)
        {
            try
            {
                var token = request.Token;
                var difficulty = assets.Difficulties.Any(level => level.Number == intent.Difficulty)
                    ? intent.Difficulty : assets.Difficulties[^1].Number;
                source ??= SimaiSourceDocument.Parse(assets.ChartText, token);
                var chart = MajMusicChart.Create(source, difficulty, token);
                var scene = BuildScene(intent.Generation, chart);
                lock (_gate)
                {
                    if (_closed || request.IsCancellationRequested || !ReferenceEquals(_load, request))
                    {
                        return;
                    }
                    _source = source;
                    if (intent.DraftRevision == 0)
                    {
                        _originalSource = source;
                        _originalScenes[difficulty] = scene;
                    }
                    Volatile.Write(ref _scene, scene);
                    Wake();
                }
                VisualChanged?.Invoke(this, EventArgs.Empty);
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                if (!request.IsCancellationRequested)
                {
                    ReportFailure(intent, exception);
                }
            }
            finally
            {
                lock (_gate)
                {
                    if (ReferenceEquals(_load, request))
                    {
                        _load = null;
                    }
                }
                request.Dispose();
            }
        }

        // Called under _gate. A PV owns the background from entry, including while its first frame decodes.
        private void PrepareStillBackground(bool videoUnavailable = false)
        {
            if ((videoUnavailable || _resolveVideo is null && Assets.VideoPath is null) && Assets.CoverPath is { } path)
            {
                _coverWork ??= Task.Run(() => LoadCoverAsync(path));
            }
        }

        private async Task LoadCoverAsync(string path)
        {
            var token = _lifetime.Token;
            try
            {
                using var stream = await _open(path, token).ConfigureAwait(false);
                var cover = Bitmap.DecodeToWidth(stream, 768);
                lock (_gate)
                {
                    if (_closed)
                    {
                        cover.Dispose();
                        return;
                    }
                    Volatile.Write(ref _cover, cover);
                }
                VisualChanged?.Invoke(this, EventArgs.Empty);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception exception) when (exception is IOException or ArgumentException or InvalidOperationException or NotSupportedException)
            {
                Trace.TraceWarning("Chart preview cover: {0}", exception.GetType().Name);
            }
        }

        private async Task RunMediaAsync()
        {
            var token = _lifetime.Token;
            Task? waveformWork = null;
            try
            {
                var media = _createMedia();
                Volatile.Write(ref _media, media);
                media.VideoFrameChanged += OnMediaFrameChanged;
                media.VideoUnavailable += OnVideoUnavailable;
                await media.OpenAsync(_resolveVideo is null || Assets.VideoPath is null ? Assets : Assets with { VideoPath = null }, token)
                    .ConfigureAwait(false);
                if (!(media.Duration > 0) || !double.IsFinite(media.Duration))
                {
                    throw new InvalidDataException("谱面音轨没有有效时长。");
                }
                ChartIntent? applied = null;
                var generation = -1;
                var nextCue = 0;
                double? parkedPosition = null;
                var waveformGeneration = -1;
                var reportedPlaying = false;
                var report = Stopwatch.GetTimestamp();
                while (!token.IsCancellationRequested)
                {
                    var intent = Volatile.Read(ref _intent);
                    var scene = Volatile.Read(ref _scene);
                    if (intent is null || scene?.Generation != intent.Generation)
                    {
                        if (media.Playing)
                        {
                            await media.SetPlayingAsync(false, token).ConfigureAwait(false);
                        }
                        await _wake.WaitAsync(token).ConfigureAwait(false);
                        continue;
                    }

                    var duration = media.Duration;
                    var end = Math.Clamp(intent.FocusEnd ?? duration, 0, duration);
                    var changed = applied?.Revision != intent.Revision;
                    if (changed)
                    {
                        if (applied is null || applied.Options != intent.Options || applied.Gain != intent.Gain)
                        {
                            await media.ConfigureAsync(intent.Options, intent.Gain, token).ConfigureAwait(false);
                        }
                        var seek = applied?.SeekRevision != intent.SeekRevision || generation != scene.Generation;
                        var target = seek ? Math.Clamp(intent.Position, 0, end) : parkedPosition ?? media.Position;
                        var shouldPlay = intent.Playing && target < end;
                        if (media.Playing && !shouldPlay)
                        {
                            await media.SetPlayingAsync(false, token).ConfigureAwait(false);
                        }
                        if (seek)
                        {
                            await media.SeekAsync(target, token).ConfigureAwait(false);
                            parkedPosition = target;
                            nextCue = NativeChartEffects.Locate(scene.Cues, target + intent.Options.OffsetMs / 1000);
                        }
                        else if (applied?.Options.OffsetMs != intent.Options.OffsetMs)
                        {
                            nextCue = NativeChartEffects.Locate(scene.Cues, media.Position + intent.Options.OffsetMs / 1000);
                        }
                        if (media.Playing != shouldPlay)
                        {
                            await media.SetPlayingAsync(shouldPlay, token).ConfigureAwait(false);
                        }
                        if (shouldPlay)
                        {
                            parkedPosition = null;
                        }
                        applied = intent;
                    }

                    // A newer seek or pause might have arrived while awaiting the platform transport.
                    if (!ReferenceEquals(intent, Volatile.Read(ref _intent)))
                    {
                        continue;
                    }
                    if (!_mediaOpened)
                    {
                        lock (_gate)
                        {
                            _mediaOpened = true;
                            UpdateDeferredVideo();
                        }
                    }

                    if (generation != scene.Generation)
                    {
                        generation = scene.Generation;
                        FrameReceived?.Invoke(new ChartFrame(generation, intent.Revision, parkedPosition ?? media.Position, duration,
                            media.Playing, Notes: scene.Chart.CreateTimeline(duration)));
                    }
                    // A decoder can seek only to a sample or millisecond. Keep a paused judgement at its exact chart time.
                    var sampleTime = Stopwatch.GetTimestamp();
                    var position = Math.Clamp(parkedPosition ?? media.Position, 0, duration);
                    var playing = media.Playing;
                    var reachedDecoderEnd = !changed && reportedPlaying && intent.Playing && position >= end;
                    if (playing || reachedDecoderEnd)
                    {
                        var cueTime = Math.Min(position, end) + intent.Options.OffsetMs / 1000;
                        nextCue = NativeChartEffects.PlayThrough(scene.Cues, nextCue, cueTime, intent, media);
                        if (position >= end)
                        {
                            if (playing)
                            {
                                await media.SetPlayingAsync(false, token).ConfigureAwait(false);
                                await media.SeekAsync(end, token).ConfigureAwait(false);
                            }
                            parkedPosition = end;
                            position = end;
                            playing = false;
                            changed = true;
                        }
                    }
                    lock (_clockGate)
                    {
                        _playbackSample = new(generation, intent.SeekRevision, position, end, playing ? intent.Options.Speed : 0, sampleTime);
                    }
                    if (intent.NeedWaveform && waveformGeneration != generation)
                    {
                        waveformWork ??= Task.Run(() => LoadWaveformAsync(media, token));
                        if (Volatile.Read(ref _waveform) is { } peaks)
                        {
                            waveformGeneration = generation;
                            FrameReceived?.Invoke(new ChartFrame(generation, intent.Revision, position, duration, playing, Waveform: peaks));
                        }
                    }
                    if (changed || reportedPlaying != playing || Stopwatch.GetElapsedTime(report) >= PositionReportInterval)
                    {
                        FrameReceived?.Invoke(new ChartFrame(generation, intent.Revision, position, duration, playing));
                        reportedPlaying = playing;
                        report = Stopwatch.GetTimestamp();
                    }
                    await _wake.WaitAsync(playing ? PlaybackTick : Timeout.InfiniteTimeSpan, token)
                        .ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                _mediaFailed = true;
                if (Volatile.Read(ref _intent) is { } intent)
                {
                    ReportFailure(intent, exception);
                }
            }
            finally
            {
                if (waveformWork is not null)
                {
                    await waveformWork.ConfigureAwait(false);
                }
            }
        }

        private async Task LoadWaveformAsync(INativeChartMedia media, CancellationToken token)
        {
            try
            {
                if (await media.ReadWaveformAsync(token).ConfigureAwait(false) is { } peaks)
                {
                    lock (_gate)
                    {
                        if (!_closed)
                        {
                            Volatile.Write(ref _waveform, peaks);
                            Wake();
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                Trace.TraceWarning("Chart preview waveform: {0}", exception);
            }
        }

        private void Wake()
        {
            if (_wake.CurrentCount == 0)
            {
                _wake.Release();
            }
        }

        private void OnMediaFrameChanged(object? sender, EventArgs args) => VisualChanged?.Invoke(this, EventArgs.Empty);

        private void OnVideoUnavailable(object? sender, EventArgs args)
        {
            lock (_gate)
            {
                if (!_closed)
                {
                    PrepareStillBackground(videoUnavailable: true);
                }
            }
        }

        private void ReportFailure(ChartIntent intent, Exception exception)
        {
            Trace.TraceWarning("Native chart preview: {0}", exception);
            FrameReceived?.Invoke(new ChartFrame(intent.Generation, intent.Revision, 0, 0, false, Failed: true));
        }

        /// <inheritdoc />
        public ValueTask DisposeAsync()
        {
            lock (_gate)
            {
                if (_disposal is null)
                {
                    _closed = true;
                    _originalScenes.Clear();
                    _lifetime.Cancel();
                    _disposal = Task.Run(ReleaseAsync);
                }
                return new ValueTask(_disposal);
            }
        }

        private async Task ReleaseAsync()
        {
            try
            {
                await Task.WhenAll(_worker ?? Task.CompletedTask, _parse ?? Task.CompletedTask, _coverWork ?? Task.CompletedTask,
                    _videoWork ?? Task.CompletedTask)
                    .ConfigureAwait(false);
            }
            finally
            {
                if (_media is { } media)
                {
                    media.VideoFrameChanged -= OnMediaFrameChanged;
                    media.VideoUnavailable -= OnVideoUnavailable;
                    await media.DisposeAsync().ConfigureAwait(false);
                }
                _cover?.Dispose();
                _lifetime.Dispose();
                _wake.Dispose();
            }
        }

        private readonly record struct PlaybackSample(int Generation, int SeekRevision, double Position, double End, double Rate, long Timestamp);

        private sealed record Scene(int Generation, MajMusicChart Chart, PlayfieldSchedule Schedule, NativeChartEffects.Cue[] Cues);
    }
}
