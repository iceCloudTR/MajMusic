#nullable enable

using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using static MajMusicView.PlayfieldCoordinates;

namespace MajMusicView
{
    public sealed partial class MajMusicPlayfield
    {
        private const double HoldEmissionInterval = .1;
        private const double HoldParticleLifetime = .3;
        private const double HoldParticleFrameAdvance = 1d / 240;
        private static readonly Lazy<Bitmap> ImpactHexagon = new(() => LoadEffectBitmap("Hex.png"));
        private static readonly Lazy<Bitmap> ImpactStar = new(() => LoadEffectBitmap("StarEffect.png"));
        private static readonly Lazy<Bitmap> HoldRing = new(() => LoadEffectBitmap("HoldRing.png"));

        // The TapEffect and BreakEffect clips share their transform and alpha curves.
        private static readonly CurveKey[] ImpactScale = [new(0, .5), new(11d / 60, 1, 16d / 9), new(.45, 1.3)];
        private static readonly CurveKey[] ImpactRotation = [new(0, 0), new(28d / 60, Math.PI, Math.PI / (28d / 60))];
        private static readonly CurveKey[] ImpactOpacity = [new(0, 1), new(14d / 60, .995328, -.044851113), new(25d / 60, 0)];
        private static readonly CurveKey[] HoldDiameter = [new(0, .22448978, 1.7448974), new(.43861136, .8877539, .41887626), new(.99853516, 1)];
        // Unity stores gradient key times as unsigned 16-bit fractions of particle lifetime.
        private static readonly (double Time, double Alpha)[] HoldOpacity =
        [
            (0, 2d / 255), (6199d / 65535, 138d / 255), (9362d / 65535, .9774867), (32894d / 65535, 1),
            (39093d / 65535, .30085242), (43648d / 65535, 79d / 255), (1, 0)
        ];

        private static readonly ImpactSatellite[] ImpactSatellites =
        [
            new(new Point(.552, -.500), new Point(.43683612, -.39568493), new Vector(-.8129214, .7363417), -1, .6, 34d / 60),
            new(new Point(-.431, .527), new Point(-.31925926, .39037037), new Vector(.862, -1.054), -1, .6, .5),
            new(new Point(.473, .468), new Point(.35037035, .34666663), new Vector(-.946, -.936), 1, .8, .5),
            new(new Point(-.502, -.492), new Point(-.3718518, -.36444443), new Vector(1.004, .984), 1, .8, .5)
        ];

        private static void PrepareRingDrawingResources()
        {
            _ = ImpactHexagon.Value;
            _ = ImpactStar.Value;
            _ = HoldRing.Value;
        }

        private static void DrawRingImpact(DrawingContext context, int lane, RingImpact impact) =>
            // Scene effect roots turn in the opposite direction from the eight sensor positions.
            DrawHitImpact(context, AtRing(lane), impact.Age, FirstLaneAngle - (lane - 1) * LaneAngle, impact.IsBreak);

        private static void DrawTapImpact(DrawingContext context, Point center, double elapsed) =>
            DrawHitImpact(context, center, elapsed, 0, false);

        private static void DrawHitImpact(DrawingContext context, Point center, double elapsed, double orientation, bool isBreak)
        {
            // Position, rotation, scale and alpha are sampled together in the Animator clip.
            var age = elapsed * PlayfieldEffects.RingImpactSpeed;
            var scale = Sample(ImpactScale, age);
            var spin = Sample(ImpactRotation, age);
            var outline = (isBreak ? ImpactStar : ImpactHexagon).Value;
            // The five SpriteRenderers use a centred sprite at 100 pixels per chart unit.
            var extent = outline.PixelSize.Width / 200d * scale;
            using var fade = context.PushOpacity(Sample(ImpactOpacity, age));
            DrawImpactOutline(context, outline, center, extent, orientation);
            var satellitePivot = Rotate(new Point(0, .002 * scale), orientation);
            foreach (var satellite in ImpactSatellites)
            {
                var local = SampleSatellitePosition(satellite, age);
                var offset = Rotate(new Point(local.X * scale, local.Y * scale), orientation + satellite.Direction * spin);
                var size = extent * (.4788 + (satellite.LargestScale - .4788) * Ease(age / (16d / 60)));
                DrawImpactOutline(context, outline, center
                    + new Vector(satellitePivot.X + offset.X, satellitePivot.Y + offset.Y), size, orientation);
            }
        }

