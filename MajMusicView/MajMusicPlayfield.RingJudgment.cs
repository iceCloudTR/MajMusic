#nullable enable

using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using static MajMusicView.PlayfieldCoordinates;

namespace MajMusicView
{
    public sealed partial class MajMusicPlayfield
    {
        private const double RingJudgeCenterRadius = 3.92;
        private const double RingJudgeTextureExtent = 4.9;
        private const double RingJudgeSettleTime = 4d / 60;
        private const double RingJudgeFadeStart = 10d / 60;
        private const double RingJudgeEnd = 16d / 60;
        private static readonly Lazy<Bitmap> NormalRingJudge = new(() => CreateRingJudgeTrail(false));
        private static readonly Lazy<Bitmap> BreakRingJudge = new(() => CreateRingJudgeTrail(true));

        /// <summary>Prepares the two procedural judgment trails shared by all lanes.</summary>
        private static void PrepareRingJudgmentResources()
        {
            _ = NormalRingJudge.Value;
            _ = BreakRingJudge.Value;
        }

        /// <summary>Draws the independently animated ring behind the hit's outward sprite pivot.</summary>
        /// <param name="context">The playfield drawing context.</param>
        /// <param name="lane">The lane that received the ring impact.</param>
        /// <param name="impact">The elapsed time and kind of the most recent lane impact.</param>
        private static void DrawRingJudgmentTrail(DrawingContext context, int lane, RingImpact impact)
        {
            var age = impact.Age;
            if (age >= RingJudgeEnd)
            {
                return;
            }

            var progress = Math.Min(age / RingJudgeSettleTime, 1);
            var extent = RingJudgeTextureExtent * Hermite(progress, 1.2, 1, -.2, 0);
            var center = AtLane(lane, RingJudgeCenterRadius);
            var bounds = new Rect(-extent, -extent, 2 * extent, 2 * extent);
            using var transform = context.PushTransform(Matrix.CreateRotation(Angle(lane) + Math.PI / 2)
                * Matrix.CreateTranslation(center.X, center.Y));
            using var fade = context.PushOpacity(FadeOut(age, RingJudgeFadeStart, RingJudgeEnd));
            context.DrawImage(NormalRingJudge.Value, bounds);
            if (impact.IsBreak && ((int)(age * 30) & 1) != 0)
            {
                context.DrawImage(BreakRingJudge.Value, bounds);
            }
        }

        /// <summary>Generates the inward, onscreen half of a soft judgment circle.</summary>
        /// <param name="isBreak">Whether to generate the red overlay used on alternating break frames.</param>
        /// <returns>The light's premultiplied bitmap.</returns>
        private static Bitmap CreateRingJudgeTrail(bool isBreak)
        {
            return CreateGlowBitmap(512, point =>
            {
                // The emitter is outside the aperture. Only the inner half of the circle can be seen.
                if (point.Y < 0)
                {
                    return default;
                }
                var radius = Math.Sqrt(point.X * point.X + point.Y * point.Y) * RingJudgeTextureExtent;
                var distance = (radius - JudgmentRadius) / .020;
                if (Math.Abs(distance) > 3)
                {
                    return default;
                }
                var deviation = Math.Asin(Math.Min(point.Y * RingJudgeTextureExtent / radius, 1));
                var strength = .055 * Math.Exp(-2.22 * deviation - .5 * distance * distance);
                return isBreak
                    ? new GlowPixel(0, 0, 254 * strength, 255 * strength)
                    : new GlowPixel(254 * strength, 109 * strength, 254 * strength, 255 * strength);
            });
        }
    }
}
