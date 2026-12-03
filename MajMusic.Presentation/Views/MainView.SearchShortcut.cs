#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MajMusic.Presentation.ViewModels;
using TKCode.Arc.Primitives;

namespace MajMusic.Presentation.Views
{
    public partial class MainView
    {
        /// <summary>The window that owns the shortcut for this visual attachment.</summary>
        private Window? _searchWindow;

        /// <inheritdoc />
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            // The visual root can be a TopLevelHost. Subscribe to the owning desktop window.
            if (!OperatingSystem.IsAndroid() && !OperatingSystem.IsIOS() && TopLevel.GetTopLevel(this) is Window window)
            {
                _searchWindow = window;
                window.KeyDown += OnSearchShortcut;
            }
        }

        /// <inheritdoc />
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            if (_searchWindow is { } window)
            {
                window.KeyDown -= OnSearchShortcut;
                _searchWindow = null;
            }
            base.OnDetachedFromVisualTree(e);
        }

        /// <summary>Routes an unhandled desktop Find gesture to the current layout's library editor.</summary>
        /// <param name="sender">The window receiving the bubbling key event.</param>
        /// <param name="e">The gesture from the focused control or its window.</param>
        private void OnSearchShortcut(object? sender, KeyEventArgs e)
        {
            var modifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
            if (e.Handled || e.Key != Key.F || e.KeyModifiers != modifier || sender is not Window window
                || e.Source is not Visual source || (source != window && source != this && !this.IsVisualAncestorOf(source)))
            {
                return;
            }
            if (DataContext is not MainViewModel owner || !CanNavigateDesktopShell(window, owner) || !owner.BeginSearchCommand.CanExecute(null))
            {
                return;
            }

            e.Handled = true;
            NavigateToSection(0);
            if (!IsMobileLayout)
            {
                // A segment click may still be waiting to navigate on the next idle turn.
                _desktopNavigationRequest++;
                UpdateDesktopNavigation();
            }
            if (!owner.IsSearchExpanded)
            {
                var draft = owner.SearchText;
                owner.BeginSearchCommand.Execute(null);
                if (!string.IsNullOrEmpty(draft))
                {
                    owner.SearchText = draft;
                }
            }
            _homeNavigationRequest++;

            if (!FocusLibraryEditor())
            {
                // Narrow desktop windows construct the new page at Background priority.
                Dispatcher.UIThread.Post(() =>
                {
                    if (SelectedSectionIndex == 0 && owner.IsSearchExpanded && DataContext == owner
                        && _searchWindow == window && window.IsActive && CanNavigateDesktopShell(window, owner))
                    {
                        FocusLibraryEditor();
                    }
                }, DispatcherPriority.Background);
            }
        }

        /// <summary>Lets foreground practice, menus and modal dialogs retain their keyboard input.</summary>
        /// <param name="window">The desktop window receiving the gesture.</param>
        /// <param name="owner">The workspace shown in this view.</param>
        /// <returns>Whether the ordinary browsing UI can take focus.</returns>
        private bool CanNavigateDesktopShell(Window window, MainViewModel owner)
        {
            if (!IsEffectivelyVisible || !IsEffectivelyEnabled || owner.IsPracticeLocked || owner.IsChartFullscreen || owner.IsSongDetailsExpanded)
            {
                return false;
            }
            if (IsMobileLayout && _mobileContent?.FindControl<TKCode.Arc.Mobile.Sheet>("MobileTrackSheet") is { IsOpen: true })
            {
                return false;
            }

            // A selector can keep focus on its anchor while its menu owns the keyboard.
            return !window.IsDialog && !window.OwnedWindows.Any(child => child.IsDialog && child.IsVisible)
                && !window.OpenedPopups.Any(popup => popup.Child is not ToolTip)
                && OverlayLayer.GetOverlayLayer(this)?.Children.OfType<ModalHost>().Any(host => host.Presence.IsOpen) != true;
        }

        /// <summary>Focuses the editor already bound to suggestions, preserving selection when it already has focus.</summary>
        /// <returns>Whether the live search editor now has keyboard focus.</returns>
        private bool FocusLibraryEditor()
        {
            var editor = IsMobileLayout
                ? _mobileContent?.GetVisualDescendants().OfType<LibrarySearchSuggestions>().FirstOrDefault()?.Editor
                : LibrarySearch;
            return editor is { IsEffectivelyVisible: true, Focusable: true } && (editor.IsKeyboardFocusWithin || editor.Focus());
        }
    }
}
