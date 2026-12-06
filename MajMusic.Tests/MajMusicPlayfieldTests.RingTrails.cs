#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using MajMusicView;
using SkiaSharp;

namespace MajMusic.Tests
{
    internal static partial class MajMusicPlayfieldTests
    {
        private static void VerifyMeshedRingJudgmentTrail()
        {
            foreach (var diameter in new[] { 180d, 389.2 })
            {
                foreach (var age in new[] { .001, .012, .025, .034, .047, .06, .067, .11, .182, .222, .255 })
                {
                    var full = new RingTrailSample(diameter, age, useMesh: false);
                    var cropped = new RingTrailSample(diameter, age, useMesh: true);
                    full.Arrange(new Rect(0, 0, Side, Side));
                    cropped.Arrange(new Rect(0, 0, Side, Side));
                    AssertMatchingTrail(Capture(full), Capture(cropped), diameter, age);
                }
            }
        }

        private static void AssertMatchingTrail(byte[] reference, byte[] mesh, double diameter, double age)
        {
            if (reference.SequenceEqual(mesh))
            {
                return;
            }

            // Moving the growth scale into the mesh transform can change rounding at isolated pixels.
            using var referenceBitmap = SKBitmap.Decode(reference);
            using var meshBitmap = SKBitmap.Decode(mesh);
            using var referencePixmap = referenceBitmap.PeekPixels();
            using var meshPixmap = meshBitmap.PeekPixels();
            var referencePixels = referencePixmap.GetPixelSpan();
            var meshPixels = meshPixmap.GetPixelSpan();
            var changed = 0;
            var maximum = 0;
            for (var index = 0; index < referencePixels.Length; index++)
            {
                var difference = Math.Abs(referencePixels[index] - meshPixels[index]);
                if (difference != 0)
                {
                    changed++;
                    maximum = Math.Max(maximum, difference);
                }
            }
            TestAssert.True(age < 4d / 60 && changed <= 24 && maximum <= 2,
                $"The ring trail mesh changed {changed} channels by up to {maximum} at {diameter} pixels and {age} seconds.");
        }

        private sealed class RingTrailSample(double diameter, double age, bool useMesh) : Control
        {
            public override void Render(DrawingContext context)
            {
                const double radius = PlayfieldCoordinates.DiscRadius;
                var scale = diameter / (2 * radius);
                context.DrawRectangle(Brushes.SlateGray, null, new Rect(5.3, 8.7, Side / 2d, Side - 17.4));
                using var projection = context.PushTransform(Matrix.CreateScale(scale, scale)
                    * Matrix.CreateTranslation(Side / 2d + .33, Side / 2d - .27));
                using var aperture = context.PushGeometryClip(new EllipseGeometry(new Rect(-radius, -radius, 2 * radius, 2 * radius)));
                for (var lane = 1; lane <= 8; lane++)
                {
                    MajMusicPlayfield.DrawRingJudgmentTrail(context, lane, new RingImpact(0, age, lane % 2 != 0), useMesh);
                }
            }
        }

    }
}
