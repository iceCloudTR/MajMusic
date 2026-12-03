#nullable enable

using Avalonia;
using Avalonia.Controls;

namespace MajMusic.Presentation.Views
{
    /// <summary>Applies the practice transition to the chart drawn inside the practice stage.</summary>
    public interface IPracticeDisc
    {
        /// <summary>Shows the centered fraction of the live chart without resizing its rendering buffer.</summary>
        /// <param name="fraction">Zero closes the disc and one reveals its full diameter.</param>
        void SetAperture(double fraction);
    }

    /// <summary>Identifies the playfield or one of the overlay groups around it.</summary>
    public enum PracticeSlot
    {
        /// <summary>The square hosting the circular chart.</summary>
        Disc,
        /// <summary>The back, lock and speed actions.</summary>
        Navigation,
        /// <summary>The fullscreen and settings actions.</summary>
        Options,
        /// <summary>The first inline group or all six fullscreen counts.</summary>
        NotesLeft,
        /// <summary>The second group of counts in the inline preview.</summary>
        NotesRight,
        /// <summary>The fullscreen speed presets shown above the chart.</summary>
        Speed,
        /// <summary>The seekable waveform and density lanes.</summary>
        Timeline,
        /// <summary>The elapsed track time.</summary>
        CurrentTime,
        /// <summary>The total track duration.</summary>
        Duration,
        /// <summary>The playback toggle.</summary>
        Play
    }

    /// <summary>Places the playfield and its controls in the inline, portrait or landscape practice view.</summary>
    internal enum PracticeLayout { Inline, Portrait, Landscape }

    /// <summary>Fits the disc against the timeline while anchoring the practice controls independently.</summary>
    public sealed class PracticeStage : Panel
    {
        /// <summary>Associates a child with its place around the disc.</summary>
        public static readonly AttachedProperty<PracticeSlot> SlotProperty =
            AvaloniaProperty.RegisterAttached<PracticeStage, Control, PracticeSlot>("Slot");

        private const double Gap = 4;
        private const double EdgeInset = 6;
        private const double TimelineThickness = 68;
        private PracticeLayout _layout;

        /// <summary>Gets the child's place in the practice stage.</summary>
        /// <param name="child">The stage element to locate.</param>
        /// <returns>The element's assigned slot.</returns>
        public static PracticeSlot GetSlot(Control child) => child.GetValue(SlotProperty);

        /// <summary>Assigns a child to its place around the disc.</summary>
        /// <param name="child">The element to position.</param>
        /// <param name="value">The requested place around the playfield.</param>
        public static void SetSlot(Control child, PracticeSlot value) => child.SetValue(SlotProperty, value);

        /// <summary>Changes the stage arrangement without reparenting the native renderer.</summary>
        /// <param name="layout">The responsive practice arrangement.</param>
        internal void SetLayout(PracticeLayout layout)
        {
            if (_layout != layout)
            {
                _layout = layout;
                InvalidateMeasure();
            }
        }

        /// <inheritdoc />
        protected override Size MeasureOverride(Size availableSize)
        {
            foreach (var child in Children)
            {
                child.Measure(availableSize);
            }

            // The parent supplies the viewport. Neither the renderer nor any overlay should enlarge it.
            return default;
        }

