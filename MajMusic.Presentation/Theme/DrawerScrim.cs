#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering;

namespace MajMusic.Presentation.Theme
{
    /// <summary>Paints the sheet's backdrop around the joined player's exposed face.</summary>
    public sealed class DrawerScrim : Control, ICustomHitTest
    {
        /// <summary>Identifies the sheet backdrop brush supplied by the Arc theme.</summary>
        public static readonly StyledProperty<IBrush?> BackgroundProperty = Border.BackgroundProperty.AddOwner<DrawerScrim>();

        private (Rect Viewport, Rect Player, double Radius)? _aperture;
        private StreamGeometry? _outline;

        static DrawerScrim()
        {
            AffectsRender<DrawerScrim>(BackgroundProperty);
        }

        /// <summary>Gets or sets the brush that dims the page behind the drawer.</summary>
        public IBrush? Background
        {
            get => GetValue(BackgroundProperty);
            set => SetValue(BackgroundProperty, value);
        }

        /// <summary>Updates the visible viewport and the rounded player aperture in local coordinates.</summary>
        /// <param name="viewport">The visible bounds of the moving drawer.</param>
        /// <param name="player">The area exposing the joined player.</param>
        /// <param name="radius">The radius of the player's top corners.</param>
        internal void SetAperture(Rect viewport, Rect player, double radius)
        {
            if (_aperture == (viewport, player, radius))
            {
                return;
            }
            _aperture = (viewport, player, radius);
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
        public bool HitTest(Point point) => Background is not null && new Rect(Bounds.Size).Contains(point)
            && (_outline?.FillContains(point) ?? true);

        internal static StreamGeometry MakeOutline(Rect viewport, Rect player, double radius)
        {
            // The bottom corners are outside the viewport, so only the upper corners trace the player.
            radius = Math.Min(radius, player.Width / 2);
            var corner = new Size(radius, radius);
            var outline = new StreamGeometry();
            using var path = outline.Open();
            path.BeginFigure(viewport.TopLeft, true);
            path.LineTo(viewport.TopRight);
            path.LineTo(viewport.BottomRight);
            path.LineTo(new Point(player.Right, viewport.Bottom));
            path.LineTo(new Point(player.Right, player.Top + radius));
            path.ArcTo(new Point(player.Right - radius, player.Top), corner, 0, false, SweepDirection.CounterClockwise);
            path.LineTo(new Point(player.Left + radius, player.Top));
            path.ArcTo(new Point(player.Left, player.Top + radius), corner, 0, false, SweepDirection.CounterClockwise);
            path.LineTo(new Point(player.Left, viewport.Bottom));
            path.LineTo(viewport.BottomLeft);
            path.EndFigure(true);
            return outline;
        }
    }
}
