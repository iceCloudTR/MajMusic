#nullable enable

using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace MajMusicView
{
    /// <summary>Draws the opaque and translucent portions of the sparse ring guide artwork.</summary>
    internal sealed class GuideSpriteTexture : IDisposable
    {
        private const int TileSize = 32;
        private static readonly SKSamplingOptions Sampling = new(SKFilterMode.Linear, SKMipmapMode.None);
        private static readonly SKPaint BitmapPaint = new() { IsAntialias = true };
        private readonly Lazy<Bitmap> _fallback;
        private readonly SKImage _image;
        private readonly SKVertices? _mesh;
        private readonly SKPaint _paint;
        private int _references = 1;

        private GuideSpriteTexture(byte[] encoded, SKImage image, SKVertices? mesh)
        {
            _fallback = new Lazy<Bitmap>(() =>
            {
                using var source = new MemoryStream(encoded, writable: false);
                return new Bitmap(source);
            });
            _image = image;
            _mesh = mesh;
            _paint = new SKPaint { IsAntialias = true };
            if (mesh is not null)
            {
                using var shader = image.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, Sampling);
                _paint.Shader = shader;
            }
        }

        internal static GuideSpriteTexture Load(Stream source)
        {
            using var encoded = new MemoryStream();
            source.CopyTo(encoded);
            encoded.Position = 0;
            using var pixels = SKBitmap.Decode(encoded) ?? throw new ArgumentException("Invalid guide texture.", nameof(source));
            pixels.SetImmutable();
            return new GuideSpriteTexture(encoded.ToArray(), SKImage.FromBitmap(pixels), BuildMesh(pixels));
        }

        internal ICustomDrawOperation Draw(Rect destination, double rotation)
        {
            // Axis-aligned image draws have specialized sampling. Keep that path for those chord arcs.
            var mesh = Math.Abs(Math.IEEERemainder(rotation, Math.PI / 2)) > 1e-6 ? _mesh : null;
            return new GuideDraw(Retain(), destination, mesh);
        }

        private GuideSpriteTexture Retain()
        {
            Interlocked.Increment(ref _references);
            return this;
        }

        public void Dispose()
        {
            if (Interlocked.Decrement(ref _references) != 0)
            {
                return;
            }
            _paint.Dispose();
            _mesh?.Dispose();
            _image.Dispose();
            if (_fallback.IsValueCreated)
            {
                _fallback.Value.Dispose();
            }
        }

        private static SKVertices? BuildMesh(SKBitmap bitmap)
        {
            if (bitmap.ColorType is not (SKColorType.Bgra8888 or SKColorType.Rgba8888))
            {
                return null;
            }

            var pixels = bitmap.GetPixelSpan();
            var positions = new List<SKPoint>();
            var width = bitmap.Width;
            var height = bitmap.Height;
            var rowBytes = bitmap.RowBytes;
            for (var top = 0; top < height; top += TileSize)
            {
                var bottom = Math.Min(top + TileSize, height);
                for (var left = 0; left < width; left += TileSize)
                {
                    var right = Math.Min(left + TileSize, width);
                    if (TouchesInk(pixels, width, height, rowBytes, left, top, right, bottom))
                    {
                        AddQuad(positions, left, top, right, bottom);
                    }
                }
            }
            return positions.Count > 0 ? SKVertices.CreateCopy(SKVertexMode.Triangles, positions.ToArray(), null) : null;
        }

        private static bool TouchesInk(ReadOnlySpan<byte> pixels, int width, int height, int rowBytes,
            int left, int top, int right, int bottom)
        {
            // Include neighboring texels so linear sampling at the tile boundary preserves the soft edge.
            var first = Math.Max(0, left - 1) * 4 + 3;
            var end = Math.Min(width, right + 1) * 4;
            var lastRow = Math.Min(height, bottom + 1);
            for (var y = Math.Max(0, top - 1); y < lastRow; y++)
            {
                var row = y * rowBytes;
                for (var alpha = first; alpha < end; alpha += 4)
                {
                    if (pixels[row + alpha] != 0)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static void AddQuad(List<SKPoint> points, int left, int top, int right, int bottom)
        {
            var first = new SKPoint(left, top);
            var opposite = new SKPoint(right, bottom);
            points.Add(first);
            points.Add(new SKPoint(right, top));
            points.Add(opposite);
            points.Add(first);
            points.Add(opposite);
            points.Add(new SKPoint(left, bottom));
        }

        private sealed class GuideDraw(GuideSpriteTexture guide, Rect destination, SKVertices? mesh) : ICustomDrawOperation
        {
            public Rect Bounds { get; } = destination;

            public void Render(ImmediateDrawingContext context)
            {
                if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature)
                {
                    context.DrawBitmap(guide._fallback.Value, Bounds);
                    return;
                }

                using var lease = feature.Lease();
                var basePaint = mesh is null ? BitmapPaint : guide._paint;
                using var faded = lease.CurrentOpacity == 1 ? null : basePaint.Clone();
                if (faded is not null)
                {
                    faded.Color = SKColors.White.WithAlpha((byte)(255 * lease.CurrentOpacity));
                }
                var paint = faded ?? basePaint;
                var canvas = lease.SkCanvas;
                var left = (float)Bounds.Left;
                var top = (float)Bounds.Top;
                var right = (float)Bounds.Right;
                var bottom = (float)Bounds.Bottom;
                if (mesh is null)
                {
                    canvas.DrawImage(guide._image, new SKRect(left, top, right, bottom), Sampling, paint);
                    return;
                }

                var save = canvas.Save();
                try
                {
                    canvas.Concat(SKMatrix.CreateScaleTranslation((right - left) / guide._image.Width,
                        (bottom - top) / guide._image.Height, left, top));
                    // The texture uses the vertex positions directly as source pixels, across all triangles.
                    canvas.DrawVertices(mesh, SKBlendMode.Modulate, paint);
                }
                finally
                {
                    canvas.RestoreToCount(save);
                }
            }

            public bool HitTest(Point point) => false;
            public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);
            public void Dispose() => guide.Dispose();
        }
    }
}
