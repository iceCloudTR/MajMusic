#nullable enable

using MajMusicView;
using SkiaSharp;

namespace MajMusic.Tests
{
    internal static partial class MajMusicPlayfieldTests
    {
        private static void VerifyRetainedFireworkMaterial()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }
            using var material = MajMusicPlayfield.RayMaterial.Create() ??
                throw new InvalidOperationException("The firework material must compile on the supported Skia runtime.");
            foreach (var (fade, phase) in new[] { (64, 2), (52, 4), (52, 4), (64, 2) })
            {
                using var expected = new SKBitmap(256, 256);
                using var actual = new SKBitmap(256, 256);
                using (var original = CreateFireworkCanvas(expected))
                using (var batched = CreateFireworkCanvas(actual))
                {
                    material.DrawBands(original, fade, phase, 1);
                    TestAssert.True(material.TryDrawUnion(batched, fade, phase), "The cached ray shader must draw successfully.");
                }
                var separatePixels = expected.GetPixelSpan();
                var unifiedPixels = actual.GetPixelSpan();
                var comparedChannels = 0;
                var differingChannels = 0;
                for (var index = 0; index < separatePixels.Length; index++)
                {
                    if (index % 4 != 3 && separatePixels[index] > 8)
                    {
                        comparedChannels++;
                    }
                    if (Math.Abs(separatePixels[index] - unifiedPixels[index]) > 5)
                    {
                        differingChannels++;
                    }
                }
                TestAssert.True(comparedChannels > 1_000 && differingChannels <= 20,
                    $"The retained shader must preserve the visible ray gradients after a fade or palette change. Channels beyond tolerance: {differingChannels}.");
            }
        }

        private static SKCanvas CreateFireworkCanvas(SKBitmap target)
        {
            var canvas = new SKCanvas(target);
            canvas.Clear(SKColors.Black);
            canvas.Translate(128.25f, 127.8f);
            canvas.RotateDegrees(23.6f);
            canvas.Scale(380);
            return canvas;
        }
    }
}
