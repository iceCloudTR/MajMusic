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
        private const int TileStride = TileSize + 2;
        private const int PixelBytes = 4;
        private static readonly SKSamplingOptions Sampling = new(SKFilterMode.Linear, SKMipmapMode.None);
        private static readonly SKPaint BitmapPaint = new() { IsAntialias = true };
        private readonly Lazy<Bitmap> _fallback;
        private readonly SKImage _image;
        private readonly SKImage? _atlas;
        private readonly SKVertices? _mesh;
        private readonly SKPaint _paint;
        private int _references = 1;

        private GuideSpriteTexture(byte[] encoded, SKImage image, SKImage? atlas, SKVertices? mesh)
        {
            _fallback = new Lazy<Bitmap>(() =>
            {
                using var source = new MemoryStream(encoded, writable: false);
                return new Bitmap(source);
            });
            _image = image;
            _atlas = atlas;
            _mesh = mesh;
            _paint = new SKPaint { IsAntialias = true };
            if (atlas is not null)
            {
                using var shader = atlas.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, Sampling);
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
            var (atlas, mesh) = BuildAtlas(pixels);
            return new GuideSpriteTexture(encoded.ToArray(), SKImage.FromBitmap(pixels), atlas, mesh);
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
            _atlas?.Dispose();
            _image.Dispose();
            if (_fallback.IsValueCreated)
            {
                _fallback.Value.Dispose();
            }
        }

        private static (SKImage?, SKVertices?) BuildAtlas(SKBitmap bitmap)
        {
            if (bitmap.ColorType is not (SKColorType.Bgra8888 or SKColorType.Rgba8888))
            {
                return default;
            }

            var pixels = bitmap.GetPixelSpan();
            var tiles = new List<SKRectI>();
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
                        tiles.Add(new SKRectI(left, top, right, bottom));
                    }
                }
            }
            var columns = (int)Math.Ceiling(Math.Sqrt(tiles.Count));
            var rows = columns > 0 ? (tiles.Count + columns - 1) / columns : 0;
            var atlasWidth = columns * TileStride;
            var atlasHeight = rows * TileStride;
            if (tiles.Count == 0 || atlasWidth * atlasHeight >= width * height)
            {
                return default;
            }

            using var atlas = new SKBitmap(new SKImageInfo(atlasWidth, atlasHeight, bitmap.ColorType, bitmap.AlphaType, bitmap.ColorSpace));
            using var destination = atlas.PeekPixels();
            var atlasPixels = destination.GetPixelSpan<byte>();
            var positions = new SKPoint[tiles.Count * 6];
            var coordinates = new SKPoint[positions.Length];
            for (var i = 0; i < tiles.Count; i++)
            {
                var tile = tiles[i];
                var x = i % columns * TileStride;
                var y = i / columns * TileStride;
                CopyTile(bitmap, pixels, tile, atlasPixels, atlas.RowBytes, x, y);
                AddQuad(positions.AsSpan(i * 6, 6), tile.Left, tile.Top, tile.Right, tile.Bottom);
                AddQuad(coordinates.AsSpan(i * 6, 6), x + 1, y + 1, x + 1 + tile.Width, y + 1 + tile.Height);
            }

            atlas.SetImmutable();
            return (SKImage.FromBitmap(atlas), SKVertices.CreateCopy(SKVertexMode.Triangles, positions, coordinates, null));
        }

        private static void CopyTile(SKBitmap bitmap, ReadOnlySpan<byte> pixels, SKRectI tile, Span<byte> atlasPixels,
            int atlasRowBytes, int x, int y)
        {
            // Include original neighboring pixels at every tile edge for the same bilinear footprint.
            var first = Math.Max(0, tile.Left - 1);
            var last = Math.Min(bitmap.Width, tile.Right + 1);
            var copyBytes = (last - first) * PixelBytes;
            var leftPad = tile.Left == 0 ? PixelBytes : 0;
            for (var row = -1; row <= tile.Height; row++)
            {
                var sourceY = Math.Clamp(tile.Top + row, 0, bitmap.Height - 1);
                var source = pixels.Slice(sourceY * bitmap.RowBytes + first * PixelBytes, copyBytes);
                var destination = atlasPixels[((y + row + 1) * atlasRowBytes + x * PixelBytes)..];
                source.CopyTo(destination[leftPad..]);
                if (leftPad != 0)
                {
                    source[..PixelBytes].CopyTo(destination);
                }
                if (tile.Right == bitmap.Width)
                {
                    source[^PixelBytes..].CopyTo(destination[(leftPad + copyBytes)..]);
                }
            }
        }

        private static bool TouchesInk(ReadOnlySpan<byte> pixels, int width, int height, int rowBytes,
            int left, int top, int right, int bottom)
        {
            // Include neighboring texels so linear sampling at the tile boundary preserves the soft edge.
            var first = Math.Max(0, left - 1) * PixelBytes + 3;
            var end = Math.Min(width, right + 1) * PixelBytes;
            var lastRow = Math.Min(height, bottom + 1);
            for (var y = Math.Max(0, top - 1); y < lastRow; y++)
            {
                var row = y * rowBytes;
                for (var alpha = first; alpha < end; alpha += PixelBytes)
                {
                    if (pixels[row + alpha] != 0)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static void AddQuad(Span<SKPoint> points, int left, int top, int right, int bottom)
        {
            var first = new SKPoint(left, top);
            var opposite = new SKPoint(right, bottom);
            points[0] = first;
            points[1] = new SKPoint(right, top);
            points[2] = opposite;
            points[3] = first;
            points[4] = opposite;
            points[5] = new SKPoint(left, bottom);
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
                    // The vertices preserve the guide's layout and sample their corresponding atlas tiles.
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
