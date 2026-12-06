#nullable enable

using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Skia.Helpers;
using Avalonia.Threading;
using SkiaSharp;

namespace MajMusicView
{
    internal static partial class PlayfieldSlideJudgment
    {
        private const int PictureWidth = 800;
        private const int PictureHeight = 400;
        private const int CacheBytesLimit = 3 * 1024 * 1024;
        private const int LargeCacheBytesLimit = 12 * 1024 * 1024;
        private const double LargePlayfieldPixels = 1200;
        private static readonly SKMatrix PictureOffset = SKMatrix.CreateTranslation(-PictureWidth / 2f, -PictureHeight / 2f);
        private static readonly SKSamplingOptions PixelSampling = new(SKFilterMode.Nearest, SKMipmapMode.None);
        private static readonly SKPicture?[] Pictures = new SKPicture?[6];
        private static readonly object CacheGate = new();
        private static readonly Dictionary<RibbonPixels, CachedRibbon> Cache = new();
        private static readonly Queue<RibbonPixels> Eviction = new();
        private static WeakReference<GRContext>? _cacheContext;
        private static int _cacheBytes;
        private static int _gpuSupport;

        private static async Task PreparePicturesAsync()
        {
            try
            {
                foreach (var kind in Enum.GetValues<SlideResultKind>())
                {
                    await PreparePictureAsync(kind, false);
                    await Dispatcher.Yield(DispatcherPriority.Background);
                    await PreparePictureAsync(kind, true);
                    await Dispatcher.Yield(DispatcherPriority.Background);
                }
            }
            catch (Exception error)
            {
                // Any missing picture continues to draw with the original Avalonia vectors.
                Trace.TraceWarning("Slide judgment picture preparation: {0}", error.GetType().Name);
            }
        }

        private static async Task PreparePictureAsync(SlideResultKind kind, bool right)
        {
            var source = new RibbonVisual(new SlideResultPose(default, 0, kind, right));
            var extent = new Rect(0, 0, PictureWidth, PictureHeight);
            source.Measure(extent.Size);
            source.Arrange(extent);
            using var recorder = new SKPictureRecorder();
            var canvas = recorder.BeginRecording(SKRect.Create(PictureWidth, PictureHeight));
            await DrawingContextHelper.RenderAsync(canvas, source, extent, new Vector(96, 96));
            Pictures[PictureIndex(kind, right)] = recorder.EndRecording();
        }

        private static int PictureIndex(SlideResultKind kind, bool right) => (int)kind * 2 + (right ? 1 : 0);

        private static bool TryDrawCachedRibbon(DrawingContext context, SlideResultPose pose, Rect bounds, double opacity)
        {
            if (!OperatingSystem.IsAndroid() || Pictures[PictureIndex(pose.Kind, pose.Right)] is not { } picture)
            {
                return false;
            }

            var support = Volatile.Read(ref _gpuSupport);
            if (support == 0 && Interlocked.CompareExchange(ref _gpuSupport, -1, 0) == 0)
            {
                context.Custom(new ProbeRibbonRenderer(bounds));
            }
            if (support != 1)
            {
                return false;
            }

            context.Custom(new RasterRibbon(picture, bounds, opacity));
            return true;
        }

        private sealed class RibbonVisual(SlideResultPose pose) : Control
        {
            public override void Render(DrawingContext context)
            {
                var art = Art.Value;
                var ribbon = GetRibbon(art, pose.Kind);
                using var placement = context.PushTransform(Matrix.CreateTranslation(PictureWidth / 2d, PictureHeight / 2d));
                DrawVectors(context, art, ribbon, pose, GetReflection(ribbon, pose));
            }
        }

        private abstract class RibbonOperation(Rect bounds) : ICustomDrawOperation
        {
            public Rect Bounds { get; } = bounds;

            public abstract void Render(ImmediateDrawingContext context);

            public bool HitTest(Point point) => false;

            public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);

            public void Dispose() { }
        }

