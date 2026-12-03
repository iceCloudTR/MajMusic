#nullable enable

using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace MajMusicView
{
    /// <summary>Applies the note material's RGB gain while keeping the skin alpha unchanged.</summary>
    internal class SpriteShineDrawing(SpriteShineTexture texture, Rect source, Rect destination, double strength) : ICustomDrawOperation
    {
        // Limit quantization to half an 8-bit channel level without allocating filters per frame.
        private const double MaximumGain = .3;
        private const int GainSteps = 77;
        internal const double MinimumShine = 1 + MaximumGain / (2 * GainSteps);
        private static readonly SKPaint[] Paints = CreatePaints();
        private static readonly SKSamplingOptions Sampling = new(SKFilterMode.Linear, SKMipmapMode.None);
        private readonly SpriteShineTexture _texture = texture.Retain();
        private readonly int _gain = Math.Clamp((int)Math.Round((strength - 1) * (GainSteps / MaximumGain)), 0, GainSteps);

        private Rect Source { get; } = source;
        public Rect Bounds { get; } = destination;

        internal static SpriteShineDrawing ForSlices(SpriteShineTexture texture, SpriteSlices slices, double strength) =>
            new Sliced(texture, slices.Source, slices.Destination, slices.SourceCap, slices.DestinationCap, strength);

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature)
            {
                DrawSlices(context, null);
                return;
            }
            using var lease = feature.Lease();
            DrawSlices(context, lease.SkCanvas);
        }

        private protected virtual void DrawSlices(ImmediateDrawingContext context, SKCanvas? canvas) =>
            DrawSlice(context, canvas, new SpriteSlice(Source, Bounds));

        private void DrawSlice(ImmediateDrawingContext context, SKCanvas? canvas, SpriteSlice slice)
        {
            if (canvas is null)
            {
                context.DrawBitmap(_texture.Bitmap, slice.Source, slice.Destination);
                return;
            }
            var x = _texture.Image.Width / _texture.Bitmap.Size.Width;
            var y = _texture.Image.Height / _texture.Bitmap.Size.Height;
            var source = slice.Source;
            var pixels = new Rect(source.X * x, source.Y * y, source.Width * x, source.Height * y);
            canvas.DrawImage(_texture.Image, ToSkia(pixels), ToSkia(slice.Destination), Sampling, Paints[_gain]);
        }

        public bool HitTest(Point point) => false;

        public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);

        public void Dispose() => _texture.Release();

        private static SKRect ToSkia(Rect rect) => new((float)rect.X, (float)rect.Y, (float)rect.Right, (float)rect.Bottom);

        private static SKPaint[] CreatePaints()
        {
            var paints = new SKPaint[GainSteps + 1];
            for (var step = 0; step < paints.Length; step++)
            {
                var gain = (float)(1 + step * MaximumGain / GainSteps);
                using var filter = SKColorFilter.CreateColorMatrix(
                    [gain, 0, 0, 0, 0, 0, gain, 0, 0, 0, 0, 0, gain, 0, 0, 0, 0, 0, 1, 0]);
                paints[step] = new SKPaint { ColorFilter = filter };
            }
            return paints;
        }

        private sealed class Sliced(SpriteShineTexture texture, Rect source, Rect destination, double sourceCap,
            double destinationCap, double strength) : SpriteShineDrawing(texture, source, destination, strength)
        {
            private protected override void DrawSlices(ImmediateDrawingContext context, SKCanvas? canvas)
            {
                // The cap and body use one texture and gain, and can share the same compositor lease.
                var slices = new SpriteSlices(Source, Bounds, sourceCap, destinationCap);
                DrawSlice(context, canvas, slices.First);
                DrawSlice(context, canvas, slices.Middle);
                DrawSlice(context, canvas, slices.Last);
            }
        }
    }

    internal readonly record struct SpriteSlice(Rect Source, Rect Destination);

    internal readonly record struct SpriteSlices(Rect Source, Rect Destination, double SourceCap, double DestinationCap)
    {
        internal SpriteSlice First => new(
            new Rect(Source.X, Source.Y, Source.Width, SourceCap),
            new Rect(Destination.X, Destination.Y, Destination.Width, DestinationCap));

        internal SpriteSlice Middle => new(
            new Rect(Source.X, Source.Y + SourceCap, Source.Width, Source.Height - 2 * SourceCap),
            new Rect(Destination.X, Destination.Y + DestinationCap, Destination.Width, Destination.Height - 2 * DestinationCap));

        internal SpriteSlice Last => new(
            new Rect(Source.X, Source.Bottom - SourceCap, Source.Width, SourceCap),
            new Rect(Destination.X, Destination.Bottom - DestinationCap, Destination.Width, DestinationCap));
    }

    /// <summary>Keeps both texture representations alive until the compositor retires the last draw.</summary>
    internal sealed class SpriteShineTexture(Bitmap bitmap, SKImage image)
    {
        private int _references = 1;

        internal Bitmap Bitmap { get; } = bitmap;
        internal SKImage Image { get; } = image;

        internal SpriteShineTexture Retain()
        {
            Interlocked.Increment(ref _references);
            return this;
        }

        internal void Release()
        {
            if (Interlocked.Decrement(ref _references) == 0)
            {
                Image.Dispose();
                Bitmap.Dispose();
            }
        }
    }
}
