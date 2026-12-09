#nullable enable

using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;
using static MajMusicView.PlayfieldCoordinates;

namespace MajMusicView
{
    public sealed partial class MajMusicPlayfield
    {
        private const int FireworkRayCount = 15;
        private const int FireworkFadeSteps = 64;
        private const double FireworkRadius = 5.4;
        private const double FireworkOpacity = .589;
        private const double RayInnerStart = .018;
        private const double RayInnerEnd = .054;
        private const double RayOuterStart = .36;
        private const double RayOuterEnd = .429;
        private static readonly Color[] FireworkColors =
        [
            Color.FromRgb(255, 116, 116), Color.FromRgb(241, 116, 255), Color.FromRgb(116, 165, 255),
            Color.FromRgb(116, 255, 165), Color.FromRgb(241, 255, 116)
        ];
        private static readonly (double Radius, double Width)[] FireworkRayProfile =
            [(.15, 8), (.30, 7), (.55, 6.4), (1, 6.1)];
        private static readonly StreamGeometry[] FireworkBands = MakeFireworkBands();
        private static readonly FireworkRayPaths? MobileFireworkPaths = OperatingSystem.IsAndroid() ? new() : null;
        private static readonly IBrush[][] FireworkRayBrushes = MakeFireworkBrushes();
        private static readonly StreamGeometry TouchSpark = MakeTouchSpark();
        private static readonly IBrush SolidTouchSpark = Solid("#FFE677");
        private static readonly IBrush HollowTouchSpark = new RadialGradientBrush
        {
            Center = new RelativePoint(0, 0, RelativeUnit.Absolute),
            GradientOrigin = new RelativePoint(0, 0, RelativeUnit.Absolute),
            RadiusX = new RelativeScalar(1, RelativeUnit.Absolute),
            RadiusY = new RelativeScalar(1, RelativeUnit.Absolute),
            GradientStops =
            [
                new GradientStop(Color.Parse("#00FFE677"), 0),
                new GradientStop(Color.Parse("#2CFFE677"), .2),
                new GradientStop(Color.Parse("#AAFFE677"), .4),
                new GradientStop(Color.Parse("#F8FFE677"), .6),
                new GradientStop(Color.Parse("#FFFFE677"), .72)
            ]
        }.ToImmutable();
        private static readonly IBrush TouchPulse = new RadialGradientBrush
        {
            GradientStops =
            [
                new GradientStop(Color.Parse("#00FFFE77"), 0),
                new GradientStop(Color.Parse("#0FFFFE77"), .1),
                new GradientStop(Color.Parse("#40FFFE77"), .3),
                new GradientStop(Color.Parse("#7DFFFE77"), .5),
                new GradientStop(Color.Parse("#BBFFFE77"), .7),
                new GradientStop(Color.Parse("#EDFFFE77"), .9),
                new GradientStop(Color.Parse("#FFFFFE77"), 1)
            ]
        }.ToImmutable();

        private static void QueueFireworkFlashPreparation()
        {
            if ((OperatingSystem.IsWindows() || OperatingSystem.IsAndroid()) && Application.Current is not null)
            {
                FireworkFlash.QueuePreparation(MobileFireworkPaths);
            }
        }

        private static class FireworkFlash
        {
            private static Bitmap? _artwork;
            private static int _queued;

            internal static Bitmap Bitmap
            {
                get
                {
                    if (Volatile.Read(ref _artwork) is { } ready)
                    {
                        return ready;
                    }
                    var created = MakeFireworkFlash();
                    if (Interlocked.CompareExchange(ref _artwork, created, null) is { } existing)
                    {
                        created.Dispose();
                        return existing;
                    }
                    return created;
                }
            }

