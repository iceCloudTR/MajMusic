#nullable enable

using Avalonia.Animation.Easings;
using Avalonia.Controls;
using TKCode.Arc.Motion;

namespace MajMusic.Presentation.Theme
{
    /// <summary>Defines the shared surface timing and easing used by music navigation and search.</summary>
    public static class MusicMotion
    {
        /// <summary>Defines one complete outgoing and incoming surface transition.</summary>
        public static readonly TimeSpan SurfaceDuration = TimeSpan.FromMilliseconds(360);
        /// <summary>Uses an explicit symmetric slow, fast, slow curve rather than Arc's default ease-out.</summary>
        public static readonly Easing InOut = new SplineEasing(0.42, 0, 0.58, 1);

        /// <summary>Ends navigation travel when a window or theme reduces motion during the gesture.</summary>
        internal static void SettleTravelWhenReduced(Control owner, Action settle)
        {
            ArcMotion.SetTracks(owner, true);
            var previous = ArcMotion.GetEffectiveLevel(owner);
            owner.Classes.CollectionChanged += (_, _) =>
            {
                var level = ArcMotion.GetEffectiveLevel(owner);
                var stopTravel = previous == ArcMotionLevel.Full && level != ArcMotionLevel.Full;
                previous = level;
                if (stopTravel)
                {
                    settle();
                }
            };
        }
    }
}
