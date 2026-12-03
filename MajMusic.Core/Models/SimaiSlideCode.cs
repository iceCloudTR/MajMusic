#nullable enable

using System.Numerics;

namespace MajMusic.Core.Models
{
    /// <summary>A position and forward tangent in the chart plane, with Y pointing up.</summary>
    public readonly record struct MajMusicSlidePose(double X, double Y, double Direction);

    /// <summary>A route compiled from a custom Simai Slide Code segment.</summary>
    public sealed class MajMusicSlidePath
    {
        private readonly SlidePathLeg[] _legs;
        private readonly double[] _ends;

        internal MajMusicSlidePath(List<SlidePathLeg> legs)
        {
            _legs = legs.ToArray();
            _ends = new double[_legs.Length];
            var length = 0d;
            for (var index = 0; index < _legs.Length; index++)
            {
                length += _legs[index].Length;
                _ends[index] = length;
            }
        }

        /// <summary>The distance traversed by the moving star.</summary>
        public double Length => _ends[^1];

        /// <summary>The signed sweep of the final leg, or zero when the slide ends on a straight leg.</summary>
        public double TerminalSweep => _legs[^1].Sweep;

        /// <summary>Returns the star pose at a fraction of the travelled distance.</summary>
        public MajMusicSlidePose Pose(double progress)
        {
            var distance = Math.Clamp(progress, 0, 1) * Length;
            var index = Array.BinarySearch(_ends, distance);
            if (index < 0)
            {
                index = ~index;
            }
            return PoseAt(index, distance);
        }

        /// <summary>Slices the route into evenly spaced arrows, aligning junctions where required.</summary>
        /// <param name="includeEndArrow">Whether this segment continues into another one.</param>
        public IEnumerable<(MajMusicSlidePose Pose, double Progress)> ArrowPoses(bool includeEndArrow)
        {
            var spacing = SimaiSlideCode.ArrowSpacing;
            var distance = 0d;
            var index = 0;
            var spacingIndex = 0;
            var end = includeEndArrow ? Length : Length - spacing * .5;
            var last = PoseAt(0, 0);
            while (distance < end)
            {
                var next = distance + spacing;
                if (spacingIndex < _legs.Length - 1 && next >= _ends[spacingIndex])
                {
                    var nextLeg = _legs[spacingIndex + 1];
                    var followingSpacing = SimaiSlideCode.ArrowSpacing;
                    if (nextLeg.Alignment == SlidePathAlignment.Smooth)
                    {
                        var remaining = _ends[spacingIndex + 1] - distance;
                        followingSpacing = remaining / Math.Max(1, Math.Round(remaining / followingSpacing));
                        next = distance + followingSpacing;
                    }
                    if (_legs[spacingIndex].Alignment == SlidePathAlignment.Junction)
                    {
                        next = _ends[spacingIndex] + followingSpacing;
                    }
                    spacingIndex++;
                    spacing = followingSpacing;
                }

                distance = next;
                if (distance >= end)
                {
                    break;
                }
                while (index < _legs.Length - 1 && distance > _ends[index])
                {
                    index++;
                }
                var pose = PoseAt(index, distance);
                if (_legs[index].IsArc)
                {
                    pose = pose with { Direction = Math.Atan2(pose.Y - last.Y, pose.X - last.X) };
                }
                yield return (pose, distance / Length);
                last = pose;
            }
        }

        private MajMusicSlidePose PoseAt(int index, double distance)
        {
            var leg = _legs[index];
            var start = index == 0 ? 0 : _ends[index - 1];
            return leg.At((distance - start) / leg.Length);
        }
    }

    /// <summary>Defines the spacing adjustment at a transition between custom route legs.</summary>
    internal enum SlidePathAlignment
    {
        Normal,
        Junction,
        Smooth
    }

    /// <summary>Represents one straight or curved portion of a compiled route.</summary>
    internal readonly record struct SlidePathLeg(Complex Origin, Complex Offset, double Sweep, SlidePathAlignment Alignment = SlidePathAlignment.Normal)
    {
        internal bool IsArc => Sweep != 0;

        internal double Length => Offset.Magnitude * (IsArc ? Math.Abs(Sweep) : 1);

        internal MajMusicSlidePose At(double progress)
        {
            var radial = IsArc ? Offset * Complex.FromPolarCoordinates(1, Sweep * progress) : Offset;
            var point = Origin + (IsArc ? radial : Offset * progress);
            var direction = IsArc ? radial.Phase + Math.CopySign(Math.PI / 2, Sweep) : radial.Phase;
            return new MajMusicSlidePose(point.Real, point.Imaginary, direction);
        }
    }

