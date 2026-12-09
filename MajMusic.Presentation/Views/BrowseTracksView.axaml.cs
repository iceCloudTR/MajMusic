#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MajMusic.Core.Models;
using MajMusic.Presentation.Theme;
using MajMusic.Presentation.ViewModels;
using System.ComponentModel;

namespace MajMusic.Presentation.Views
{
    /// <summary>Keeps a separately laid-out native card list for each home mode.</summary>
    public partial class BrowseTracksView : UserControl
    {
        /// <summary>Identifies the mobile browser's initial column preference.</summary>
        public static readonly StyledProperty<bool> ForceSingleColumnProperty =
            AvaloniaProperty.Register<BrowseTracksView, bool>(nameof(ForceSingleColumn));
        /// <summary>Identifies the density shared by the three lists and the loading cards.</summary>
        public static readonly StyledProperty<SongCardLayout> CardLayoutProperty =
            AvaloniaProperty.Register<BrowseTracksView, SongCardLayout>(nameof(CardLayout));
        /// <summary>Identifies the surrounding surface color used by the bottom edge fade.</summary>
        public static readonly StyledProperty<ISolidColorBrush?> BottomFadeBrushProperty =
            AvaloniaProperty.Register<BrowseTracksView, ISolidColorBrush?>(nameof(BottomFadeBrush));
        /// <summary>Identifies the height of the fade above the resting playback card.</summary>
        public static readonly StyledProperty<double> BottomFadeHeightProperty =
            AvaloniaProperty.Register<BrowseTracksView, double>(nameof(BottomFadeHeight));

        private readonly ResidentBrowseStrip _strip;
        private readonly MusicSurfaceHost _surface;
        private readonly BrowseCardListBox[] _lists;
        private readonly HomeBrowsePage?[] _pages = new HomeBrowsePage?[3];
        private readonly long[] _navigationOnDetach = new long[3];
        private readonly BrowseRowsPresentation?[] _presentations = new BrowseRowsPresentation?[3];
        private readonly Grid _skeletonLayer;
        private readonly Grid _emptyLayer;
        private readonly Border _bottomFade;
        private readonly RectangleGeometry _bottomFadeClip = new();
        private readonly TranslateTransform _overlayMotion = new();
        private MainViewModel? _browseOwner;
        private HomeBrowseMode _residentMode;
        private Size _browseViewport;
        private bool _observing;
        private TaskCompletionSource? _transitionCompletion;
        private long _keyboardNavigationVersion;
        private (HomeBrowseMode Mode, long Navigation, Size Viewport, Vector Offset)? _rotationScroll;

        /// <summary>Gets or sets the mobile browser's initial column preference.</summary>
        public bool ForceSingleColumn
        {
            get => GetValue(ForceSingleColumnProperty);
            set => SetValue(ForceSingleColumnProperty, value);
        }
        /// <summary>Gets the density shared by the three lists and the loading cards.</summary>
        public SongCardLayout CardLayout
        {
            get => GetValue(CardLayoutProperty);
            private set => SetValue(CardLayoutProperty, value);
        }
        /// <summary>Gets or sets the surrounding solid surface that cards fade into.</summary>
        public ISolidColorBrush? BottomFadeBrush
        {
            get => GetValue(BottomFadeBrushProperty);
            set => SetValue(BottomFadeBrushProperty, value);
        }
        /// <summary>Gets or sets the fixed overlay height, including its solid lower half.</summary>
        public double BottomFadeHeight
        {
            get => GetValue(BottomFadeHeightProperty);
            set => SetValue(BottomFadeHeightProperty, value);
        }
        /// <summary>Gets the actual content lane after the native scrollbar's reserved track.</summary>
        public Size ContentViewport => _browseViewport;
        /// <summary>Gets the native list for the currently chosen mode.</summary>
        public ListBox ActiveList => GetResidentList(_residentMode);
        /// <summary>Gets an existing native list without navigating to it.</summary>
        public ListBox GetResidentList(HomeBrowseMode mode) => _lists[(int)mode];
        /// <summary>Gets completion of the latest motion between home modes.</summary>
        public Task<bool> ResidentTransitionUpdate => _strip.TransitionUpdate;
        /// <summary>Gets whether this browser can prepare offscreen cards and placeholders.</summary>
        internal bool IsBrowseWarmupAllowed { get; private set; } = true;