        /// <inheritdoc />
        protected override Size ArrangeOverride(Size finalSize)
        {
            var viewport = new Rect(finalSize);
            var landscape = _layout == PracticeLayout.Landscape;
            var portrait = _layout == PracticeLayout.Portrait;
            var free = new Size(landscape ? Math.Max(0, viewport.Width - TimelineThickness) : viewport.Width,
                portrait ? Math.Max(0, viewport.Height - TimelineThickness) : viewport.Height);
            var disc = FitDisc(viewport, free);
            var inset = _layout == PracticeLayout.Inline ? 0 : Math.Min(EdgeInset, Math.Min(free.Width, free.Height) / 2);
            var corners = new Rect(free).Deflate(inset);
            var rail = landscape ? new Rect(free.Width, 0, viewport.Width - free.Width, viewport.Height)
                : new Rect(0, free.Height, viewport.Width, viewport.Height - free.Height);

            // Landscape captions bookend the rail. Portrait captions are the bottom row of the two corner stacks.
            var current = PlaceCaption(DesiredSizeOf(PracticeSlot.CurrentTime), true, landscape, corners, rail);
            var duration = PlaceCaption(DesiredSizeOf(PracticeSlot.Duration), false, landscape, corners, rail);
            var timeline = landscape ? new Rect(rail.X, current.Bottom + Gap, rail.Width,
                Math.Max(0, duration.Y - current.Bottom - 2 * Gap)) : rail;
            var navigationHeight = DesiredSizeOf(PracticeSlot.Navigation).Height;
            var notesBottom = portrait ? current.Y - Gap : corners.Bottom;
            var playBottom = portrait ? duration.Y - Gap : corners.Bottom;
            foreach (var child in Children)
            {
                if (!child.IsVisible)
                {
                    continue;
                }
                var slot = GetSlot(child);
                var size = child.DesiredSize.Constrain(corners.Size);
                var right = corners.Right - size.Width;
                var bounds = slot switch
                {
                    PracticeSlot.Disc => disc,
                    PracticeSlot.Timeline => timeline,
                    PracticeSlot.CurrentTime => current,
                    PracticeSlot.Duration => duration,
                    PracticeSlot.Navigation => new Rect(corners.TopLeft, size),
                    PracticeSlot.Options when _layout != PracticeLayout.Inline =>
                        new Rect(corners.X, corners.Y + navigationHeight + Gap, size.Width, size.Height),
                    PracticeSlot.Options or PracticeSlot.Speed => new Rect(right, corners.Y, size.Width, size.Height),
                    PracticeSlot.NotesLeft => new Rect(corners.X, Math.Max(corners.Y, notesBottom - size.Height), size.Width, size.Height),
                    PracticeSlot.NotesRight => new Rect(right, corners.Bottom - size.Height, size.Width, size.Height),
                    PracticeSlot.Play => new Rect(right, Math.Max(corners.Y, playBottom - size.Height), size.Width, size.Height),
                    _ => throw new ArgumentOutOfRangeException(nameof(slot))
                };
                child.Arrange(bounds);
            }
            return finalSize;
        }

        /// <summary>Centers on the full viewport, shifting only as far as necessary to clear the timeline.</summary>
        private static Rect FitDisc(Rect viewport, Size free)
        {
            var diameter = Math.Min(free.Width, free.Height);
            var left = Math.Min((viewport.Width - diameter) / 2, free.Width - diameter);
            var top = Math.Min((viewport.Height - diameter) / 2, free.Height - diameter);
            return new Rect(left, top, diameter, diameter);
        }

        private Size DesiredSizeOf(PracticeSlot slot)
        {
            foreach (var child in Children)
            {
                if (child.IsVisible && GetSlot(child) == slot)
                {
                    return child.DesiredSize;
                }
            }
            return default;
        }

        private static Rect PlaceCaption(Size desired, bool elapsed, bool landscape, Rect corners, Rect rail)
        {
            if (landscape)
            {
                var size = desired.Constrain(new Size(rail.Width, Math.Max(0, rail.Height / 2 - 2 * Gap)));
                var x = rail.Center.X - size.Width / 2;
                var y = elapsed ? rail.Y + Gap : rail.Bottom - Gap - size.Height;
                return new Rect(x, y, size.Width, size.Height);
            }
            var caption = desired.Constrain(corners.Size);
            return new Rect(elapsed ? corners.X : corners.Right - caption.Width, corners.Bottom - caption.Height,
                caption.Width, caption.Height);
        }
    }
}
