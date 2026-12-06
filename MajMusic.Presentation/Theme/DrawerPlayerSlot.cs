#nullable enable

using Avalonia;
using Avalonia.Controls;

namespace MajMusic.Presentation.Theme
{
    /// <summary>Reserves the transport's natural height while its glass extends behind the drawer.</summary>
    public sealed class DrawerPlayerSlot : Panel
    {
        private double _extension;
        private bool _reserveCompact;

        /// <summary>Reads the measured height added by the two drawer footer rows.</summary>
        internal Func<double>? ReadRevealedHeight { get; set; }

        /// <summary>Gets the revealed height drawn above the page's reserved footer.</summary>
        internal double UnreservedReveal { get; private set; }

        /// <summary>Holds the page's footer at its compact height during drawer motion.</summary>
        internal void ReserveCompactHeight(bool reserve)
        {
            if (_reserveCompact != reserve)
            {
                _reserveCompact = reserve;
                InvalidateMeasure();
            }
        }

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
            UnreservedReveal = _reserveCompact ? Math.Min(natural.Height, ReadRevealedHeight?.Invoke() ?? 0) : 0;
            return natural.WithHeight(natural.Height - UnreservedReveal);
        }

        /// <inheritdoc />
        protected override Size ArrangeOverride(Size finalSize)
        {
            var upperExtent = _extension + UnreservedReveal;
            var bounds = new Rect(0, -upperExtent, finalSize.Width, finalSize.Height + upperExtent);
            foreach (var child in Children)
            {
                child.Arrange(bounds);
            }
            return finalSize;
        }
    }
}
