#nullable enable

using Avalonia.Controls;
using Avalonia.Layout;

namespace MajMusic.Presentation.Views
{
    public partial class MainView
    {
        /// <summary>Fits the desktop pages and transport to a landscape touch viewport.</summary>
        /// <param name="compact">Whether to reduce the height of the desktop chrome.</param>
        private void SetCompactDesktopChrome(bool compact)
        {
            if (DesktopLayout is not { } layout ||
                (layout.Classes.Contains("touchLandscape") && layout.Classes.Contains("shortViewport") == compact))
            {
                return;
            }

            layout.Classes.Set("touchLandscape", true);
            layout.Classes.Set("shortViewport", compact);
            layout.RowSpacing = compact ? 3 : 4;
            layout.RowDefinitions[0].Height = new GridLength(compact ? 40 : 44);
            layout.RowDefinitions[3].Height = new GridLength(compact ? 76 : 88);
            DesktopTopNavigation.Width = compact ? double.NaN : 410;
            DesktopTopNavigation.Height = compact ? 40 : 44;
            DesktopTopNavigation.HorizontalAlignment = compact ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;

            LibraryLayout.RowSpacing = compact ? 4 : 10;
            LibraryLayout.RowDefinitions[2].Height = new GridLength(compact ? 14 : 28);
            DesktopTransportRows.RowDefinitions[0].Height = new GridLength(compact ? 40 : 44);
            DesktopTransportColumns.ColumnDefinitions[1].Width = new GridLength(compact ? 200 : 224);
            PlaybackVolume.ColumnDefinitions[0].Width = compact ? new GridLength(0) : GridLength.Star;
            PlaybackVolume.ColumnDefinitions[2].Width = compact ? GridLength.Star : new GridLength(100);

            // Keep room for directory results while the editor is open beside them.
            DesktopDirectoryLayout.RowSpacing = compact ? 4 : 8;
            DesktopDirectoryLayout.ColumnDefinitions[1].Width = compact ? new GridLength(.8, GridUnitType.Star) : new GridLength(0);
            DesktopDirectoryEditorFields.ColumnDefinitions[0].Width = new GridLength(compact ? 86 : 130);
        }
    }
}