        private static Point SampleSatellitePosition(ImpactSatellite satellite, double age)
        {
            const double midpoint = .25;
            if (age < midpoint)
            {
                var fraction = age / midpoint;
                return new Point(
                    Hermite(fraction, satellite.Start.X, satellite.Middle.X, 0, satellite.MiddleTangent.X * midpoint),
                    Hermite(fraction, satellite.Start.Y, satellite.Middle.Y, 0, satellite.MiddleTangent.Y * midpoint));
            }

            var remaining = satellite.EndTime - midpoint;
            var progress = Math.Min((age - midpoint) / remaining, 1);
            return new Point(
                Hermite(progress, satellite.Middle.X, 0, satellite.MiddleTangent.X * remaining, 0),
                Hermite(progress, satellite.Middle.Y, 0, satellite.MiddleTangent.Y * remaining, 0));
        }

        private static void DrawImpactOutline(DrawingContext context, Bitmap outline, Point center,
            double extent, double rotation)
        {
            using var transform = context.PushTransform(Matrix.CreateRotation(rotation) * Matrix.CreateTranslation(center.X, center.Y));
            context.DrawImage(outline, new Rect(-extent, -extent, extent * 2, extent * 2));
        }

        private static void DrawHoldAura(DrawingContext context, Point center, double elapsed)
        {
            var generation = (long)Math.Floor(elapsed / HoldEmissionInterval);
            var youngest = elapsed - generation * HoldEmissionInterval;
            // The prewarmed emitter recycles the dead particle's slot. The newest quad draws last
            // and the other two alternate in the unsorted renderer's premultiplied-alpha draw order.
            var first = (generation & 1) == 0 ? 2 : 1;
            DrawParticle(youngest + first * HoldEmissionInterval);
            DrawParticle(youngest + (3 - first) * HoldEmissionInterval);
            DrawParticle(youngest);

            void DrawParticle(double seconds)
            {
                var age = seconds / HoldParticleLifetime;
                var radius = Sample(HoldDiameter, age) * 1.2;
                using var fade = context.PushOpacity(SampleHoldOpacity(age));
                context.DrawImage(HoldRing.Value, new Rect(center.X - radius, center.Y - radius, radius * 2, radius * 2));
            }
        }

        private static Bitmap LoadEffectBitmap(string fileName)
        {
            using var asset = AssetLoader.Open(new Uri($"avares://MajMusicView/Assets/Effects/{fileName}"));
            return new Bitmap(asset);
        }

        private static Bitmap CreateGlowBitmap(int size, Func<Point, GlowPixel> sample)
        {
            var image = new WriteableBitmap(new PixelSize(size, size), new Vector(96, 96), PixelFormats.Bgra8888, AlphaFormat.Premul);
            using var pixels = image.Lock();
            var row = new byte[size * 4];
            for (var y = 0; y < size; y++)
            {
                var vertical = (2d * y + 1 - size) / size;
                for (var x = 0; x < size; x++)
                {
                    var horizontal = (2d * x + 1 - size) / size;
                    var pixel = sample(new Point(horizontal, vertical));
                    var offset = x * 4;
                    row[offset] = (byte)Math.Round(pixel.Blue);
                    row[offset + 1] = (byte)Math.Round(pixel.Green);
                    row[offset + 2] = (byte)Math.Round(pixel.Red);
                    row[offset + 3] = (byte)Math.Round(pixel.Alpha);
                }
                Marshal.Copy(row, 0, IntPtr.Add(pixels.Address, y * pixels.RowBytes), row.Length);
            }
            return image;
        }

        private static double SampleHoldOpacity(double age) => SampleLinear(HoldOpacity, age);

        private static double SampleLinear(ReadOnlySpan<(double Key, double Value)> keys, double time)
        {
            if (time <= keys[0].Key)
            {
                return keys[0].Value;
            }
            for (var index = 1; index < keys.Length; index++)
            {
                var before = keys[index - 1];
                var after = keys[index];
                if (time <= after.Key)
                {
                    return before.Value + (after.Value - before.Value) * ((time - before.Key) / (after.Key - before.Key));
                }
            }
            return keys[^1].Value;
        }

        private static double Sample(ReadOnlySpan<CurveKey> keys, double age)
        {
            for (var index = 1; index < keys.Length; index++)
            {
                var before = keys[index - 1];
                var after = keys[index];
                if (age <= after.Time)
                {
                    var duration = after.Time - before.Time;
                    return Hermite((age - before.Time) / duration, before.Value, after.Value, before.Slope * duration, after.Slope * duration);
                }
            }
            return keys[^1].Value;
        }

        private static double Hermite(double t, double start, double end, double startTangent, double endTangent)
        {
            var t2 = t * t;
            var t3 = t2 * t;
            return start + (end - start) * (3 * t2 - 2 * t3) + startTangent * (t3 - 2 * t2 + t) + endTangent * (t3 - t2);
        }

        private readonly record struct CurveKey(double Time, double Value, double Slope = 0);
        private readonly record struct GlowPixel(double Blue, double Green, double Red, double Alpha);
        private readonly record struct ImpactSatellite(Point Start, Point Middle, Vector MiddleTangent, int Direction,
            double LargestScale, double EndTime);
    }
}