        /// <summary>Suspends optional preparation while keeping the current cards and reading position.</summary>
        /// <param name="allowed">Whether this browser is the exposed home surface.</param>
        internal void SetBrowseWarmupAllowed(bool allowed)
        {
            if (IsBrowseWarmupAllowed == allowed)
            {
                return;
            }

            IsBrowseWarmupAllowed = allowed;
            if (allowed)
            {
                RefreshBrowseViewport();
                QueuePlaceholderWarmup();
            }
            else if (_observing)
            {
                CancelPlaceholderWarmup();
                _browseOwner!.SetBrowseViewportSize(0, 0);
            }
        }

        /// <summary>Initializes the lists, loading presentation, and keyboard navigation.</summary>
        public BrowseTracksView()
        {
            InitializeComponent();
            _strip = this.FindControl<ResidentBrowseStrip>("BrowseStrip")!;
            _surface = this.FindControl<MusicSurfaceHost>("BrowseSurfaceTransition")!;
            _skeletonLayer = this.FindControl<Grid>("BrowseSkeletonPresentation")!;
            _emptyLayer = this.FindControl<Grid>("BrowseEmptyPresentation")!;
            _bottomFade = this.FindControl<Border>("BrowseBottomFade")!;
            _bottomFade.Clip = _bottomFadeClip;
            UpdateBottomFadeSize();
            UpdateBottomFadeBrush();
            _strip.PositionChanged += UpdateOverlayPosition;
            _strip.InitializePages();
            _lists = [
                this.FindControl<BrowseCardListBox>("RecommendationCardRows")!,
                this.FindControl<BrowseCardListBox>("PlaylistCardRows")!,
                this.FindControl<BrowseCardListBox>("LibraryCardRows")!
            ];
            DataContextChanged += OnBrowseContextChanged;
            foreach (var list in _lists)
            {
                list.AddHandler(KeyDownEvent, OnBrowseKeyDown, RoutingStrategies.Tunnel);
            }
            AddHandler(ScrollViewer.ScrollChangedEvent, OnBrowseScrollChanged, RoutingStrategies.Bubble);
            _surface.PropertyChanged += OnBrowseSurfaceChanged;
        }

