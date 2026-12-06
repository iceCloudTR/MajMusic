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
            VerifyExactColorConversion(converter);
            return Task.CompletedTask;
        }

        private static void VerifyExactColorConversion(Yuv420FrameConverter converter)
        {
            const int lumaStride = 31;
            const int cbStride = 17;
            const int crStride = 19;
            const int sentinel = 0x1020304;
            var y = new byte[276];
            var u = new byte[81];
            var v = new byte[89];
            var noise = new Random(420);
            noise.NextBytes(y);
            noise.NextBytes(u);
            noise.NextBytes(v);
            var crop = new PixelRect(1, 1, 12, 8);

            foreach (var size in new[] { new PixelSize(3, 4), new PixelSize(7, 7), new PixelSize(11, 5), new PixelSize(15, 9) })
            foreach (var rotation in new[] { 0, 90, 180, 270 })
            foreach (var cbStep in new[] { 1, 2 })
            foreach (var crStep in new[] { 1, 2 })
            foreach (var bt709 in new[] { false, true })
            foreach (var fullRange in new[] { false, true })
            {
                var actual = new int[size.Width * size.Height + 4];
                Array.Fill(actual, sentinel);
                converter.Convert(new(y, lumaStride, 2), new(u, cbStride, cbStep), new(v, crStride, crStep),
                    crop, size, rotation, bt709, fullRange, actual);

                // Project the original integer conversion independently through the padded and cropped planes.
                var (redV, blueU, greenU, greenV) = (bt709, fullRange) switch
                {
                    (true, true) => (403, 475, 48, 120),
                    (false, true) => (359, 454, 88, 183),
                    (true, false) => (459, 541, 55, 136),
                    _ => (409, 516, 100, 208)
                };
                for (var row = 0; row < size.Height; row++)
                {
                    var sourceRow = crop.Y + row * crop.Height / size.Height;
                    for (var col = 0; col < size.Width; col++)
                    {
                        var sourceColumn = crop.X + col * crop.Width / size.Width;
                        var sample = y[sourceRow * lumaStride + sourceColumn * 2];
                        var colorU = u[sourceRow / 2 * cbStride + sourceColumn / 2 * cbStep] - 128;
                        var colorV = v[sourceRow / 2 * crStride + sourceColumn / 2 * crStep] - 128;
                        var light = (fullRange ? sample * 256 : Math.Max(0, sample - 16) * 298) + 128;
                        var r = Math.Clamp((light + redV * colorV) >> 8, 0, 255);
                        var g = Math.Clamp((light - greenU * colorU - greenV * colorV) >> 8, 0, 255);
                        var b = Math.Clamp((light + blueU * colorU) >> 8, 0, 255);
                        var expected = unchecked((int)0xff000000) | r << 16 | g << 8 | b;
                        var target = rotation switch
                        {
                            90 => col * size.Height + size.Height - row - 1,
                            180 => (size.Height - row - 1) * size.Width + size.Width - col - 1,
                            270 => (size.Width - col - 1) * size.Height + row,
                            _ => row * size.Width + col
                        };
                        TestAssert.Equal(expected, actual[target], "PV vector and scalar paths must preserve every BGRA byte.");
                    }
                }

                for (var index = size.Width * size.Height; index < actual.Length; index++)
                {
                    TestAssert.Equal(sentinel, actual[index], "PV vector writes must respect the frame and odd row tail.");
                }
            }
        }
    }
}