    /// <summary>Compiles the nodes, lines and orbital transitions of Simai Slide Code.</summary>
    internal static class SimaiSlideCode
    {
        private const double MainRadius = 4.8;
        internal const double ArrowSpacing = MainRadius * Math.PI / 32;
        private const double OnCircleTolerance = .1;
        private const double SamePointTolerance = 1e-6;
        private const double SameAngleTolerance = .002;
        private static readonly double CenterRadius = MainRadius * Math.Cos(Math.PI * 3 / 8);
        private static readonly double NodeBRadius = CenterRadius / Math.Cos(Math.PI / 8);
        private static readonly double SideFraction = Math.Cos(Math.PI / 8) / 2;
        private static readonly double SideRadius = MainRadius * SideFraction;
        private static readonly double TransferRadius;
        private static readonly double TransferAngle;

        static SimaiSlideCode()
        {
            // The transfer circle is tangent internally to the ring and externally to the side orbit.
            var inset = 1 - SideFraction;
            var adjacent = SideFraction * Math.Cos(Math.PI / 4);
            var delta = (inset * inset + SideFraction * SideFraction - 2 * inset * adjacent) / (2 * (inset - adjacent));
            TransferRadius = MainRadius * (SideFraction + delta);
            TransferAngle = Math.Acos((delta * delta + SideFraction * SideFraction - (inset - delta) * (inset - delta))
                / (2 * SideFraction * delta));
        }

        internal static bool IsCommand(char character) => character is 'A' or 'B' or 'C' or 'P' or 'Q' or 'K';

        internal static double? StandardLength(string shape, int start, int pivot, int end)
        {
            var relative = (end - start) & 7;
            var upper = start is 1 or 2 or 7 or 8;
            var body = shape switch
            {
                "-" => $"K{end}",
                "V" => $"A{pivot}K{end}",
                "v" => $"CK{end}",
                ">" => $"{(upper ? 'Q' : 'P')}9K{end}",
                "<" => $"{(upper ? 'P' : 'Q')}9K{end}",
                "^" => $"{(relative < 4 ? 'Q' : 'P')}9K{end}",
                "p" => $"P0K{end}",
                "q" => $"Q0K{end}",
                "pp" => SideLoop(start, end, true),
                "qq" => SideLoop(start, end, false),
                "s" => $"B{Wrap(start - 2)}{Wrap(start + 2)}K{end}",
                "z" => $"B{Wrap(start + 2)}{Wrap(start - 2)}K{end}",
                _ => null
            };
            return body is null ? null : Compile(start, body)?.Length;
        }

        private static string SideLoop(int start, int end, bool counterClockwise)
        {
            var command = counterClockwise ? 'P' : 'Q';
            var circle = Wrap(start + (counterClockwise ? 2 : -1));
            var relative = (counterClockwise ? end - start : start - end) & 7;
            return relative is 3 or 4 ? $"{command}{circle}{circle}K{end}" : $"{command}{circle}K{end}";
        }

        private static int Wrap(int key) => ((key - 1) & 7) + 1;

        internal static MajMusicSlidePath? Compile(int start, ReadOnlySpan<char> code)
        {
            var builder = new PathBuilder(start);
            var mode = '\0';
            var hasArgument = false;
            for (var index = 0; index < code.Length; index++)
            {
                var value = code[index];
                if (IsCommand(value))
                {
                    if (mode != '\0' && !hasArgument)
                    {
                        return null;
                    }
                    mode = value;
                    hasArgument = value == 'C';
                    if (hasArgument && !builder.Move(new Command('C', 0)))
                    {
                        return null;
                    }
                    continue;
                }
                var digit = value - '0';
                var valid = mode switch
                {
                    'P' or 'Q' => digit is >= 0 and <= 9,
                    'A' or 'B' => digit is >= 1 and <= 8,
                    'K' => index == code.Length - 1 && digit is >= 1 and <= 8,
                    _ => false
                };
                if (!valid || !builder.Move(new Command(mode, digit)))
                {
                    return null;
                }
                hasArgument = true;
            }
            return mode == 'K' && hasArgument && builder.Legs.Count > 0 ? new MajMusicSlidePath(builder.Legs) : null;
        }

        private readonly record struct Command(char Symbol, int Index)
        {
            internal bool IsOrbit => Symbol is 'P' or 'Q';

            internal int Direction => Symbol == 'P' ? 1 : -1;

            internal Complex Node => Complex.FromPolarCoordinates(Symbol == 'C' ? 0 : Symbol == 'B' ? NodeBRadius : MainRadius,
                Math.PI * (5d / 8 - Index / 4d));
        }

        private readonly record struct Orbit(Complex Center, double Radius)
        {
            internal static Orbit At(int index) => index switch
            {
                0 => new(Complex.Zero, CenterRadius),
                9 => new(Complex.Zero, MainRadius),
                _ => new(Complex.FromPolarCoordinates(SideRadius, SideAngle(index)), SideRadius)
            };

            internal double TangentFrom(Complex point, int direction)
            {
                var delta = point - Center;
                return Math.IEEERemainder(delta.Phase + direction * Math.Acos(Math.Clamp(Radius / delta.Magnitude, -1, 1)), Math.Tau);
            }

            internal Complex PointAt(double angle) => Center + Complex.FromPolarCoordinates(Radius, angle);

            internal static double SideAngle(int index) => Math.PI * (3d / 4 - index / 4d);
        }

