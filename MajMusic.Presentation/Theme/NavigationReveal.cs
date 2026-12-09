#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using TKCode.Arc.Motion;

namespace MajMusic.Presentation.Theme
{
    /// <summary>Reveals a navigation strip at its natural size while giving the remaining space back to the page.</summary>
    public sealed class NavigationReveal : Decorator
    {
        /// <summary>Identifies whether the strip should be exposed.</summary>
        public static readonly StyledProperty<bool> IsExpandedProperty =
            AvaloniaProperty.Register<NavigationReveal, bool>(nameof(IsExpanded));

        /// <summary>Identifies whether the strip opens from the bottom edge.</summary>
        public static readonly StyledProperty<bool> AnchorBottomProperty =
            AvaloniaProperty.Register<NavigationReveal, bool>(nameof(AnchorBottom));

        private MotionValue<double>? _motion;
        private double _naturalHeight;
        private double _measuredHeight;

        static NavigationReveal()
        {
            AffectsArrange<NavigationReveal>(AnchorBottomProperty);
        }

        /// <summary>Creates a closed strip that follows the current Arc motion preference.</summary>
        public NavigationReveal()
        {
            ClipToBounds = true;
            ApplyProgress(0);
            UpdateInput();
            MusicMotion.SettleTravelWhenReduced(this, Settle);
        }

        /// <summary>Gets or sets whether the strip should occupy its full height.</summary>
        public bool IsExpanded
        {
            get => GetValue(IsExpandedProperty);
            set => SetValue(IsExpandedProperty, value);
        }

        /// <summary>Gets or sets whether the strip is attached to a footer instead of a header.</summary>
        public bool AnchorBottom
        {
            get => GetValue(AnchorBottomProperty);
            set => SetValue(AnchorBottomProperty, value);
        }

        /// <summary>Gets the currently exposed fraction of the strip.</summary>
        public double RevealProgress { get; private set; }

        /// <summary>Gets completion of the current animation. False indicates a newer target interrupted it.</summary>
        public Task<bool> RevealUpdate { get; private set; } = Task.FromResult(true);

        private double Target => IsExpanded ? 1 : 0;

        /// <inheritdoc />
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _motion = new MotionValue<double>(this, Target, MotionVectors.Double);
            _motion.Changed += ApplyProgress;
            ApplyProgress(Target);
        }

        /// <inheritdoc />
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            if (_motion is not null)
            {
                _motion.Changed -= ApplyProgress;
                _motion.Dispose();
                _motion = null;
            }
            Settle();
            base.OnDetachedFromVisualTree(e);
        }

        /// <inheritdoc />
        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property != IsExpandedProperty)
            {
                return;
            }

            IsVisible = IsExpanded || RevealProgress > 0;
            UpdateInput();
            if (_motion is null || !IsEffectivelyVisible || ArcMotion.GetEffectiveLevel(this) != ArcMotionLevel.Full)
            {
                Settle();
                return;
            }

            var duration = TimeSpan.FromMilliseconds(Math.Clamp(Math.Abs(Target - RevealProgress) * 240, 90, 240));
            RevealUpdate = _motion.AnimateTo(Target, MotionSpec.Tween(duration, MusicMotion.InOut));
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
            _measuredHeight = GetRevealedHeight();
            return new Size(child.DesiredSize.Width, _measuredHeight);
        }

        /// <inheritdoc />
        protected override Size ArrangeOverride(Size finalSize)
        {
            if (Child is { } child)
            {
                var height = Math.Max(finalSize.Height, _naturalHeight);
                var top = AnchorBottom ? 0 : finalSize.Height - height;
                child.Arrange(new Rect(0, top, finalSize.Width, height));
            }
            return finalSize;
        }

        private void Settle()
        {
            _motion?.Jump(Target);
            ApplyProgress(Target);
            RevealUpdate = Task.FromResult(true);
        }

        private void ApplyProgress(double progress)
        {
            RevealProgress = Math.Clamp(progress, 0, 1);
            Opacity = RevealProgress;
            IsVisible = IsExpanded || RevealProgress > 0;
            if (_measuredHeight != GetRevealedHeight())
            {
                InvalidateMeasure();
            }
        }

        private void UpdateInput()
        {
            IsHitTestVisible = IsExpanded;
            KeyboardNavigation.SetTabNavigation(this, IsExpanded ? KeyboardNavigationMode.Continue : KeyboardNavigationMode.None);
        }

        private double GetRevealedHeight()
        {
            var height = _naturalHeight * RevealProgress;
            var scale = UseLayoutRounding ? (VisualRoot as TopLevel)?.RenderScaling ?? 1 : 0;
            return scale > 0 ? Math.Round(height * scale) / scale : height;
        }
    }
}
