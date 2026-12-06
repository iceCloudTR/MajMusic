#nullable enable

using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;

namespace MajMusicView
{
    /// <summary>Draws the autoplay slide-success ribbon independently of the selected note skin.</summary>
    internal static partial class PlayfieldSlideJudgment
    {
        private const double WorldUnit = .01;
        private static readonly RenderOptions ComposedOpacity = new() { RequiresFullOpacityHandling = true };
        private static readonly Color Orange = Color.FromRgb(255, 157, 0);
        private static readonly Color Crimson = Color.FromRgb(140, 0, 0);
        private static readonly IBrush PerfectInk = new SolidColorBrush(Orange).ToImmutable();
        private static readonly IBrush JustShadow = new SolidColorBrush(Color.FromRgb(76, 47, 0)).ToImmutable();
        private static readonly IPen JustOutline = Outline(JustShadow, 7);
        private static readonly IBrush CaptionRim = new SolidColorBrush(Crimson).ToImmutable();
        private static readonly IPen PerfectOutline = Outline(CaptionRim, 8);
        private static readonly IPen ThickPerfectOutline = Outline(CaptionRim, 10);
        private static readonly IPen JustWeight = Outline(Brushes.White, 2.3);
        private static readonly IPen PerfectWeight = Outline(PerfectInk, 1.4);
        private static readonly IPen ThinPerfectWeight = Outline(PerfectInk, .6);
        private static readonly Typeface DisplayFace = new("Arial Black, DejaVu Sans", weight: FontWeight.Black);
        private static readonly Lazy<Artwork> Art = new(LazyThreadSafetyMode.PublicationOnly);
        private static int _preparationQueued;

        /// <summary>Prepares the shared ribbon outlines during the first preview without holding up its transport.</summary>
        internal static void QueuePreparation()
        {
            if (Application.Current is null || Interlocked.Exchange(ref _preparationQueued, 1) != 0)
            {
                return;
            }
            _ = Task.Run(() =>
            {
                try
                {
                    _ = Art.Value;
                    if (OperatingSystem.IsAndroid())
                    {
                        Dispatcher.UIThread.Post(() => _ = PreparePicturesAsync(), DispatcherPriority.Background);
                    }
                }
                catch (Exception error)
                {
                    // The renderer can still prepare the shapes on first use if a backend requires its thread.
                    Trace.TraceWarning("Slide judgment preparation: {0}", error.GetType().Name);
                }
            });
        }

        internal static void Draw(DrawingContext context, SlideResultPose pose, double opacity, bool reuseOpaqueBitmap)
        {
            var art = Art.Value;
            var ribbon = GetRibbon(art, pose.Kind);
            var reflection = GetReflection(ribbon, pose);
            using var transform = context.PushTransform(Matrix.CreateScale(WorldUnit, WorldUnit)
                * Matrix.CreateRotation(pose.Rotation) * Matrix.CreateTranslation(pose.Center.X, pose.Center.Y));
            if (opacity >= 1)
            {
                // Reuse the same device-pixel artwork before and during the fade.
                if (!reuseOpaqueBitmap ||
                    !TryDrawCachedRibbon(context, pose, ribbon.FadeBounds.TransformToAABB(reflection), opacity))
                {
                    DrawVectors(context, art, ribbon, pose, reflection);
                }
                return;
            }

            // The ribbon and its lettering form one image and share the same fade.
            var fadeBounds = ribbon.FadeBounds.TransformToAABB(reflection);
            using var bounds = context.PushClip(fadeBounds);
            if (TryDrawCachedRibbon(context, pose, fadeBounds, opacity))
            {
                return;
            }

            using var composition = context.PushRenderOptions(ComposedOpacity);
            using var fade = context.PushOpacity(opacity);
            DrawVectors(context, art, ribbon, pose, reflection);
        }

        private static Ribbon GetRibbon(Artwork art, SlideResultKind kind) => kind switch
        {
            SlideResultKind.Arc => art.Arc,
            SlideResultKind.Wifi => art.Wifi,
            _ => art.Straight
        };

