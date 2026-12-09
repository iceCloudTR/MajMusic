#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using TKCode.Arc.Motion;

namespace MajMusic.Presentation.Theme
{
    /// <summary>Morphs the navigation button's three strokes into a close icon.</summary>
    public sealed class NavigationMenuGlyph : Control
    {
        /// <summary>Identifies which end of the icon transition represents the current menu state.</summary>
        public static readonly StyledProperty<bool> IsExpandedProperty =
            AvaloniaProperty.Register<NavigationMenuGlyph, bool>(nameof(IsExpanded));

        /// <summary>Uses the surrounding button's ink or an explicit theme brush.</summary>
        public static readonly StyledProperty<IBrush?> ForegroundProperty =
            TextElement.ForegroundProperty.AddOwner<NavigationMenuGlyph>();

        private static readonly MotionSpec Morph = MotionSpec.Tween(TimeSpan.FromMilliseconds(180), MusicMotion.InOut);
        private MotionValue<double>? _motion;
        private Pen? _pen;

        /// <summary>Creates a drawing that leaves pointer and keyboard input to its button.</summary>
        public NavigationMenuGlyph()
        {
            IsHitTestVisible = false;
            MusicMotion.SettleTravelWhenReduced(this, () => _motion?.Jump(Target));
        }

        /// <summary>Gets or sets whether the navigation menu is expanded.</summary>
        public bool IsExpanded
        {
            get => GetValue(IsExpandedProperty);
            set => SetValue(IsExpandedProperty, value);
        }

        /// <summary>Gets or sets the stroke brush.</summary>
        public IBrush? Foreground
        {
            get => GetValue(ForegroundProperty);
            set => SetValue(ForegroundProperty, value);
        }

        private double Target => IsExpanded ? 1 : 0;

        /// <inheritdoc />
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _motion = new MotionValue<double>(this, Target, MotionVectors.Double);
            _motion.Changed += OnProgressChanged;
        }

        /// <inheritdoc />
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            if (_motion is { } motion)
            {
                motion.Changed -= OnProgressChanged;
                motion.Dispose();
                _motion = null;
            }
            base.OnDetachedFromVisualTree(e);
        }

        /// <inheritdoc />
        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == ForegroundProperty)
            {
                _pen = CreatePen();
                InvalidateVisual();
            }
            else if (change.Property == IsExpandedProperty)
            {
                if (_motion is { } motion && IsLoaded && IsEffectivelyVisible
                    && ArcMotion.GetEffectiveLevel(this) == ArcMotionLevel.Full)
                {
                    _ = motion.AnimateTo(Target, Morph);
                }
                else
                {
                    _motion?.Jump(Target);
                    InvalidateVisual();
                }
            }
        }

        /// <inheritdoc />
        public override void Render(DrawingContext context)
        {
            if ((_pen ??= CreatePen()) is not { } pen)
            {
                return;
            }

            const double halfLength = 6.2;
            var progress = _motion?.Value ?? Target;
            var remaining = 1 - progress;
            var (sin, cos) = Math.SinCos(progress * Math.PI / 4);
            var x = halfLength * cos;
            var y = halfLength * sin;
            var separation = 4.15 * remaining;
            var scale = Math.Min(Bounds.Width, Bounds.Height) / 20;
            using var transform = context.PushTransform(Matrix.CreateScale(scale, scale)
                * Matrix.CreateTranslation(Bounds.Width / 2, Bounds.Height / 2));

            context.DrawLine(pen, new Point(-x, -separation - y), new Point(x, -separation + y));
            context.DrawLine(pen, new Point(-x, separation + y), new Point(x, separation - y));
            if (remaining > 0)
            {
                using var opacity = context.PushOpacity(remaining * remaining);
                var middleLength = halfLength * (1 - 0.3 * progress);
                context.DrawLine(pen, new Point(-middleLength, 0), new Point(middleLength, 0));
            }
        }

        private Pen? CreatePen() => Foreground is { } brush ? new Pen(brush, 1.7, lineCap: PenLineCap.Round) : null;

        private void OnProgressChanged(double progress) => InvalidateVisual();
    }
}
