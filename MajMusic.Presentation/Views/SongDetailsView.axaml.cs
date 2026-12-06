#nullable enable

using System.Globalization;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Data.Converters;
using MajMusic.Presentation.ViewModels;
using TKCode.Arc;

namespace MajMusic.Presentation.Views
{
    /// <summary>Hosts the mobile overview, discussion and chart panes below the song header.</summary>
    public partial class SongDetailsView : UserControl
    {
        /// <summary>Indicates that the full source reader has taken over from the player's single-line strip.</summary>
        public static readonly DirectProperty<SongDetailsView, bool> IsChartSourceOpenProperty =
            AvaloniaProperty.RegisterDirect<SongDetailsView, bool>(nameof(IsChartSourceOpen), view => view.IsChartSourceOpen);
        /// <summary>Identifies the visible chart tab throughout a drawer transition.</summary>
        public static readonly DirectProperty<SongDetailsView, bool> IsChartPaneVisibleProperty =
            AvaloniaProperty.RegisterDirect<SongDetailsView, bool>(nameof(IsChartPaneVisible), view => view.IsChartPaneVisible);

        /// <summary>Observes only the attached detail owner's social availability.</summary>
        private MainViewModel? _owner;
        private readonly SongPreviewTabs _tabs;
        private bool _sourceOpen;
        private bool _editingInPane;
        private bool _drawerPreview;
        private bool _chartPaneVisible;

        /// <summary>Whether the moving drawer currently presents the chart, including before a drag commits.</summary>
        public bool IsChartPaneVisible => _chartPaneVisible;

        internal void SetDrawerVideo(bool enabled, double expansion) => ChartPreviewHost.SetDrawerVideo(enabled, expansion);

        internal (Task Center, Task Side, Task Tools, Task Difficulty, Task Reader) ChartPaneMotion =>
            (MobileDetailsPaneMotion.TransitionUpdate, Task.CompletedTask, MobileSourceActionMotion.TransitionUpdate,
                ChartPreviewHost.DifficultyUpdate, (MobileSourceHost.Child as ChartSourcePane)?.DifficultyUpdate ?? Task.CompletedTask);

        /// <summary>Whether this sheet's source reader is open.</summary>
        public bool IsChartSourceOpen => _sourceOpen;

        /// <summary>Reveals the destination stage while the finger still owns the drawer.</summary>
        internal void SetDrawerPreview(bool preview)
        {
            if (_drawerPreview == preview)
            {
                return;
            }
            _drawerPreview = preview;
            _tabs.SetDrawerPreview(preview);
            UpdatePaneVisibility();
        }

        /// <summary>Creates the expanded content without requesting social data or starting playback.</summary>
        public SongDetailsView()
        {
            InitializeComponent();
            _tabs = this.FindControl<SongPreviewTabs>("SongPreviewSegments")!;
            _tabs.SelectionChanged += OnDetailsTabSelectionChanged;
            DataContextChanged += OnOwnerChanged;
            SizeChanged += (_, e) =>
            {
                var compact = e.NewSize.Height is > 0 and < 280;
                Classes.Set("compactComposer", compact);
                _tabs.SetCompactHeight(compact);
            };
            ChartWorkspace.SizeChanged += (_, _) => ArrangeChartSource();
            UpdatePaneVisibility();
        }

        private void OnSourceToggle(object? sender, RoutedEventArgs e)
        {
            SetSourceOpen(!_sourceOpen);
        }

        internal bool TryCloseChartSource()
        {
            if (!_sourceOpen || !MobileSourceHost.IsVisible)
            {
                return false;
            }
            SetSourceOpen(false);
            return true;
        }

        private void SetSourceOpen(bool open)
        {
            if (_sourceOpen != open && ChartWorkspace.IsVisible && CanAnimatePanes)
            {
                MobileDetailsPaneMotion.Start(open);
                MobileSourceActionMotion.Start(open);
            }
            SetAndRaise(IsChartSourceOpenProperty, ref _sourceOpen, open);
            ArrangeChartSource();
        }