        private static Matrix GetReflection(Ribbon ribbon, SlideResultPose pose)
        {
            // Mirror the ribbon without mirroring the lettering.
            var reflectX = !pose.Right && pose.Kind != SlideResultKind.Wifi ? -1d : 1d;
            var reflectY = !pose.Right && pose.Kind == SlideResultKind.Wifi ? -1d : 1d;
            return Matrix.CreateTranslation(-ribbon.Center.X, -ribbon.Center.Y) * Matrix.CreateScale(reflectX, reflectY);
        }

        private static void DrawVectors(DrawingContext context, Artwork art, Ribbon ribbon, SlideResultPose pose,
            Matrix reflection)
        {
            using (context.PushTransform(reflection))
            {
                context.DrawGeometry(ribbon.Fill, ribbon.Edge, ribbon.Shape);
            }
            var (just, perfect, titleOffset, captionOffset, strongerCaptionRim) = pose.Kind switch
            {
                SlideResultKind.Arc => (art.WideJust, art.ArcPerfect, pose.Right ? default : new Vector(5, 0), default, false),
                SlideResultKind.Wifi when pose.Right => (art.WideJust, art.WifiPerfect, default, default, false),
                SlideResultKind.Wifi => (art.WifiDownJust, art.WifiDownPerfect, new Vector(-.5, -4.5), new Vector(0, -2), true),
                _ => (art.Just, art.Perfect, new Vector(pose.Right ? 0 : 1, .5), new Vector(1, .5), true)
            };
            var angle = ribbon.Angle * reflection.M11;
            DrawWord(context, just, ribbon.Just.Transform(reflection) + titleOffset, angle, JustWeight, JustOutline, JustShadow, 4);
            DrawWord(context, perfect, ribbon.Perfect.Transform(reflection) + captionOffset, angle,
                strongerCaptionRim ? ThinPerfectWeight : PerfectWeight,
                strongerCaptionRim ? ThickPerfectOutline : PerfectOutline, null, 0);
        }

        private static Geometry CreateWord(string text, double width, double height, double radius = 0)
        {
            var formatted = FormatWord(text);
            var geometry = formatted.BuildGeometry(default)!;
            var bounds = geometry.Bounds;
            var scale = Matrix.CreateScale(width / bounds.Width, height / bounds.Height);
            if (radius == 0)
            {
                geometry.Transform = new MatrixTransform(Matrix.CreateTranslation(-bounds.Center.X, -bounds.Center.Y) * scale);
                return geometry;
            }

            var result = new GeometryGroup { FillRule = FillRule.NonZero };
            var left = 0d;
            foreach (var character in text)
            {
                var letter = FormatWord(character.ToString());
                var shape = letter.BuildGeometry(default)!;
                var center = shape.Bounds.Center.X;
                var x = (left + center - bounds.Center.X) * scale.M11;
                // Give each letter the position and tangent of the ribbon at its center.
                var angle = Math.Asin(x / radius);
                var y = radius * (1 - Math.Cos(angle));
                shape.Transform = new MatrixTransform(Matrix.CreateTranslation(-center, -bounds.Center.Y) * scale
                    * Matrix.CreateRotation(angle) * Matrix.CreateTranslation(x, y));
                result.Children.Add(shape);
                left += letter.WidthIncludingTrailingWhitespace;
            }
            return result;
        }

        private static FormattedText FormatWord(string text) =>
            new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, DisplayFace, 40, Brushes.White);

        private static void DrawWord(DrawingContext context, Geometry word, Point center, double angle,
            IPen ink, IPen outline, IBrush? shadow, double depth)
        {
            using var transform = context.PushTransform(Matrix.CreateRotation(angle)
                * Matrix.CreateTranslation(center.X, center.Y));
            if (shadow is not null)
            {
                using var offset = context.PushTransform(Matrix.CreateTranslation(0, depth));
                context.DrawGeometry(shadow, outline, word);
            }
            context.DrawGeometry(null, outline, word);
            context.DrawGeometry(ink.Brush, ink, word);
        }