            internal static void QueuePreparation(FireworkRayPaths? mobilePaths)
            {
                if (Interlocked.Exchange(ref _queued, 1) != 0)
                {
                    return;
                }
                _ = Task.Run(() =>
                {
                    try
                    {
                        _ = Bitmap;
                        mobilePaths?.PrepareNativeRays();
                    }
                    catch (Exception error)
                    {
                        Trace.TraceWarning("Firework flash preparation: {0}", error.GetType().Name);
                    }
                });
            }
        }

        private static void DrawTouchImpact(DrawingContext context, Point center, double age)
        {
            var pulseRadius = 2.56 * (.1 + .25 * Ease(age / .3));
            using (context.PushOpacity(1 - Ease(age * 60 / 19)))
            {
                context.DrawEllipse(TouchPulse, null, center, pulseRadius, pulseRadius);
            }
        }

        private static void DrawTouchSparks(DrawingContext context, Point center, double age)
        {
            // The shrinking outer group contains the hollow cardinal and solid diagonal sparks.
            var starProgress = Ease(age * 4);
            var innerScale = 1 + .5 * starProgress;
            var outerScale = 2 - 1.8 * starProgress;
            for (var index = 0; index < 4; index++)
            {
                var angle = Math.PI / 2 * index;
                DrawFlashShape(context, TouchSpark, center + Polar(angle, .246 * innerScale), .0897 * innerScale,
                    0, SolidTouchSpark, null);
                DrawFlashShape(context, TouchSpark, center + Polar(angle, .359 * outerScale), .1636 * outerScale,
                    0, HollowTouchSpark, null);
                var diagonal = angle + Math.PI / 4;
                DrawFlashShape(context, TouchSpark, center + Polar(diagonal, .3606 * outerScale), .1636 * outerScale,
                    Math.PI / 4, SolidTouchSpark, null);
            }
        }

        private static StreamGeometry MakeTouchSpark()
        {
            var spark = new StreamGeometry();
            using var path = spark.Open();
            path.BeginFigure(new Point(0, -1), true);
            for (var quadrant = 0; quadrant < 4; quadrant++)
            {
                var angle = quadrant * Math.PI / 2;
                path.CubicBezierTo(Rotate(new Point(.1, -.4), angle), Rotate(new Point(.4, -.1), angle),
                    Rotate(new Point(1, 0), angle));
            }
            path.EndFigure(true);
            return spark;
        }

        private void DrawFirework(DrawingContext context, Point center, double age, double visualTime, double pixelDiameter)
        {
            const double rayStart = .1;
            const double rotationStart = 8d / 60;
            const double rotationKnot = 73d / 60;

            if (age > rayStart)
            {
                var scale = age < rotationStart ? Interpolate(age, rayStart, rotationStart, 0, .6, 0, 9.375)
                    : age < 14d / 60 ? Interpolate(age, rotationStart, 14d / 60, .6, 1.25, 9.375, 13d / 6)
                    : Interpolate(age, 14d / 60, PlayfieldEffects.FireworkDuration, 1.25, 5, 13d / 6, 0);
                var radius = FireworkRadius * scale;
                var opacity = 1 - Ease((age - .5) / (PlayfieldEffects.FireworkDuration - .5));
                var fade = (int)Math.Round(opacity * FireworkFadeSteps);
                if (FireworkRaysMayIntersectDisc(center, radius, fade, pixelDiameter))
                {
                    var rotation = age < rotationKnot ? Math.Max(0, age - rotationStart) * 864 / 13
                        : Interpolate(age, rotationKnot, PlayfieldEffects.FireworkDuration, 72, 78.85715, 58.775543, 102.857155);
                    // The material cycles the palette independently of the note animation.
                    var phase = (int)(Math.Ceiling(visualTime * 2.5) % FireworkColors.Length);
                    var angle = (rotation + 8.5) * Math.PI / 180;
                    using var transform = context.PushTransform(Matrix.CreateScale(radius, radius)
                        * Matrix.CreateRotation(angle)
                        * Matrix.CreateTranslation(center.X, center.Y));
                    if (!TryDrawExpandedFirework(context, center, radius, fade, phase))
                    {
                        var brushes = FireworkRayBrushes[fade];
                        if (MobileFireworkPaths is { } paths)
                        {
                            paths.Draw(context, center, radius, fade, angle, pixelDiameter, brushes, phase);
                        }
                        else
                        {
                            for (var band = 0; band < FireworkBands.Length; band++)
                            {
                                var color = (band + brushes.Length - phase) % brushes.Length;
                                context.DrawGeometry(brushes[color], null, FireworkBands[band]);
                            }
                        }
                    }
                }
            }

            var outerOpacity = age < 1d / 6 ? Interpolate(age, 1d / 15, 1d / 6, 1, .1, 0, -.48979604)
                : Interpolate(age, 1d / 6, 53d / 60, .1, 0, -.48979604, 0);
            DrawFireworkFlash(context, center, 2.56 * (1 + .15 * Ease(age / .3)), outerOpacity);
            var innerOpacity = age < .2 ? Interpolate(age, .1, .2, 1, .1, 0, -2)
                : Interpolate(age, .2, .3, .1, 0, -2, 0);
            DrawFireworkFlash(context, center, 2.56 * (.2 + .3 * Ease(age / .1)), innerOpacity);
        }

