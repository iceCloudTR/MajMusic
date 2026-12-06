#nullable enable

using Android.Content;
using Android.Media;
using MajMusic.Core.Models;
using MajMusicView;

namespace MajMusic.Android.Preview;

/// <summary>Streams all Android chart effects through one bounded, low-latency audio track.</summary>
internal sealed class AndroidChartEffects : IDisposable
{
    private readonly Lock _gate = new();
    private readonly ManualResetEventSlim _active = new();
    private readonly AudioTrack _track;
    private readonly AndroidChartEffectMix _mix;
    private readonly short[] _frames;
    private readonly Thread _writer;
    private int _position;
    private bool _disposed;

    internal AndroidChartEffects(Context context)
    {
        var audio = context.GetSystemService(Context.AudioService) as AudioManager;
        var sampleRate = ReadOutputProperty(audio, AudioManager.PropertyOutputSampleRate, 48_000);
        var framesPerBurst = Math.Clamp(ReadOutputProperty(audio, AudioManager.PropertyOutputFramesPerBuffer, sampleRate / 250), 96, 480);
        var targetBuffer = framesPerBurst * 3;
        var minimumBytes = AudioTrack.GetMinBufferSize(sampleRate, ChannelOut.Mono, Encoding.Pcm16bit);

        _mix = new AndroidChartEffectMix(sampleRate);
        _frames = new short[framesPerBurst];
        _position = _frames.Length;
        using var attributes = new AudioAttributes.Builder()!.SetUsage(AudioUsageKind.Media)!
            .SetContentType(AudioContentType.Sonification)!.Build()!;
        using var format = new AudioFormat.Builder()!.SetSampleRate(sampleRate)!
            .SetEncoding(Encoding.Pcm16bit)!.SetChannelMask(ChannelOut.Mono)!.Build()!;
        using var builder = new AudioTrack.Builder()!.SetAudioAttributes(attributes)!.SetAudioFormat(format)!
            .SetTransferMode(AudioTrackMode.Stream)!.SetBufferSizeInBytes(Math.Max(minimumBytes, targetBuffer * sizeof(short)))!;
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            builder.SetPerformanceMode(AudioTrackPerformanceMode.LowLatency);
        }

        _track = builder.Build() ?? throw new InvalidOperationException("Android could not open the chart effect stream.");
        if (_track.State != AudioTrackState.Initialized)
        {
            _track.Dispose();
            throw new InvalidOperationException("Android could not initialize the chart effect stream.");
        }
        if (OperatingSystem.IsAndroidVersionAtLeast(24))
        {
            _track.SetBufferSizeInFrames(targetBuffer);
        }
        if (OperatingSystem.IsAndroidVersionAtLeast(31))
        {
            _track.SetStartThresholdInFrames(framesPerBurst);
        }

        _writer = new Thread(WriteAudio) { IsBackground = true, Name = "MajMusic chart effects" };
        _writer.Start();
    }

    internal void Start()
    {
        lock (_gate)
        {
            if (!_disposed && !_active.IsSet)
            {
                _track.Play();
                _active.Set();
            }
        }
    }

    internal void Play(ChartPracticeEffect effect, double gain)
    {
        lock (_gate)
        {
            if (!_disposed && _active.IsSet)
            {
                _mix.Play(effect, gain);
            }
        }
    }

    internal void ApplyMix(ChartPracticeOptions options, double gain, float ceiling)
    {
        lock (_gate)
        {
            _mix.ApplyMix(options, gain, ceiling);
        }
    }

    internal void Stop(ChartPracticeEffect effect)
    {
        lock (_gate)
        {
            _mix.Stop(effect);
        }
    }

    internal void Suspend()
    {
        lock (_gate)
        {
            _mix.Clear();
            _position = _frames.Length;
            if (_disposed || !_active.IsSet)
            {
                return;
            }
            _active.Reset();
            _track.Pause();
            _track.Flush();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            // Wake the writer even when its track was suspended.
            _active.Set();
        }

        _writer.Join();
        _track.Release();
        _track.Dispose();
        _active.Dispose();
    }

    private void WriteAudio()
    {
        try
        {
            global::Android.OS.Process.SetThreadPriority(global::Android.OS.ThreadPriority.Audio);
        }
        catch (Java.Lang.SecurityException)
        {
            // A platform may keep app-owned threads at their default priority.
        }
        while (true)
        {
            _active.Wait();
            bool waitingForSpace;
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }
                if (!_active.IsSet)
                {
                    continue;
                }
                if (_position == _frames.Length)
                {
                    _mix.Render(_frames);
                    _position = 0;
                }

                var written = _track.Write(_frames, _position, _frames.Length - _position, WriteMode.NonBlocking);
                if (written < 0)
                {
                    global::Android.Util.Log.Warn("MajMusic.ChartAudio", $"AudioTrack write failed with status {written}.");
                    _active.Reset();
                    continue;
                }
                _position += written;
                waitingForSpace = written == 0;
            }
            if (waitingForSpace)
            {
                Thread.Sleep(2);
            }
        }
    }

    private static int ReadOutputProperty(AudioManager? audio, string property, int fallback) =>
        int.TryParse(audio?.GetProperty(property), out var value) && value > 0 ? value : fallback;
}
