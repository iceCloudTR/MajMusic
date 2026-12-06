#nullable enable

using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;
using static MajMusicView.PlayfieldCoordinates;

namespace MajMusicView
{
    /// <summary>Submits the judgment ring and its eight lane markers as one retained native drawing.</summary>
    internal sealed class PlayfieldJudgmentRing : ICustomDrawOperation
    {
        private const double MarkerRadius = .144;
        private const double RingThickness = .06;
        private static readonly SKRect[] Ovals = MakeOvals();
        private static readonly SKRect Ring = new((float)-JudgmentRadius, (float)-JudgmentRadius,
            (float)JudgmentRadius, (float)JudgmentRadius);
        private static readonly SKRect Extent = new((float)(-JudgmentRadius - MarkerRadius), (float)(-JudgmentRadius - MarkerRadius),
            (float)(JudgmentRadius + MarkerRadius), (float)(JudgmentRadius + MarkerRadius));
        private static readonly ImmutablePen RingPen = new Pen(Brushes.White, RingThickness).ToImmutable();
        private static readonly SKPicture Picture = Record();
        internal static readonly PlayfieldJudgmentRing Instance = new();

        public Rect Bounds { get; } = new(-JudgmentRadius - MarkerRadius, -JudgmentRadius - MarkerRadius,
            2 * (JudgmentRadius + MarkerRadius), 2 * (JudgmentRadius + MarkerRadius));

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature)
            {
                context.DrawEllipse(null, RingPen, default, JudgmentRadius, JudgmentRadius);
                for (var lane = 1; lane <= Ovals.Length; lane++)
                {
                    context.DrawEllipse(Brushes.White, null, AtRing(lane), MarkerRadius, MarkerRadius);
                }
                return;
            }

            using var lease = feature.Lease();
            if (lease.CurrentOpacity == 1)
            {
                lease.SkCanvas.DrawPicture(Picture);
                return;
            }
            Draw(lease.SkCanvas, (float)lease.CurrentOpacity);
        }

        public bool HitTest(Point point) => false;

        public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);

        public void Dispose()
        {
        }

        private static void Draw(SKCanvas canvas, float opacity)
        {
            using var paint = new SKPaint
            {
                ColorF = new SKColorF(1, 1, 1, opacity),
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = (float)RingThickness
            };
            canvas.DrawOval(Ring, paint);
            paint.Style = SKPaintStyle.Fill;
            foreach (var oval in Ovals)
            {
                canvas.DrawOval(oval, paint);
            }
        }

        private static SKPicture Record()
        {
            using var picture = new SKPictureRecorder();
            Draw(picture.BeginRecording(Extent), 1);
            return picture.EndRecording();
        }

        private static SKRect[] MakeOvals()
        {
            var ovals = new SKRect[8];
            for (var lane = 1; lane <= ovals.Length; lane++)
            {
                var p = AtRing(lane);
                var bounds = new Rect(p.X - MarkerRadius, p.Y - MarkerRadius, 2 * MarkerRadius, 2 * MarkerRadius);
                ovals[lane - 1] = new SKRect((float)bounds.X, (float)bounds.Y, (float)bounds.Right, (float)bounds.Bottom);
            }
            return ovals;
        }
    }
}