        /// <summary>Checks whether the nontransparent portion of the ray gradient can reach the disc.</summary>
        /// <param name="center">The firework's origin relative to the center of the disc.</param>
        /// <param name="radius">The current ray scale in playfield units.</param>
        /// <param name="fade">The current gradient level.</param>
        /// <param name="pixelDiameter">The disc's diameter in physical pixels before clipping.</param>
        /// <returns>Whether any ray can still paint a pixel inside the disc.</returns>
        internal static bool FireworkRaysMayIntersectDisc(Point center, double radius, int fade, double pixelDiameter)
        {
            var alpha = FireworkOpacity * fade / FireworkFadeSteps;
            if (alpha <= RayInnerStart)
            {
                return false;
            }

            // The gradient applies its inner cutoff to squared distance. Keep a two-pixel
            // margin so sampling and antialiasing at the disc edge cannot expose a removed ray.
            var firstVisibleRadius = radius * Math.Sqrt(RayInnerStart / alpha);
            var farthestDiscPoint = DiscRadius + Math.Sqrt(center.X * center.X + center.Y * center.Y);
            var edgeMargin = 4 * DiscRadius / pixelDiameter;
            return firstVisibleRadius <= farthestDiscPoint + edgeMargin;
        }

        private static void DrawFireworkFlash(DrawingContext context, Point center, double radius, double opacity)
        {
            if (opacity <= 0)
            {
                return;
            }
            var bounds = new Rect(center.X - radius, center.Y - radius, 2 * radius, 2 * radius);
            using var fade = context.PushOpacity(opacity);
            using var blend = context.PushRenderOptions(new RenderOptions { BitmapBlendingMode = BitmapBlendingMode.Plus });
            context.DrawImage(FireworkFlash.Bitmap, bounds);
        }

        private static Bitmap MakeFireworkFlash()
        {
            const int size = 128;
            var bitmap = new WriteableBitmap(new PixelSize(size, size), new Vector(96, 96), PixelFormats.Bgra8888, AlphaFormat.Premul);
            try
            {
                using var target = bitmap.Lock();
                var row = new byte[size * 4];
                for (var y = 0; y < size; y++)
                {
                    var dy = (y + .5) * 2 / size - 1;
                    for (var x = 0; x < size; x++)
                    {
                        var dx = (x + .5) * 2 / size - 1;
                        var radius = Math.Sqrt(dx * dx + dy * dy);
                        var index = x * 4;
                        if (radius >= 1)
                        {
                            Array.Clear(row, index, 4);
                            continue;
                        }
                        var vertical = dy / radius;
                        var reach = Ease((radius - .12) / .66);
                        var cyan = Ease((-vertical - .48) / .5);
                        var warm = Ease((vertical + .6) / .7);
                        var red = 1 - reach * cyan;
                        var green = reach * Math.Max(.98 * warm, .96 * cyan);
                        var blue = 1 - reach * warm;
                        var ring = .12 + .88 * Ease(radius / .49);
                        var edge = 1 - .56 * Ease((radius - .80) / .052) - .44 * Ease((radius - .85) / .15);
                        var opacity = ring * edge * 255;
                        row[index] = (byte)Math.Round(blue * opacity);
                        row[index + 1] = (byte)Math.Round(green * opacity);
                        row[index + 2] = (byte)Math.Round(red * opacity);
                        row[index + 3] = (byte)Math.Round(opacity);
                    }
                    Marshal.Copy(row, 0, IntPtr.Add(target.Address, y * target.RowBytes), row.Length);
                }
                return bitmap;
            }
            catch
            {
                bitmap.Dispose();
                throw;
            }
        }

