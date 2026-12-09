#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MajMusic.Presentation.ViewModels;
using TKCode.Arc.Primitives;

namespace MajMusic.Presentation.Views
{
    public partial class MainView
    {
        private TopLevel? _responsiveBackHost;

        private void OnResponsiveBackAttached(object? sender, VisualTreeAttachmentEventArgs args)
        {
            _responsiveBackHost = TopLevel.GetTopLevel(this);
            if (_responsiveBackHost is { } host)
            {
                host.BackRequested += OnLandscapeBackRequested;
            }
        }

        private void OnResponsiveBackDetached(object? sender, VisualTreeAttachmentEventArgs args)
        {
            if (_responsiveBackHost is { } host)
            {
                host.BackRequested -= OnLandscapeBackRequested;
                _responsiveBackHost = null;
            }
        }

        private void OnLandscapeBackRequested(object? sender, RoutedEventArgs args)
        {
            if (args.Handled || IsMobileLayout || !IsEffectivelyVisible || !IsEffectivelyEnabled
                || DataContext is not MainViewModel owner || sender is not TopLevel host)
            {
                return;
            }

            var modal = ModalPresence.GetModals(host).LastOrDefault(item => item.IsOpen);
            var popup = MobileMusicView.ForegroundPopup(host.OpenedPopups, modal);
            if (modal is not null && popup is null)
            {
                if (modal.DismissOnEscape)
                {
                    modal.Dismiss(DismissReason.Escape);
                }
            }
            else if (modal is null && owner.IsSongChartPreviewSelected && this.FindControl<DesktopSongDetailsView>("DesktopSongDetails")?
                .GetVisualDescendants().OfType<ChartPreviewPane>().FirstOrDefault()?.TryHandlePracticeBack(popup) == true)
            {
                // The practice surface owns its lock, menus, and fullscreen exit.
            }
            else if (popup is not null)
            {
                MobileMusicView.DismissForegroundPopup(popup);
            }
            else if (TryCloseNavigation())
            {
                // Keep the current page when dismissing its navigation.
            }
            else if (owner.IsSongDetailsExpanded)
            {
                owner.CloseExpandedSongDetailsCommand.Execute(null);
            }
            else if (SelectedSectionIndex != 0)
            {
                NavigateToSection(0);
            }
            else if (owner.IsSearchExpanded)
            {
                if (this.FindControl<LibrarySearchSuggestions>("DesktopSearchSuggestions")?.TryDismissSuggestions() != true
                    && owner.CancelSearchCommand.CanExecute(null))
                {
                    owner.CancelSearchCommand.Execute(null);
                }
            }
            else
            {
                return;
            }
            args.Handled = true;
        }
    }
}