        private void ArrangeChartSource()
        {
            var showSource = _sourceOpen && ChartWorkspace.IsVisible && _owner?.IsChartFullscreen != true;
            var size = ChartWorkspace.Bounds.Size;
            var sideBySide = showSource && size.Width >= 580;
            var stacked = showSource && !sideBySide && size.Height >= 220;
            if (showSource)
            {
                MobileSourceHost.Child ??= new ChartSourcePane();
            }

            MobileSourceHost.IsVisible = showSource;
            // Spanning the unused divisions preserves the user's star proportions across rotations and closing the reader.
            Grid.SetRowSpan(ChartPreviewHost, stacked ? 1 : 3);
            Grid.SetColumnSpan(ChartPreviewHost, sideBySide ? 1 : 3);
            Grid.SetColumn(MobileSourceHost, sideBySide ? 2 : 0);
            Grid.SetRow(MobileSourceHost, stacked ? 2 : 0);
            Grid.SetRowSpan(MobileSourceHost, stacked ? 1 : 3);
            Grid.SetColumnSpan(MobileSourceHost, sideBySide ? 1 : 3);

            var rows = ChartWorkspace.RowDefinitions;
            var columns = ChartWorkspace.ColumnDefinitions;
            rows[0].MinHeight = stacked ? Math.Min(156, size.Height * 0.50) : 0;
            rows[2].MinHeight = stacked ? Math.Min(104, size.Height * 0.36) : 0;
            columns[0].MinWidth = sideBySide ? 220 : 0;
            columns[2].MinWidth = sideBySide ? 180 : 0;
            MobileSourceDivider.IsVisible = sideBySide || stacked;
            MobileSourceDivider.Classes.Set("sideBySide", sideBySide);
            MobileSourceDivider.ResizeDirection = sideBySide ? GridResizeDirection.Columns : GridResizeDirection.Rows;
            Grid.SetRow(MobileSourceDivider, stacked ? 1 : 0);
            Grid.SetColumn(MobileSourceDivider, sideBySide ? 1 : 0);
            Grid.SetRowSpan(MobileSourceDivider, stacked ? 1 : 3);
            Grid.SetColumnSpan(MobileSourceDivider, sideBySide ? 1 : 3);
            // With the keyboard open the reader gets the viewport; the live playfield keeps its session.
            var showChart = !showSource || sideBySide || stacked;
            ChartPreviewHost.Opacity = showChart ? 1 : 0;
            ChartPreviewHost.IsHitTestVisible = showChart;
            ChartPreviewHost.IsEnabled = showChart;
        }

        /// <summary>Gives discussions and the chart area the available height while metadata retains its artwork summary.</summary>
        /// <param name="sender">The detail content tabs.</param>
        /// <param name="e">The selected detail pane.</param>
        private void OnDetailsTabSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (ReferenceEquals(e.Source, _tabs))
            {
                if (CanAnimatePanes && _owner?.IsSongChartPreviewSelected == false && !ChartWorkspace.IsVisible
                    && e.RemovedItems.Count == 1 && e.RemovedItems[0] is SegmentedOption { Value: -1 or 0 }
                    && _tabs.SelectedValue is -1 or 0)
                {
                    var toComments = _tabs.SelectedValue is 0;
                    if (toComments != SongCommentsLayout.IsVisible)
                    {
                        MobileDetailsPaneMotion.Start(toComments);
                    }
                }
                UpdatePaneVisibility();
            }
        }

        private void UpdatePaneVisibility()
        {
            // The stage creates its native surface only after the view model commits the chart session.
            var chart = _drawerPreview || _owner?.IsSongChartPreviewSelected == true;
            SetAndRaise(IsChartPaneVisibleProperty, ref _chartPaneVisible, chart);
            var comments = !chart && _owner?.IsSongSocialVisible == true && _tabs.SelectedValue is 0;
            SongOverviewPane.IsVisible = !chart && !comments;
            SongCommentsLayout.IsVisible = comments;
            ChartWorkspace.IsVisible = chart;
            ChartPreviewHost.AllowDrawerScore = chart;
            ChartPreviewHost.IsVisible = chart;
            MobileSourceActionMotion.IsVisible = chart || _owner?.MajViewDifficulties.Count > 0;
            MobileSourceToggle.IsVisible = chart;
            var editing = !_drawerPreview && chart && _owner?.IsChartSourceEditing == true;
            SetSourceOpen(chart && (_sourceOpen || editing && !_editingInPane));
            _editingInPane = editing;
        }

