#nullable enable

using Avalonia;
using Avalonia.Controls;

namespace MajMusic.Presentation.Theme
{
    /// <summary>Keeps the details content at its expanded size while the moving drawer clips it.</summary>
    public sealed class DrawerDetailsViewport : Decorator
    {
        private double _contentHeight = double.NaN;
        private double _heightAdjustment;
        private bool _moving;

        /// <summary>Reports the remaining chrome height around the details while the drawer moves.</summary>
        internal Func<(bool Moving, double HeightAdjustment)>? ReadTransition { get; set; }

        /// <summary>Restricts painting and input to the visible chart or discussion viewport.</summary>
        public DrawerDetailsViewport()
        {
            ClipToBounds = true;
        }

        /// <inheritdoc />
        protected override Size MeasureOverride(Size availableSize)
        {
            if (Child is not { } child)
            {
                return default;
            }

            var (moving, adjustment) = ReadTransition?.Invoke() ?? default;
            var target = Math.Max(0, availableSize.Height + adjustment);
            var physicalPixel = 1 / ((VisualRoot as TopLevel)?.RenderScaling ?? 1);
            // Header and footer round independently. Carry their pixel remainder in the clip
            // while the chart uses one layout instead of repeatedly resizing and rerasterizing.
            if (!moving || !_moving || !double.IsFinite(_contentHeight) || Math.Abs(target - _contentHeight) > 2 * physicalPixel)
            {
                _contentHeight = target;
            }
            _moving = moving;
            _heightAdjustment = adjustment;
            child.Measure(new Size(availableSize.Width, _contentHeight));
            return new Size(child.DesiredSize.Width, Math.Min(availableSize.Height, child.DesiredSize.Height));
        }

        /// <inheritdoc />
        protected override Size ArrangeOverride(Size finalSize)
        {
            var height = _moving && double.IsFinite(_contentHeight)
                ? _contentHeight : Math.Max(0, finalSize.Height + _heightAdjustment);
            Child?.Arrange(new Rect(0, 0, finalSize.Width, height));
            return finalSize;
        }
    }
}
