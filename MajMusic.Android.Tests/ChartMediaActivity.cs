#nullable enable

using Android.App;
using Android.OS;
using MajMusic.Android.Preview;
using MajMusic.Core.Models;
using MajMusicView;

namespace MajMusic.Android.NativeTests;

/// <summary>Checks actual Android decoding and sound-bank loading under the test application's private UID.</summary>
[Activity(Name = "com.icecloud.majmusic.tests.ChartMediaActivity", Exported = true)]
public sealed class ChartMediaActivity : Activity
{
    protected override async void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        var root = FilesDir!.AbsolutePath;
        var path = Path.Combine(root, "chart-native-test.wav");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            const int rate = 44100;
            const double duration = 60.192;
            var frames = (int)Math.Round(duration * rate);
            using (var writer = new BinaryWriter(File.Create(path)))
            {
                writer.Write("RIFF"u8);
                writer.Write(36 + frames * sizeof(short));
                writer.Write("WAVEfmt "u8);
                writer.Write(16);
                writer.Write((short)1);
                writer.Write((short)1);
                writer.Write(rate);
                writer.Write(rate * sizeof(short));
                writer.Write((short)2);
                writer.Write((short)16);
                writer.Write("data"u8);
                writer.Write(frames * sizeof(short));
                for (var index = 0; index < frames; index++)
                {
                    writer.Write((short)(index < frames / 2 ? 0 : Math.Sin(index * Math.PI / 8) * 16384));
                }
            }
            var peaks = await Task.Run(() => AndroidChartWaveform.Read(this, path, duration, timeout.Token));
            if (peaks?.Length != ChartNoteTimeline.BinCount || peaks.Take(60).Any(value => value != 0)
                || peaks.Skip(68).Any(value => value is < 126 or > 129))
            {
                throw new InvalidDataException("The quiet and loud waveform bins did not match the source.");
            }
            using var effects = new AndroidChartEffects(this);
            await effects.Ready.WaitAsync(timeout.Token);
            foreach (var effect in Enum.GetValues<ChartPracticeEffect>())
            {
                if (!effects.Play(effect, .25))
                {
                    throw new InvalidOperationException($"SoundPool rejected the prepared {effect} sample.");
                }
                effects.ApplyMix(new ChartPracticeOptions(Effects: .5, ExVolume: .2), .6);
                effects.Stop(effect);
            }
            effects.StopAll();
            global::Android.Util.Log.Info("MajMusic.ChartTest", "PASS waveform and judgement sound bank");
        }
        catch (Exception exception)
        {
            global::Android.Util.Log.Error("MajMusic.ChartTest", $"FAIL {exception}");
        }
        finally
        {
            File.Delete(path);
            Finish();
        }
    }
}
