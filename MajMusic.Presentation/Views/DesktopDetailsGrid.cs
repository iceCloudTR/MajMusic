#nullable enable

using Avalonia;
using Avalonia.Controls;

namespace MajMusic.Presentation.Views
{
    /// <summary>Allocates the desktop detail cards around the two resize gutters.</summary>
    public sealed class DesktopDetailsGrid : Grid
    {
        internal const int LeftCard = 0;
        internal const int RightCard = 4;
        private const double CompactMinimum = 180;
        private const double DefaultSideMaximum = 280;
        private const double CenterMinimum = 190;
        private double _compactCardWidth = CompactMinimum;
        private double? _leftPreference;
        private double? _rightPreference;
        private double _minimum;
        private double _maximum;
        private double _sideBudget;

        internal void SetCompactWidth(double width)
        {
            if (width > 0 && double.IsFinite(width) && _compactCardWidth != width)
            {
                _compactCardWidth = width;
                InvalidateMeasure();
            }
        }

        internal double GetCardWidth(int column) => ColumnDefinitions[column].Width.Value;

        internal void ResizeCard(int column, double width)
        {
            var other = GetCardWidth(column == LeftCard ? RightCard : LeftCard);
            var reachableMaximum = Math.Max(_minimum, Math.Min(_maximum, _sideBudget - other));
            var clamped = Math.Clamp(width, _minimum, reachableMaximum);
            if (Math.Abs(GetCardWidth(column) - clamped) < .01)
            {
                return;
            }

            _leftPreference = column == LeftCard ? clamped : other;
            _rightPreference = column == RightCard ? clamped : other;
            InvalidateMeasure();
        }

        /// <inheritdoc />
        protected override Size MeasureOverride(Size availableSize)
        {
            if (double.IsFinite(availableSize.Width) && double.IsFinite(availableSize.Height))
            {
                var gutters = GetCardWidth(1) + GetCardWidth(3);
                var availableWidth = Math.Max(0, availableSize.Width - gutters);
                var bodyHeight = Math.Max(0, availableSize.Height - RowDefinitions[0].Height.Value - RowSpacing);
                // Both tabs reserve the preview square so switching content leaves the dividers in place.
                // At narrow widths the compact side cards take priority, leaving a readable center.
                _minimum = Math.Min(_compactCardWidth, Math.Max(0, availableWidth - CenterMinimum) / 2);
                _maximum = Math.Max(_minimum, bodyHeight);
                var centerMinimum = Math.Min(bodyHeight, availableWidth - 2 * _minimum);
                _sideBudget = availableWidth - centerMinimum;

                var defaultWidth = Math.Min(DefaultSideMaximum, availableWidth * (0.65 / 2.3));
                var leftExtra = Math.Clamp(_leftPreference ?? defaultWidth, _minimum, _maximum) - _minimum;
                var rightExtra = Math.Clamp(_rightPreference ?? defaultWidth, _minimum, _maximum) - _minimum;
                var totalExtra = leftExtra + rightExtra;
                var extraBudget = _sideBudget - 2 * _minimum;
                var scale = totalExtra > extraBudget && totalExtra > 0 ? extraBudget / totalExtra : 1;
                SetCardWidth(LeftCard, _minimum + leftExtra * scale);
                SetCardWidth(RightCard, _minimum + rightExtra * scale);
            }
            return base.MeasureOverride(availableSize);
        }

        private void SetCardWidth(int column, double width)
        {
            var definition = ColumnDefinitions[column];
            var next = new GridLength(width);
            if (definition.Width != next)
            {
                definition.Width = next;
            }
        }
    }
}