        private sealed class PathBuilder(int start)
        {
            private Command _last = new('A', start);
            private Complex _position = new Command('A', start).Node;

            internal List<SlidePathLeg> Legs { get; } = [];

            internal bool Move(Command next)
            {
                var success = (_last.IsOrbit, next.IsOrbit) switch
                {
                    (false, false) => MoveToNode(next.Node),
                    (false, true) => Enter(next),
                    (true, false) => Exit(next.Node),
                    _ => Transfer(next)
                };
                _last = next;
                return success;
            }

            private bool MoveToNode(Complex target)
            {
                var offset = target - _position;
                if (offset.Magnitude > SamePointTolerance)
                {
                    Legs.Add(new SlidePathLeg(_position, offset, 0));
                    _position = target;
                }
                return true;
            }

            private bool Enter(Command orbit)
            {
                var circle = Orbit.At(orbit.Index);
                var distance = (_position - circle.Center).Magnitude;
                if (Math.Abs(distance - circle.Radius) < OnCircleTolerance)
                {
                    if (_last.Symbol == 'A' && orbit.Index == 9 && Legs.Count > 0)
                    {
                        Legs[^1] = Legs[^1] with { Alignment = SlidePathAlignment.Junction };
                    }
                    return true;
                }
                return distance > circle.Radius && MoveToNode(circle.PointAt(circle.TangentFrom(_position, orbit.Direction)));
            }

            private bool Exit(Complex target)
            {
                var circle = Orbit.At(_last.Index);
                var delta = target - circle.Center;
                if (Math.Abs(delta.Magnitude - circle.Radius) < OnCircleTolerance)
                {
                    ArcTo(circle.Center, delta.Phase, _last.Direction);
                    return true;
                }
                if (delta.Magnitude < circle.Radius)
                {
                    return false;
                }

                var actualCircle = new Orbit(circle.Center, (_position - circle.Center).Magnitude);
                ArcTo(circle.Center, actualCircle.TangentFrom(target, -_last.Direction), _last.Direction);
                return MoveToNode(target);
            }

            private bool Transfer(Command next)
            {
                if (_last.Direction != next.Direction || (_last.Index, next.Index) is (0, 9) or (9, 0))
                {
                    return false;
                }
                var circle = Orbit.At(_last.Index);
                var direction = _last.Direction;
                if (_last.Index == next.Index)
                {
                    ArcTo(circle.Center, (_position - circle.Center).Phase, direction);
                }
                else if (next.Index == 9)
                {
                    var (center, inner, outer) = TransferAt(_last.Index, direction);
                    ArcTo(circle.Center, inner, direction);
                    ArcTo(center, outer, direction, alignment: SlidePathAlignment.Smooth);
                }
                else if (_last.Index == 9)
                {
                    var (center, inner, outer) = TransferAt(next.Index, -direction);
                    ArcTo(circle.Center, outer, direction, skipFullTurn: true);
                    ArcTo(center, inner, direction);
                }
                else
                {
                    var target = Orbit.At(next.Index);
                    var difference = target.Radius - (_position - circle.Center).Magnitude;
                    var angle = Math.Abs(difference) < .0001
                        ? ((target.Center - circle.Center) * (-direction * Complex.ImaginaryOne)).Phase
                        : difference > 0
                            ? new Orbit(target.Center, difference).TangentFrom(circle.Center, direction)
                            : new Orbit(circle.Center, -difference).TangentFrom(target.Center, -direction);
                    ArcTo(circle.Center, angle, direction);
                    MoveToNode(target.PointAt(angle));
                }
                return true;
            }

            private static (Complex Center, double Inner, double Outer) TransferAt(int side, int direction)
            {
                var angle = Orbit.SideAngle(side);
                var outer = angle + direction * Math.PI / 4;
                return (Complex.FromPolarCoordinates(MainRadius - TransferRadius, outer),
                    Math.IEEERemainder(angle - direction * TransferAngle, Math.Tau), Math.IEEERemainder(outer, Math.Tau));
            }

            private void ArcTo(Complex center, double angle, int direction, bool skipFullTurn = false,
                SlidePathAlignment alignment = SlidePathAlignment.Normal)
            {
                var radius = _position - center;
                var start = radius.Phase;
                if (Math.Abs(Math.IEEERemainder(angle - start, Math.Tau)) < SameAngleTolerance)
                {
                    if (skipFullTurn)
                    {
                        return;
                    }
                    angle = start + direction * Math.Tau;
                }
                else if ((angle - start) * direction < 0)
                {
                    start -= direction * Math.Tau;
                }
                var sweep = angle - start;
                Legs.Add(new SlidePathLeg(center, radius, sweep, alignment));
                _position = center + Complex.FromPolarCoordinates(radius.Magnitude, start + sweep);
            }
        }
    }
}

