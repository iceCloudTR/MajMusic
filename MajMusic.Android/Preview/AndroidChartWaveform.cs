#nullable enable

using Android.Content;
using Android.Media;
using Java.Interop;
using MajMusic.Core.Models;

namespace MajMusic.Android.Preview;

internal static class AndroidChartWaveform
{
    /// <summary>Decodes the original soundtrack into timed waveform peaks without touching audible playback.</summary>
    internal static unsafe int[]? Read(Context context, string path, double duration, CancellationToken token)
    {
        if (!(duration > 0) || !double.IsFinite(duration)) return null;
        using var decoder = new AndroidChartDecoder(context, path, video: false);
        var peaks = new int[ChartNoteTimeline.BinCount];
        var haveSamples = false;
        var rate = 0;
        var channels = 0;
        var encoding = Encoding.Pcm16bit;
        var sampleSize = sizeof(short);
        decoder.OutputFormatChanged += format =>
        {
            rate = format.GetInteger(MediaFormat.KeySampleRate);
            channels = format.GetInteger(MediaFormat.KeyChannelCount);
            encoding = format.ContainsKey("pcm-encoding") ? (Encoding)format.GetInteger("pcm-encoding") : Encoding.Pcm16bit;
            sampleSize = OperatingSystem.IsAndroidVersionAtLeast(31) && encoding == Encoding.Pcm24bitPacked ? 3
                : OperatingSystem.IsAndroidVersionAtLeast(31) && encoding == Encoding.Pcm32bit ? 4 : encoding switch
            {
                Encoding.Pcm8bit => 1,
                Encoding.Pcm16bit => 2,
                Encoding.PcmFloat => 4,
                _ => throw new InvalidDataException($"Unsupported PCM encoding {encoding}.")
            };
        };
        void ReadPcm(MediaCodec codec, int output, MediaCodec.BufferInfo info)
        {
            using var buffer = codec.GetOutputBuffer(output)!;
            var address = JniEnvironment.IO.GetDirectBufferAddress(buffer.PeerReference);
            if (channels <= 0 || rate <= 0 || address == 0 || info.Offset < 0 || info.Size > buffer.Capacity() - info.Offset)
                throw new InvalidDataException("Invalid decoded audio buffer.");
            var bytes = (byte*)address + info.Offset;
            var stride = channels * sampleSize;
            var frames = info.Size / stride;
            var firstFrame = Math.Max(0, info.PresentationTimeUs * rate / 1_000_000);
            var framesPerBin = duration * rate / peaks.Length;
            var index = 0;
            while (index < frames)
            {
                var bin = Math.Min(peaks.Length - 1, (int)((firstFrame + index) / framesPerBin));
                var end = bin == peaks.Length - 1 ? frames : Math.Clamp(
                    (int)Math.Ceiling((bin + 1) * framesPerBin - firstFrame), index + 1, frames);
                var peak = peaks[bin];
                for (var sample = index * channels; sample < end * channels; sample++)
                {
                    var ptr = bytes + sample * sampleSize;
                    var amplitude = sampleSize switch
                    {
                        1 => Math.Abs(*ptr - 128) / 128d,
                        2 => Math.Abs((int)*(short*)ptr) / 32768d,
                        3 => Math.Abs((ptr[0] | ptr[1] << 8 | (sbyte)ptr[2] << 16) / 8388608d),
                        _ => encoding == Encoding.PcmFloat ? Math.Min(1, Math.Abs(*(float*)ptr)) : Math.Abs(*(int*)ptr / 2147483648d)
                    };
                    peak = Math.Max(peak, (int)Math.Round(amplitude * 255));
                }
                peaks[bin] = peak;
                index = end;
            }
            haveSamples |= frames > 0;
        }
        Action<MediaCodec, int, MediaCodec.BufferInfo> consume = ReadPcm;
        while (!decoder.Ended) decoder.Read(consume, token);
        return haveSamples ? peaks : null;
    }
}
