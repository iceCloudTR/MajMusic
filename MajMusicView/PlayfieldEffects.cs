#nullable enable

using MajMusic.Core.Models;

namespace MajMusicView
{
    /// <summary>Defines the visible tails of the preview's independently timed effects.</summary>
    internal static class PlayfieldEffects
    {
        internal const double RingImpactSpeed = 1.3;
        internal const double RingImpactDuration = 25d / 60 / RingImpactSpeed;
        internal const double TouchDuration = .25;
        internal const double SlideDuration = 23d / 60;
        internal const double FireworkDuration = 4d / 3;

        internal static double TouchHitTime(MajMusicNote note) =>
            note.EndTime + (note.Kind == MajMusicNoteKind.Touch ? PlayfieldPose.TouchConfirmation : 0);

        internal static double TouchImpactDuration(MajMusicNote note) =>
            note.Kind == MajMusicNoteKind.TouchHold ? RingImpactDuration : TouchDuration;

    }
}
