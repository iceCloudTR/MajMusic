#nullable enable

using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace MajMusic.Presentation.Views
{
    /// <summary>An immutable, ordered triangle batch for one displayed frame.</summary>
    internal sealed class XxlbMeshDrawing(Rect destination, Rect modelBounds, SKVertices vertices, SKPaint paint) : ICustomDrawOperation
    {
        private readonly float _scale = (float)(destination.Width / XxlbArtwork.Side);
        public Rect Bounds { get; } = new(destination.X + modelBounds.X * destination.Width / XxlbArtwork.Side,
            destination.Y + modelBounds.Y * destination.Height / XxlbArtwork.Side,
            modelBounds.Width * destination.Width / XxlbArtwork.Side, modelBounds.Height * destination.Height / XxlbArtwork.Side);

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature)
            {
                context.DrawBitmap(XxlbArtwork.Poster, destination);
                return;
            }
            using var lease = feature.Lease();
            var canvas = lease.SkCanvas;
            using var restore = new SKAutoCanvasRestore(canvas, true);
            canvas.Translate((float)destination.X, (float)destination.Y);
            canvas.Scale(_scale);
            canvas.DrawVertices(vertices, SKBlendMode.Modulate, paint);
        }

        public bool HitTest(Point p) => Bounds.Contains(p);
        public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);

        public void Dispose()
        {
            vertices.Dispose();
            paint.Dispose();
        }
    }
}
