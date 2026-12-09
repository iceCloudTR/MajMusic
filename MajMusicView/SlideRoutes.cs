#nullable enable

using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Media;
using MajMusic.Core.Models;
using SkiaSharp;
using static MajMusicView.PlayfieldCoordinates;

namespace MajMusicView
{
    /// <summary>Projects the reference viewer's slide markers and moving stars onto the chart plane.</summary>
    internal sealed class SlideRoutes
    {
        private const double Radians = Math.PI / 180;
        private const int WifiTemplate = SlideResultPoses.WifiTemplate;
        private static readonly Size NormalArrowSize = new(.7, .94);
        private static readonly Size[] WifiSizes =
        [
            new(1.11, .68), new(1.6, .9), new(2.04, 1.1), new(2.53, 1.36),
            new(2.98, 1.54), new(3.53, 1.79), new(4.1, 2.05), new(4.64, 2.26),
            new(5.19, 2.51), new(5.71, 2.71), new(6.53, 3.13)
        ];
        private readonly Dictionary<RouteKey, Track> _paths = new();
        private readonly ConditionalWeakTable<MajMusicSlidePath, Track> _customPaths = new();
        private readonly ConditionalWeakTable<MajMusicSlidePath, Track> _customContinuations = new();

        internal Track Get(MajMusicSlideSegment segment)
        {
            if (segment.CustomPath is { } custom)
            {
                return segment.Continues
                    ? _customContinuations.GetValue(custom, static path => BuildCustom(path, true))
                    : _customPaths.GetValue(custom, static path => BuildCustom(path, false));
            }
            var key = new RouteKey(segment.Shape, segment.StartPosition, segment.PivotPosition, segment.EndPosition);
            if (!_paths.TryGetValue(key, out var path))
            {
                path = Build(key);
                _paths.Add(key, path);
            }
            return path;
        }

        private static Track Build(RouteKey key)
        {
            var relative = (key.End - key.Start) & 7;
            var topHalf = key.Start is 1 or 2 or 7 or 8;
            var pivot = (key.Pivot - key.Start) & 7;
            var index = key.Shape switch
            {
                "-" when relative is >= 2 and <= 6 => relative - 2,
                ">" when topHalf => 5 + relative,
                ">" => -(5 + Mirror(relative)),
                "<" when topHalf => -(5 + Mirror(relative)),
                "<" => 5 + relative,
                "^" when relative is >= 1 and <= 3 => 5 + relative,
                "^" when relative is >= 5 and <= 7 => -(5 + Mirror(relative)),
                "v" when relative is >= 1 and <= 3 => 12 + relative,
                "v" when relative is >= 5 and <= 7 => 11 + relative,
                "p" => 27 + relative,
                "q" => -(27 + Mirror(relative)),
                "pp" => 19 + relative,
                "qq" => -(19 + Mirror(relative)),
                "s" when relative == 4 => 35,
                "z" when relative == 4 => -35,
                "V" when pivot == 6 && relative is >= 1 and <= 4 => 36 + relative,
                "V" when pivot == 2 && relative is >= 4 and <= 7 => -(36 + Mirror(relative)),
                "w" => WifiTemplate,
                _ => int.MaxValue
            };
            if (index == int.MaxValue)
            {
                // Keep invalid geometry out of the reference pose table during live editing.
                return new Track([], [new Route([AtRing(key.Start), AtRing(key.End)], [0, 0])], AtRing(key.End), false);
            }
            return index == WifiTemplate ? BuildWifi(key) : BuildTrack(key, index);
        }

        private static int Mirror(int relative) => -relative & 7;

        private static Track BuildCustom(MajMusicSlidePath path, bool continues)
        {
            var arrows = path.ArrowPoses(continues).ToArray();
            var bars = new Arrow[arrows.Length];
            var progress = new double[arrows.Length];
            for (var index = 0; index < arrows.Length; index++)
            {
                var (pose, fraction) = arrows[index];
                bars[index] = new Arrow(ToPoint(pose), NormalArrowSize, -pose.Direction - Math.PI, -pose.Direction);
                progress[index] = fraction;
            }
            var end = path.Pose(1);
            return new Track(bars, [new Route([], [], path)], ToPoint(end), false, progress,
                SlideResultPoses.CreateCustom(path, end));
        }

        private static Point ToPoint(MajMusicSlidePose pose) => new(pose.X, -pose.Y);

