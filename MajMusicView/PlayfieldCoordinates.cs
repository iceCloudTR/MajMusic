#nullable enable

using Avalonia;
using Avalonia.Media;

namespace MajMusicView
{
    /// <summary>Maps the eight ring lanes and the five touch areas to the chart plane.</summary>
    internal static class PlayfieldCoordinates
    {
        internal const double JudgmentRadius = 4.8;
        internal const double DiscRadius = 5.4;
        internal const double LaneAngle = Math.PI / 4;
        internal const double FirstLaneAngle = -3 * Math.PI / 8;
        private static readonly Point[] Ring = Enumerable.Range(1, 8).Select(lane => Polar(Angle(lane), JudgmentRadius)).ToArray();
        private static readonly Point[] Inner = Enumerable.Range(1, 8).Select(lane => Polar(Angle(lane), 1)).ToArray();
        private static readonly Point[][] TouchSensors =
        [
            TouchRing(4.1, 0), TouchRing(2.3, 0), new Point[8],
            TouchRing(4.1, -LaneAngle / 2), TouchRing(3, -LaneAngle / 2)
        ];

        internal static double Angle(int lane) => FirstLaneAngle + (lane - 1) * LaneAngle;


        internal static Point AtRing(int lane) => Ring[(lane - 1) & 7];

        internal static Point AtLane(int lane, double radius)
        {
            var point = Inner[(lane - 1) & 7];
            return new Point(point.X * radius, point.Y * radius);
        }

        internal static Point AtTouch(char area, int lane) => area is >= 'A' and <= 'E' ? TouchSensors[area - 'A'][(lane - 1) & 7] : default;

        private static Point[] TouchRing(double radius, double offset) =>
            Enumerable.Range(1, 8).Select(lane => Polar(Angle(lane) + offset, radius)).ToArray();

        internal static Point Polar(double angle, double radius) => new(Math.Cos(angle) * radius, Math.Sin(angle) * radius);

        internal static Point Rotate(Point point, double radians)
        {
            var (sin, cos) = Math.SinCos(radians);
            return new Point(point.X * cos - point.Y * sin, point.X * sin + point.Y * cos);
        }

        internal static Point Interpolate(Point start, Point end, double amount) =>
            new(start.X + (end.X - start.X) * amount, start.Y + (end.Y - start.Y) * amount);

        internal static StreamGeometry? Connection(int firstLane, int secondLane) =>
            ChordGuides.Paths[(firstLane - 1) & 7, (secondLane - 1) & 7];

        // Numeric coordinate helpers also run during background preparation.
        private static class ChordGuides
        {
            internal static readonly StreamGeometry?[,] Paths = CreateChordArcs();
        }

        private static StreamGeometry?[,] CreateChordArcs()
        {
            var arcs = new StreamGeometry?[8, 8];
            for (var first = 0; first < 8; first++)
            {
                for (var second = first + 1; second < 8; second++)
                {
                    var path = new StreamGeometry();
                    using (var builder = path.Open())
                    {
                        builder.BeginFigure(Ring[first], false);
                        builder.ArcTo(Ring[second], new Size(JudgmentRadius, JudgmentRadius), 0, false,
                            second - first <= 4 ? SweepDirection.Clockwise : SweepDirection.CounterClockwise);
                        builder.EndFigure(false);
                    }
                    arcs[first, second] = arcs[second, first] = path;
                }
            }
            return arcs;
        }
    }
}