        private static double Interpolate(double time, double from, double to, double first, double last,
            double outgoing, double incoming)
        {
            var duration = to - from;
            var position = Math.Clamp((time - from) / duration, 0, 1);
            return Hermite(position, first, last, outgoing * duration, incoming * duration);
        }

        private static IBrush[][] MakeFireworkBrushes()
        {
            var levels = new IBrush[FireworkFadeSteps + 1][];
            levels[0] = [];
            for (var level = 1; level < levels.Length; level++)
            {
                var alpha = FireworkOpacity * level / FireworkFadeSteps;
                levels[level] = Array.ConvertAll(FireworkColors, color => MakeRayBrush(color, alpha));
            }
            return levels;
        }

        private static IBrush MakeRayBrush(Color color, double alpha)
        {
            // The material applies both cutoffs to squared distance multiplied by its fading opacity.
            // Split the transition intervals so a radial brush reproduces the quadratic falloff.
            var stops = new GradientStops();
            var previous = -1d;
            var origin = new RelativePoint(0, 0, RelativeUnit.Absolute);
            AddStop(0);
            AddTransition(RayInnerStart, RayInnerEnd);
            AddTransition(RayOuterStart, RayOuterEnd);
            AddStop(1);
            return new RadialGradientBrush
            {
                Center = origin,
                GradientOrigin = origin,
                RadiusX = new RelativeScalar(1, RelativeUnit.Absolute),
                RadiusY = new RelativeScalar(1, RelativeUnit.Absolute),
                GradientStops = stops
            }.ToImmutable();

            void AddTransition(double from, double to)
            {
                const int subdivisions = 4;
                var start = Math.Sqrt(from / alpha);
                var end = Math.Sqrt(to / alpha);
                for (var step = 0; step <= subdivisions; step++)
                {
                    AddStop(start + (end - start) * step / subdivisions);
                }
            }

            void AddStop(double position)
            {
                position = Math.Min(1, position);
                if (position <= previous)
                {
                    return;
                }
                var radius = position * position * alpha;
                var inner = Math.Clamp((radius - RayInnerStart) / (RayInnerEnd - RayInnerStart), 0, 1);
                var outer = Math.Clamp((RayOuterEnd - radius) / (RayOuterEnd - RayOuterStart), 0, 1);
                var opacity = (byte)Math.Round(alpha * inner * outer * 255);
                stops.Add(new GradientStop(Color.FromArgb(opacity, color.R, color.G, color.B), position));
                previous = position;
            }
        }

        private const int AllFireworkRaysInBand = 7;

        private static StreamGeometry[] MakeFireworkBands()
        {
            var bands = new StreamGeometry[FireworkColors.Length];
            for (var band = 0; band < bands.Length; band++)
            {
                bands[band] = MakeFireworkBand(band, AllFireworkRaysInBand);
            }
            return bands;
        }

        private static StreamGeometry MakeFireworkBand(int band, int mask)
        {
            var shape = new StreamGeometry();
            using var path = shape.Open();
            WriteFireworkBand(band, mask, path, null);
            return shape;
        }