        private static Track BuildTrack(RouteKey key, int index)
        {
            var mirror = index < 0;
            var direction = (key.Start - (mirror ? 0 : 1)) * LaneAngle;
            var template = Math.Abs(index);
            var sample = SlideRouteCoordinates.Arrows[template];
            var bars = new Arrow[sample.Length];
            var points = new Point[sample.Length + 1];
            var rotations = new double[points.Length];
            points[0] = AtRing(key.Start);
            for (var i = 0; i < bars.Length; i++)
            {
                var (x, y, degrees) = sample[i];
                var origin = Rotate(new Point(mirror ? -x : x, y), direction);
                var spriteAngle = degrees * Radians;
                var angle = direction + (mirror ? -spriteAngle : spriteAngle);
                var velocity = origin - points[i];
                // The texture sits sideways in the source. Choose its travel-facing half turn.
                var forwardAngle = Math.Atan2(velocity.Y, velocity.X);
                var facing = ClosestHalfTurn(angle, forwardAngle);
                var (flipX, flipY) = SlideRouteCoordinates.SpriteFlips(template, i);
                var textureAngle = flipY ? angle + Math.PI : angle;
                bars[i] = new Arrow(origin, NormalArrowSize, textureAngle, facing, mirror ^ flipX ^ flipY);
                points[i + 1] = origin;
                rotations[i] = angle - 15 * Radians;
            }
            rotations[^1] = rotations[^2];
            return new Track(bars, [new Route(points, rotations)], AtRing(key.End), false,
                ResultPose: SlideResultPoses.Create(index, key.Start, key.End), Template: template);
        }

        private static double ClosestHalfTurn(double angle, double toward)
        {
            return angle + Math.Round((toward - angle) / Math.PI) * Math.PI;
        }

        private static Track BuildWifi(RouteKey key)
        {
            var direction = (key.Start - 1) * LaneAngle;
            var template = SlideRouteCoordinates.Arrows[WifiTemplate];
            var bars = new Arrow[template.Length];
            for (var i = 0; i < bars.Length; i++)
            {
                var (x, y, _) = template[i];
                bars[i] = new Arrow(Rotate(new Point(x, y), direction), WifiSizes[i], direction,
                    direction + FirstLaneAngle + Math.PI, true);
            }
            var routes = new Route[3];
            for (var branch = 0; branch < routes.Length; branch++)
            {
                var rotation = Math.PI / 8 + (branch + 3 + key.Start) * LaneAngle;
                routes[branch] = new Route([AtRing(key.Start), AtRing(key.End + branch - 1)], [rotation, rotation]);
            }
            return new Track(bars, routes, AtRing(key.End), true, ResultPose: SlideResultPoses.Create(WifiTemplate, key.Start, key.End));
        }

        private static StreamGeometry MakeFallback(in Arrow arrow, bool wifi)
        {
            var unit = new Vector(Math.Cos(arrow.Facing), Math.Sin(arrow.Facing));
            var normal = new Vector(-unit.Y, unit.X);
            var center = arrow.Center;
            var size = arrow.Size;
            var halfWidth = size.Width * .47;
            var tip = wifi ? size.Height * .32 : .23;
            var back = wifi ? size.Height * .15 : .11;
            var depth = wifi ? .12 : .17;
            var geometry = new StreamGeometry();
            using var path = geometry.Open();
            path.BeginFigure(center + unit * tip, true);
            path.LineTo(center - unit * back + normal * halfWidth);
            path.LineTo(center - unit * (back + depth) + normal * halfWidth);
            path.LineTo(center + unit * (tip - depth));
            path.LineTo(center - unit * (back + depth) - normal * halfWidth);
            path.LineTo(center - unit * back - normal * halfWidth);
            path.EndFigure(true);
            return geometry;
        }

        private readonly record struct RouteKey(string Shape, int Start, int Pivot, int End);

