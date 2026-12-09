#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Interactivity;
using MajMusic.Presentation.ViewModels;
using MajMusic.Presentation.Theme;
using MajMusic.Presentation.Diagnostics;
using ArcPage = TKCode.Arc.Mobile.Page;

namespace MajMusic.Presentation.Views
{
    /// <summary>Hosts desktop and touch presentations around the same music workspace and commands.</summary>
    public partial class MainView
    {
        /// <summary>Identifies the shared navigation section independently of the desktop or mobile chrome.</summary>
        public static readonly StyledProperty<int> SelectedSectionIndexProperty = AvaloniaProperty.Register<MainView, int>(
            nameof(SelectedSectionIndex), defaultBindingMode: BindingMode.TwoWay);
        /// <summary>Identifies whether the active presentation uses the touch layout.</summary>
        public static readonly StyledProperty<bool> IsMobileLayoutProperty = AvaloniaProperty.Register<MainView, bool>(nameof(IsMobileLayout));
        /// <summary>Retains the desktop tree constructed by XAML without replacing the current shell.</summary>
        internal Control? DesktopContent { get; set; }
        /// <summary>Retains the touch presentation and its page-local navigation.</summary>
        private MobileMusicView? _mobileContent;
        private Grid? _responsiveHost;
        private bool _useViewportAspectRatio;
        private Thickness? _platformSafeArea;

        /// <summary>Gets or sets the active home, playlists, directories, accounts or settings section.</summary>
        public int SelectedSectionIndex
        {
            get => GetValue(SelectedSectionIndexProperty);
            set => SetValue(SelectedSectionIndexProperty, Math.Clamp(value, 0, 4));
        }
        /// <summary>Gets whether the current viewport displays the touch presentation.</summary>
        public bool IsMobileLayout => GetValue(IsMobileLayoutProperty);

        /// <inheritdoc />
        protected override Size MeasureOverride(Size availableSize)
        {
            if (_useViewportAspectRatio && double.IsFinite(availableSize.Width) && double.IsFinite(availableSize.Height))
            {
                UpdateResponsiveShell(availableSize);
            }
            return base.MeasureOverride(availableSize);
        }

        /// <summary>Registers responsive layout ownership without starting a second workspace or playback service.</summary>
        private void InitializeResponsiveShell(bool useViewportAspectRatio)
        {
            _useViewportAspectRatio = useViewportAspectRatio;
            if (!useViewportAspectRatio)
            {
                SizeChanged += (_, e) => UpdateResponsiveShell(e.NewSize);
            }
            DataContextChanged += OnDesktopDetailsContextChanged;
            DataContextChanged += (_, _) =>
            {
                if (TopLevel.GetTopLevel(this) is not null)
                {
                    UpdateChartViewportOwner(DataContext as MainViewModel);
                }
            };
            AttachedToVisualTree += OnDesktopDetailsAttached;
            AttachedToVisualTree += (_, _) => UpdateChartViewportOwner(DataContext as MainViewModel);
            DetachedFromVisualTree += OnDesktopDetailsDetached;
            DetachedFromVisualTree += (_, _) => UpdateChartViewportOwner(null);
            if (useViewportAspectRatio)
            {
                AttachedToVisualTree += OnResponsiveBackAttached;
                DetachedFromVisualTree += OnResponsiveBackDetached;
            }
        }

        private void RegisterDesktopContent()
        {
            var tabs = this.FindControl<TabControl>("MainTabs")!;
            tabs.SelectionChanged += (_, args) =>
            {
                if (!IsMobileLayout && ReferenceEquals(args.Source, tabs))
                {
                    SelectedSectionIndex = tabs.SelectedIndex;
                }
            };
        }

