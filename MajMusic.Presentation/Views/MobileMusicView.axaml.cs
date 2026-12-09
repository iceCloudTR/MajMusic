#nullable enable

using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MajMusic.Core.Models;
using MajMusic.Presentation.Theme;
using MajMusic.Presentation.ViewModels;
using TKCode.Arc.Mobile;
using ArcSlider = TKCode.Arc.Slider;

namespace MajMusic.Presentation.Views
{
    /// <summary>Hosts touch-first music pages over the existing workspace and playback commands.</summary>
    public partial class MobileMusicView : UserControl
    {
        /// <summary>Separates an independently opened song sheet from the fixed transport.</summary>
        private const double SongSheetPlayerGap = 6;

        /// <summary>Identifies the active shared section without creating hidden duplicate account editors.</summary>
        public static readonly StyledProperty<int> SelectedSectionIndexProperty = AvaloniaProperty.Register<MobileMusicView, int>(
            nameof(SelectedSectionIndex), 0, defaultBindingMode: BindingMode.TwoWay, coerce: (_, value) => Math.Clamp(value, 0, 4));
        /// <summary>Identifies the transport currently shown at the drawer's visible height.</summary>
        public static readonly DirectProperty<MobileMusicView, ITransportReadout?> DisplayedTransportProperty =
            AvaloniaProperty.RegisterDirect<MobileMusicView, ITransportReadout?>(nameof(DisplayedTransport), view => view.DisplayedTransport);
        private ITransportReadout? _displayedTransport;
        /// <summary>Gets the readout shared by the footer artwork, title, play glyph and timeline.</summary>
        public ITransportReadout? DisplayedTransport => _displayedTransport;
        /// <summary>Names the lazily instantiated section templates in navigation order.</summary>
        private static readonly string[] SectionTemplates = ["MobileHomeTemplate", "MobilePlaylistsTemplate", "MobileDirectoriesTemplate", "MobileAccountsTemplate", "MobileSettingsTemplate"];
        /// <summary>Names the section currently presented in the navigation bar.</summary>
        private static readonly string[] SectionTitles = ["MajMusic", "歌单管理", "本地目录", "账号", "设置"];
        /// <summary>Keeps visited page controls and their local state for this workspace.</summary>
        private readonly Control?[] _sections = new Control?[SectionTemplates.Length];
        /// <summary>Tracks the cached browser even while another section or an expanded drawer covers it.</summary>
        private BrowseTracksView? _homeBrowser;
        /// <summary>Observes browsing changes while this view is attached to its responsive host.</summary>
        private MainViewModel? _owner;
        /// <summary>Prevents restoring a segment selection from issuing another browsing command.</summary>
        private bool _restoringMode;
        /// <summary>Indicates whether this view is the active responsive presentation.</summary>
        private bool _attached;
        private bool _responsiveActive = true;
        /// <summary>Rejects page construction queued for an earlier tab, owner or attachment.</summary>
        private long _sectionPresentationRequest;
        /// <summary>Coalesces browsing input before starting its synchronous surface snapshot.</summary>
        private long _homeModeRequest;
        /// <summary>Owns only a drag that started on the noninteractive part of the bottom player.</summary>
        private IPointer? _miniPlayerPointer;
        /// <summary>Retains the player gesture origin in stable mobile-root coordinates.</summary>
        private Point _miniPlayerGestureStart;
        /// <summary>Retains the exact workspace that owned the player at pointer contact.</summary>
        private MainViewModel? _miniPlayerOwner;
        /// <summary>Retains the actual playing song rather than an unrelated inspector selection.</summary>
        private MusicTrack? _miniPlayerTrack;
        /// <summary>Indicates that the sheet is following this player's upward pull.</summary>
        private bool _miniPlayerDragging;
        /// <summary>Retains the latest actual pointer movement for release velocity.</summary>
        private Point _miniPlayerLastPosition;
        /// <summary>Times the latest actual movement independently of rendering or media I/O.</summary>
        private long _miniPlayerLastMovement;
        /// <summary>Retains vertical pointer velocity in logical pixels per second.</summary>
        private double _miniPlayerVelocityY;
        private readonly RotateTransform _detentRotation = new();
        private ResourceInclude? _joinedDrawerPalette;
        private bool _graphiteDrawer;

        internal (int Revision, Task Sheet, Task Drag, (Task Center, Task Side, Task Tools, Task Difficulty, Task Reader) Panes) ChartMotion =>
            (MobileTrackSheet.MotionRevision, MobileTrackSheet.SheetUpdate, MobileTrackSheet.DragUpdate,
                MobileSongDetails.ChartPaneMotion);

        /// <summary>Initializes the mobile shell and its existing seek gesture boundary.</summary>
        public MobileMusicView()
        {
            InitializeComponent();
            InitializeSectionWarmup();
            var sheet = this.FindControl<InterruptibleSongSheet>("MobileTrackSheet")!;
            sheet.CompactContent = this.FindControl<StackPanel>("MobileSongHeader");
            MobilePlayerSlot.ReadRevealedHeight = () => (MobileAudioReveal.IsVisible ? MobileAudioReveal.DesiredSize.Height : 0)
                + (MobileTimingReveal.IsVisible ? MobileTimingReveal.DesiredSize.Height : 0);
            MobileDetailsViewport.ReadTransition = ReadDrawerDetailsTransition;
            sheet.PropertyChanged += OnSongSheetChanged;
            sheet.PositionChanged += OnDrawerPositionChanged;
            sheet.DragStarted += OnDrawerDragStarted;
            sheet.Settling += OnDrawerSettling;
            sheet.DragStarted += UpdateHomeBrowseWarmup;
            sheet.Settling += UpdateDrawerHomeBrowseWarmup;
            MobileSongDetails.PropertyChanged += (_, change) =>
            {
                if (change.Property == SongDetailsView.IsChartPaneVisibleProperty)
                {
                    UpdateDrawerTransport();
                    UpdateDrawerVideo();
                }
            };
            MobileDetailDetentButton.TemplateApplied += (_, args) =>
            {
                if (args.NameScope.Find<Control>("PART_Icon") is { } icon)
                {
                    icon.RenderTransform = _detentRotation;
                }
            };
            DataContextChanged += OnOwnerChanged;
            SizeChanged += OnMobileSizeChanged;
            MobilePage.PropertyChanged += (_, change) =>
            {
                if (change.Property == TKCode.Arc.Mobile.Page.KeyboardInsetProperty)
                {
                    UpdatePlayerDensity();
                }
            };
            var timeline = this.FindControl<ArcSlider>("MobilePlaybackTimeline")!;
            timeline.AddHandler(PointerPressedEvent, OnSeekPressed, RoutingStrategies.Tunnel, true);
            timeline.AddHandler(PointerReleasedEvent, OnSeekReleased, RoutingStrategies.Bubble, true);
            timeline.AddHandler(KeyDownEvent, OnSeekKeyPressed, RoutingStrategies.Tunnel, true);
            timeline.AddHandler(KeyUpEvent, OnSeekKeyReleased, RoutingStrategies.Bubble, true);
            timeline.LostFocus += OnSeekLostFocus;
            var player = this.FindControl<Border>("MobileMiniPlayer")!;
            player.AddHandler(PointerPressedEvent, OnMiniPlayerPressed, RoutingStrategies.Tunnel, true);
            player.AddHandler(PointerMovedEvent, OnMiniPlayerMoved, RoutingStrategies.Bubble, true);
            player.AddHandler(PointerReleasedEvent, OnMiniPlayerReleased, RoutingStrategies.Bubble, true);
            player.PointerCaptureLost += OnMiniPlayerCaptureLost;
        }

