#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MajMusic.Presentation.Theme;
using TKCode.Arc.Primitives;

namespace MajMusic.Presentation.Views
{
    public partial class MobileMusicView
    {
        /// <summary>Identifies whether the portrait header and navigation strip are expanded.</summary>
        public static readonly StyledProperty<bool> IsNavigationExpandedProperty =
            AvaloniaProperty.Register<MobileMusicView, bool>(nameof(IsNavigationExpanded));

        /// <summary>Gets or sets whether the portrait navigation is exposed.</summary>
        public bool IsNavigationExpanded
        {
            get => GetValue(IsNavigationExpandedProperty);
            set => SetValue(IsNavigationExpandedProperty, value);
        }

        private TopLevel? _backHost;
        private bool _ownsEscapePress;

        private void OnToggleNavigationClicked(object? sender, RoutedEventArgs e) =>
            SetCurrentValue(IsNavigationExpandedProperty, !IsNavigationExpanded);

        internal void RestoreMenuFocus()
        {
            if (MobileNavigationBar.IsKeyboardFocusWithin)
            {
                MobileMenuButton.Focus();
            }
        }

        private void ConnectBackInput()
        {
            _backHost = TopLevel.GetTopLevel(this);
            if (_backHost is { } host)
            {
                host.BackRequested += OnMobileBackRequested;
                // Android can also deliver KEYCODE_BACK as Escape. Intercept it before Arc's sheet closes both detents.
                host.AddHandler(KeyDownEvent, OnMobileEscapeDown, RoutingStrategies.Tunnel);
                host.AddHandler(KeyUpEvent, OnMobileEscapeUp, RoutingStrategies.Tunnel);
            }
        }

        private void DisconnectBackInput()
        {
            if (_backHost is { } host)
            {
                host.BackRequested -= OnMobileBackRequested;
                host.RemoveHandler(KeyDownEvent, OnMobileEscapeDown);
                host.RemoveHandler(KeyUpEvent, OnMobileEscapeUp);
            }
            _backHost = null;
            _ownsEscapePress = false;
        }

        private void OnMobileBackRequested(object? sender, RoutedEventArgs e)
        {
            if (!e.Handled && sender is TopLevel host && TryNavigateBack(host))
            {
                e.Handled = true;
            }
        }

        private void OnMobileEscapeDown(object? sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape || e.Handled || sender is not TopLevel host)
            {
                return;
            }
            if (!_ownsEscapePress)
            {
                if (e.KeyModifiers != KeyModifiers.None || (_owner?.IsSeeking == true && MobilePlaybackTimeline.IsKeyboardFocusWithin)
                    || (host.FocusManager?.GetFocusedElement() is TextBox editor && editor.GetVisualDescendants()
                        .OfType<TextPresenter>().Any(presenter => !string.IsNullOrEmpty(presenter.PreeditText))))
                {
                    return;
                }
                _ownsEscapePress = TryNavigateBack(host);
            }
            e.Handled = _ownsEscapePress;
        }

        private void OnMobileEscapeUp(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && _ownsEscapePress)
            {
                _ownsEscapePress = false;
                e.Handled = true;
            }
        }

        /// <summary>Gives one visible layer the request. Returning false lets the platform navigate from the root.</summary>
        private bool TryNavigateBack(TopLevel host)
        {
            if (!IsEffectivelyVisible || !IsEffectivelyEnabled || _owner is not { } owner)
            {
                return false;
            }

            var modal = ModalPresence.GetModals(host).LastOrDefault(item => item.IsOpen);
            var popup = ForegroundPopup(host.OpenedPopups, modal);
            if (modal is not null && popup is null)
            {
                if (modal.DismissOnEscape)
                {
                    modal.Dismiss(DismissReason.Escape);
                }
                return true; // A modal can veto dismissal and still owns this press.
            }

            var sheet = MobileTrackSheet;
            if (modal is null && sheet.IsOpen && owner.IsSongChartPreviewSelected && sheet.GetVisualDescendants()
                .OfType<ChartPreviewPane>().FirstOrDefault()?.TryHandlePracticeBack(popup) == true)
            {
                return true;
            }
            if (popup is not null)
            {
                DismissForegroundPopup(popup);
                return true;
            }
            if (IsNavigationExpanded)
            {
                RestoreMenuFocus();
                SetCurrentValue(IsNavigationExpandedProperty, false);
                return true;
            }

            if (_miniPlayerDragging)
            {
                ReleaseMiniPlayerGesture();
                return true;
            }
            if (sheet.IsOpen)
            {
                if (sheet.IsExpanded && sheet.GetVisualDescendants().OfType<SongDetailsView>()
                    .Any(view => view.TryCloseChartSource()))
                {
                    return true;
                }
                if (sheet.IsExpanded && owner.SelectedTrack is not null)
                {
                    sheet.SetCurrentValue(InterruptibleSongSheet.IsExpandedProperty, false);
                }
                else if (sheet.IsDismissible)
                {
                    sheet.SetCurrentValue(InterruptibleSongSheet.IsOpenProperty, false);
                }
                return true;
            }
            if (SelectedSectionIndex != 0)
            {
                SetCurrentValue(SelectedSectionIndexProperty, 0);
                return true;
            }
            if (owner.IsSearchExpanded)
            {
                var menu = FindSectionControl<LibrarySearchSuggestions>("MobileSearchSuggestions");
                if (menu?.TryDismissSuggestions() != true && owner.CancelSearchCommand.CanExecute(null))
                {
                    owner.CancelSearchCommand.Execute(null);
                }
                return true;
            }
            return false;
        }

        /// <summary>Finds the deepest open menu above the active modal, ignoring tooltips and menus behind it.</summary>
        internal static Popup? ForegroundPopup(IReadOnlyList<Popup> popups, ModalPresence? modal = null)
        {
            for (var i = popups.Count - 1; i >= 0; i--)
            {
                var popup = popups[i];
                if (popup.IsOpen && popup.Child is not ToolTip &&
                    (modal is null || (popup.PlacementTarget is { } anchor && modal.Contains(anchor))))
                {
                    return ForegroundPopup(popup.OpenedPopups) ?? popup;
                }
            }
            return null;
        }

        internal static void DismissForegroundPopup(Popup popup)
        {
            if (popup.Child is TKCode.Arc.MenuSurface menu)
            {
                menu.Close();
            }
            else if (popup.IsLightDismissEnabled)
            {
                popup.Close();
            }
        }
    }
}
