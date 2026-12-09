#nullable enable

using Avalonia;
using Avalonia.Controls;

namespace MajMusic.Presentation.Theme
{
    /// <summary>Reserves the compact transport height while the revealed rows and glass extend above it.</summary>
    public sealed class DrawerPlayerSlot : Panel
    {
        private double _extension;

        /// <summary>Reads the measured height added by the two drawer footer rows.</summary>
        internal Func<double>? ReadRevealedHeight { get; set; }

        /// <summary>Gets the revealed height drawn above the page's reserved footer.</summary>
        internal double UnreservedReveal { get; private set; }

        /// <summary>Gets the extended card bounds in the resting slot's own coordinates.</summary>
        internal Rect CardBounds => GetCardBounds(Bounds.Size);

        /// <summary>Extends the surfaces above the slot without changing the footer's measured size.</summary>
        /// <param name="height">The distance the joined card extends above the transport.</param>
        internal void SetExtension(double height)
        {
            if (UseLayoutRounding)
            {
                var scale = (VisualRoot as TopLevel)?.RenderScaling ?? 1;
                height = Math.Round(height * scale) / scale;
            }
            if (_extension == height)
            {
                return;
            }

            _extension = height;
            InvalidateArrange();
        }

        /// <inheritdoc />
        protected override Size MeasureOverride(Size availableSize)
        {
            var natural = base.MeasureOverride(availableSize);
            UnreservedReveal = Math.Min(natural.Height, ReadRevealedHeight?.Invoke() ?? 0);
            return natural.WithHeight(natural.Height - UnreservedReveal);
        }

        /// <inheritdoc />
        protected override Size ArrangeOverride(Size finalSize)
        {
            var bounds = GetCardBounds(finalSize);
            foreach (var child in Children)
            {
                child.Arrange(bounds);
            }
            return finalSize;
        }

        private Rect GetCardBounds(Size size)
        {
            var upperExtent = _extension + UnreservedReveal;
            return new Rect(0, -upperExtent, size.Width, size.Height + upperExtent);
        }
    }
}
