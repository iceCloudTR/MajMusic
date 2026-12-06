#nullable enable

using Avalonia;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;
using static MajMusicView.PlayfieldCoordinates;

namespace MajMusicView
{
    public sealed partial class MajMusicPlayfield
    {
        private const double RingJudgeCenterRadius = 3.92;
        private const double RingJudgeSettleTime = 4d / 60;
        private const double RingJudgeFadeStart = 10d / 60;
        private const double RingJudgeEnd = 16d / 60;

        /// <summary>Draws the independently animated ring behind the hit's outward sprite pivot.</summary>
        /// <param name="context">The playfield drawing context.</param>
        /// <param name="lane">The lane that received the ring impact.</param>
        /// <param name="impact">The elapsed time and kind of the most recent lane impact.</param>
        /// <param name="useMesh">Whether the projected trail can use the padded texture mesh.</param>
        internal static void DrawRingJudgmentTrail(DrawingContext context, int lane, RingImpact impact, bool useMesh)
        {
            var age = impact.Age;
            if (age >= RingJudgeEnd)
            {
                return;
            }

            var progress = Math.Min(age / RingJudgeSettleTime, 1);
            var scale = Hermite(progress, 1.2, 1, -.2, 0);
            var center = AtLane(lane, RingJudgeCenterRadius);
            var placement = Matrix.CreateRotation(Angle(lane) + Math.PI / 2)
                * Matrix.CreateTranslation(center.X, center.Y);
            // The mesh and shader share local coordinates, so the same transform animates their size.
            using var transform = context.PushTransform(useMesh && progress < 1
                ? Matrix.CreateScale(scale, scale) * placement
                : placement);
            using var fade = context.PushOpacity(FadeOut(age, RingJudgeFadeStart, RingJudgeEnd));
            var breakVisible = impact.IsBreak && ((int)(age * 30) & 1) != 0;
            if (useMesh)
            {
                context.Custom(breakVisible ? TrailDrawing.Flashing : TrailDrawing.Normal);
                return;
            }
            var extent = PlayfieldEffectTextures.RingJudgeExtent * scale;
            var bounds = new Rect(-extent, -extent, 2 * extent, 2 * extent);
            context.DrawImage(PlayfieldEffectTextures.NormalRingJudge.Value.Bitmap, bounds);
            if (breakVisible)
            {
                context.DrawImage(PlayfieldEffectTextures.BreakRingJudge.Value.Bitmap, bounds);
            }
        }

        private sealed class TrailDrawing(bool breakVisible) : ICustomDrawOperation
        {
            private static readonly SKVertices Vertices = MakeTrailMesh();
            internal static readonly TrailDrawing Normal = new(false);
            internal static readonly TrailDrawing Flashing = new(true);

            public Rect Bounds { get; } = new(-PlayfieldEffectTextures.RingJudgeExtent, -PlayfieldEffectTextures.RingJudgeExtent,
                2 * PlayfieldEffectTextures.RingJudgeExtent, 2 * PlayfieldEffectTextures.RingJudgeExtent);

            public void Render(ImmediateDrawingContext context)
            {
                var normal = PlayfieldEffectTextures.NormalRingJudge.Value;
                if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature)
                {
                    context.DrawBitmap(normal.Bitmap, new Rect(normal.Bitmap.Size), Bounds);
                    if (breakVisible)
                    {
                        var flashing = PlayfieldEffectTextures.BreakRingJudge.Value.Bitmap;
                        context.DrawBitmap(flashing, new Rect(flashing.Size), Bounds);
                    }
                    return;
                }

                using var lease = feature.Lease();
                var canvas = lease.SkCanvas;
                var alpha = (byte)(lease.CurrentOpacity * 255);
                canvas.DrawVertices(Vertices, SKBlendMode.SrcOver, normal.Paints[alpha]);
                if (breakVisible)
                {
                    canvas.DrawVertices(Vertices, SKBlendMode.SrcOver, PlayfieldEffectTextures.BreakRingJudge.Value.Paints[alpha]);
                }
            }

            public bool HitTest(Point point) => false;

            public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);

            public void Dispose()
            {
            }

            private static SKVertices MakeTrailMesh()
            {
                // The texture is transparent outside the semicircle. Pad the strip past its filtered edges.
                const int sections = 32;
                const double padding = .16;
                const double anglePadding = .04;
                var outer = JudgmentRadius + .06 + padding;
                var inner = JudgmentRadius - .06 - padding;
                var points = new SKPoint[2 * (sections + 1)];
                for (var index = 0; index <= sections; index++)
                {
                    var angle = -anglePadding + index * ((Math.PI + 2 * anglePadding) / sections);
                    var (sin, cos) = Math.SinCos(angle);
                    points[2 * index] = new SKPoint((float)(inner * cos), (float)(inner * sin));
                    points[2 * index + 1] = new SKPoint((float)(outer * cos), (float)(outer * sin));
                }
                // Unspecified UVs keep the shader in the original sprite's local coordinate space.
                return SKVertices.CreateCopy(SKVertexMode.TriangleStrip, points, null);
            }
        }
    }
}
