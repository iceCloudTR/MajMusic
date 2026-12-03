#nullable enable

using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MajMusic.Core.Models;
using MajMusic.Presentation.ViewModels;

namespace MajMusic.Presentation.Views
{
    public partial class MainView
    {
        private Button? _locateButton;
        private MainViewModel? _locateOwner;
        private CancellationTokenSource? _locateRequest;

        /// <summary>Tracks the latest explicit request, including list layout and selection.</summary>
        internal Task LocatePlaybackUpdate { get; private set; } = Task.CompletedTask;

        private void OnLocateButtonAttached(object? sender, VisualTreeAttachmentEventArgs e)
        {
            _locateButton = (Button)sender!;
            _locateButton.DataContextChanged += OnLocateContextChanged;
            BindLocateOwner(_locateButton.DataContext as MainViewModel);
        }

        private void OnLocateButtonDetached(object? sender, VisualTreeAttachmentEventArgs e)
        {
            ((Button)sender!).DataContextChanged -= OnLocateContextChanged;
            BindLocateOwner(null);
            _locateButton = null;
        }

        private void OnLocateContextChanged(object? sender, EventArgs e) => BindLocateOwner(_locateButton?.DataContext as MainViewModel);

        private void BindLocateOwner(MainViewModel? owner)
        {
            _locateRequest?.Cancel();
            if (_locateOwner is { } previous)
            {
                previous.PropertyChanged -= OnLocateAvailabilityChanged;
            }
            _locateOwner = owner;
            if (owner is not null)
            {
                owner.PropertyChanged += OnLocateAvailabilityChanged;
            }
            UpdateLocateAvailability();
        }

        private void OnLocateAvailabilityChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(MainViewModel.PlaybackTrack) or nameof(MainViewModel.IsSongDetailsExpanded)
                or nameof(MainViewModel.IsChartFullscreen) or nameof(MainViewModel.IsPracticeLocked) or nameof(MainViewModel.IsSongChartPreviewSelected)
                or nameof(MainViewModel.IsIdle) or nameof(MainViewModel.HomeMode))
            {
                UpdateLocateAvailability();
            }
        }

        private void UpdateLocateAvailability()
        {
            if (_locateButton is { } button)
            {
                button.IsEnabled = _locateOwner?.LocatablePlaybackTrack is not null;
                if (!button.IsEnabled)
                {
                    _locateRequest?.Cancel();
                }
            }
        }

        private void OnLocatePlaybackClicked(object? sender, RoutedEventArgs e)
        {
            if (IsMobileLayout || sender != _locateButton || _locateOwner is not { LocatablePlaybackTrack: { } track } owner
                || TopLevel.GetTopLevel(this) is not Window window || !CanNavigateDesktopShell(window, owner))
            {
                return;
            }

            _locateRequest?.Cancel();
            LocatePlaybackUpdate = LocatePlaybackAsync(window, owner, track);
            e.Handled = true;
        }

        /// <summary>Resolves the song before moving the shell. Each await belongs to this click, song and browsing intent.</summary>
        private async Task LocatePlaybackAsync(Window window, MainViewModel owner, MusicTrack track)
        {
            using var request = new CancellationTokenSource();
            _locateRequest = request;
            var token = request.Token;
            var browseVersion = owner.BrowseNavigationVersion;
            var sectionRequest = _desktopNavigationRequest;
            var modeRequest = _homeNavigationRequest;
            var navigating = false;

            bool IsCurrent() => !token.IsCancellationRequested && ReferenceEquals(owner, _locateOwner) && !IsMobileLayout
                && owner.StillLocating(track) && browseVersion == owner.BrowseNavigationVersion
                && sectionRequest == _desktopNavigationRequest && modeRequest == _homeNavigationRequest && CanNavigateDesktopShell(window, owner);

            void OnSectionChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
            {
                if (!navigating && (e.Property == SelectedSectionIndexProperty || e.Property == IsMobileLayoutProperty))
                {
                    request.Cancel();
                }
            }
            void OnBrowseChanged(object? sender, PropertyChangedEventArgs e)
            {
                if (!navigating && (browseVersion != owner.BrowseNavigationVersion
                    || e.PropertyName == nameof(MainViewModel.PlaybackTrack) && !owner.StillLocating(track)))
                {
                    request.Cancel();
                }
            }
            void OnDeactivated(object? sender, EventArgs e) => request.Cancel();

            PropertyChanged += OnSectionChanged;
            owner.PropertyChanged += OnBrowseChanged;
            window.Deactivated += OnDeactivated;
            try
            {
                await owner.WaitForLocatePageAsync(track, token);
                if (!IsCurrent())
                {
                    return;
                }

                var onCurrentPage = owner.GetLocateTrackIndex(track) >= 0;
                var destination = onCurrentPage ? null : await owner.FindAlternatePlaybackPageAsync(track, token);
                if (!IsCurrent())
                {
                    return;
                }
                if (owner.GetLocateTrackIndex(track) >= 0)
                {
                    // A refresh may have published the matching card during the fallback lookup.
                    destination = null;
                }
                else if (destination is null)
                {
                    owner.ReportMissingPlaybackTrack(track);
                    return;
                }

                navigating = true;
                _desktopNavigationRequest++;
                _homeNavigationRequest++;
                NavigateToSection(0);
                UpdateDesktopNavigation();
                destination?.Execute(null);
                browseVersion = owner.BrowseNavigationVersion;
                sectionRequest = _desktopNavigationRequest;
                modeRequest = _homeNavigationRequest;
                navigating = false;

                await owner.WaitForLocatePageAsync(track, token);
                if (IsCurrent() && destination == owner.ShowLibraryModeCommand && owner.GetLocateTrackIndex(track) < 0)
                {
                    await owner.RefreshLocateLibraryAsync(token);
                }
                // A tab can be selected before its native list has reattached and measured its columns.
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (IsCurrent() && !SongBrowser.ActiveList.IsArrangeValid)
                    {
                        UpdateLayout();
                    }
                }, DispatcherPriority.Loaded, token);
                if (!IsCurrent())
                {
                    return;
                }
                if (owner.GetLocateTrackIndex(track) < 0)
                {
                    owner.ReportMissingPlaybackTrack(track);
                }
                else if (SongBrowser.TryRevealPlaybackTrack(owner, track))
                {
                    await owner.LoadCoverAsync();
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // The new interaction owns navigation, focus and status.
            }
            catch (Exception error)
            {
                if (IsCurrent())
                {
                    owner.ReportError(error);
                }
            }
            finally
            {
                PropertyChanged -= OnSectionChanged;
                owner.PropertyChanged -= OnBrowseChanged;
                window.Deactivated -= OnDeactivated;
                if (ReferenceEquals(_locateRequest, request))
                {
                    _locateRequest = null;
                }
            }
        }
    }
}
