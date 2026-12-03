#nullable enable

using Avalonia;
using Avalonia.Controls;

namespace MajMusic.Presentation.Theme
{
    /// <summary>Reserves the transport's natural height while its glass extends behind the drawer.</summary>
    public sealed class DrawerPlayerSlot : Panel
    {
        private double _extension;

        /// <summary>Extends the surfaces above the slot without changing the footer's measured size.</summary>
        /// <param name="height">The distance the joined card extends above the transport.</param>
        internal void SetExtension(double height)
        {
            if (_extension == height)
            {
                return;
            }

            _extension = height;
            InvalidateArrange();
        }

        /// <inheritdoc />
        protected override Size ArrangeOverride(Size finalSize)
        {
            var bounds = new Rect(0, -_extension, finalSize.Width, finalSize.Height + _extension);
            foreach (var child in Children)
            {
                child.Arrange(bounds);
            }
            return finalSize;
        }
    }
}
