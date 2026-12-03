#nullable enable

using Avalonia;
using MajMusic.Core.Models;
using static MajMusicView.PlayfieldCoordinates;

namespace MajMusicView
{
    /// <summary>Resolves the authored anchor and facing of the completion sprite for an ordinary slide.</summary>
    internal static class SlideResultPoses
    {
        private const double Radians = Math.PI / 180;
        private const double StraightTurnOffset = .27;
        internal const int WifiTemplate = 36;
        private static readonly LocalPose[] Poses =
        [
            new(3.45, -0.2, 67.353114), // Star_Line_3
            new(1.7, 2.43, 89.999935), // Star_Line_4
            new(-1.08, 2.3, 112.795466), // Star_Line_5
            new(-3.12, 0.32, 134.999815), // Star_Line_6
            new(-2.398, -2.752, 157.058788), // Star_Line_7
            new(0.03766048, -4.6582947, 0), // Star_Circle_1
            new(3.26, -3.26, 44.999908), // Star_Circle_2
            new(4.64, 0.01, 89.999998), // Star_Circle_3
            new(3.25, 3.3, 134.999815), // Star_Circle_4
            new(-0.04, 4.65, 179.999841), // Star_Circle_5
            new(-3.31, 3.24, -135.000364), // Star_Circle_6
            new(-4.62, -0.07, -89.999874), // Star_Circle_7
            new(-3.24, -3.29, -45.000267), // Star_Circle_8
            new(2.37, -0.85, -23.028757), // Star_V_2
            new(2.31, 1.15, 21.368196), // Star_V_3
            new(0.92, 2.45, 67.283594), // Star_V_4
            new(-2.44, 0.92, 155.86588), // Star_V_6
            new(-2.3, -1.11, -158.528193), // Star_V_7
            new(-0.84, -2.35, -113.213124), // Star_V_8
            new(3.19, -2.62, -123.461317), // Star_ppqq_1
            new(4.58, 0.36, -89.999905), // Star_ppqq_2
            new(2.59, 2.31, -10.680415), // Star_ppqq_3
            new(0.79, 2.47, 66.121352), // Star_ppqq_4
            new(-1.21, 2.36, 110.108572), // Star_ppqq_5
            new(-2.66, 0.52, 146.924264), // Star_ppqq_6
            new(-2.49, -2.09, 177.354181), // Star_ppqq_7
            new(0.222, -3.547, -154.018168), // Star_ppqq_8
            new(2.02, -2.26, -89.999817), // Star_pq_1
            new(3.06, -0.24, -44.999916), // Star_pq_2
            new(2.37, 1.96, 0), // Star_pq_3
            new(0.31, 3.07, 44.999908), // Star_pq_4
            new(-1.94, 2.41, 89.999935), // Star_pq_5
            new(-2.88, 0.18, 134.99975), // Star_pq_6
            new(-2.32, -1.93, 179.999807), // Star_pq_7
            new(-0.22, -3, -135.341247), // Star_pq_8
            new(-0.61, 3.03, 134.38761), // Star_S
            new(-1.61, 3.87, -157.429571), // Slide_Wifi
            new(2.437452, -1.72, 0), // Star_L_2
            new(2.28, 1.09, 22.712596), // Star_L_3
            new(0.36, 3.1, 45.244846), // Star_L_4
            new(-2.73, 2.38, 68.287663), // Star_L_5
        ];

        // These numerical transforms follow the same reference prefab order as SlideRouteCoordinates.
        internal static SlideResultPose Create(int template, int start, int end)
        {
            var mirrored = template < 0;
            var index = Math.Abs(template);
            var local = Poses[index];
            var rotation = (start - (mirrored ? 0 : 1)) * LaneAngle;
            var localAngle = local.Degrees * Radians;
            var kind = index == WifiTemplate ? SlideResultKind.Wifi
                : index is >= 5 and <= 12 ? SlideResultKind.Arc : SlideResultKind.Straight;
            var right = kind switch
            {
                SlideResultKind.Wifi => end is 1 or 2 or 7 or 8,
                SlideResultKind.Arc => !mirrored,
                _ => end is >= 1 and <= 4
            };
            var center = Rotate(new Point(mirrored ? -local.X : local.X, local.Y), rotation);
            var angle = rotation + (mirrored ? -localAngle : localAngle);
            if (kind == SlideResultKind.Wifi && !right)
            {
                angle += Math.PI;
            }
            else if (kind == SlideResultKind.Straight && right == mirrored)
            {
                angle += Math.PI;
                // Shift along the final facing normal, including the reflected local angle.
                center += new Vector(-Math.Sin(angle), Math.Cos(angle)) * StraightTurnOffset;
            }
            return new SlideResultPose(center, angle, kind, right);
        }

        // Custom paths use the terminal pose from MajdataPlay's procedural slide geometry.
        internal static SlideResultPose CreateCustom(MajMusicSlidePath path, MajMusicSlidePose end)
        {
            const double arcLabelRadius = 4.62;
            const double straightLabelInset = 2.05;
            var endAngle = Math.Atan2(-end.Y, end.X);
            var endLane = ((int)Math.Round((endAngle - FirstLaneAngle) / LaneAngle) & 7) + 1;
            if (path.TerminalSweep != 0)
            {
                var rightArc = path.TerminalSweep < 0;
                var center = Polar((endLane - (rightArc ? 3 : 2)) * LaneAngle, arcLabelRadius);
                var rotation = (endLane - (rightArc ? 1 : 0)) * LaneAngle;
                return new SlideResultPose(center, rotation, SlideResultKind.Arc, rightArc);
            }

            var right = endLane <= 4;
            var tangent = -end.Direction;
            var anchor = new Point(end.X, -end.Y) - new Vector(Math.Cos(tangent), Math.Sin(tangent)) * straightLabelInset;
            return new SlideResultPose(anchor, tangent + (right ? 0 : Math.PI), SlideResultKind.Straight, right);
        }

        private readonly record struct LocalPose(double X, double Y, double Degrees);
    }

    internal enum SlideResultKind
    {
        Arc,
        Straight,
        Wifi
    }

    internal readonly record struct SlideResultPose(Point Center, double Rotation, SlideResultKind Kind, bool Right);
}