        private static void WriteFireworkBand(int band, int mask, StreamGeometryContext? stream, SKPath? native)
        {
            var profile = FireworkRayProfile;
            for (var ray = band; ray < FireworkRayCount; ray += FireworkColors.Length, mask >>= 1)
            {
                if ((mask & 1) == 0)
                {
                    continue;
                }
                var angle = ray * Math.Tau / FireworkRayCount;
                stream?.BeginFigure(default, true);
                native?.MoveTo(0, 0);
                foreach (var (radius, width) in profile)
                {
                    LineTo(Polar(angle - width * Math.PI / 180, radius));
                }
                var outer = Polar(angle + profile[^1].Width * Math.PI / 180, 1);
                stream?.ArcTo(outer, new Size(1, 1), 0, false, SweepDirection.Clockwise);
                native?.ArcTo(1, 1, 0, SKPathArcSize.Small, SKPathDirection.Clockwise, (float)outer.X, (float)outer.Y);
                for (var point = profile.Length - 2; point >= 0; point--)
                {
                    var (radius, width) = profile[point];
                    LineTo(Polar(angle + width * Math.PI / 180, radius));
                }
                stream?.EndFigure(true);
                native?.Close();
            }

            void LineTo(Point point)
            {
                stream?.LineTo(point);
                native?.LineTo((float)point.X, (float)point.Y);
            }
        }

        private sealed class FireworkRayPaths
        {
            private static readonly Point[] Directions = Enumerable.Range(0, FireworkRayCount)
                .Select(ray => Polar(ray * Math.Tau / FireworkRayCount, 1)).ToArray();
            // Even between profile samples, each full ray fits within this cone.
            private static readonly (double Sin, double Cos) MaxWidth = Math.SinCos(8 * Math.PI / 180);
            private readonly StreamGeometry[,] _paths = CreatePaths();
            private NativeFireworkRays? _native;

            internal void PrepareNativeRays() => Volatile.Write(ref _native, new NativeFireworkRays());

            internal void Draw(DrawingContext context, Point center, double radius, int fade, double angle,
                double pixelDiameter, IBrush[] brushes, int phase)
            {
                var centerDistanceSquared = center.X * center.X + center.Y * center.Y;
                var centerDistance = Math.Sqrt(centerDistanceSquared);
                var disc = DiscRadius + 4 * DiscRadius / pixelDiameter;
                var discSquared = disc * disc;
                var first = radius * Math.Sqrt(RayInnerStart / (FireworkOpacity * fade / FireworkFadeSteps));
                var cull = centerDistance + first > disc;
                var localCenter = cull ? Rotate(new Point(-center.X, -center.Y), -angle) : default;
                var masks = 0;

                for (var band = 0; band < FireworkColors.Length; band++)
                {
                    var mask = AllFireworkRaysInBand;
                    if (cull)
                    {
                        mask = 0;
                        var bit = 1;
                        for (var ray = band; ray < FireworkRayCount; ray += FireworkColors.Length, bit <<= 1)
                        {
                            var direction = Directions[ray];
                            var dot = localCenter.X * direction.X + localCenter.Y * direction.Y;
                            var cross = localCenter.X * direction.Y - localCenter.Y * direction.X;
                            // Project onto the nearest direction in the cone, then clamp to the painted radial range.
                            var nearestProjection = dot >= centerDistance * MaxWidth.Cos ? centerDistance
                                : dot * MaxWidth.Cos + Math.Abs(cross) * MaxWidth.Sin;
                            var nearestRadius = Math.Clamp(nearestProjection, first, radius);
                            if (centerDistanceSquared + nearestRadius * (nearestRadius - 2 * nearestProjection) <= discSquared)
                            {
                                mask |= bit;
                            }
                        }
                    }
                    masks |= mask << (band * 3);
                }

                if (masks == 0)
                {
                    return;
                }
                if (Volatile.Read(ref _native) is { } native)
                {
                    context.Custom(new FireworkDraw(native, masks, fade, phase));
                    return;
                }

                for (var band = 0; band < FireworkColors.Length; band++)
                {
                    var mask = (masks >> (band * 3)) & AllFireworkRaysInBand;
                    if (mask != 0)
                    {
                        var color = (band + brushes.Length - phase) % brushes.Length;
                        context.DrawGeometry(brushes[color], null, _paths[band, mask - 1]);
                    }
                }
            }

