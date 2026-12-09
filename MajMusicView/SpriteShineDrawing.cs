#nullable enable

using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace MajMusicView
{
    /// <summary>Draws skin sprites under one compositor lease and optionally applies their RGB shine.</summary>
    internal class SpriteShineDrawing(SpriteShineTexture texture, Rect source, Rect destination, double strength) : ICustomDrawOperation
    {
        // Limit quantization to half an 8-bit channel level without allocating filters per frame.
        private const double MaximumGain = .3;
        private const int GainSteps = 77;
        internal const double MinimumShine = 1 + MaximumGain / (2 * GainSteps);
        private static readonly SKPaint[] Paints = CreatePaints();
        private static readonly SKPaint[] PlainPaints = CreatePlainPaints();
        private static readonly SKSamplingOptions Sampling = new(SKFilterMode.Linear, SKMipmapMode.None);
        private readonly SpriteShineTexture _texture = texture.Retain();
        private readonly int _gain = Math.Clamp((int)Math.Round((strength - 1) * (GainSteps / MaximumGain)), 0, GainSteps);

        private Rect Source { get; } = source;
        public Rect Bounds { get; } = destination;

        internal static SpriteShineDrawing ForSlices(SpriteShineTexture texture, SpriteSlices slices, double strength) =>
            new Sliced(texture, slices.Source, slices.Destination, slices.SourceCap, slices.DestinationCap, strength);

        internal static SpriteShineDrawing ForRail(SpriteShineTexture texture, Rect source, SlideRoutes.Track track,
            int first, int end, double strength) => new Rail(texture, source, track, first, end, strength);

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature)
            {
                DrawSlices(context, null, null);
                return;
            }
            using var lease = feature.Lease();
            // Ordinary sprites use the same filtered sampling, antialiasing and alpha as Avalonia's DrawBitmap.
            var paint = _gain == 0 ? PlainPaints[(byte)(255 * lease.CurrentOpacity)] : Paints[_gain];
            DrawSlices(context, lease.SkCanvas, paint);
        }

        private protected virtual void DrawSlices(ImmediateDrawingContext context, SKCanvas? canvas, SKPaint? paint) =>
            DrawSlice(context, canvas, paint, new SpriteSlice(Source, Bounds));

        private void DrawSlice(ImmediateDrawingContext context, SKCanvas? canvas, SKPaint? paint, SpriteSlice slice)
        {
            if (canvas is null)
            {
                context.DrawBitmap(_texture.Bitmap, slice.Source, slice.Destination);
                return;
            }
            canvas.DrawImage(_texture.Image, _texture.PixelRect(slice.Source), ToSkia(slice.Destination), Sampling, paint);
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

        private static SKPaint[] CreatePlainPaints()
        {
            var paints = new SKPaint[256];
            for (var alpha = 0; alpha < paints.Length; alpha++)
            {
                paints[alpha] = new SKPaint { Color = SKColors.White.WithAlpha((byte)alpha), IsAntialias = true };
            }
            return paints;
        }

        private sealed class Sliced(SpriteShineTexture texture, Rect source, Rect destination, double sourceCap,
            double destinationCap, double strength) : SpriteShineDrawing(texture, source, destination, strength)
        {
            private protected override void DrawSlices(ImmediateDrawingContext context, SKCanvas? canvas, SKPaint? paint)
            {
                // The cap and body use one texture and gain, and can share the same compositor lease.
                var slices = new SpriteSlices(Source, Bounds, sourceCap, destinationCap);
                DrawSlice(context, canvas, paint, slices.First);
                DrawSlice(context, canvas, paint, slices.Middle);
                DrawSlice(context, canvas, paint, slices.Last);
            }
        }

        private sealed class Rail(SpriteShineTexture texture, Rect source, SlideRoutes.Track track, int first,
            int end, double strength) : SpriteShineDrawing(texture, source, track.Bounds, strength)
        {
            private protected override void DrawSlices(ImmediateDrawingContext context, SKCanvas? canvas, SKPaint? paint)
            {
                if (canvas is null)
                {
                    foreach (ref readonly var arrow in track.Arrows.AsSpan(first, end - first))
                    {
                        using var transform = context.PushPreTransform(arrow.Transform);
                        context.DrawBitmap(_texture.Bitmap, Source, arrow.Destination);
                    }
                    return;
                }

                var sourcePixels = _texture.PixelRect(Source);
                var projection = canvas.TotalMatrix;
                var save = canvas.Save();
                try
                {
                    // Arrows only change the matrix. Keep the clip and save state shared by the entire run.
                    foreach (ref readonly var arrow in track.NativeArrows.AsSpan(first, end - first))
                    {
                        canvas.SetMatrix(projection.PreConcat(arrow.Transform));
                        canvas.DrawImage(_texture.Image, sourcePixels, arrow.Destination, Sampling, paint);
                    }
                }
                finally
                {
                    canvas.RestoreToCount(save);
                }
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
        private readonly double _pixelsPerX = image.Width / bitmap.Size.Width;
        private readonly double _pixelsPerY = image.Height / bitmap.Size.Height;

        internal Bitmap Bitmap { get; } = bitmap;
        internal SKImage Image { get; } = image;

        internal SKRect PixelRect(Rect source) => new((float)(source.X * _pixelsPerX), (float)(source.Y * _pixelsPerY),
            (float)(source.Right * _pixelsPerX), (float)(source.Bottom * _pixelsPerY));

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
