#nullable enable

using Android.Content;
using Android.Media;
using MajMusicView;

namespace MajMusic.Android.Preview;

/// <summary>Mixes the bundled judgement sounds through Android's low-latency polyphonic player.</summary>
internal sealed class AndroidChartEffects : IDisposable
{
    private readonly SoundPool _pool;
    private readonly Dictionary<int, ChartPracticeEffect> _loading = new();
    private readonly Dictionary<ChartPracticeEffect, int> _sounds = new();
    private readonly HashSet<ChartPracticeEffect> _playFailures = new();
    private readonly Dictionary<ChartPracticeEffect, int> _voices = new();
    private readonly Lock _gate = new();
    private readonly TaskCompletionSource<bool> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task<bool> Ready => _ready.Task;

    internal AndroidChartEffects(Context context)
    {
        using var attributes = new AudioAttributes.Builder()!.SetUsage(AudioUsageKind.Media)!.SetContentType(AudioContentType.Sonification)!.Build()!;
        using var builder = new SoundPool.Builder();
        _pool = builder.SetMaxStreams(Enum.GetValues<ChartPracticeEffect>().Length)!.SetAudioAttributes(attributes)!.Build()!;
        _pool.LoadComplete += OnLoadComplete;
        try
        {
            using var path = Java.IO.File.CreateTempFile("chart-effects-", ".wav", context.CacheDir);
            try
            {
                var ranges = new List<(ChartPracticeEffect Effect, long Start, long Length)>();
                using (var bank = File.OpenWrite(path.AbsolutePath))
                {
                    foreach (var effect in Enum.GetValues<ChartPracticeEffect>())
                    {
                        using var wave = ChartEffectAudio.OpenWave(effect);
                        ranges.Add((effect, bank.Position, wave.Length));
                        wave.CopyTo(bank);
                    }
                }

                // SoundPool duplicates a read-only descriptor and asynchronously decodes each complete range.
                using var file = new Java.IO.FileInputStream(path);
                using var descriptor = file.FD!;
                lock (_gate)
                {
                    foreach (var (effect, start, length) in ranges)
                    {
                        var id = _pool.Load(descriptor, start, length, 1);
                        if (id != 0)
                        {
                            _loading.Add(id, effect);
                        }
                        else
                        {
                            global::Android.Util.Log.Warn("MajMusic.ChartAudio", $"SoundPool rejected {effect}.");
                        }
                    }
                    CompleteBankIfReady();
                }
            }
            finally
            {
                path.Delete();
            }
        }
        catch
        {
            _pool.Release();
            _pool.Dispose();
            throw;
        }
    }

    private void OnLoadComplete(object? sender, SoundPool.LoadCompleteEventArgs e)
    {
        lock (_gate)
        {
            if (!_loading.Remove(e.SampleId, out var effect))
            {
                return;
            }
            if (e.Status == 0)
            {
                _sounds.Add(effect, e.SampleId);
            }
            else
            {
                global::Android.Util.Log.Warn("MajMusic.ChartAudio", $"SoundPool could not decode {effect} (status {e.Status}).");
            }
            CompleteBankIfReady();
        }
    }

    private void CompleteBankIfReady()
    {
        if (_loading.Count == 0)
        {
            _ready.TrySetResult(_sounds.Count != 0);
        }
    }

    internal bool Play(ChartPracticeEffect effect, double gain)
    {
        lock (_gate)
        {
            if (!_sounds.TryGetValue(effect, out var sample)) return false;
            // MajView restarts its AudioSource for this channel while the other sounds continue.
            if (_voices.Remove(effect, out var previous))
            {
                _pool.Stop(previous);
            }
            var volume = (float)Math.Clamp(gain, 0, 1);
            var stream = _pool.Play(sample, volume, volume, 1, 0, 1);
            if (stream == 0)
            {
                if (_playFailures.Add(effect))
                {
                    global::Android.Util.Log.Warn("MajMusic.ChartAudio", $"SoundPool refused a voice for {effect}.");
                }
                return false;
            }
            _voices.Add(effect, stream);
            return true;
        }
    }

    internal void Stop(ChartPracticeEffect effect)
    {
        lock (_gate)
        {
            if (_voices.Remove(effect, out var stream)) _pool.Stop(stream);
        }
    }

    internal void StopAll()
    {
        lock (_gate)
        {
            foreach (var stream in _voices.Values)
            {
                _pool.Stop(stream);
            }
            _voices.Clear();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _loading.Clear();
            _sounds.Clear();
            _voices.Clear();
            _pool.LoadComplete -= OnLoadComplete;
            _pool.Release();
            _pool.Dispose();
            _ready.TrySetCanceled();
        }
    }
}
