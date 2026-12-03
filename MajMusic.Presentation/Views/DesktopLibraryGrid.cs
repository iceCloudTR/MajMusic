#nullable enable

using Avalonia;
using Avalonia.Controls;

namespace MajMusic.Presentation.Views
{
    /// <summary>Bounds the desktop library inspector while retaining the library's original compact width.</summary>
    public sealed class DesktopLibraryGrid : Grid
    {
        private const double GutterWidth = 12;
        private const double CompactMinimum = 180;
        private const double CompactMaximum = 220;
        private const double CompactRatio = .24 / 1.24;
        private const double LibraryMinimum = 280;

        private GridLength _defaultWidth = new(CompactMinimum);
        private bool _hasResized;

        internal static double GetCompactInspectorWidth(double width) =>
            Math.Clamp((width - GutterWidth) * CompactRatio, CompactMinimum, CompactMaximum);

        /// <inheritdoc />
        protected override Size MeasureOverride(Size availableSize)
        {
            if (double.IsFinite(availableSize.Width) && double.IsFinite(availableSize.Height))
            {
                var inspector = ColumnDefinitions[2];
                var compact = GetCompactInspectorWidth(availableSize.Width);
                var width = Math.Max(0, availableSize.Width - GutterWidth);
                var height = Math.Max(0, availableSize.Height - RowDefinitions[0].Height.Value
                    - RowDefinitions[2].Height.Value - 2 * RowSpacing);
                var libraryMinimum = Math.Min(LibraryMinimum, Math.Max(0, width - compact));
                inspector.MinWidth = Math.Min(width, compact);
                inspector.MaxWidth = Math.Max(inspector.MinWidth, Math.Min(height, width - libraryMinimum));
                ColumnDefinitions[0].MinWidth = libraryMinimum;

                _hasResized |= inspector.Width != _defaultWidth;
                if (!_hasResized)
                {
                    _defaultWidth = new GridLength(compact);
                    inspector.Width = _defaultWidth;
                }
            }

            return base.MeasureOverride(availableSize);
        }
    }
}
