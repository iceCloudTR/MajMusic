#nullable enable

using Avalonia;
using MajMusic.Android.Preview;

namespace MajMusic.Tests
{
    /// <summary>Verifies PV sampling without needing a device or native decoder.</summary>
    internal static class AndroidChartVideoTests
    {
        internal static Task RunAsync()
        {
            // A cropped 9x6 picture with chroma samples interleaved with unused bytes.
            var y = new byte[9 * 6];
            for (var i = 0; i < y.Length; i++)
            {
                y[i] = (byte)(16 + 4 * i);
            }
            var u = new byte[10 * 3];
            var v = new byte[10 * 3];
            for (var i = 0; i < u.Length; i++)
            {
                u[i] = i % 2 == 0 ? (byte)(64 + 7 * (i / 2)) : byte.MaxValue;
                v[i] = i % 2 == 0 ? (byte)(224 - 9 * (i / 2)) : byte.MaxValue;
            }

            // Expected pixels from the original per-pixel projection, in rotated row order.
            ReadOnlySpan<uint> expected =
            [
                0xFFB6A5B8, 0xFFAA3A1E, 0xFFC80000,
                0xFFACAECB, 0xFFA04431, 0xFFBE0300,
                0xFFA7BCE3, 0xFF9B5148, 0xFFB91100,
                0xFFA2CAFA, 0xFF965F60, 0xFFB41F00
            ];
            var pixels = new int[expected.Length];
            var converter = new Yuv420FrameConverter();
            converter.Convert(new(y, 9, 1), new(u, 10, 2), new(v, 10, 2),
                new PixelRect(1, 1, 7, 5), new PixelSize(4, 3), 90, bt709: false, fullRange: false, pixels);

            for (var i = 0; i < pixels.Length; i++)
            {
                TestAssert.Equal(expected[i], unchecked((uint)pixels[i]),
                    $"A rotated, rescaled PV must use the correct cropped luma and chroma samples at pixel {i}.");
            }
            return Task.CompletedTask;
        }
    }
}