        internal sealed record Track(Arrow[] Arrows, Route[] Routes, Point Judgment, bool IsWifi, double[]? ArrowProgress = null,
            SlideResultPose? ResultPose = null, int Template = -1)
        {
            internal ArrowRun[] DrawRuns { get; } = BuildRuns(Template, Arrows.Length);
            internal Rect Bounds { get; } = CalculateBounds(Arrows);
            internal SkiaArrow[] NativeArrows { get; } = IsWifi ? [] : Array.ConvertAll(Arrows, SkiaArrow.FromArrow);

            // A decoded skin usually provides every arrow. Only spend on vector paths when one is missing.
            private StreamGeometry?[]? _fallbackArrows;

            internal StreamGeometry FallbackArrow(int index)
            {
                _fallbackArrows ??= new StreamGeometry[Arrows.Length];
                return _fallbackArrows[index] ??= MakeFallback(Arrows[index], IsWifi);
            }

            internal int FirstVisibleArrow(double progress)
            {
                if (ArrowProgress is { } positions)
                {
                    var index = Array.BinarySearch(positions, progress);
                    return index < 0 ? ~index : index + 1;
                }
                // The reference leaves the last marker visible through the moving star's final step.
                // Wi-Fi has one fewer time step because its first and last bars are both pose anchors.
                var lastArrow = Math.Max(0, Arrows.Length - 1);
                var steps = IsWifi ? lastArrow : Arrows.Length;
                return Math.Clamp((int)Math.Ceiling(progress * steps), 0, lastArrow);
            }
        }

        private static Rect CalculateBounds(Arrow[] arrows)
        {
            var bounds = default(Rect);
            foreach (ref readonly var arrow in arrows.AsSpan())
            {
                bounds = bounds.Union(arrow.Destination.TransformToAABB(arrow.Transform));
            }
            return bounds;
        }

        // A rail has at most four contiguous runs, reused on every frame. Movement keeps its original arrow indices.
        private static ArrowRun[] BuildRuns(int template, int length)
        {
            if (length == 0)
            {
                return [];
            }
            List<ArrowRun>? runs = null;
            var first = 0;
            var layer = SlideRouteCoordinates.ArrowLayer(template, 0);
            for (var index = 1; index < length; index++)
            {
                var next = SlideRouteCoordinates.ArrowLayer(template, index);
                if (next != layer)
                {
                    runs ??= new List<ArrowRun>(4);
                    runs.Add(new ArrowRun(first, index, layer));
                    first = index;
                    layer = next;
                }
            }
            var last = new ArrowRun(first, length, layer);
            if (runs is null)
            {
                return [last];
            }
            runs.Add(last);
            return runs.OrderBy(run => run.Layer).ToArray();
        }

        internal readonly record struct ArrowRun(int First, int End, int Layer);

        internal readonly record struct SkiaArrow(SKMatrix Transform, SKRect Destination)
        {
            internal static SkiaArrow FromArrow(Arrow arrow)
            {
                var matrix = arrow.Transform;
                var bounds = arrow.Destination;
                return new SkiaArrow(new SKMatrix
                {
                    ScaleX = (float)matrix.M11,
                    SkewX = (float)matrix.M21,
                    TransX = (float)matrix.M31,
                    SkewY = (float)matrix.M12,
                    ScaleY = (float)matrix.M22,
                    TransY = (float)matrix.M32,
                    Persp2 = 1
                }, new SKRect((float)bounds.X, (float)bounds.Y, (float)bounds.Right, (float)bounds.Bottom));
            }
        }

        internal readonly record struct Arrow(Point Center, Size Size, double Rotation, double Facing, bool FlipX = false)
        {
            internal Matrix Transform { get; } = Rotation == 0 && !FlipX ? Matrix.Identity :
                Matrix.CreateScale(FlipX ? -1 : 1, 1) * Matrix.CreateRotation(Rotation)
                * Matrix.CreateTranslation(Center.X, Center.Y);

            internal Rect Destination { get; } = new(
                (Rotation == 0 && !FlipX ? Center.X : 0) - Size.Width / 2,
                (Rotation == 0 && !FlipX ? Center.Y : 0) - Size.Height / 2,
                Size.Width, Size.Height);
        }

        internal sealed record Route(Point[] Positions, double[] Rotations, MajMusicSlidePath? CustomPath = null)
        {
            internal (Point Point, double Rotation) Pose(double progress)
            {
                if (CustomPath is { } path)
                {
                    var pose = path.Pose(progress);
                    return (ToPoint(pose), -pose.Direction - Math.PI * 1.1);
                }
                var parameter = Math.Clamp(progress, 0, 1) * (Positions.Length - 1);
                var index = Math.Min((int)parameter, Positions.Length - 2);
                var fraction = parameter - index;
                var delta = Math.IEEERemainder(Rotations[index + 1] - Rotations[index], Math.Tau);
                return (Interpolate(Positions[index], Positions[index + 1], fraction), Rotations[index] + delta * fraction);
            }
        }
    }
}