        /// <inheritdoc />
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            ObserveOwner(DataContext as MainViewModel);
        }

        /// <inheritdoc />
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            ObserveOwner(null);
            base.OnDetachedFromVisualTree(e);
        }

        /// <summary>Rebinds social availability when an existing content view receives another workspace.</summary>
        /// <param name="sender">The detail view.</param>
        /// <param name="e">The changed context.</param>
        private void OnOwnerChanged(object? sender, EventArgs e)
        {
            if (TopLevel.GetTopLevel(this) is not null)
            {
                ObserveOwner(DataContext as MainViewModel);
            }
        }

        /// <summary>Prevents a hidden social tab from retaining active controls for an offline or local selection.</summary>
        /// <param name="owner">The currently attached workspace, or null on detach.</param>
        private void ObserveOwner(MainViewModel? owner)
        {
            if (ReferenceEquals(_owner, owner))
            {
                return;
            }
            if (_owner is not null)
            {
                _owner.ChartTabChanging -= OnChartTabChanging;
                _owner.PropertyChanged -= OnSocialAvailabilityChanged;
            }
            SettlePaneMotion();
            SetDrawerPreview(false);
            _owner = owner;
            if (_owner is not null)
            {
                _owner.ChartTabChanging += OnChartTabChanging;
                _owner.PropertyChanged += OnSocialAvailabilityChanged;
            }
            UpdatePaneVisibility();
        }

        /// <summary>Captures the lower pane and its toolbar before the preview changes session.</summary>
        /// <param name="chart">Whether the destination is a chart difficulty.</param>
        private void OnChartTabChanging(bool chart)
        {
            if (CanAnimatePanes)
            {
                MobileDetailsPaneMotion.Start(chart);
                MobileSourceActionMotion.Start(chart);
            }
        }

        private bool CanAnimatePanes => IsEffectivelyVisible && _owner is { IsSongDetailsExpanded: true, IsChartFullscreen: false };

        /// <summary>Releases the outgoing image when the sheet closes or the viewport changes to fullscreen.</summary>
        private void SettlePaneMotion()
        {
            MobileDetailsPaneMotion.Settle();
            MobileSourceActionMotion.Settle();
        }

        /// <summary>Returns to ordinary metadata when social actions stop belonging to the selected song.</summary>
        /// <param name="sender">The current workspace.</param>
        /// <param name="e">The changed social or selection property.</param>
        private void OnSocialAvailabilityChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.IsChartFullscreen)
                || e.PropertyName == nameof(MainViewModel.IsSongDetailsExpanded) && _owner?.IsSongDetailsExpanded == false)
            {
                SettlePaneMotion();
            }
            if (e.PropertyName is nameof(MainViewModel.IsSongChartPreviewSelected)
                or nameof(MainViewModel.IsSongSocialVisible) or nameof(MainViewModel.IsChartFullscreen)
                or nameof(MainViewModel.IsChartSourceEditing) or nameof(MainViewModel.MajViewDifficulties))
            {
                UpdatePaneVisibility();
            }
        }
    }

    /// <summary>Preserves visible thread depth while bounding indentation on narrow screens.</summary>
    public sealed class CommentIndentConverter : IValueConverter
    {
        /// <inheritdoc />
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            return new Thickness(value is int depth ? Math.Clamp(depth, 0, 3) * 12 : 0, 0, 0, 0);
        }

        /// <inheritdoc />
        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            throw new NotSupportedException("Thread indentation is one-way.");
        }
    }
}
