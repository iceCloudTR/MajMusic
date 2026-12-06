#nullable enable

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
    private AndroidChartEffects? _effects;
    private AndroidChartVideo? _video;
    private volatile bool _videoActive = true;
    private string? _audioPath;
    private double _rate = 1;
    private ChartPracticeOptions _options = new();
    private double _gain;
    private float _effectCeiling;

    internal AndroidChartMedia(Context context)
    {
        _context = context.ApplicationContext ?? context;
        _focus = new AndroidChartFocus(_context);
        _audio = new AndroidMediaPlayerBackend(_context, _focus.AcquireAsync, _focus.Dispose, useChartClock: true);
        _focus.Lost += _audio.PauseForFocusLoss;
        _audio.StateChanged += OnAudioChanged;
    }

    public double Duration => _audio.Snapshot.Duration?.TotalSeconds ?? 0;
    public double Position => Math.Clamp(_audio.ChartClock.Position, 0, Duration);

    /// <inheritdoc />
    public (double Position, double Rate) ReadClock(double requestedRate) => _audio.ChartClock;

    /// <inheritdoc />
    public (double Position, double Rate)? ReadVisualClock() => _audio.ChartClock;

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
        _effects?.Suspend();
        await _audio.SeekAsync(TimeSpan.FromSeconds(seconds), token).ConfigureAwait(false);
        if (Playing && _effectCeiling > 0)
        {
            _effects?.Start();
        }
        _video?.Refresh();
    }

    public async Task SetPlayingAsync(bool playing, CancellationToken token)
    {
        if (playing)
        {
            PrepareEffectsForPlayback(token);
            await _audio.PlayAsync(token).ConfigureAwait(false);
            if (_effectCeiling > 0)
            {
                _effects?.Start();
            }
        }
        else
        {
            await _audio.PauseAsync(token).ConfigureAwait(false);
            _effects?.Suspend();
            _focus.Abandon();
        }
        _video?.Refresh();
    }

    public async Task ConfigureAsync(ChartPracticeOptions options, double gain, CancellationToken token)
    {
        if (_rate != options.Speed)
        {
            await _audio.SetPlaybackRateAsync(options.Speed, token).ConfigureAwait(false);
            _rate = options.Speed;
        }
        var levels = AndroidChartEffectMix.GetLevels(options, gain);
        _options = options;
        _gain = gain;
        if (levels.EffectCeiling == 0)
        {
            _effects?.Suspend();
        }
        if (levels.MusicVolume > _audio.Preferences.Volume)
        {
            _effects?.ApplyMix(options, gain, levels.EffectCeiling);
        }
        if (levels.MusicVolume != _audio.Preferences.Volume)
        {
            await _audio.SetVolumeAsync(levels.MusicVolume, token).ConfigureAwait(false);
        }
        _effectCeiling = levels.EffectCeiling;
        _effects?.ApplyMix(options, gain, _effectCeiling);
        if (Playing && _effectCeiling > 0)
        {
            PrepareEffectsForPlayback(token);
            _effects?.Start();
        }
    }

    private void PrepareEffectsForPlayback(CancellationToken token)
    {
        if (_effectCeiling <= 0 || _effects is not null)
        {
            return;
        }

        // Prepare the cue stream on the playback worker before the soundtrack starts.
        token.ThrowIfCancellationRequested();
        _effects = new AndroidChartEffects(_context);
        _effects.ApplyMix(_options, _gain, _effectCeiling);
    }

    private void OnAudioChanged(object? sender, EventArgs args)
    {
        var state = _audio.Snapshot;
        if (state.State != PlaybackState.Playing)
        {
            _effects?.Suspend();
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
        _effects?.Suspend();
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
