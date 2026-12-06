#nullable enable

using Avalonia;
using Avalonia.Controls;

namespace MajMusic.Presentation.Theme
{
    /// <summary>Reveals a footer row at its natural text size as the drawer moves.</summary>
    public sealed class DrawerReveal : Decorator
    {
        /// <summary>Identifies the fraction of the row exposed by the mobile drawer.</summary>
        public static readonly StyledProperty<double> ProgressProperty =
            AvaloniaProperty.Register<DrawerReveal, double>(nameof(Progress));

        private double _naturalHeight;
        private double _measuredHeight;

        /// <summary>Gets the height still to reveal when the drawer settles.</summary>
        internal double RemainingHeight => IsVisible && Child?.IsVisible == true ? _naturalHeight - _measuredHeight : 0;

        /// <summary>Clips the content to its revealed height.</summary>
        public DrawerReveal()
        {
            ClipToBounds = true;
            Opacity = 0;
        }

        /// <summary>Gets or sets the visible height as a fraction of the row's natural height.</summary>
        public double Progress
        {
            get => GetValue(ProgressProperty);
            set => SetValue(ProgressProperty, value);
        }

        /// <inheritdoc />
        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == ProgressProperty)
            {
                Opacity = Math.Clamp(Progress, 0, 1);
                if (_measuredHeight != RevealedHeight())
                {
                    InvalidateMeasure();
                }
            }
        }

        /// <inheritdoc />
        protected override Size MeasureOverride(Size availableSize)
        {
            if (Child is not { } child)
            {
                _naturalHeight = _measuredHeight = 0;
                return default;
            }
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            _naturalHeight = child.DesiredSize.Height;
            _measuredHeight = RevealedHeight();
            return new Size(child.DesiredSize.Width, _measuredHeight);
        }

        /// <summary>Uses the same physical-pixel precision as the arranged footer.</summary>
        private double RevealedHeight()
        {
            var height = _naturalHeight * Math.Clamp(Progress, 0, 1);
            var scale = UseLayoutRounding ? (VisualRoot as TopLevel)?.RenderScaling ?? 1 : 0;
            return scale > 0 ? Math.Round(height * scale) / scale : height;
        }

        /// <inheritdoc />
        protected override Size ArrangeOverride(Size finalSize)
        {
            if (Child is { } child)
            {
                child.Arrange(new Rect(0, 0, finalSize.Width, Math.Max(finalSize.Height, child.DesiredSize.Height)));
            }
            return finalSize;
        }
    }
}