        /// <summary>Retains expanded content until it leaves the viewport and adapts it to short screens.</summary>
        /// <param name="sender">The song sheet.</param>
        /// <param name="e">The changed expanded state or available size.</param>
        private void OnSongSheetChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (sender is not InterruptibleSongSheet sheet)
            {
                return;
            }

            if (e.Property == InterruptibleSongSheet.IsOpenProperty)
            {
                GlassLighting.Find(this)?.SetSheetOpen(sheet.IsOpen);
                if (!sheet.IsOpen)
                {
                    _owner?.InterruptUnopenedChart();
                    MusicContextMenus.Close(MobileMoreSongActions);
                    MusicContextMenus.Close(MobileDetailAddButton);
                }
            }
            var detentChanged = e.Property == InterruptibleSongSheet.IsExpandedProperty;
            if (detentChanged)
            {
                UpdatePlayerExpansion();
            }
            var contentChanged = e.Property == InterruptibleSongSheet.ShowsExpandedContentProperty;
            if (_owner is { } owner)
            {
                if (detentChanged && !sheet.IsExpanded)
                {
                    owner.InterruptUnopenedChart();
                }
                if (detentChanged && sheet.IsExpanded && !owner.IsSongDetailsExpanded && owner.SelectedTrack is not null)
                {
                    _ = owner.OpenDefaultMajViewAsync();
                }
                else if ((detentChanged || contentChanged) && !sheet.IsExpanded && !sheet.ShowsExpandedContent)
                {
                    owner.IsSongDetailsExpanded = false;
                    owner.EndDrawerPreview();
                }
            }
            if (detentChanged || contentChanged)
            {
                UpdateHomeBrowseWarmup();
            }
        }

        /// <summary>Opens the eligible destinations for the inspected track without changing the browsed playlist.</summary>
        private void OnAddToPlaylistClicked(object? sender, RoutedEventArgs e)
        {
            if (DataContext is MainViewModel { SelectedTrack: { } track } owner)
            {
                MusicContextMenus.OpenSongPlaylists(MobileDetailAddButton, owner, track);
            }
        }

        /// <summary>Opens the current playback ordering and repeat options.</summary>
        private void OnMoreSongActionsClicked(object? sender, RoutedEventArgs e)
        {
            if (DataContext is MainViewModel owner)
            {
                MusicContextMenus.OpenPlaybackModes(MobileMoreSongActions, owner,
                    (Avalonia.Media.Geometry)Resources["MobileShuffleIcon"]!, (Avalonia.Media.Geometry)Resources["MobileRepeatIcon"]!);
            }
        }

        /// <summary>Retargets the drawer directly, including while an earlier movement is still in flight.</summary>
        /// <param name="sender">The expand or collapse action.</param>
        /// <param name="e">The click notification.</param>
        private void OnToggleExpandedDetailsClicked(object? sender, RoutedEventArgs e)
        {
            var sheet = this.FindControl<InterruptibleSongSheet>("MobileTrackSheet")!;
            sheet.IsExpanded = !sheet.IsExpanded;
        }

        /// <summary>Gets or sets the visible home, playlists, directories, accounts or settings section.</summary>
        public int SelectedSectionIndex
        {
            get => GetValue(SelectedSectionIndexProperty);
            set => SetValue(SelectedSectionIndexProperty, value);
        }

        /// <summary>Requests the responsive host's existing platform folder picker.</summary>
        public event EventHandler? BrowseDirectoryRequested;
        /// <summary>Requests the responsive host's existing Maj collection import picker.</summary>
        public event EventHandler? ImportCollectionRequested;
        /// <summary>Requests the responsive host's existing Maj collection export picker.</summary>
        public event EventHandler? ExportCollectionRequested;

        /// <summary>Opens a fresh chart or resumes the unsaved chart from the library.</summary>
        public event EventHandler? CreateChartRequested;

        private void OnCreateChartFromLibrary(object? sender, RoutedEventArgs e) =>
            CreateChartRequested?.Invoke(this, EventArgs.Empty);

        /// <summary>Opens the inspected song's cover, metadata and existing music actions.</summary>
        public void OpenTrackDetails()
        {
            if (DataContext is MainViewModel { SelectedTrack: not null })
            {
                UpdateSheetViewport();
                var sheet = this.FindControl<InterruptibleSongSheet>("MobileTrackSheet")!;
                sheet.SetCurrentValue(InterruptibleSongSheet.IsExpandedProperty, false);
                sheet.IsOpen = true;
            }
        }

        /// <summary>Reconciles the detached drawer before attaching it at the new viewport size.</summary>
        /// <param name="expanded">Whether the shared song details are currently expanded.</param>
        internal void RestoreDetailDetent(bool expanded)
        {
            if (expanded)
            {
                MobileTrackSheet.IsExpanded = true;
            }
            else if (MobileTrackSheet.IsExpanded)
            {
                MobileTrackSheet.IsOpen = false;
            }
        }

        /// <summary>Transfers drawer and navigation ownership without detaching the touch controls.</summary>
        internal void SetResponsiveActive(bool active)
        {
            _responsiveActive = active;
            if (active && !_attached && TopLevel.GetTopLevel(this) is not null)
            {
                ActivateShell();
            }
            else if (!active && _attached)
            {
                DeactivateShell(transfer: true);
            }
        }