        /// <inheritdoc />
        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == SelectedSectionIndexProperty)
            {
                TryCloseNavigation();
                if (DataContext is MainViewModel owner)
                {
                    owner.RecordDiagnostic(DiagnosticArea.Navigation, DiagnosticAction.ChangeSection, DiagnosticResult.Succeeded,
                        value: SelectedSectionIndex);
                    if (owner.IsSongDetailsExpanded)
                    {
                        owner.CloseExpandedSongDetailsCommand.Execute(null);
                    }
                }
                if (!IsMobileLayout && DesktopContent is not null && this.FindControl<TabControl>("MainTabs") is { } tabs
                    && tabs.SelectedIndex != SelectedSectionIndex)
                {
                    tabs.SelectedIndex = SelectedSectionIndex;
                }

                if (_mobileContent is not null && _mobileContent.SelectedSectionIndex != SelectedSectionIndex)
                {
                    _mobileContent.SelectedSectionIndex = SelectedSectionIndex;
                }
            }
        }

        /// <summary>Changes page presentation while retaining the current music, queue, search and account state.</summary>
        /// <param name="section">Zero-based home, playlists, directories, accounts or settings section.</param>
        public void NavigateToSection(int section)
        {
            SelectedSectionIndex = section;
        }

        /// <summary>Opens the touch inspector after a card selection; desktop details remain in their fixed sidebar.</summary>
        public void OpenTrackDetails()
        {
            if (IsMobileLayout)
            {
                _mobileContent?.OpenTrackDetails();
            }
        }

        /// <summary>Keeps the layout decision based on the same usable bounds as the active shell.</summary>
        /// <param name="safeArea">The normalized insets for the current native viewport.</param>
        internal void SetResponsiveSafeArea(Thickness safeArea)
        {
            if (_platformSafeArea == safeArea)
            {
                return;
            }

            _platformSafeArea = safeArea;
            ApplyResponsiveSafeArea();
            InvalidateMeasure();
        }

        private void ApplyResponsiveSafeArea()
        {
            if (_platformSafeArea is not { } safeArea)
            {
                return;
            }
            if (IsMobileLayout)
            {
                Padding = default;
                if (_mobileContent?.FindControl<ArcPage>("MobilePage") is { } page)
                {
                    page.UsePlatformSafeArea = false;
                    page.SafeArea = safeArea;
                }
            }
            else
            {
                Padding = DataContext is MainViewModel { IsChartFullscreen: true } ? default : safeArea;
            }
        }

        /// <summary>Selects the active shell using the current viewport and insets.</summary>
        /// <param name="viewport">The current viewport before system insets.</param>
        private void UpdateResponsiveShell(Size viewport)
        {
            var safeArea = _platformSafeArea.GetValueOrDefault();
            var width = viewport.Width - safeArea.Left - safeArea.Right;
            var height = viewport.Height - safeArea.Top - safeArea.Bottom;
            // Avalonia can measure against a 1×1 placeholder before Android supplies its surface bounds.
            if (width <= 1 || height <= 1)
            {
                return;
            }

            var mobile = _useViewportAspectRatio ? width <= height : width < 680;
            var hasShell = Content is not null;
            if (hasShell && (mobile == IsMobileLayout || DataContext is MainViewModel { IsChartFullscreen: true }))
            {
                if (!IsMobileLayout)
                {
                    UpdateDesktopViewportClasses(height);
                }
                return;
            }

            var owner = DataContext as MainViewModel;
            var transfer = _useViewportAspectRatio && hasShell && owner is not null;
            if (hasShell && owner is not null)
            {
                if (owner.IsSeeking)
                {
                    owner.CancelSeek();
                }
                if (!transfer && owner.IsSongDetailsExpanded)
                {
                    owner.IsSongDetailsExpanded = false;
                }
            }

            if (owner is not null)
            {
                owner.IsChangingResponsiveShell = transfer;
            }
            try
            {
                MountResponsiveShell(mobile, height, owner?.IsSongDetailsExpanded == true);
            }
            finally
            {
                if (owner is not null)
                {
                    owner.IsChangingResponsiveShell = false;
                }
            }
        }

        private void MountResponsiveShell(bool mobile, double height, bool expanded)
        {
            if (_useViewportAspectRatio)
            {
                MountResidentShell(mobile, height, expanded);
            }
            else if (mobile)
            {
                var touch = GetMobileContent();
                touch.RestoreDetailDetent(expanded);
                SetValue(IsMobileLayoutProperty, true);
                Content = touch;
            }
            else
            {
                SetValue(IsMobileLayoutProperty, false);
                RestoreDesktopNavigation(expanded);
                Content = DesktopContent!;
            }
            ApplyResponsiveSafeArea();
            RestartDesktopPageWarmup();
            if (!mobile)
            {
                NotifyPageViewports();
            }
        }

        /// <summary>Retains both initialized layouts while measuring and showing only the active one.</summary>
        private void MountResidentShell(bool mobile, double height, bool expanded)
        {
            var host = _responsiveHost ??= new Grid();
            if (mobile)
            {
                if (DesktopContent is not null)
                {
                    this.FindControl<BrowseTracksView>("SongBrowser")!.SuspendForRotation();
                    DesktopContent.IsVisible = false;
                }
                var touch = GetMobileContent();
                touch.RestoreDetailDetent(expanded);
                SetValue(IsMobileLayoutProperty, true);
                touch.IsVisible = true;
                if (!host.Children.Contains(touch))
                {
                    host.Children.Add(touch);
                }
                touch.SetResponsiveActive(true);
            }
            else
            {
                if (_mobileContent is { } touch)
                {
                    touch.SetResponsiveActive(false);
                    touch.IsVisible = false;
                }
                if (DesktopContent is null)
                {
                    InitializeDesktopShell();
                    host.Children.Add(DesktopContent!);
                }
                SetValue(IsMobileLayoutProperty, false);
                RestoreDesktopNavigation(expanded);
                UpdateDesktopViewportClasses(height);
                DesktopContent!.IsVisible = true;
                this.FindControl<BrowseTracksView>("SongBrowser")!.ResumeAfterRotation();
            }
            if (!ReferenceEquals(Content, host))
            {
                Content = host;
            }
        }

        private void RestoreDesktopNavigation(bool expanded)
        {
            this.FindControl<TabControl>("MainTabs")!.SelectedIndex = SelectedSectionIndex;
            this.FindControl<SharedSongCardFlight>("DesktopSongCardFlight")!.MoveTo(expanded);
        }

        private void UpdateDesktopViewportClasses(double height)
        {
            if (_useViewportAspectRatio && DesktopContent is not null)
            {
                SetCompactDesktopChrome(height < 500);
            }
        }

        /// <summary>Connects the touch shell to the existing platform pickers and navigation state once.</summary>
        private MobileMusicView GetMobileContent()
        {
            if (_mobileContent is not null)
            {
                return _mobileContent;
            }

            var mobile = new MobileMusicView { SelectedSectionIndex = SelectedSectionIndex };
            mobile.Bind(DataContextProperty, new Binding(nameof(DataContext)) { Source = this });
            mobile.Bind(MobileMusicView.IsNavigationExpandedProperty,
                new Binding(nameof(IsNavigationExpanded)) { Source = this, Mode = BindingMode.TwoWay });
            mobile.PropertyChanged += (_, change) =>
            {
                if (change.Property == MobileMusicView.SelectedSectionIndexProperty)
                {
                    SelectedSectionIndex = mobile.SelectedSectionIndex;
                }
            };
            mobile.CreateChartRequested += (_, _) => OnCreateLibraryChart(this, new RoutedEventArgs());
            mobile.BrowseDirectoryRequested += (_, _) => OnDirectoryBrowseClicked(this, new RoutedEventArgs());
            mobile.ImportCollectionRequested += (_, _) => OnCollectionImportClicked(this, new RoutedEventArgs());
            mobile.ExportCollectionRequested += (_, _) => OnCollectionExportClicked(this, new RoutedEventArgs());
            return _mobileContent = mobile;
        }
    }
}