        private static Ribbon CreateRibbon(string path, Point center, Point fadeStart, Point fadeEnd,
            Point just, Point perfect, double angle, bool fadeBothEnds = false)
        {
            var shape = Geometry.Parse(path);
            // Include the lettering and its shadow beyond the edge of the platform.
            return new Ribbon(shape, shape.Bounds.Inflate(32), center, just, perfect, angle,
                Fade(Orange, fadeStart, fadeEnd, fadeBothEnds),
                Outline(Fade(Crimson, fadeStart, fadeEnd, fadeBothEnds), 3.5));
        }

        private static IBrush Fade(Color color, Point start, Point end, bool both)
        {
            var stops = new GradientStops();
            const double wifiHalfSweep = 41.4;
            var feather = both ? 12.2 / 360 : 1;
            stops.Add(new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 0));
            stops.Add(new GradientStop(Color.FromArgb(40, color.R, color.G, color.B), .25 * feather));
            stops.Add(new GradientStop(Color.FromArgb(128, color.R, color.G, color.B), .5 * feather));
            stops.Add(new GradientStop(Color.FromArgb(215, color.R, color.G, color.B), .75 * feather));
            stops.Add(new GradientStop(color, feather));
            if (both)
            {
                var endOffset = 2 * wifiHalfSweep / 360;
                stops.Add(new GradientStop(color, endOffset - feather));
                stops.Add(new GradientStop(Color.FromArgb(215, color.R, color.G, color.B), endOffset - .75 * feather));
                stops.Add(new GradientStop(Color.FromArgb(128, color.R, color.G, color.B), endOffset - .5 * feather));
                stops.Add(new GradientStop(Color.FromArgb(40, color.R, color.G, color.B), endOffset - .25 * feather));
                stops.Add(new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), endOffset));
                return new ConicGradientBrush
                {
                    Center = new RelativePoint(334, 518, RelativeUnit.Absolute),
                    Angle = -wifiHalfSweep,
                    GradientStops = stops
                }.ToImmutable();
            }
            return new LinearGradientBrush
            {
                StartPoint = new RelativePoint(start, RelativeUnit.Absolute),
                EndPoint = new RelativePoint(end, RelativeUnit.Absolute),
                GradientStops = stops
            }.ToImmutable();
        }

        private static IPen Outline(IBrush brush, double width) =>
            new Pen(brush, width, lineJoin: PenLineJoin.Round).ToImmutable();

        private sealed record Ribbon(Geometry Shape, Rect FadeBounds, Point Center, Point Just, Point Perfect,
            double Angle, IBrush Fill, IPen Edge);

        private sealed class Artwork
        {
            internal Ribbon Straight { get; } = CreateRibbon(
                "M 3,3 L 352,3 L 375,41 L 353,78 L 3,78 Z", new Point(189.5, 54), new Point(3, 0), new Point(114, 0),
                new Point(305, 36.5), new Point(290, 90), 0);
            internal Ribbon Arc { get; } = CreateRibbon(
                "M 20,53 A 498,498 0 0 1 355,40 L 364,81 L 334,109 A 445,445 0 0 0 46,119 Z",
                new Point(205, 70), new Point(18, 53), new Point(56, 38),
                new Point(279.5, 58.5), new Point(276, 110), Math.PI / 18);
            internal Ribbon Wifi { get; } = CreateRibbon(
                "M 4,124 A 514,514 0 0 1 664,124 L 621,184 A 442,442 0 0 0 47,184 Z",
                new Point(334, 94), new Point(4, 0), new Point(664, 0),
                new Point(334, 40), new Point(334, 92), 0, fadeBothEnds: true);
            internal Geometry Just { get; } = CreateWord("JUST", 93, 24);
            internal Geometry Perfect { get; } = CreateWord("PERFECT", 118, 17);
            internal Geometry WideJust { get; } = CreateWord("JUST", 101, 28);
            internal Geometry ArcPerfect { get; } = CreateWord("PERFECT", 112, 18);
            internal Geometry WifiPerfect { get; } = CreateWord("PERFECT", 124, 19);
            internal Geometry WifiDownJust { get; } = CreateWord("JUST", 101, 25.5, -475);
            internal Geometry WifiDownPerfect { get; } = CreateWord("PERFECT", 130, 18, -430);
        }
    }
}
