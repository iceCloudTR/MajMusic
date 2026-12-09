#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace MajMusic.Presentation.Theme
{
    /// <summary>Paints an inset dashed outline on a panel without changing the border's layout.</summary>
    public class InsetOutlineBorder : Border
    {
        /// <summary>Specifies the inner dashed line.</summary>
        public static readonly StyledProperty<IBrush?> InsetOutlineBrushProperty =
            AvaloniaProperty.Register<InsetOutlineBorder, IBrush?>(nameof(InsetOutlineBrush));

        /// <summary>Specifies an optional solid edge that does not occupy layout space.</summary>
        public static readonly StyledProperty<IBrush?> OuterOutlineBrushProperty =
            AvaloniaProperty.Register<InsetOutlineBorder, IBrush?>(nameof(OuterOutlineBrush));

        private const double Inset = 3.5;
        private static readonly IDashStyle Stitch = new ImmutableDashStyle([4d, 3d], 0);
        private IPen? _insetPen;
        private IPen? _outerPen;
        private Outline? _outline;

        /// <summary>Gets or sets the inner dashed line.</summary>
        public IBrush? InsetOutlineBrush
        {
            get => GetValue(InsetOutlineBrushProperty);
            set => SetValue(InsetOutlineBrushProperty, value);
        }

        /// <summary>Gets or sets the optional solid edge.</summary>
        public IBrush? OuterOutlineBrush
        {
            get => GetValue(OuterOutlineBrushProperty);
            set => SetValue(OuterOutlineBrushProperty, value);
        }

        /// <inheritdoc />
        protected override Type StyleKeyOverride => typeof(Border);

        /// <inheritdoc />
        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == InsetOutlineBrushProperty)
            {
                _insetPen = CreateInsetPen(InsetOutlineBrush);
                UpdateOutline();
            }
            else if (change.Property == OuterOutlineBrushProperty)
            {
                _outerPen = CreatePen(OuterOutlineBrush, 1);
                UpdateOutline();
            }
            else if (change.Property == CornerRadiusProperty)
            {
                _outline?.InvalidateVisual();
            }
        }

        /// <inheritdoc />
        protected override Size MeasureOverride(Size availableSize)
        {
            var desiredSize = base.MeasureOverride(availableSize);
            _outline?.Measure(availableSize);
            return desiredSize;
        }

        /// <inheritdoc />
        protected override Size ArrangeOverride(Size finalSize)
        {
            var arrangedSize = base.ArrangeOverride(finalSize);
            _outline?.Arrange(new Rect(arrangedSize));
            return arrangedSize;
        }

        private void UpdateOutline()
        {
            if (_insetPen is null && _outerPen is null)
            {
                if (_outline is { } outline)
                {
                    VisualChildren.Remove(outline);
                    _outline = null;
                    InvalidateMeasure();
                }
            }
            else if (_outline is null)
            {
                // Keep the decoration behind the single logical child.
                _outline = new Outline(this) { IsHitTestVisible = false };
                VisualChildren.Insert(0, _outline);
                InvalidateMeasure();
            }
            else
            {
                _outline.InvalidateVisual();
            }
        }

        internal static IPen? CreateInsetPen(IBrush? brush) => CreatePen(brush, 1, Stitch);

        internal static IPen? CreatePen(IBrush? brush, double thickness, IDashStyle? dashStyle = null) =>
            thickness <= 0 || brush is null or { Opacity: <= 0 } or ISolidColorBrush { Color.A: 0 }
                ? null : new Pen(brush, thickness, dashStyle).ToImmutable();

        internal static void DrawOutline(DrawingContext context, Rect rect, double radius, IPen? pen, double inset)
        {
            if (pen is not null && rect.Width > inset * 2 && rect.Height > inset * 2)
            {
                context.DrawRectangle(null, pen, new RoundedRect(rect.Deflate(inset), Math.Max(0, radius - inset)));
            }
        }

        internal static void DrawDecoration(DrawingContext context, Rect rect, double radius, IPen? outer, IPen? inset)
        {
            DrawOutline(context, rect, radius, outer, .5);
            DrawOutline(context, rect, radius, inset, Inset);
        }

        /// <summary>Renders the owner's decoration independently of the sealed border renderer.</summary>
        private sealed class Outline(InsetOutlineBorder owner) : Control
        {
            /// <inheritdoc />
            public override void Render(DrawingContext context)
            {
                base.Render(context);
                DrawDecoration(context, new Rect(Bounds.Size), owner.CornerRadius.TopLeft, owner._outerPen, owner._insetPen);
            }
        }
    }
}