            private static StreamGeometry[,] CreatePaths()
            {
                var variants = new StreamGeometry[FireworkColors.Length, AllFireworkRaysInBand];
                for (var band = 0; band < FireworkColors.Length; band++)
                {
                    for (var mask = 1; mask <= AllFireworkRaysInBand; mask++)
                    {
                        variants[band, mask - 1] = mask == AllFireworkRaysInBand
                            ? FireworkBands[band] : MakeFireworkBand(band, mask);
                    }
                }
                return variants;
            }
        }

        // Android's Skia backend otherwise rebuilds a radial shader for each band on every frame.
        private sealed class NativeFireworkRays
        {
            private readonly SKPath[,] _paths = new SKPath[FireworkColors.Length, AllFireworkRaysInBand];
            private readonly SKPaint[][] _paints = new SKPaint[FireworkFadeSteps + 1][];

            internal NativeFireworkRays()
            {
                for (var band = 0; band < FireworkColors.Length; band++)
                {
                    for (var mask = 1; mask <= AllFireworkRaysInBand; mask++)
                    {
                        var path = new SKPath { FillType = SKPathFillType.EvenOdd };
                        WriteFireworkBand(band, mask, null, path);
                        _ = path.Bounds;
                        _paths[band, mask - 1] = path;
                    }
                }

                _paints[0] = [];
                for (var fade = 1; fade < _paints.Length; fade++)
                {
                    _paints[fade] = Array.ConvertAll(FireworkRayBrushes[fade], CreatePaint);
                }
            }

            private static SKPaint CreatePaint(IBrush brush)
            {
                var stops = ((IRadialGradientBrush)brush).GradientStops;
                var colors = new SKColor[stops.Count];
                var offsets = new float[stops.Count];
                for (var index = 0; index < stops.Count; index++)
                {
                    var stop = stops[index];
                    colors[index] = stop.Color.ToSKColor();
                    offsets[index] = (float)stop.Offset;
                }
                using var shader = SKShader.CreateRadialGradient(default, 1, colors, offsets, SKShaderTileMode.Clamp);
                return new SKPaint { IsAntialias = true, Shader = shader };
            }

            internal void Draw(SKCanvas canvas, int masks, int fade, int phase, double opacity)
            {
                var paints = _paints[fade];
                for (var band = 0; band < paints.Length; band++, masks >>= 3)
                {
                    var mask = masks & AllFireworkRaysInBand;
                    if (mask == 0)
                    {
                        continue;
                    }
                    var paint = paints[(band + paints.Length - phase) % paints.Length];
                    using var faded = opacity == 1 ? null : paint.Clone();
                    if (faded is not null)
                    {
                        faded.Color = SKColors.White.WithAlpha((byte)(255 * opacity));
                    }
                    canvas.DrawPath(_paths[band, mask - 1], faded ?? paint);
                }
            }
        }

        private sealed class FireworkDraw(NativeFireworkRays rays, int masks, int fade, int phase) : ICustomDrawOperation
        {
            public Rect Bounds => new(-1, -1, 2, 2);

            public void Render(ImmediateDrawingContext context)
            {
                if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature)
                {
                    return;
                }
                using var lease = feature.Lease();
                rays.Draw(lease.SkCanvas, masks, fade, phase, lease.CurrentOpacity);
            }

            public bool HitTest(Point point) => false;

            public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);

            public void Dispose()
            {
            }
        }
    }
}