        /// <inheritdoc />
        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == SelectedSectionIndexProperty && _attached)
            {
                _homeModeRequest++;
                _preparingRequestedSection = false;
                DelaySectionWarmup();
                UpdateHomeBrowseWarmup();
                ReleaseMiniPlayerGesture();
                this.FindControl<InterruptibleSongSheet>("MobileTrackSheet")!.IsOpen = false;
                QueueSectionPresentation();
            }
        }

        /// <inheritdoc />
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            if (_responsiveActive)
            {
                ActivateShell();
            }
        }

        private void ActivateShell()
        {
            _attached = true;
            GlassLighting.Find(this)?.SetSheetOpen(this.FindControl<InterruptibleSongSheet>("MobileTrackSheet")!.IsOpen);
            ConnectBackInput();
            LayoutUpdated += OnMobileLayoutUpdated;
            ObserveOwner();
            PresentSection();
            _homeBrowser?.ResumeAfterRotation();
            UpdateSheetViewport();
            if (_owner is { IsChangingResponsiveShell: true } owner)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (_attached && ReferenceEquals(_owner, owner))
                    {
                        UpdateDrawerVideo();
                    }
                }, DispatcherPriority.Loaded);
            }
        }

        /// <inheritdoc />
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            var transfer = _owner?.IsChangingResponsiveShell == true;
            if (_attached)
            {
                DeactivateShell(transfer);
            }
            else if (!_responsiveActive)
            {
                ReleaseSections();
            }
            base.OnDetachedFromVisualTree(e);
        }

        private void DeactivateShell(bool transfer)
        {
            _attached = false;
            ResetDrawerAudio();
            GlassLighting.Find(this)?.SetSheetOpen(false);
            DisconnectBackInput();
            _sectionPresentationRequest++;
            _homeModeRequest++;
            LayoutUpdated -= OnMobileLayoutUpdated;
            ReleaseMiniPlayerGesture();
            if (transfer)
            {
                ResetSectionWarmup();
                RestoreSectionDrawing();
                _homeBrowser?.SuspendForRotation();
                _homeBrowser?.SetBrowseWarmupAllowed(false);
            }
            else
            {
                ReleaseSections();
            }
            if (_owner is not null)
            {
                _owner.PropertyChanged -= OnOwnerPropertyChanged;
                if (!transfer)
                {
                    _owner.IsSongDetailsExpanded = false;
                    _owner.CancelSeek();
                }
                _owner.EndDrawerPreview();
                _owner.SetDrawerVideoAllowed(null);
                _owner.PreserveEmptyDrawerTransport = false;
                _owner.SetMobileHomeObscured(false);
                _owner = null;
                SetAndRaise(DisplayedTransportProperty, ref _displayedTransport, null);
            }

            if (!transfer)
            {
                MobileTrackSheet.IsOpen = false;
            }
        }

        /// <summary>Transfers the shell's property observer when its responsive host changes workspace.</summary>
        /// <param name="sender">The mobile shell.</param>
        /// <param name="e">The data-context change.</param>
        private void OnOwnerChanged(object? sender, EventArgs e)
        {
            ReleaseMiniPlayerGesture();
            ReleaseSections();
            ObserveOwner();
            if (_attached)
            {
                PresentSection();
            }
        }

        /// <summary>Observes only the currently attached workspace.</summary>
        private void ObserveOwner()
        {
            var previous = _owner;
            if (_owner is not null)
            {
                _owner.PropertyChanged -= OnOwnerPropertyChanged;
                if (!ReferenceEquals(DataContext, _owner))
                {
                    ResetDrawerAudio();
                    _owner.IsSongDetailsExpanded = false;
                    _owner.EndDrawerPreview();
                    _owner.SetDrawerVideoAllowed(null);
                    _owner.PreserveEmptyDrawerTransport = false;
                    _owner.SetMobileHomeObscured(false);
                }
            }

            _owner = _attached ? DataContext as MainViewModel : null;
            if (_owner is not null && !ReferenceEquals(previous, _owner))
            {
                _owner.PreserveEmptyDrawerTransport = true;
                if (!_owner.IsChangingResponsiveShell)
                {
                    _owner.SetDrawerVideoAllowed(false);
                }
            }
            this.FindControl<InterruptibleSongSheet>("MobileTrackSheet")!.IsExpanded = _owner?.IsSongDetailsExpanded == true;
            UpdatePlayerExpansion();
            if (_owner is not null)
            {
                _owner.PropertyChanged += OnOwnerPropertyChanged;
            }
        }

        /// <summary>Builds each visited page once and changes the live surface only after its destination is ready.</summary>
        private void PresentSection()
        {
            _sectionPresentationRequest++;
            var index = SelectedSectionIndex;
            MobileNavbar.Title = SectionTitles[index];
            if (DataContext is not MainViewModel owner)
            {
                return;
            }

            var showingFirstPage = MobileSectionHost.ActivePage is null;
            _restoringMode = true;
            try
            {
                var section = GetOrBuildSection(owner, index);
                var preparing = !showingFirstPage && index != 0 && MobileSectionHost.CanSlide
                    && !MobileSectionHost.IsPrepared(section);
                MobileSectionHost.Present(section, index, preparing);
                if (preparing)
                {
                    PrepareRequestedSection(section);
                }
                if (index == 0)
                {
                    _homeBrowser ??= FindSectionControl<BrowseTracksView>("MobileSongBrowser");
                    RestoreBrowsingMode();
                    var transition = MobileSectionHost.TransitionUpdate;
                    if (!transition.IsCompleted)
                    {
                        _ = ResumeHomeBrowseWarmupAsync(transition);
                    }
                }
                UpdateHomeBrowseWarmup();
            }
            finally
            {
                _restoringMode = false;
            }
            if (showingFirstPage)
            {
                StartSectionWarmupAfterFirstFrame();
            }
            else
            {
                DelaySectionWarmup();
            }
        }

        /// <summary>Builds a section once for both idle preparation and direct navigation.</summary>
        /// <param name="owner">The workspace owned by the active shell.</param>
        /// <param name="index">The destination index in the bottom navigation.</param>
        private Control GetOrBuildSection(MainViewModel owner, int index)
        {
            if (_sections[index] is not { } section)
            {
                var template = (IDataTemplate)Resources[SectionTemplates[index]]!;
                section = template.Build(owner)!;
                section.DataContext = owner;
                _sections[index] = section;
            }
            return section;
        }

        /// <summary>Lets the tab selection render before constructing its next page and drops superseded requests.</summary>
        private void QueueSectionPresentation()
        {
            var request = ++_sectionPresentationRequest;
            var section = SelectedSectionIndex;
            var owner = DataContext;
            Dispatcher.UIThread.Post(() =>
            {
                if (_attached && request == _sectionPresentationRequest && section == SelectedSectionIndex
                    && ReferenceEquals(DataContext, owner))
                {
                    PresentSection();
                }
            }, DispatcherPriority.Background);
        }

        /// <summary>Releases all visited pages together when their workspace or mobile shell goes away.</summary>
        private void ReleaseSections()
        {
            ResetSectionWarmup();
            RestoreSectionDrawing();
            MobileSectionHost.ClearPages();
            _homeBrowser = null;
            foreach (var section in _sections)
            {
                if (section is not null)
                {
                    section.DataContext = null;
                }
            }
            Array.Clear(_sections);
        }

        /// <summary>Prepares hidden cards only when Home is exposed and its entrance has settled.</summary>
        private void UpdateHomeBrowseWarmup()
        {
            var homeExposed = SelectedSectionIndex == 0
                && ReferenceEquals(MobileSectionHost.ActivePage, _sections[0])
                && MobileSectionHost.TransitionUpdate.IsCompleted
                && !MobileTrackSheet.IsDragging && MobileTrackSheet.SheetUpdate.IsCompleted
                && !MobileTrackSheet.IsExpanded && !MobileTrackSheet.ShowsExpandedContent;
            _owner?.SetMobileHomeObscured(!homeExposed);
            _homeBrowser?.SetBrowseWarmupAllowed(homeExposed);
        }

        /// <summary>Resumes optional loading after the current slide without reviving an interrupted section.</summary>
        /// <param name="transition">The specific entrance animation for Home.</param>
        private async Task ResumeHomeBrowseWarmupAsync(Task<bool> transition)
        {
            if (await transition && _attached && ReferenceEquals(MobileSectionHost.TransitionUpdate, transition))
            {
                UpdateHomeBrowseWarmup();
            }
        }

        /// <summary>Adapts the mini player and drawer to the available touch viewport.</summary>
        /// <param name="sender">The touch shell.</param>
        /// <param name="e">The updated touch viewport size.</param>
        private void OnMobileSizeChanged(object? sender, SizeChangedEventArgs e)
        {
            ReleaseMiniPlayerGesture();
            UpdatePlayerDensity();
            UpdateSheetViewport();
        }

        private bool _shortPlayer;

        private void UpdatePlayerDensity() => SetShortPlayerLayout(Bounds.Height is > 0 and < 540 || MobilePage.KeyboardInset > 0);

        private void SetShortPlayerLayout(bool compact)
        {
            if (compact == _shortPlayer) return;
            _shortPlayer = compact;
            MobileNavigationBar.Height = compact ? 44 : 52;
            MobileSongHeader.Margin = new Thickness(8, 0, 8, compact ? 2 : 8);
            MobilePlayerRows.RowDefinitions = new RowDefinitions(compact ? "Auto,Auto,Auto,0,0" : "Auto,Auto,44,Auto,Auto");
            MobilePlayerRows.ColumnDefinitions = new ColumnDefinitions(compact ? "1.3*,*" : "*");
            Grid.SetRow(MobileSeekRow, compact ? 0 : 2);
            Grid.SetColumn(MobileSeekRow, compact ? 1 : 0);
            Grid.SetRow(MobileTimingReveal, compact ? 1 : 3);
            Grid.SetRow(MobileAudioReveal, compact ? 2 : 1);
            MobileDetailCaption.MaxWidth = compact ? 100 : 150;
            MobilePlayerStatus.IsVisible = !compact;
        }

        /// <summary>Keeps the sheet's clipped bottom on the actual navigation bar after safe-area or footer layout changes.</summary>
        /// <param name="sender">The laid-out mobile shell.</param>
        /// <param name="e">The completed layout notification.</param>
        private void OnMobileLayoutUpdated(object? sender, EventArgs e)
        {
            if (MobileTrackSheet.IsOpen || _miniPlayerDragging || !MobileTrackSheet.SheetUpdate.IsCompleted)
            {
                UpdateSheetViewport();
                UpdateDrawerBackdrop();
                UpdateSectionOcclusion();
            }
            PositionPlayerGrabber(GetDrawerLift(MobileTrackSheet.VisiblePanelHeight));
        }

        private (double Progress, bool Expanded, bool Visible)? _appliedDrawerMotion;
        private bool _drawerOnCurrentSong;

        private (double Progress, bool Expanded, bool Visible) ReadDrawerMotion() =>
            (MobileTrackSheet.ExpansionProgress, MobileTrackSheet.IsFullyExpanded, MobileTrackSheet.VisiblePanelHeight > 0);

        private void OnDrawerPositionChanged()
        {
            if (_appliedDrawerMotion != ReadDrawerMotion())
            {
                UpdatePlayerExpansion();
            }
            else
            {
                UpdateDrawerGeometry();
            }
        }

        /// <summary>Updates drawer controls and preview policy when the song or reveal stage changes.</summary>
        private void UpdatePlayerExpansion()
        {
            var sheet = MobileTrackSheet;
            _appliedDrawerMotion = ReadDrawerMotion();
            _drawerOnCurrentSong = _owner is { IsChartFullscreen: false, SelectedTrack: { } selected, MusicTransportTrack: { } music }
                && selected.Id == music.Id;
            ApplyJoinedDrawerPalette(_drawerOnCurrentSong && _owner?.MaterialPreference == SurfaceStyle.Maji);
            UpdateDrawerPreview();
            UpdateDrawerVideo();
            UpdateDrawerTransport();
            UpdateDrawerHeader(sheet.ExpansionProgress, _drawerOnCurrentSong);
            UpdateDrawerGeometry();
        }

        private void UpdateDrawerPreview() =>
            MobileSongDetails.SetDrawerPreview(MobileTrackSheet.ExpansionProgress > 0 && _owner is { IsSongDetailsExpanded: false });

        /// <summary>Moves the card and grip without republishing controls for footer-only layout changes.</summary>
        private void UpdateDrawerGeometry()
        {
            var sheet = MobileTrackSheet;
            var visible = sheet.VisiblePanelHeight;
            var lift = GetDrawerLift(visible);
            PositionPlayerGrabber(lift);
            var joined = _drawerOnCurrentSong && visible > 0;
            MobilePlayerSlot.SetExtension(joined ? lift : 0);
            sheet.SetPlayerJoined(joined);
            UpdateDrawerBackdrop();
            UpdateSectionOcclusion();
        }

        /// <summary>Fades one page-wide backdrop while leaving the player and navigation reachable.</summary>
        private void UpdateDrawerBackdrop()
        {
            var backdrop = MobileDrawerBackdrop;
            var opacity = _owner?.IsChartFullscreen == true ? 0 : MobileTrackSheet.TransitionProgress;
            backdrop.Opacity = opacity;
            backdrop.IsHitTestVisible = opacity > 0;
            if (opacity <= 0)
            {
                backdrop.ClearAperture();
                return;
            }

            var slot = MobilePlayerSlot;
            var viewport = new Rect(backdrop.Bounds.Size);
            if (slot.TranslatePoint(default, backdrop) is not { } origin || viewport.Height <= 0)
            {
                return;
            }
            var player = slot.CardBounds.Translate(new Vector(origin.X, origin.Y));
            var gap = _owner?.MaterialPreference == SurfaceStyle.Maji && !_drawerOnCurrentSong && MobileTrackSheet.VisiblePanelHeight > 0
                ? SongSheetPlayerGap : 0;
            backdrop.SetAperture(viewport, player, MobileMiniPlayer.CornerRadius.TopLeft, gap);
            backdrop.DismissalBounds = viewport.WithHeight(Math.Clamp(player.Bottom + slot.Margin.Bottom, 0, viewport.Height));
        }

        private void OnDrawerBackdropPressed(object? sender, PointerPressedEventArgs e)
        {
            if (MobileTrackSheet is { IsOpen: true, IsDismissible: true } sheet)
            {
                e.Handled = true;
                sheet.SetCurrentValue(InterruptibleSongSheet.IsOpenProperty, false);
            }
        }

        /// <summary>Keeps joined controls readable on the playback card without changing the surrounding page.</summary>
        private void ApplyJoinedDrawerPalette(bool graphite)
        {
            if (_graphiteDrawer == graphite)
            {
                return;
            }
            _graphiteDrawer = graphite;
            var palettes = MobileTrackSheet.Resources.MergedDictionaries;
            if (graphite)
            {
                var source = new Uri("avares://MajMusic.Presentation/Styles/MajiGraphite.axaml");
                _joinedDrawerPalette ??= new ResourceInclude(source) { Source = source };
                palettes.Add(_joinedDrawerPalette);
            }
            else
            {
                palettes.Remove(_joinedDrawerPalette!);
            }
            MobileDrawerTheme.RequestedThemeVariant = graphite ? ThemeVariant.Dark : ThemeVariant.Default;
        }

        private Rect? _visibleSectionBand;
        private RectangleGeometry? _visibleSectionClip;
        private BitmapCache? _coveredSectionCache;

        private void RestoreSectionDrawing()
        {
            _visibleSectionBand = null;
            MobileSectionHost.Opacity = 1;
            MobileSectionHost.Clip = null;
            MobileSectionHost.CacheMode = null;
            if (_homeBrowser is { } browser)
            {
                browser.Opacity = 1;
            }
        }

        private void UpdateSectionOcclusion()
        {
            var section = new Rect(MobileSectionHost.Bounds.Size);
            var covered = MobileTrackSheet.OpaqueBodyBounds(MobileSectionHost, opaquePlayer: _graphiteDrawer).Intersect(section);
            Rect? visible = null;
            if (covered.Width == section.Width && covered.Height > 0)
            {
                if (covered.Top <= section.Top)
                {
                    visible = new Rect(0, covered.Bottom, section.Width, section.Bottom - covered.Bottom);
                }
                else if (covered.Bottom >= section.Bottom)
                {
                    visible = new Rect(0, 0, section.Width, covered.Top);
                }
            }
            if (_visibleSectionBand != visible)
            {
                _visibleSectionBand = visible;
                MobileSectionHost.Opacity = visible is { Height: <= 0 } ? 0 : 1;
                if (visible is { Height: > 0 } band)
                {
                    _visibleSectionClip ??= new RectangleGeometry();
                    _visibleSectionClip.Rect = band;
                    MobileSectionHost.Clip = _visibleSectionClip;
                }
                else
                {
                    MobileSectionHost.Clip = null;
                }
            }
            var browserCovered = false;
            if (_homeBrowser is { } browser)
            {
                browserCovered = SelectedSectionIndex == 0 && covered.Height > 0
                    && browser.TranslatePoint(default, MobileSectionHost) is { } origin
                    && covered.Contains(new Rect(origin, browser.Bounds.Size));
                // Keep any exposed toolbar or footer visible without visiting hidden song cards.
                browser.Opacity = browserCovered ? 0 : 1;
            }
            var cacheBackdrop = MobileTrackSheet.IsFullyExpanded
                || (_owner?.MaterialPreference == SurfaceStyle.Maji && MobileTrackSheet.TransitionProgress > 0);
            if (OperatingSystem.IsAndroid() && cacheBackdrop && visible is null && !browserCovered)
            {
                // Keep the covered page rasterized across the sheet's motion instead of redrawing its cards.
                MobileSectionHost.CacheMode = _coveredSectionCache ??= new BitmapCache { SnapsToDevicePixels = true };
            }
            else if (MobileSectionHost.CacheMode is not null)
            {
                MobileSectionHost.CacheMode = null;
            }
        }

        private void UpdateDrawerVideo()
        {
            if (!_attached || _owner?.IsChangingResponsiveShell == true)
            {
                return;
            }
            var sheet = MobileTrackSheet;
            var enabled = sheet.IsFullyExpanded && MobileSongDetails.IsChartPaneVisible;
            MobileSongDetails.SetDrawerVideo(enabled, sheet.ExpansionProgress);
            _owner?.SetDrawerVideoAllowed(enabled);
        }

        private static double GetDrawerLift(double visible) => visible + SongSheetPlayerGap * Math.Clamp(visible / 12, 0, 1);

        /// <summary>Keeps one grip at the leading edge of the player and drawer throughout the gesture.</summary>
        private void PositionPlayerGrabber(double lift)
        {
            var show = _owner is { IsChartFullscreen: false } owner && (lift > 0 || owner.MusicTransportTrack is not null);
            MobilePlayerGrabber.IsVisible = show;
            MobilePlayerGrabber.Classes.Set("majiGrabber", _owner?.MaterialPreference == SurfaceStyle.Maji);
            if (!show || MobilePlayerSlot.TranslatePoint(default, MobileDrawerOverlay) is not { } playerTop)
            {
                return;
            }

            var grip = (TranslateTransform)MobilePlayerGrabber.RenderTransform!;
            grip.X = playerTop.X + (MobilePlayerSlot.Bounds.Width - MobileDrawerOverlay.Bounds.Width) / 2;
            grip.Y = playerTop.Y - MobilePlayerSlot.UnreservedReveal - lift;
        }

        private void UpdateDrawerTransport()
        {
            var showChart = _owner?.IsChartFullscreen == true ||
                (MobileTrackSheet.ExpansionProgress >= .5 && MobileSongDetails.IsChartPaneVisible);
            var readout = _owner?.ReadDrawerTransport(showChart, _displayedTransport);
            SetAndRaise(DisplayedTransportProperty, ref _displayedTransport, readout);
            MobilePlayerRows.IsHitTestVisible = ReferenceEquals(readout, _owner);
        }

        private double _compactUtilityHeight;

        private (bool Moving, double HeightAdjustment) ReadDrawerDetailsTransition()
        {
            if (MobileTrackSheet.ExpansionProgress <= 0 || _owner?.IsChartFullscreen == true)
            {
                return default;
            }
            if (MobileTrackSheet.IsFullyExpanded)
            {
                return (false, -MobilePlayerSlot.UnreservedReveal);
            }
            var row = MobileSongActions.RowDefinitions[1].Height;
            var header = MobileSongHeader.IsVisible && row.IsAbsolute ? row.Value : 0;
            return (true, header - MobilePlayerSlot.UnreservedReveal - MobileAudioReveal.RemainingHeight - MobileTimingReveal.RemainingHeight);
        }

        /// <summary>Keeps the primary actions anchored and moves the secondary actions between their two slots while faded out.</summary>
        private void UpdateDrawerHeader(double expansion, bool sameSong)
        {
            var compact = 1 - expansion;
            // The inspected song's artwork and its secondary actions share the leading column at full height.
            const double handoff = .68;
            var expandedSlot = sameSong ? expansion >= 1 : expansion >= handoff;
            MobileSongActions.Classes.Set("joined", sameSong && !expandedSlot);
            MobileSongActions.Classes.Set("expanded", expandedSlot);
            _detentRotation.Angle = 180 * expansion;
            var fadingOut = Math.Max(0, 1 - expansion / handoff);
            MobileSongIdentity.Opacity = fadingOut;
            MobileJoinedSourceAudio.Opacity = Math.Max(0, 1 - expansion * 2);
            MobileExpandedMetadata.Opacity = fadingOut;
            MobileSongSecondaryActions.Opacity = sameSong ? 1 : expandedSlot ? (expansion - handoff) / (1 - handoff) : fadingOut;
            MobileSongSecondaryActions.IsHitTestVisible = MobileSongSecondaryActions.Opacity > .2;

            var row = MobileSongActions.RowDefinitions[1];
            if (expansion <= 0)
            {
                row.Height = GridLength.Auto;
                return;
            }
            if (row.Height.IsAuto)
            {
                _compactUtilityHeight = row.ActualHeight;
            }
            row.Height = new GridLength(_compactUtilityHeight * compact);
        }

        /// <summary>Measures from the resting slot so growing the glass does not move the drawer's anchor.</summary>
        private void UpdateSheetViewport()
        {
            var sheet = MobileTrackSheet;
            var player = MobilePlayerSlot;
            if (!_attached || sheet.GetVisualParent() is not Visual overlay || overlay.Bounds.Height <= 0)
            {
                return;
            }
            var inset = 0d;
            var safeTop = 0d;
            var panelGutter = default(Thickness);
            if (_owner?.IsChartFullscreen != true)
            {
                if (player.Bounds.Height <= 0 || player.TranslatePoint(default, overlay) is not { } top || !double.IsFinite(top.Y))
                {
                    return;
                }
                inset = Math.Clamp(overlay.Bounds.Height - top.Y + SongSheetPlayerGap, 0, overlay.Bounds.Height);
                panelGutter = new Thickness(Math.Max(0, top.X), player.Margin.Left,
                    Math.Max(0, overlay.Bounds.Width - top.X - player.Bounds.Width), 0);
                if (MobilePage.TranslatePoint(new Point(0, MobilePage.SafeArea.Top), overlay) is { } contentTop)
                {
                    safeTop = Math.Clamp(contentTop.Y, 0, overlay.Bounds.Height);
                }
            }
            if (Math.Abs(sheet.Margin.Top - safeTop) > 0.1)
            {
                sheet.Margin = new Thickness(sheet.Margin.Left, safeTop, sheet.Margin.Right, sheet.Margin.Bottom);
            }
            if (sheet.PanelGutter != panelGutter)
            {
                sheet.PanelGutter = panelGutter;
            }
            if (Math.Abs(sheet.BottomInset - inset) > 0.1)
            {
                sheet.BottomInset = inset;
            }
            sheet.SetUnreservedFooter(_owner?.IsChartFullscreen == true ? 0 : player.UnreservedReveal);
        }

        /// <summary>Tracks a tap or drag only when it begins on the bottom player's noninteractive information area.</summary>
        /// <param name="sender">The persistent bottom player.</param>
        /// <param name="e">The initial pointer contact.</param>
        private void OnMiniPlayerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (sender is not Border player || !_attached || _miniPlayerPointer is not null || !ReferenceEquals(_displayedTransport, _owner)
                || DataContext is not MainViewModel { IsSongChartPreviewSelected: false, TransportTrack: { } playing } owner
                || e.Pointer.Type == PointerType.Mouse && !e.GetCurrentPoint(player).Properties.IsLeftButtonPressed)
            {
                return;
            }

            for (var source = e.Source as Visual; source is not null && !ReferenceEquals(source, player); source = source.GetVisualParent())
            {
                if (source is Avalonia.Controls.Button or TextBox or ArcSlider or Thumb or ChartSourceStrip)
                {
                    return;
                }
            }

            _miniPlayerGestureStart = e.GetPosition(this);
            _miniPlayerLastPosition = _miniPlayerGestureStart;
            _miniPlayerLastMovement = Stopwatch.GetTimestamp();
            _miniPlayerVelocityY = 0;
            _miniPlayerOwner = owner;
            _miniPlayerTrack = playing;
            _miniPlayerPointer = e.Pointer;
            e.Pointer.Capture(player);
        }

        /// <summary>Lets an upward player pull reveal the current song at the finger's actual position.</summary>
        /// <param name="sender">The persistent bottom player.</param>
        /// <param name="e">The captured pointer movement.</param>
        private async void OnMiniPlayerMoved(object? sender, PointerEventArgs e)
        {
            if (!ReferenceEquals(_miniPlayerPointer, e.Pointer))
            {
                return;
            }

            if (!HasCurrentPlayerGestureOwner())
            {
                ReleaseMiniPlayerGesture();
                return;
            }

            var position = e.GetPosition(this);
            var movement = position - _miniPlayerGestureStart;
            SampleMiniPlayerVelocity(position);
            var started = false;
            var owner = _miniPlayerOwner!;
            var sheet = this.FindControl<InterruptibleSongSheet>("MobileTrackSheet")!;
            if (!_miniPlayerDragging)
            {
                if (movement.Y > 8 || Math.Abs(movement.X) > 8 && Math.Abs(movement.X) > -movement.Y / 1.5)
                {
                    ReleaseMiniPlayerGesture();
                    return;
                }

                if (movement.Y > -6 || -movement.Y < Math.Abs(movement.X) * 1.5)
                {
                    return;
                }

                owner.SelectedTrack = _miniPlayerTrack;
                UpdateSheetViewport();
                if (!sheet.BeginInteractiveOpen())
                {
                    ReleaseMiniPlayerGesture();
                    return;
                }

                _miniPlayerDragging = true;
                started = true;
            }

            e.Handled = true;
            e.PreventGestureRecognition();
            sheet.UpdateInteractiveOpen(-movement.Y);
            if (started)
            {
                await LoadPlayerDetailCoverAsync(owner);
            }
        }

        /// <summary>Settles a following sheet or opens the current song after a short information-area tap.</summary>
        /// <param name="sender">The persistent bottom player.</param>
        /// <param name="e">The pointer release completing the local player gesture.</param>
        private async void OnMiniPlayerReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (!ReferenceEquals(_miniPlayerPointer, e.Pointer))
            {
                return;
            }

            var movement = e.GetPosition(this) - _miniPlayerGestureStart;
            if (!HasCurrentPlayerGestureOwner())
            {
                ReleaseMiniPlayerGesture();
                return;
            }

            var owner = _miniPlayerOwner!;
            var playing = _miniPlayerTrack!;
            if (_miniPlayerDragging)
            {
                SampleMiniPlayerVelocity(e.GetPosition(this));
                var velocity = Stopwatch.GetElapsedTime(_miniPlayerLastMovement).TotalMilliseconds <= 120
                    ? -_miniPlayerVelocityY : 0;
                var sheet = this.FindControl<InterruptibleSongSheet>("MobileTrackSheet")!;
                sheet.UpdateInteractiveOpen(-movement.Y);
                sheet.EndInteractiveOpen(velocity, reachedUpperHalf: e.GetPosition(this).Y <= Bounds.Height * 0.5);
                if (!sheet.IsExpanded && !sheet.ShowsExpandedContent)
                {
                    owner.EndDrawerPreview();
                }
                _miniPlayerDragging = false;
                ReleaseMiniPlayerGesture();
                e.Handled = true;
                e.PreventGestureRecognition();
                return;
            }

            var isTap = Math.Abs(movement.X) <= 8 && Math.Abs(movement.Y) <= 8;
            var isUpwardSwipe = movement.Y <= -8 && -movement.Y >= Math.Abs(movement.X) * 1.5;
            ReleaseMiniPlayerGesture();
            if (!isTap && !isUpwardSwipe)
            {
                return;
            }

            e.Handled = true;
            owner.SelectedTrack = playing;
            OpenTrackDetails();
            await LoadPlayerDetailCoverAsync(owner);
        }

        /// <summary>Loads artwork once when a tap or recognized pull begins, without delaying pointer movement.</summary>
        /// <param name="owner">The workspace whose playing song is being inspected.</param>
        /// <returns>The observed cover request.</returns>
        private static async Task LoadPlayerDetailCoverAsync(MainViewModel owner)
        {
            try
            {
                await owner.LoadCoverAsync();
            }
            catch (OperationCanceledException)
            {
                // A changed selection or application shutdown superseded the inspector artwork.
            }
            catch (Exception exception)
            {
                owner.ReportError(exception);
            }
        }

        /// <summary>Forgets an interrupted player-only pointer gesture.</summary>
        /// <param name="sender">The bottom player losing pointer capture.</param>
        /// <param name="e">The capture-loss notification.</param>
        private void OnMiniPlayerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
        {
            if (ReferenceEquals(_miniPlayerPointer, e.Pointer))
            {
                ReleaseMiniPlayerGesture();
            }
        }

        /// <summary>Rejects a pull whose playing song or workspace changed before release.</summary>
        /// <returns>Whether the captured player still belongs to the same actual playback owner.</returns>
        private bool HasCurrentPlayerGestureOwner()
        {
            return ReferenceEquals(DataContext, _miniPlayerOwner) && _miniPlayerTrack is { } captured &&
                _miniPlayerOwner?.TransportTrack is { } current && current.Id == captured.Id &&
                current.EndpointId == captured.EndpointId && current.SourceId == captured.SourceId &&
                current.Revision == captured.Revision;
        }

        /// <summary>Samples only actual vertical movement so a stationary release does not erase a recent flick.</summary>
        /// <param name="position">The pointer position in stable mobile-root coordinates.</param>
        private void SampleMiniPlayerVelocity(Point position)
        {
            var distance = position.Y - _miniPlayerLastPosition.Y;
            if (Math.Abs(distance) > 0.001)
            {
                var now = Stopwatch.GetTimestamp();
                var elapsed = Stopwatch.GetElapsedTime(_miniPlayerLastMovement, now).TotalSeconds;
                if (elapsed > 0)
                {
                    _miniPlayerVelocityY = distance / elapsed;
                }

                _miniPlayerLastPosition = position;
                _miniPlayerLastMovement = now;
            }
        }

        /// <summary>Releases the local player gesture without stealing a browser or slider pointer.</summary>
        private void ReleaseMiniPlayerGesture()
        {
            var pointer = _miniPlayerPointer;
            _miniPlayerPointer = null;
            var dragging = _miniPlayerDragging;
            _miniPlayerDragging = false;
            _miniPlayerOwner = null;
            _miniPlayerTrack = null;
            if (dragging)
            {
                this.FindControl<InterruptibleSongSheet>("MobileTrackSheet")?.EndInteractiveOpen(0, true);
                _owner?.EndDrawerPreview();
            }

            if (pointer is not null && pointer.Captured == this.FindControl<Border>("MobileMiniPlayer"))
            {
                pointer.Capture(null);
            }
        }

        /// <summary>Finds a named control within the currently presented page template.</summary>
        /// <typeparam name="T">The expected section control.</typeparam>
        /// <param name="name">The template-local name.</param>
        /// <returns>The current page's matching control, or null on another page.</returns>
        private T? FindSectionControl<T>(string name) where T : Control
        {
            return MobileSectionHost.ActivePage is { } section
                ? section.GetVisualDescendants().OfType<T>().FirstOrDefault(control => control.Name == name) : null;
        }

        /// <summary>Updates the selected browsing mode after existing commands finish without rebuilding the page.</summary>
        /// <param name="sender">The shared view model.</param>
        /// <param name="e">The changed property.</param>
        private void OnOwnerPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.IsPlaying) && MobileTrackSheet.IsDragging && sender is MainViewModel playingOwner)
            {
                PauseDrawerAudio(playingOwner);
            }
            if (e.PropertyName is nameof(MainViewModel.SelectedTrack) or nameof(MainViewModel.MusicTransportTrack)
                or nameof(MainViewModel.IsSongChartPreviewSelected) or nameof(MainViewModel.IsChartFullscreen)
                or nameof(MainViewModel.MaterialPreference))
            {
                UpdatePlayerExpansion();
            }
            if (_miniPlayerPointer is not null && e.PropertyName == nameof(MainViewModel.PlaybackTitle) &&
                !HasCurrentPlayerGestureOwner())
            {
                ReleaseMiniPlayerGesture();
            }

            if (e.PropertyName == nameof(MainViewModel.IsChartFullscreen) && sender is MainViewModel practice)
            {
                MobileTrackSheet.SetPracticeFullscreen(practice.IsChartFullscreen);
                UpdateSheetViewport();
            }
            if (e.PropertyName == nameof(MainViewModel.HomeMode))
            {
                RestoreBrowsingMode();
            }
            else if (e.PropertyName == nameof(MainViewModel.IsSongDetailsExpanded) && sender is MainViewModel owner)
            {
                if (!owner.IsSongDetailsExpanded && owner.SelectedTrack is null)
                {
                    MobileTrackSheet.IsOpen = false;
                }
                else
                {
                    MobileTrackSheet.IsExpanded = owner.IsSongDetailsExpanded;
                }
                UpdateDrawerPreview();
            }
        }

        /// <summary>Projects the shared browsing mode into the mobile segments and search action.</summary>
        private void RestoreBrowsingMode()
        {
            if (DataContext is not MainViewModel owner)
            {
                return;
            }

            var restoring = _restoringMode;
            _restoringMode = true;
            try
            {
                if (FindSectionControl<Segmented>("MobileHomeModes") is { } modes)
                {
                    modes.SelectedIndex = (int)owner.HomeMode;
                }

            }
            finally
            {
                _restoringMode = restoring;
            }
        }

        /// <summary>Changes browsing through the same observed commands as the desktop segments.</summary>
        /// <param name="sender">The mobile mode selector.</param>
        /// <param name="e">The selected mode.</param>
        private void OnHomeModeChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (!_restoringMode && e.AddedItems.Count > 0 && ReferenceEquals(e.Source, sender) && sender is Segmented modes)
            {
                QueueHomeModeChange(modes);
            }
        }

        /// <summary>Leaves search when the current browsing segment is tapped again.</summary>
        /// <param name="sender">The home mode selector.</param>
        /// <param name="e">The completed pointer gesture.</param>
        private void OnHomeModePointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (DataContext is MainViewModel { IsSearchExpanded: true } && sender is Segmented modes
                && (e.InitialPressMouseButton == MouseButton.Left || e.Pointer.Type is PointerType.Touch or PointerType.Pen)
                && modes.ContainerFromIndex(modes.SelectedIndex) is { } segment && e.Source is Visual hit
                && (ReferenceEquals(segment, hit) || hit.GetVisualAncestors().Contains(segment)))
            {
                QueueHomeModeChange(modes);
            }
        }

        /// <summary>Leaves search when the current browsing segment is activated by keyboard.</summary>
        /// <param name="sender">The home mode selector.</param>
        /// <param name="e">The segment activation key.</param>
        private void OnHomeModeKeyDown(object? sender, KeyEventArgs e)
        {
            if (DataContext is MainViewModel { IsSearchExpanded: true } && sender is Segmented modes
                && e.KeyModifiers == KeyModifiers.None && e.Key is Key.Enter or Key.Space)
            {
                QueueHomeModeChange(modes);
                e.Handled = true;
            }
        }

        /// <summary>Coalesces queued input before invoking the existing browsing command.</summary>
        /// <param name="modes">The active mobile home mode selector.</param>
        private void QueueHomeModeChange(Segmented modes)
        {
            if (DataContext is not MainViewModel owner || modes.SelectedIndex < 0
                || modes.SelectedIndex == (int)owner.HomeMode && !owner.IsSearchExpanded)
            {
                return;
            }

            var mode = (HomeBrowseMode)modes.SelectedIndex;
            var request = ++_homeModeRequest;
            Dispatcher.UIThread.Post(() =>
            {
                if (!_attached || !modes.IsLoaded || request != _homeModeRequest || SelectedSectionIndex != 0
                    || !ReferenceEquals(DataContext, owner) || modes.SelectedIndex != (int)mode)
                {
                    return;
                }

                var command = mode switch
                {
                    HomeBrowseMode.Playlists => owner.ShowPlaylistsModeCommand,
                    HomeBrowseMode.Library => owner.ShowLibraryModeCommand,
                    _ => owner.ShowRecommendationsModeCommand
                };
                if (command.CanExecute(null))
                {
                    command.Execute(null);
                }
            }, DispatcherPriority.Background);
        }

        /// <summary>Opens or exits progressive search while preserving the shared search behavior.</summary>
        /// <param name="sender">The navbar search action.</param>
        /// <param name="e">The click notification.</param>
        private void OnSearchClicked(object? sender, RoutedEventArgs e)
        {
            if (DataContext is MainViewModel owner)
            {
                var opening = !owner.IsSearchExpanded;
                var command = opening ? owner.BeginSearchCommand : owner.CancelSearchCommand;
                if (command.CanExecute(null))
                {
                    command.Execute(null);
                    if (opening)
                    {
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (ReferenceEquals(DataContext, owner) && owner.IsSearchExpanded)
                            {
                                FindSectionControl<Searchbar>("MobileSearchBox")?.Focus();
                            }
                        }, DispatcherPriority.Input);
                    }
                }
            }
        }

        /// <summary>Returns to the home browser after opening the selected playlist.</summary>
        /// <param name="sender">The playlist open action.</param>
        /// <param name="e">The click notification.</param>
        private void OnOpenPlaylistClicked(object? sender, RoutedEventArgs e)
        {
            SelectedSectionIndex = 0;
        }

        /// <summary>Explicitly plays the inspected song even when a different queue owner is paused.</summary>
        /// <param name="sender">The inspected song's play action.</param>
        /// <param name="e">The click notification.</param>
        private async void OnPlaySelectedClicked(object? sender, RoutedEventArgs e)
        {
            if (DataContext is MainViewModel owner)
            {
                this.FindControl<InterruptibleSongSheet>("MobileTrackSheet")!.IsOpen = false;
                await owner.PlaySelectedAsync();
            }
        }

        /// <summary>Persists only actual saved-account choices in the currently instantiated card.</summary>
        /// <param name="sender">The selected source's account picker.</param>
        /// <param name="e">The added and removed account choices.</param>
        private void OnSavedAccountSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (sender is Control { DataContext: EndpointCardViewModel owner } && e.AddedItems.OfType<SavedAccountOption>().Any()
                && owner.SelectAccountCommand.CanExecute(null))
            {
                owner.SelectAccountCommand.Execute(null);
            }
        }

        /// <summary>Requests the host's existing folder picker without duplicating import logic.</summary>
        /// <param name="sender">The folder browse action.</param>
        /// <param name="e">The click notification.</param>
        private void OnDirectoryBrowseClicked(object? sender, RoutedEventArgs e)
        {
            BrowseDirectoryRequested?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Requests the host's existing collection import picker.</summary>
        /// <param name="sender">The import action.</param>
        /// <param name="e">The click notification.</param>
        private void OnCollectionImportClicked(object? sender, RoutedEventArgs e)
        {
            ImportCollectionRequested?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Requests the host's existing collection export picker.</summary>
        /// <param name="sender">The export action.</param>
        /// <param name="e">The click notification.</param>
        private void OnCollectionExportClicked(object? sender, RoutedEventArgs e)
        {
            ExportCollectionRequested?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Begins the existing seek preview before the slider changes its value.</summary>
        /// <param name="sender">The seek slider.</param>
        /// <param name="e">The pointer press.</param>
        private void OnSeekPressed(object? sender, PointerPressedEventArgs e)
        {
            if (DataContext is MainViewModel owner && (e.Pointer.Type is PointerType.Touch or PointerType.Pen
                || e.GetCurrentPoint(this).Properties.IsLeftButtonPressed))
            {
                owner.BeginSeek();
            }
        }

        /// <summary>Commits the existing seek after the slider processes the pointer release.</summary>
        /// <param name="sender">The seek slider.</param>
        /// <param name="e">The pointer release.</param>
        private async void OnSeekReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (DataContext is MainViewModel owner && (e.InitialPressMouseButton == MouseButton.Left || e.Pointer.Type is PointerType.Touch or PointerType.Pen))
            {
                await owner.CommitSeekAsync();
            }
        }

        /// <summary>Preserves the existing keyboard preview and cancellation behavior.</summary>
        /// <param name="sender">The seek slider.</param>
        /// <param name="e">The keyboard press.</param>
        private void OnSeekKeyPressed(object? sender, KeyEventArgs e)
        {
            if (DataContext is MainViewModel owner)
            {
                if (e.Key == Key.Escape && owner.IsSeeking)
                {
                    owner.CancelSeek();
                    e.Handled = true;
                }
                else if (IsSeekKey(e.Key) && e.KeyModifiers == KeyModifiers.None)
                {
                    if (owner.BeginSeek(keepPlayingOnCommit: true))
                    {
                        var target = e.Key switch
                        {
                            Key.Home => 0,
                            Key.End => owner.DurationSeconds,
                            Key.Left or Key.Down => owner.PositionSeconds - 5,
                            Key.Right or Key.Up => owner.PositionSeconds + 5,
                            Key.PageDown => owner.PositionSeconds - 15,
                            _ => owner.PositionSeconds + 15
                        };
                        owner.PositionSeconds = Math.Clamp(target, 0, owner.DurationSeconds);
                        if (sender is RangeBase slider)
                        {
                            slider.SetCurrentValue(RangeBase.ValueProperty, owner.PositionSeconds);
                        }
                    }

                    e.Handled = true;
                }
            }
        }

        /// <summary>Commits the completed seek navigation key.</summary>
        /// <param name="sender">The seek slider.</param>
        /// <param name="e">The keyboard release.</param>
        private async void OnSeekKeyReleased(object? sender, KeyEventArgs e)
        {
            if (IsSeekKey(e.Key) && DataContext is MainViewModel owner)
            {
                await owner.CommitSeekAsync();
            }
        }

        /// <summary>Discards an unfinished seek when the input focus leaves the player.</summary>
        /// <param name="sender">The seek slider.</param>
        /// <param name="e">The focus notification.</param>
        private void OnSeekLostFocus(object? sender, RoutedEventArgs e)
        {
            if (DataContext is MainViewModel { IsSeeking: true } owner)
            {
                owner.CancelSeek();
            }
        }

        /// <summary>Identifies the keyboard keys participating in a seek gesture.</summary>
        /// <param name="key">The input key.</param>
        /// <returns>Whether the key may change the timeline value.</returns>
        private static bool IsSeekKey(Key key)
        {
            return key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown;
        }
    }
}