        private sealed class ProbeRibbonRenderer(Rect bounds) : RibbonOperation(bounds)
        {
            public override void Render(ImmediateDrawingContext context)
            {
                if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is { } feature)
                {
                    using var lease = feature.Lease();
                    if (lease.GrContext?.Backend == GRBackend.OpenGL)
                    {
                        Volatile.Write(ref _gpuSupport, 1);
                    }
                }
            }
        }

        private readonly record struct RibbonPixels(SKPicture Picture, SKMatrix Projection);

        private sealed record CachedRibbon(SKImage Image, SKRect Destination, int Bytes);

        private sealed class RasterRibbon(SKPicture picture, Rect bounds, double opacity) : RibbonOperation(bounds)
        {
            public override void Render(ImmediateDrawingContext context)
            {
                // Android uses Avalonia.Skia for both the EGL and software renderers.
                if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature)
                {
                    Volatile.Write(ref _gpuSupport, -1);
                    return;
                }

                using var lease = feature.Lease();
                var canvas = lease.SkCanvas;
                var alpha = (float)(opacity * lease.CurrentOpacity);
                using var paint = new SKPaint { ColorF = new SKColorF(1, 1, 1, alpha) };
                if (lease.GrContext is { Backend: GRBackend.OpenGL } gpu)
                {
                    lock (CacheGate)
                    {
                        if (_cacheContext is null || !_cacheContext.TryGetTarget(out var previous) || previous != gpu)
                        {
                            ClearCache();
                            _cacheContext = new WeakReference<GRContext>(gpu);
                        }

                        var key = new RibbonPixels(picture, canvas.TotalMatrix);
                        if (Cache.TryGetValue(key, out var entry) || TryCacheRibbon(gpu, key, Bounds, out entry))
                        {
                            DrawRaster(canvas, entry, paint);
                            return;
                        }
                    }
                }
                else
                {
                    lock (CacheGate)
                    {
                        ClearCache();
                        _cacheContext = null;
                    }
                    Volatile.Write(ref _gpuSupport, -1);
                }

                canvas.DrawPicture(picture, in PictureOffset, alpha == 1 ? null : paint);
            }

            private static void DrawRaster(SKCanvas canvas, CachedRibbon entry, SKPaint paint)
            {
                var save = canvas.Save();
                try
                {
                    // The destination is already in physical pixels including the exact subpixel phase.
                    canvas.ResetMatrix();
                    canvas.DrawImage(entry.Image, entry.Destination, PixelSampling, paint);
                }
                finally
                {
                    canvas.RestoreToCount(save);
                }
            }
        }

        private static bool TryCacheRibbon(GRContext gpu, RibbonPixels key, Rect bounds,
            [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out CachedRibbon? entry)
        {
            var aligned = key.Projection.MapRect(new SKRect((float)bounds.X, (float)bounds.Y, (float)bounds.Right, (float)bounds.Bottom));
            var x = (int)Math.Floor(aligned.Left) - 1;
            var y = (int)Math.Floor(aligned.Top) - 1;
            var width = (int)Math.Ceiling(aligned.Right) + 1 - x;
            var height = (int)Math.Ceiling(aligned.Bottom) + 1 - y;
            entry = null;
            if (width <= 0 || height <= 0 || width > 1600 || height > 1600)
            {
                return false;
            }

            // Match Avalonia's RGBA8888 EGL render target and its default color space.
            var format = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
            var bytes = format.BytesSize;
            var cacheBytesLimit = GetRibbonCacheBytesLimit(key.Projection);
            if (bytes > cacheBytesLimit)
            {
                return false;
            }

            while (_cacheBytes + bytes > cacheBytesLimit)
            {
                var oldest = Eviction.Dequeue();
                var expired = Cache[oldest];
                Cache.Remove(oldest);
                _cacheBytes -= expired.Bytes;
                expired.Image.Dispose();
            }

            using var surface = SKSurface.Create(gpu, false, format, 0, GRSurfaceOrigin.TopLeft);
            if (surface is null)
            {
                return false;
            }

            var pixels = surface.Canvas;
            pixels.Clear(SKColors.Transparent);
            var shift = SKMatrix.Concat(SKMatrix.CreateTranslation(-x, -y), key.Projection);
            pixels.SetMatrix(in shift);
            pixels.DrawPicture(key.Picture, in PictureOffset);
            if (surface.Snapshot() is not { } image)
            {
                return false;
            }

            entry = new CachedRibbon(image, SKRect.Create(x, y, width, height), bytes);
            Cache.Add(key, entry);
            Eviction.Enqueue(key);
            _cacheBytes += bytes;
            return true;
        }

        private static int GetRibbonCacheBytesLimit(SKMatrix projection)
        {
            // The projected basis gives the playfield size in physical pixels, even after rotation.
            const double threshold = LargePlayfieldPixels / (2 * PlayfieldCoordinates.DiscRadius) * WorldUnit;
            var scaleSquared = (double)projection.ScaleX * projection.ScaleX + (double)projection.SkewY * projection.SkewY;
            return scaleSquared >= threshold * threshold ? LargeCacheBytesLimit : CacheBytesLimit;
        }

        private static void ClearCache()
        {
            foreach (var item in Cache.Values)
            {
                item.Image.Dispose();
            }

            Cache.Clear();
            Eviction.Clear();
            _cacheBytes = 0;
        }
    }
}
