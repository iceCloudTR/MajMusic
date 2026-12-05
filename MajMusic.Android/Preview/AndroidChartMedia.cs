#nullable enable

using System.Diagnostics;
using Android.Content;
using Avalonia.Media;
using MajMusic.Android.Audio;
using MajMusic.Core.Models;
using MajMusic.Core.Playback;
using MajMusicView;

namespace MajMusic.Android.Preview;

/// <summary>Runs an independent foreground chart transport, with the music file as its only clock.</summary>
internal sealed class AndroidChartMedia : INativeChartMedia
{
    private readonly Context _context;
    private readonly AndroidMediaPlayerBackend _audio;
    private readonly AndroidChartFocus _focus;
    private readonly Lock _clock = new();
    private AndroidChartEffects? _effects;
    private AndroidChartVideo? _video;
    private volatile bool _videoActive = true;
    private string? _audioPath;
    private long _sampleTime;
    private double _samplePosition;
    private double _rate = 1;
    private bool _playing;
    private bool _effectsEnabled;

    internal AndroidChartMedia(Context context)
    {
        _context = context.ApplicationContext ?? context;
        _focus = new AndroidChartFocus(_context);
        _audio = new AndroidMediaPlayerBackend(_context, _focus.AcquireAsync, _focus.Dispose);
        _focus.Lost += _audio.PauseForFocusLoss;
        _audio.StateChanged += OnAudioChanged;
    }

    public double Duration => _audio.Snapshot.Duration?.TotalSeconds ?? 0;
    public double Position
    {
        get
        {
            lock (_clock)
            {
                return Math.Clamp(CurrentClock(), 0, Duration);
            }
        }
    }
    public bool Playing => _audio.Snapshot.State == PlaybackState.Playing;
    public IImage? VideoFrame => _video?.Frame;
    public event EventHandler? VideoFrameChanged;
    public event EventHandler? VideoUnavailable;

    public async Task OpenAsync(ChartPreviewAssets assets, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await _audio.OpenAsync(assets.AudioPath, cancellationToken).ConfigureAwait(false);
        _audioPath = assets.AudioPath;
        if (assets.VideoPath is { } path)
        {
            StartVideo(path);
        }
    }

    public void StartVideo(string path)
    {
        var video = new AndroidChartVideo();
        _video = video;
        video.FrameChanged += OnVideoChanged;
        video.Start(_context, path, () => Position, () => Playing, () => _videoActive,
            () => VideoUnavailable?.Invoke(this, EventArgs.Empty));
    }

    public void SetVideoActive(bool active)
    {
        if (_videoActive != active)
        {
            _videoActive = active;
            _video?.Refresh();
        }
    }

    public Task<int[]?> ReadWaveformAsync(CancellationToken token) =>
        Task.Run(() => AndroidChartWaveform.Read(_context, _audioPath!, Duration, token), token);

    public async Task SeekAsync(double seconds, CancellationToken token)
    {
        _effects?.StopAll();
        await _audio.SeekAsync(TimeSpan.FromSeconds(seconds), token).ConfigureAwait(false);
        _video?.Refresh();
    }

    public async Task SetPlayingAsync(bool playing, CancellationToken token)
    {
        if (playing)
        {
            await WaitForEffectsAsync(token).ConfigureAwait(false);
            await _audio.PlayAsync(token).ConfigureAwait(false);
        }
        else
        {
            await _audio.PauseAsync(token).ConfigureAwait(false);
            _effects?.StopAll();
            _focus.Abandon();
        }
        _video?.Refresh();
    }

    public async Task ConfigureAsync(ChartPracticeOptions options, double gain, CancellationToken token)
    {
        if (_rate != options.Speed)
        {
            await _audio.SetPlaybackRateAsync(options.Speed, token).ConfigureAwait(false);
            lock (_clock)
            {
                _samplePosition = CurrentClock();
                _sampleTime = Stopwatch.GetTimestamp();
                _rate = options.Speed;
            }
        }
        var volume = (int)Math.Round(100 * Math.Clamp(gain * options.BgmVolume, 0, 1));
        if (volume != _audio.Preferences.Volume)
        {
            await _audio.SetVolumeAsync(volume, token).ConfigureAwait(false);
        }
        _effectsEnabled = gain > 0 && options.Effects > 0;
        if (!_effectsEnabled)
        {
            _effects?.StopAll();
        }
        else
        {
            // A silent drawer preview does not need a SoundPool or an extracted sample bank.
            _effects ??= new AndroidChartEffects(_context);
            if (Playing)
            {
                await WaitForEffectsAsync(token).ConfigureAwait(false);
            }
        }
    }

    private async Task WaitForEffectsAsync(CancellationToken token)
    {
        if (_effectsEnabled && _effects is not null && !await _effects.Ready.WaitAsync(token).ConfigureAwait(false))
        {
            throw new InvalidDataException("Android 无法载入谱面打击音效。");
        }
    }

    private double CurrentClock() => _playing
        ? _samplePosition + Stopwatch.GetElapsedTime(_sampleTime).TotalSeconds * _rate : _samplePosition;

    private void OnAudioChanged(object? sender, EventArgs args)
    {
        var state = _audio.Snapshot;
        lock (_clock)
        {
            _samplePosition = state.Position.TotalSeconds;
            _sampleTime = Stopwatch.GetTimestamp();
            _playing = state.State == PlaybackState.Playing;
        }
        if (!_playing)
        {
            _effects?.StopAll();
            _video?.Refresh();
            if (state.State is PlaybackState.Completed or PlaybackState.Failed)
            {
                _focus.Abandon();
            }
        }
    }

    private void OnVideoChanged(object? sender, EventArgs args) => VideoFrameChanged?.Invoke(this, args);
    public void PlayEffect(ChartPracticeEffect effect, double gain) => _effects?.Play(effect, gain);
    public void StopEffect(ChartPracticeEffect effect) => _effects?.Stop(effect);

    public async ValueTask DisposeAsync()
    {
        _focus.Lost -= _audio.PauseForFocusLoss;
        _audio.StateChanged -= OnAudioChanged;
        await _audio.DisposeAsync().ConfigureAwait(false);
        if (_video is { } video)
        {
            video.FrameChanged -= OnVideoChanged;
            await video.DisposeAsync().ConfigureAwait(false);
        }
        _effects?.Dispose();
    }
}