        /// <inheritdoc />
        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == ForceSingleColumnProperty && Bounds.Width > 0 && _observing)
            {
                RefreshBrowseViewport();
            }
            else if (change.Property == BottomFadeBrushProperty && _bottomFade is not null)
            {
                UpdateBottomFadeBrush();
                UpdateBottomFade(FindScrollViewer(ActiveList));
            }
            else if (change.Property == BottomFadeHeightProperty && _bottomFade is not null)
            {
                UpdateBottomFadeSize();
                UpdateBottomFade(FindScrollViewer(ActiveList));
            }
        }

        /// <inheritdoc />
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            ObserveOwner();
            ResumeAfterRotation();
        }

        /// <inheritdoc />
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            if (_browseOwner?.IsChangingResponsiveShell == true)
            {
                SuspendForRotation();
            }
            LayoutUpdated -= RestoreRotationScroll;
            StopObservingOwner();
            base.OnDetachedFromVisualTree(e);
        }

        /// <summary>Preserves the scroll offset before the other shell changes shared card columns.</summary>
        internal void SuspendForRotation()
        {
            LayoutUpdated -= RestoreRotationScroll;
            if (_observing && _rotationScroll is null && _pages[(int)_residentMode] is { } page
                && FindScrollViewer(ActiveList) is { Offset.Y: > 0 } scroller)
            {
                _rotationScroll = (_residentMode, page.NavigationVersion, scroller.Viewport, scroller.Offset);
            }
        }

        /// <summary>Restores the current viewport and its scroll position after the shell becomes visible.</summary>
        internal void ResumeAfterRotation()
        {
            RefreshBrowseViewport();
            if (_rotationScroll is not null)
            {
                LayoutUpdated -= RestoreRotationScroll;
                LayoutUpdated += RestoreRotationScroll;
            }
        }

        private void OnBrowseContextChanged(object? sender, EventArgs e)
        {
            LayoutUpdated -= RestoreRotationScroll;
            _rotationScroll = null;
            StopObservingOwner();
            for (var index = 0; index < _lists.Length; index++)
            {
                _lists[index].ItemsSource = null;
                _presentations[index]?.Dispose();
                _presentations[index] = null;
                _pages[index] = null;
            }
            _browseOwner = DataContext as MainViewModel;
            if (TopLevel.GetTopLevel(this) is not null)
            {
                ObserveOwner();
            }
        }

        private void RestoreRotationScroll(object? sender, EventArgs e)
        {
            if (_rotationScroll is not { } saved || saved.Mode != _residentMode
                || _pages[(int)_residentMode]?.NavigationVersion != saved.Navigation)
            {
                LayoutUpdated -= RestoreRotationScroll;
                _rotationScroll = null;
                return;
            }

            // The other shell can change the shared grid's density while this scroller is detached.
            if (ActiveList.IsEffectivelyVisible && FindScrollViewer(ActiveList) is { Viewport.Height: > 0 } scroller
                && Math.Abs(scroller.Viewport.Width - saved.Viewport.Width) < 1
                && Math.Abs(scroller.Viewport.Height - saved.Viewport.Height) < 1
                && scroller.Extent.Height - scroller.Viewport.Height >= saved.Offset.Y - 1)
            {
                LayoutUpdated -= RestoreRotationScroll;
                _rotationScroll = null;
                scroller.Offset = saved.Offset;
            }
        }

        private void ObserveOwner()
        {
            if (_observing || _browseOwner is not { } owner)
            {
                return;
            }

            _observing = true;
            CardLayout = owner.SelectedCardLayout;
            _residentMode = owner.HomeMode;
            _strip.Navigate(_residentMode, false);
            owner.PropertyChanged += OnBrowseOwnerChanged;
            for (var index = 0; index < _lists.Length; index++)
            {
                var page = owner.GetBrowsePage((HomeBrowseMode)index);
                page.PropertyChanged += OnResidentPageChanged;
                _lists[index].CardLayout = CardLayout;
                if (_presentations[index] is null)
                {
                    _pages[index] = page;
                    _presentations[index] = new BrowseRowsPresentation(owner, page.Rows);
                    _lists[index].ItemsSource = _presentations[index];
                }
                else if (page.NavigationVersion != _navigationOnDetach[index])
                {
                    ResetNavigationOffset(_lists[index]);
                }
            }
            UpdatePageVisibility();
            RefreshBrowseViewport();
            UpdateSkeletonViewport();
            UpdateRecommendationFooter();
        }

        private void StopObservingOwner()
        {
            if (!_observing)
            {
                return;
            }

            _observing = false;
            CancelPlaceholderWarmup();
            ReleaseBrowseTransition();
            _keyboardNavigationVersion++;
            _browseOwner!.PropertyChanged -= OnBrowseOwnerChanged;
            _browseOwner.SetBrowseViewportSize(0, 0);
            for (var index = 0; index < _lists.Length; index++)
            {
                var page = _pages[index]!;
                page.PropertyChanged -= OnResidentPageChanged;
                _navigationOnDetach[index] = page.NavigationVersion;
            }
            _emptyLayer.IsVisible = false;
            _emptyLayer.DataContext = null;
            _skeletonLayer.IsVisible = false;
            _bottomFade.Opacity = 0;
            this.FindControl<BrowseSkeletonView>("BrowseSkeletonSurface")!.ClearPlaceholders();
        }

        private void OnBrowseOwnerChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (_browseOwner is not { } owner)
            {
                return;
            }
            if (e.PropertyName == nameof(MainViewModel.SelectedCardLayout))
            {
                CardLayout = owner.SelectedCardLayout;
                foreach (var list in _lists)
                {
                    list.CardLayout = CardLayout;
                }
                RefreshBrowseViewport();
                UpdateSkeletonViewport();
            }
            else if (e.PropertyName == nameof(MainViewModel.BrowseTransitionVersion))
            {
                RegisterBrowseTransition(owner);
            }
            else if (e.PropertyName is nameof(MainViewModel.IsBrowsePlaceholderVisible) or nameof(MainViewModel.BrowseColumns)
                or nameof(MainViewModel.IsBusy) or nameof(MainViewModel.SelectedAccountLabel))
            {
                UpdatePageVisibility();
                RefreshBrowseViewport();
                UpdateSkeletonViewport();
            }
        }

        private void OnResidentPageChanged(object? sender, PropertyChangedEventArgs e)
        {
            var index = Array.FindIndex(_pages, page => ReferenceEquals(page, sender));
            if (index < 0)
            {
                return;
            }
            if (e.PropertyName == nameof(HomeBrowsePage.NavigationVersion))
            {
                ResetNavigationOffset(_lists[index]);
            }
            if (e.PropertyName == nameof(HomeBrowsePage.IsReady))
            {
                UpdatePageVisibility();
                UpdateSkeletonViewport();
            }
            UpdateRecommendationFooter();
        }

        private void UpdatePageVisibility()
        {
            // The next page can publish readiness before its navigation event captures the outgoing overlay.
            if (!_observing || _browseOwner is not { } owner || owner.HomeMode != _residentMode)
            {
                return;
            }
            var index = (int)_residentMode;
            var placeholder = owner.IsBrowsePlaceholderVisible;
            var prompt = owner.GetBrowseEmptyPrompt();
            for (var listIndex = 0; listIndex < _lists.Length; listIndex++)
            {
                var page = _pages[listIndex];
                var active = listIndex == index;
                // An empty native list still measures the scrollbar lane for the next set of cards.
                var showList = active && prompt is not null ? page?.CardTracks.Count == 0 : page?.IsReady == true;
                _lists[listIndex].IsVisible = showList && !(active && placeholder);
                _lists[listIndex].Focusable = !active || prompt is null;
            }
            if (!Equals(_emptyLayer.DataContext, prompt))
            {
                _emptyLayer.DataContext = prompt;
            }
            _emptyLayer.IsVisible = prompt is not null;
            _skeletonLayer.IsVisible = placeholder;
            UpdateBottomFade(_lists[index].IsVisible && prompt is null ? FindScrollViewer(_lists[index]) : null);
            UpdateOverlayPosition();
        }

        private void UpdateOverlayPosition()
        {
            var overlay = _skeletonLayer.IsVisible ? _skeletonLayer : _emptyLayer;
            if (overlay.IsVisible)
            {
                _overlayMotion.X = _strip.OffsetFor(_residentMode);
                overlay.RenderTransform = _overlayMotion.X == 0 ? null : _overlayMotion;
                overlay.Opacity = _strip.Children[(int)_residentMode].Opacity;
                _emptyLayer.IsHitTestVisible = Math.Abs(_strip.Position - (int)_residentMode) < 0.001;
            }
        }

        private void OnBrowseEmptyActionClicked(object? sender, RoutedEventArgs e)
        {
            if (_browseOwner is { } owner && sender is TKCode.Arc.Button button && ReferenceEquals(button.Command, owner.NewDirectoryCommand)
                && this.FindAncestorOfType<MainView>() is { } host)
            {
                // Let the button start a new music-directory draft before navigation detaches it.
                Dispatcher.UIThread.Post(() =>
                {
                    if (ReferenceEquals(host.DataContext, owner))
                    {
                        host.NavigateToSection(2);
                    }
                }, DispatcherPriority.Input);
            }
        }

        private void UpdateRecommendationFooter()
        {
            _presentations[(int)HomeBrowseMode.Recommendations]?.SetFooterVisible(
                _pages[(int)HomeBrowseMode.Recommendations] is { HasRecommendationPages: true, IsReady: true }
                && (_residentMode != HomeBrowseMode.Recommendations || _surface.TransitionProgress >= 1));
        }

        private void OnBrowseSurfaceChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == MusicSurfaceHost.TransitionProgressProperty && _surface.TransitionProgress is 0 or 1)
            {
                UpdateRecommendationFooter();
            }
        }

        private void RegisterBrowseTransition(MainViewModel owner)
        {
            ReleaseBrowseTransition();
            _keyboardNavigationVersion++;
            var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _transitionCompletion = completed;
            owner.SetBrowseTransitionCompletion(owner.BrowseTransitionVersion, completed.Task);
            var nextMode = owner.HomeMode;
            Task transition;
            if (nextMode != _residentMode)
            {
                // Empty states and loading cards share one overlay. Preserve its painted frame before rebinding it.
                var useLivePages = !owner.CrossfadeBrowseTransition && !_emptyLayer.IsVisible && !_skeletonLayer.IsVisible
                    && (_pages[(int)nextMode]?.IsReady == true && _surface.TransitionUpdate.IsCompleted
                        || !_strip.TransitionUpdate.IsCompleted);
                if (!useLivePages)
                {
                    StartSameSurfaceTransition(owner);
                }
                _residentMode = nextMode;
                _strip.Navigate(nextMode, useLivePages);
                UpdatePageVisibility();
                UpdateSkeletonViewport();
                transition = useLivePages ? _strip.TransitionUpdate : _surface.TransitionUpdate;
            }
            else
            {
                var stripMoving = !_strip.TransitionUpdate.IsCompleted;
                if (!stripMoving || owner.CrossfadeBrowseTransition)
                {
                    StartSameSurfaceTransition(owner);
                    if (stripMoving)
                    {
                        _strip.Navigate(nextMode, false);
                        UpdateOverlayPosition();
                    }
                }
                transition = _strip.TransitionUpdate.IsCompleted ? _surface.TransitionUpdate : _strip.TransitionUpdate;
            }
            _ = transition.ContinueWith(static (task, state) =>
            {
                _ = task.Exception;
                ((TaskCompletionSource)state!).TrySetResult();
            }, completed, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        private void StartSameSurfaceTransition(MainViewModel owner)
        {
            _surface.FadeInPlace = owner.CrossfadeBrowseTransition;
            _surface.SlideDirection = owner.BrowseTransitionDirection;
            _surface.ChangeVersion = owner.BrowseTransitionVersion;
        }

        private void ReleaseBrowseTransition()
        {
            _transitionCompletion?.TrySetResult();
            _transitionCompletion = null;
        }

        private void UpdateSkeletonViewport()
        {
            var skeleton = this.FindControl<BrowseSkeletonView>("BrowseSkeletonSurface")!;
            if (TopLevel.GetTopLevel(this) is not null && _skeletonLayer.IsVisible && _browseOwner is { } owner)
            {
                CancelPlaceholderWarmup();
                skeleton.SetViewport(_browseViewport, owner.BrowseColumns, CardLayout);
            }
            else
            {
                skeleton.ClearPlaceholders();
                QueuePlaceholderWarmup();
            }
        }

        private static void ResetNavigationOffset(ListBox list)
        {
            list.SelectedItem = null;
            if (FindScrollViewer(list) is { } scroll)
            {
                scroll.Offset = default;
            }
        }

        private static ScrollViewer? FindScrollViewer(ListBox list) => list.GetVisualDescendants().OfType<ScrollViewer>()
            .FirstOrDefault(item => ReferenceEquals(item.TemplatedParent, list));

        private void OnBrowseSizeChanged(object? sender, SizeChangedEventArgs e)
        {
            RefreshBrowseViewport();
            UpdateSkeletonViewport();
        }

        private void OnBrowseScrollChanged(object? sender, ScrollChangedEventArgs e)
        {
            if (e.ViewportDelta != default)
            {
                RefreshBrowseViewport();
                UpdateSkeletonViewport();
            }
            else if (e.Source is ScrollViewer viewer && ReferenceEquals(viewer.TemplatedParent, ActiveList))
            {
                UpdateBottomFade(viewer);
            }
        }

        private void RefreshBrowseViewport()
        {
            if (!_observing || _browseOwner is not { } owner || !IsEffectivelyVisible || TopLevel.GetTopLevel(this) is null)
            {
                return;
            }
            var viewer = _skeletonLayer.IsVisible
                ? this.FindControl<ScrollViewer>("BrowseSkeletonScroll")
                : FindScrollViewer(ActiveList);
            var presenter = viewer?.GetVisualDescendants().OfType<ScrollContentPresenter>()
                .FirstOrDefault(control => ReferenceEquals(control.TemplatedParent, viewer));
            if (presenter is not { Bounds.Width: > 0, Bounds.Height: > 0 })
            {
                return;
            }
            _browseViewport = presenter.Bounds.Size;
            UpdateBottomFadeSize();
            UpdateBottomFade(_skeletonLayer.IsVisible ? null : viewer);
            owner.SetBrowseViewportWidth(_browseViewport.Width);
            if (IsBrowseWarmupAllowed)
            {
                owner.SetBrowseViewportSize(_browseViewport.Width, _browseViewport.Height);
            }
        }

        private void UpdateBottomFadeSize()
        {
            _bottomFade.Height = BottomFadeHeight;
            _bottomFadeClip.Rect = new Rect(0, 0, _browseViewport.Width, BottomFadeHeight);
        }

        private void UpdateBottomFade(ScrollViewer? viewer)
        {
            var height = BottomFadeHeight;
            var remaining = height > 0 && BottomFadeBrush is not null && viewer is { IsVisible: true, Viewport.Height: > 0 }
                && ActiveList.IsVisible && !_skeletonLayer.IsVisible && !_emptyLayer.IsVisible
                ? viewer.Extent.Height - viewer.Viewport.Height - viewer.Offset.Y
                : 0;
            _bottomFade.Opacity = remaining > 0 ? Math.Min(remaining / height, 1) : 0;
        }

        private void UpdateBottomFadeBrush()
        {
            if (BottomFadeBrush is not { } brush)
            {
                _bottomFade.Opacity = 0;
                _bottomFade.Background = null;
                return;
            }

            var color = brush.Color;
            _bottomFade.Background = new LinearGradientBrush
            {
                StartPoint = RelativePoint.TopLeft,
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new(Color.FromArgb(0, color.R, color.G, color.B), 0),
                    new(color, .5),
                    new(color, 1)
                }
            }.ToImmutable();
        }

        /// <summary>Selects the exact song in the visible native list and reveals its virtual row in the current layout.</summary>
        internal bool TryRevealPlaybackTrack(MainViewModel owner, MusicTrack target)
        {
            var index = owner.GetLocateTrackIndex(target);
            if (index < 0 || !_observing || !ReferenceEquals(owner, _browseOwner) || _residentMode != owner.HomeMode
                || !ActiveList.IsEffectivelyVisible || !owner.StillLocating(target))
            {
                return false;
            }

            _keyboardNavigationVersion++;
            var row = owner.BrowseRows[index / owner.BrowseColumns];
            owner.SelectedTrack = owner.Tracks[index];
            ActiveList.SelectedItem = row;
            ActiveList.Focus();
            ActiveList.ScrollIntoView(row);
            return true;
        }

        private async void OnBrowseKeyDown(object? sender, KeyEventArgs e)
        {
            if (!ReferenceEquals(sender, ActiveList) || !_strip.TransitionUpdate.IsCompleted
                || _browseOwner is not { } owner || owner.IsBrowsePlaceholderVisible || owner.CardTracks.Count == 0 || e.KeyModifiers != KeyModifiers.None
                || e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End))
            {
                return;
            }
            e.Handled = true;
            var keyboardVersion = ++_keyboardNavigationVersion;
            var index = owner.GetBrowseCardIndex(owner.SelectedBrowseCard);
            var last = owner.CardTracks.Count - 1;
            var target = e.Key switch
            {
                Key.Home => 0,
                Key.End => last,
                Key.Left => index < 0 ? last : Math.Max(0, index - 1),
                Key.Right => index < 0 ? 0 : Math.Min(last, index + 1),
                Key.Up => index < 0 ? last : Math.Max(0, index - owner.BrowseColumns),
                _ => index < 0 ? 0 : Math.Min(last, index + owner.BrowseColumns)
            };
            owner.SelectedBrowseCard = owner.CardTracks[target];
            var row = owner.BrowseRows[target / owner.BrowseColumns];
            var list = ActiveList;
            var presentation = _presentations[(int)_residentMode];
            list.SelectedItem = row;
            list.ScrollIntoView(row);
            if (e.Key == Key.End && presentation?.Footer is { } footer)
            {
                list.ScrollIntoView(footer);
                Dispatcher.UIThread.Post(() =>
                {
                    if (_keyboardNavigationVersion == keyboardVersion && ReferenceEquals(_browseOwner, owner)
                        && ReferenceEquals(presentation.Footer, footer) && TopLevel.GetTopLevel(this) is not null)
                    {
                        var container = list.ContainerFromIndex(presentation.Count - 1);
                        container?.GetVisualDescendants().OfType<TKCode.Arc.Button>()
                            .FirstOrDefault(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled)?.Focus();
                    }
                }, DispatcherPriority.Loaded);
            }
            else
            {
                list.Focus();
            }
            await owner.LoadCoverAsync();
        }
    }
}
