#nullable enable

using Avalonia.Animation.Easings;

namespace MajMusic.Presentation.Theme
{
    /// <summary>Slides and dissolves the content of a song-details region within its existing bounds.</summary>
    public sealed class DetailPaneTransition : FixedTransitionHost
    {
        private int _direction = 1;

        /// <inheritdoc />
        protected override double TextTravel => _direction * Math.Min(24, Bounds.Width * .12);

        /// <inheritdoc />
        protected override TimeSpan FullDuration => TimeSpan.FromMilliseconds(230);

        /// <inheritdoc />
        protected override Easing FullEasing => MusicMotion.InOut;

        /// <summary>Captures the displayed composite before selection changes the live controls.</summary>
        /// <param name="forward">True for entry or a later tab, false for return or an earlier tab.</param>
        internal void Start(bool forward)
        {
            _direction = forward ? 1 : -1;
            BeginTransition();
        }

        /// <summary>Releases the outgoing frame when the details view closes or changes presentation.</summary>
        internal void Settle() => FinishTransition();
    }
}
