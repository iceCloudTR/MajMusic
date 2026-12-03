#nullable enable

namespace MajMusicView
{
    /// <summary>Evaluates the original note material brightness curves in elapsed animation time.</summary>
    internal static class PlayfieldShine
    {
        private const double PeakTime = 8d / 60;
        internal const double BreakPeriod = 4 * PeakTime;

        internal static double Break(double elapsed, double initialPhase) =>
            elapsed < 0 ? 1 : Pulse((elapsed + initialPhase * BreakPeriod) % BreakPeriod);

        internal static double Hold(double elapsed) => elapsed < 0 ? 1 : Pulse(elapsed % (2 * PeakTime));

        private static double Pulse(double phase)
        {
            var normalized = Math.Clamp(1 - Math.Abs(phase / PeakTime - 1), 0, 1);
            return 1 + .3 * normalized * normalized * (3 - 2 * normalized);
        }
    }
}
