#nullable enable

using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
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

        internal static void QueueFireworkFlashPreparation()
        {
            if ((OperatingSystem.IsWindows() || OperatingSystem.IsAndroid()) && Application.Current is not null)
            {
                FireworkFlash.QueuePreparation();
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

            internal static void QueuePreparation()
            {
                if (Interlocked.Exchange(ref _queued, 1) != 0)
                {
                    return;
                }
                _ = Task.Run(static () =>
                {
                    try
                    {
                        _ = Bitmap;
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
                    using var transform = context.PushTransform(Matrix.CreateScale(radius, radius)
                        * Matrix.CreateRotation((rotation + 8.5) * Math.PI / 180)
                        * Matrix.CreateTranslation(center.X, center.Y));
                    if (!TryDrawExpandedFirework(context, center, radius, fade, phase))
                    {
                        var brushes = FireworkRayBrushes[fade];
                        for (var band = 0; band < FireworkBands.Length; band++)
                        {
                            var color = (band + brushes.Length - phase) % brushes.Length;
                            context.DrawGeometry(brushes[color], null, FireworkBands[band]);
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

        private static StreamGeometry[] MakeFireworkBands()
        {
            var bands = new StreamGeometry[FireworkColors.Length];
            var profile = FireworkRayProfile;
            for (var band = 0; band < bands.Length; band++)
            {
                var shape = new StreamGeometry();
                using var path = shape.Open();
                for (var ray = band; ray < FireworkRayCount; ray += bands.Length)
                {
                    var angle = ray * Math.Tau / FireworkRayCount;
                    path.BeginFigure(default, true);
                    foreach (var (radius, width) in profile)
                    {
                        path.LineTo(Polar(angle - width * Math.PI / 180, radius));
                    }
                    path.ArcTo(Polar(angle + profile[^1].Width * Math.PI / 180, 1), new Size(1, 1),
                        0, false, SweepDirection.Clockwise);
                    for (var point = profile.Length - 2; point >= 0; point--)
                    {
                        var (radius, width) = profile[point];
                        path.LineTo(Polar(angle + width * Math.PI / 180, radius));
                    }
                    path.EndFigure(true);
                }
                bands[band] = shape;
            }
            return bands;
        }
    }
}
