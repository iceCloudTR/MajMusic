#nullable enable

using Avalonia;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace MajMusic.Presentation.Theme
{
    /// <summary>Paints the rounded outline of the visible drawer without remeasuring its moving contents.</summary>
    public sealed class SongSheetFace : TemplatedControl
    {
        /// <summary>Identifies the inset dashed outline of the sheet.</summary>
        public static readonly StyledProperty<IBrush?> InsetOutlineBrushProperty = InsetOutlineBorder.InsetOutlineBrushProperty.AddOwner<SongSheetFace>();
        /// <summary>Identifies the solid decorative outline of the sheet.</summary>
        public static readonly StyledProperty<IBrush?> OuterOutlineBrushProperty = InsetOutlineBorder.OuterOutlineBrushProperty.AddOwner<SongSheetFace>();

        private IPen? _borderPen;
        private IPen? _outerPen;
        private IPen? _insetPen;

        static SongSheetFace()
        {
            AffectsRender<SongSheetFace>(BackgroundProperty, BorderBrushProperty, BorderThicknessProperty,
                CornerRadiusProperty, OuterOutlineBrushProperty, InsetOutlineBrushProperty);
        }

        /// <summary>Gets or sets the inset dashed outline of the sheet.</summary>
        public IBrush? InsetOutlineBrush
        {
            get => GetValue(InsetOutlineBrushProperty);
            set => SetValue(InsetOutlineBrushProperty, value);
        }

        /// <summary>Gets or sets the solid decorative outline of the sheet.</summary>
        public IBrush? OuterOutlineBrush
        {
            get => GetValue(OuterOutlineBrushProperty);
            set => SetValue(OuterOutlineBrushProperty, value);
        }

        /// <summary>Gets the visible portion of the translated drawer in this surface's coordinates.</summary>
        internal Rect VisibleBounds { get; private set; }

        /// <summary>Updates the painted rectangle without scheduling a layout pass.</summary>
        internal void SetVisibleBounds(Rect bounds)
        {
            if (VisibleBounds != bounds)
            {
                VisibleBounds = bounds;
                InvalidateVisual();
            }
        }

        /// <inheritdoc />
        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == BorderBrushProperty || change.Property == BorderThicknessProperty)
            {
                _borderPen = InsetOutlineBorder.CreatePen(BorderBrush, BorderThickness.Left);
            }
            else if (change.Property == OuterOutlineBrushProperty)
            {
                _outerPen = InsetOutlineBorder.CreatePen(OuterOutlineBrush, 1);
            }
            else if (change.Property == InsetOutlineBrushProperty)
            {
                _insetPen = InsetOutlineBorder.CreateInsetPen(InsetOutlineBrush);
            }
        }

        /// <inheritdoc />
        public override void Render(DrawingContext context)
        {
            base.Render(context);
            var bounds = VisibleBounds;
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                return;
            }

            var radius = Math.Min(CornerRadius.TopLeft, Math.Min(bounds.Width, bounds.Height) / 2);
            context.DrawRectangle(Background, null, new RoundedRect(bounds, radius));
            if (_borderPen is { } border)
            {
                InsetOutlineBorder.DrawOutline(context, bounds, radius, border, border.Thickness / 2);
            }
            InsetOutlineBorder.DrawDecoration(context, bounds, radius, _outerPen, _insetPen);
        }
    }
}
