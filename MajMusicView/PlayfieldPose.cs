#nullable enable

using static MajMusicView.PlayfieldCoordinates;

namespace MajMusicView
{
    /// <summary>Calculates the reference motion at any audio time, including after a seek.</summary>
    internal static class PlayfieldPose
    {
        internal const double MinimumRingDistance = 1.225;
        internal static readonly RingAppearance MajViewAppearance = new(.4, 53);
        internal static readonly RingAppearance PlayAppearance = new(.265, 58);
        internal const double TouchSpeedExponent = -.9549621752;
        internal const double TouchConfirmation = .05;
        private const double TouchApproachReach = .42;
        private const double TouchApproachBias = .85;
        private static readonly double TouchConvergenceFraction = (Math.Log(TouchApproachReach) + TouchApproachBias) / 4;

        // MajView's settings slider controls an exponential approach-speed curve.
        internal static double RingSpeed(double setting) => 107.25 / (71.4184491 * Math.Pow(setting + .9975, -.985558604));

        internal static double TouchLead(double speed) => 3.209385682 * Math.Pow(speed, TouchSpeedExponent);

        internal static double TouchConvergence(double speed) => TouchLead(speed) * TouchConvergenceFraction;

        internal static TouchNote Touch(double age, double speed)
        {
            var lead = TouchLead(speed);
            var elapsed = age / lead;
            return new TouchNote(.226 + Math.Clamp(TouchApproachReach - Math.Exp(elapsed * 4 - TouchApproachBias), 0, .4),
                Math.Clamp((1 + elapsed) * 5, 0, 1));
        }

        internal static double SlideBarOpacity(double age, double speed)
        {
            return Math.Clamp(1 + age * speed / 3, 0, 1);
        }

        internal static double StarHeadRotation(double elapsed, double pathDuration) =>
            pathDuration > 0 ? elapsed * Math.PI / pathDuration : 0;

        internal static double TapStarRotation(double elapsed) => -elapsed * (400 * Math.PI / 180);

        internal static double TouchHoldSweep(double progress)
        {
            // The reference cutoff advances uniformly through a radial mask with a smooth angular ramp.
            var cutoff = Math.Clamp(progress * .91 * 255 / 230, 0, 1);
            var lower = 0d;
            var upper = 1d;
            for (var i = 0; i < 12; i++)
            {
                var phase = (lower + upper) / 2;
                var alpha = phase * (.5 + phase * (1.5 - phase));
                if (alpha < cutoff)
                {
                    lower = phase;
                }
                else
                {
                    upper = phase;
                }
            }
            return Math.Tau * (lower + upper) / 2;
        }

        internal static double WaitingStarOpacity(double age, double wait)
        {
            return wait > 0 ? Math.Clamp(age / wait, .5, 1) : 1;
        }

        /// <summary>Describes how a ring note reaches full size at the inner ring.</summary>
        /// <param name="GrowthRate">Scale gained per unit of virtual approach distance.</param>
        /// <param name="HoldCapPixels">Protected HOLD cap height at 100 pixels per chart unit.</param>
        internal readonly record struct RingAppearance(double GrowthRate, double HoldCapPixels)
        {
            internal double Travel => JudgmentRadius - MinimumRingDistance + 1 / GrowthRate;

            internal RingNote Ring(double age, double speed)
            {
                var distance = JudgmentRadius + age * speed;
                return new RingNote(Math.Clamp(distance, MinimumRingDistance, JudgmentRadius), ScaleAt(distance));
            }

            internal HoldNote Hold(double age, double tailAge, double speed)
            {
                var headDistance = JudgmentRadius + age * speed;
                if (headDistance < MinimumRingDistance)
                {
                    // The sliced sprite grows at the inner ring before either end starts moving.
                    return new HoldNote(MinimumRingDistance, MinimumRingDistance, ScaleAt(headDistance), 1.42, false);
                }

                var tailDistance = JudgmentRadius + tailAge * speed;
                return new HoldNote(Math.Min(headDistance, JudgmentRadius), Math.Max(tailDistance, MinimumRingDistance),
                    1, 1.4, tailDistance >= MinimumRingDistance);
            }

            private double ScaleAt(double distance) => Math.Clamp(1 + (distance - MinimumRingDistance) * GrowthRate, 0, 1);
        }

        internal readonly record struct RingNote(double Distance, double Scale)
        {
            internal bool ShowsGuide => Scale > .3;
        }

        internal readonly record struct HoldNote(double Head, double Tail, double Scale, double CapSpan, bool ShowsTail)
        {
            internal double Width => 1.22 * Scale;
            internal double Length => Head - Tail + CapSpan * Scale;
            internal double Center => (Head + Tail) / 2;
            internal double TailMarker => Center + .6825 - Length / 2;
        }

        internal readonly record struct TouchNote(double Radius, double Opacity);
    }
}
