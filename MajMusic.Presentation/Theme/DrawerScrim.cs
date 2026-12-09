#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering;

namespace MajMusic.Presentation.Theme
{
    /// <summary>Dims the page around the exposed player while preserving its touch targets.</summary>
    public sealed class DrawerScrim : Control, ICustomHitTest
    {
        /// <summary>Identifies the sheet backdrop brush supplied by the Arc theme.</summary>
        public static readonly StyledProperty<IBrush?> BackgroundProperty = Border.BackgroundProperty.AddOwner<DrawerScrim>();
        /// <summary>Identifies the page color painted between separate detail and playback cards.</summary>
        public static readonly StyledProperty<IBrush?> GapBackgroundProperty =
            AvaloniaProperty.Register<DrawerScrim, IBrush?>(nameof(GapBackground));

        private (Rect Viewport, Rect Player, double Radius, double Gap)? _aperture;
        private StreamGeometry? _outline;

        /// <summary>Limits dismissal input independently of the painted page backdrop.</summary>
        internal Rect? DismissalBounds { get; set; }

        static DrawerScrim()
        {
            AffectsRender<DrawerScrim>(BackgroundProperty, GapBackgroundProperty);
        }

        /// <summary>Gets or sets the brush that dims the page behind the drawer.</summary>
        public IBrush? Background
        {
            get => GetValue(BackgroundProperty);
            set => SetValue(BackgroundProperty, value);
        }

        /// <summary>Gets or sets the page color beneath a detached drawer's lower gap.</summary>
        public IBrush? GapBackground
        {
            get => GetValue(GapBackgroundProperty);
            set => SetValue(GapBackgroundProperty, value);
        }

        /// <summary>Updates the page bounds and the rounded player aperture in local coordinates.</summary>
        /// <param name="viewport">The bounds of the scrim.</param>
        /// <param name="player">The bounds of the visible transport card.</param>
        /// <param name="radius">The corner radius of the transport card.</param>
        /// <param name="gap">The height to fill above a detached transport card.</param>
        internal void SetAperture(Rect viewport, Rect player, double radius, double gap = 0)
        {
            if (_aperture == (viewport, player, radius, gap))
            {
                return;
            }
            _aperture = (viewport, player, radius, gap);
            _outline = MakeOutline(viewport, player, radius);
            InvalidateVisual();
        }

        /// <summary>Returns the backdrop to its full rectangular coverage.</summary>
        internal void ClearAperture()
        {
            if (_outline is not null)
            {
                _aperture = null;
                _outline = null;
                InvalidateVisual();
            }
        }

        /// <inheritdoc />
        public override void Render(DrawingContext context)
        {
            if (_aperture is { Gap: > 0 } aperture)
            {
                var player = aperture.Player;
                context.DrawRectangle(GapBackground, null, new Rect(player.Left, player.Top - aperture.Gap, player.Width, aperture.Gap));
            }
            if (_outline is { } outline)
            {
                // Painting the shape directly avoids rasterizing a moving mask over a full rectangle.
                context.DrawGeometry(Background, null, outline);
            }
            else
            {
                context.DrawRectangle(Background, null, new Rect(Bounds.Size));
            }
        }

        /// <inheritdoc />
        public bool HitTest(Point point) => Background is not null && (DismissalBounds ?? new Rect(Bounds.Size)).Contains(point)
            && (_outline?.FillContains(point) ?? true);

        internal static StreamGeometry MakeOutline(Rect viewport, Rect player, double radius)
        {
            radius = Math.Min(radius, Math.Min(player.Width, player.Height) / 2);
            var corner = new Size(radius, radius);
            var outline = new StreamGeometry();
            using var path = outline.Open();
            path.SetFillRule(FillRule.EvenOdd);
            path.BeginFigure(viewport.TopLeft, true);
            path.LineTo(viewport.TopRight);
            path.LineTo(viewport.BottomRight);
            path.LineTo(viewport.BottomLeft);
            path.EndFigure(true);
            path.BeginFigure(new Point(player.Left + radius, player.Top), true);
            path.LineTo(new Point(player.Right - radius, player.Top));
            path.ArcTo(new Point(player.Right, player.Top + radius), corner, 0, false, SweepDirection.Clockwise);
            path.LineTo(new Point(player.Right, player.Bottom - radius));
            path.ArcTo(new Point(player.Right - radius, player.Bottom), corner, 0, false, SweepDirection.Clockwise);
            path.LineTo(new Point(player.Left + radius, player.Bottom));
            path.ArcTo(new Point(player.Left, player.Bottom - radius), corner, 0, false, SweepDirection.Clockwise);
            path.LineTo(new Point(player.Left, player.Top + radius));
            path.ArcTo(new Point(player.Left + radius, player.Top), corner, 0, false, SweepDirection.Clockwise);
            path.EndFigure(true);
            return outline;
        }
    }
}
