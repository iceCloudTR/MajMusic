#nullable enable

using System.Diagnostics;
using LibVLCSharp.Shared;
using MajMusic.Core.Models;

namespace MajMusic.Preview
{
    /// <summary>Decodes peaks without creating an audible output or changing the transport clock.</summary>
    internal static class DesktopChartWaveform
    {
        private const uint SampleRate = 16_000;

        internal static async Task<int[]?> ReadAsync(LibVLC engine, string path, double duration, CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var destination = Path.Combine(Path.GetTempPath(), $"MajMusic-waveform-{Guid.NewGuid():N}.pcm");
                var accumulator = new PeakAccumulator(Math.Max(1, (long)(duration * SampleRate)));
                try
                {
                    await DesktopChartPcm.DecodeAsync(engine, path, destination, SampleRate, 1, cancellationToken).ConfigureAwait(false);
                    using var audio = File.OpenRead(destination);
                    var bytes = new byte[32_768];
                    int read;
                    while ((read = await audio.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false)) >= 2)
                    {
                        accumulator.Add(bytes.AsSpan(0, read & ~1));
                    }
                    return accumulator.GetPeaks();
                }
                finally
                {
                    File.Delete(destination);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return null;
            }
            catch (Exception exception) when (exception is VLCException or IOException or TimeoutException)
            {
                Trace.TraceWarning("MajMusic native waveform skipped: {0}", exception.Message);
                return null;
            }
        }

        private sealed class PeakAccumulator(long totalSamples)
        {
            private readonly int[] _peaks = new int[ChartNoteTimeline.BinCount];
            private long _nextOffset;

            internal void Add(ReadOnlySpan<byte> samples)
            {
                var count = samples.Length / sizeof(short);
                var offset = 0;
                while (offset < count)
                {
                    var bin = (int)((_nextOffset + offset) * _peaks.Length / totalSamples);
                    if (bin >= _peaks.Length)
                    {
                        break;
                    }
                    var boundary = (long)Math.Ceiling((bin + 1) * (double)totalSamples / _peaks.Length) - _nextOffset;
                    var end = (int)Math.Min(count, boundary);
                    var peak = _peaks[bin];
                    for (; offset < end; offset++)
                    {
                        var sample = System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(samples[(offset * sizeof(short))..]);
                        peak = Math.Max(peak, Math.Abs((int)sample));
                    }
                    _peaks[bin] = peak;
                }
                _nextOffset += count;
            }

            internal int[]? GetPeaks() => _nextOffset > 0
                ? _peaks.Select(peak => (int)Math.Round(peak * 255 / 32768d)).ToArray()
                : null;
        }
    }
}
