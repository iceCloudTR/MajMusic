#nullable enable

using System.Buffers.Binary;
using LibVLCSharp.Shared;
using SoundTouch;

namespace MajMusic.Preview
{
    /// <summary>Decodes audio without creating an output device and prepares a reusable slow-practice track.</summary>
    internal static class DesktopChartPcm
    {
        internal const double SlowTrackRate = .4;
        private const uint SlowSampleRate = 32_000;
        private const int SlowChannels = 2;

        internal static async Task DecodeAsync(LibVLC engine, string path, string destination,
            uint sampleRate, int channels, CancellationToken cancellationToken)
        {
            var address = destination.Replace('\\', '/').Replace("'", "\\'");
            var output = $":sout=#transcode{{acodec=s16l,channels={channels},samplerate={sampleRate}}}:std{{access=file,mux=raw,dst='{address}'}}";
            using var media = new Media(engine, path, FromType.FromPath, ":no-video", ":no-spu", ":no-audio-time-stretch", output);
            using var player = new MediaPlayer(media);
            var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            player.EndReached += (_, _) => completed.TrySetResult(true);
            player.EncounteredError += (_, _) => completed.TrySetResult(false);
            try
            {
                if (!player.Play() || !await completed.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false))
                {
                    throw new IOException("无法解码谱面音轨。");
                }
            }
            finally
            {
                player.Stop();
            }
        }

        internal static async Task<string> PrepareSlowTrackAsync(LibVLC engine, string path, CancellationToken token)
        {
            var prefix = Path.Combine(Path.GetTempPath(), $"MajMusic-practice-{Guid.NewGuid():N}");
            var raw = prefix + ".pcm";
            var wave = prefix + ".wav";
            try
            {
                await DecodeAsync(engine, path, raw, SlowSampleRate, SlowChannels, token).ConfigureAwait(false);
                Stretch(raw, wave, token);
                return wave;
            }
            catch
            {
                File.Delete(wave);
                throw;
            }
            finally
            {
                File.Delete(raw);
            }
        }

        private static void Stretch(string raw, string wave, CancellationToken token)
        {
            using var source = File.OpenRead(raw);
            using var destination = new FileStream(wave, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            const int bufferFrames = 2_048;
            const int frameSize = SlowChannels * sizeof(short);
            var processor = new SoundTouchProcessor { SampleRate = (int)SlowSampleRate, Channels = SlowChannels, Tempo = SlowTrackRate };
            processor.SetSetting(SettingId.UseQuickSeek, 1);
            var input = new byte[bufferFrames * frameSize];
            var output = new byte[input.Length];
            var samples = new float[bufferFrames * SlowChannels];
            destination.Position = 44;
            int read;
            while ((read = source.ReadAtLeast(input, input.Length, throwOnEndOfStream: false)) >= frameSize)
            {
                token.ThrowIfCancellationRequested();
                var frames = read / frameSize;
                for (var index = 0; index < frames * SlowChannels; index++)
                {
                    var sample = BinaryPrimitives.ReadInt16LittleEndian(input.AsSpan(index * sizeof(short)));
                    samples[index] = sample / 32768f;
                }
                processor.PutSamples(samples, frames);
                Drain();
            }
            processor.Flush();
            Drain();
            if (destination.Length <= 44 || destination.Length - 8 > uint.MaxValue)
            {
                throw new InvalidDataException("无法生成慢速练习音轨。");
            }
            using var headers = new BinaryWriter(destination, System.Text.Encoding.UTF8, leaveOpen: true);
            destination.Position = 0;
            headers.Write("RIFF"u8);
            headers.Write((uint)(destination.Length - 8));
            headers.Write("WAVEfmt "u8);
            headers.Write(16u);
            headers.Write((ushort)1);
            headers.Write((ushort)SlowChannels);
            headers.Write(SlowSampleRate);
            headers.Write(SlowSampleRate * frameSize);
            headers.Write((ushort)frameSize);
            headers.Write((ushort)16);
            headers.Write("data"u8);
            headers.Write((uint)(destination.Length - 44));

            void Drain()
            {
                int frames;
                while ((frames = processor.ReceiveSamples(samples, bufferFrames)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    for (var index = 0; index < frames * SlowChannels; index++)
                    {
                        var sample = (short)Math.Clamp(Math.Round(samples[index] * 32768), short.MinValue, short.MaxValue);
                        BinaryPrimitives.WriteInt16LittleEndian(output.AsSpan(index * sizeof(short)), sample);
                    }
                    destination.Write(output, 0, frames * frameSize);
                }
            }
        }
    }
}
