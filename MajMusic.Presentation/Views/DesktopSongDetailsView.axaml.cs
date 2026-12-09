#nullable enable

using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MajMusic.Presentation.ViewModels;

namespace MajMusic.Presentation.Views
{
    /// <summary>Uses simultaneous artwork, discussion and composer columns while the original song card moves into its left slot.</summary>
    public partial class DesktopSongDetailsView : UserControl
    {
        private MainViewModel? _owner;
        private bool _showChartCompanion;
        private IPointer? _resizePointer;
        private Border? _resizeGrip;
        private double _resizeOriginX;
        private double _resizeOriginWidth;
        private TaskCompletionSource? _resizeUpdate;

        /// <summary>Creates the desktop panes without opening another player or submitting source interactions.</summary>
        public DesktopSongDetailsView()
        {
            InitializeComponent();
            DesktopSongPreviewTabs.RowsChanged += rows =>
                DesktopDetailsColumns.RowDefinitions[0].Height = new GridLength(rows == 1 ? 44 : 72);
            DataContextChanged += (_, _) => ObserveOwner(DataContext as MainViewModel);
            UpdateSocialPaneVisibility();
        }

        internal void SetCompactWidth(double width) => DesktopDetailsColumns.SetCompactWidth(width);

        /// <summary>Uses a full card behind MAJI comments and picks the matching syntax colors.</summary>
        /// <param name="maji">Whether MAJI is the active material.</param>
        /// <param name="graphite">Whether the selected song is in the music player.</param>
        internal void SetCardAppearance(bool maji, bool graphite)
        {
            DesktopDiscussionPane.Classes.Set("maji", maji);
            DesktopNotationTheme.RequestedThemeVariant = graphite ? ThemeVariant.Dark : ThemeVariant.Default;
        }

        internal (Task Center, Task Side, Task Tools, Task Difficulty, Task Reader) ChartPaneMotion =>
            (DesktopDiscussionTransition.TransitionUpdate, DesktopComposerTransition.TransitionUpdate,
                DesktopToolsTransition.TransitionUpdate, ChartPreviewHost.DifficultyUpdate, DesktopChartSourcePane.DifficultyUpdate);

        internal Task ResizeUpdate => _resizeUpdate?.Task ?? Task.CompletedTask;
        internal int ResizeRevision { get; private set; }

        /// <inheritdoc />
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            ObserveOwner(DataContext as MainViewModel);
        }

        /// <inheritdoc />
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            _resizePointer?.Capture(null);
            ObserveOwner(null);
            base.OnDetachedFromVisualTree(e);
        }

        private void ObserveOwner(MainViewModel? owner)
        {
            if (ReferenceEquals(_owner, owner))
            {
                return;
            }
            if (_owner is not null)
            {
                _owner.PropertyChanged -= OnOwnerPropertyChanged;
                _owner.ChartTabChanging -= OnChartTabChanging;
            }
            _owner = owner;
            _showChartCompanion = false;
            if (_owner is not null)
            {
                _owner.PropertyChanged += OnOwnerPropertyChanged;
                _owner.ChartTabChanging += OnChartTabChanging;
            }
            UpdateSocialPaneVisibility();
        }

        private void OnChartTabChanging(bool toChart)
        {
            if (IsEffectivelyVisible && _owner is { IsSongDetailsExpanded: true, IsChartFullscreen: false, IsSongSocialVisible: true })
            {
                DesktopDiscussionTransition.Start(toChart);
                DesktopComposerTransition.Start(toChart);
                DesktopToolsTransition.Start(toChart);
            }
        }

        private void OnOwnerPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(MainViewModel.IsChartFullscreen) or nameof(MainViewModel.IsSongDetailsExpanded))
            {
                DesktopDiscussionTransition.Settle();
                DesktopComposerTransition.Settle();
                DesktopToolsTransition.Settle();
            }
            if (e.PropertyName == nameof(MainViewModel.IsSongChartPreviewSelected))
            {
                _showChartCompanion = false;
            }
            if (e.PropertyName is nameof(MainViewModel.IsSongSocialVisible)
                or nameof(MainViewModel.IsSongSocialPaneVisible)
                or nameof(MainViewModel.SelectedTrack)
                or nameof(MainViewModel.IsSongDetailsExpanded)
                or nameof(MainViewModel.IsSongChartPreviewSelected)
                or nameof(MainViewModel.IsChartFullscreen))
            {
                UpdateSocialPaneVisibility();
            }
        }

        private void ToggleChartPane(object? sender, RoutedEventArgs e)
        {
            DesktopComposerTransition.Start(!_showChartCompanion);
            DesktopToolsTransition.Start(!_showChartCompanion);
            _showChartCompanion = !_showChartCompanion;
            UpdateSocialPaneVisibility();
        }

        private void UpdateSocialPaneVisibility()
        {
            var discussion = this.FindControl<Border>("DesktopDiscussionPane");
            var composer = this.FindControl<Border>("DesktopComposerPane");
            if (discussion is null || composer is null)
            {
                return;
            }
            discussion.IsVisible = _owner?.IsSongSocialPaneVisible == true;
            var chart = _owner is { IsSongDetailsExpanded: true, IsSongChartPreviewSelected: true, IsChartFullscreen: false };
            var hasCompanion = _owner is { IsSongDetailsExpanded: true, IsChartFullscreen: false, HasMajNetSelection: true };
            var companion = hasCompanion && (!chart || _showChartCompanion);
            var form = _owner is { IsSongSocialVisible: true, IsSongChartPreviewSelected: false, IsChartFullscreen: false };
            DesktopCommentHeader.IsVisible = _owner is { IsChartFullscreen: false, IsSongChartPreviewSelected: false };
            DesktopChartPaneToggle.IsVisible = chart && hasCompanion;
            DesktopChartPaneToggle.Content = companion ? "谱面源码" : "伙伴";
            DesktopComposerForm.IsVisible = form;
            DesktopChartCompanion.IsVisible = companion;
            DesktopChartSourcePane.IsVisible = chart && !companion;
            composer.IsVisible = form || companion || chart;
            var showGrips = _owner is { IsSongDetailsExpanded: true, IsChartFullscreen: false } && composer.IsVisible;
            DesktopLeftDetailsGrip.IsVisible = DesktopRightDetailsGrip.IsVisible = showGrips;
            if (!showGrips)
            {
                _resizePointer?.Capture(null);
            }
        }

        private void OnGripPressed(object? sender, PointerPressedEventArgs e)
        {
            if (_resizePointer is not null || sender is not Border grip
                || !e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed)
            {
                return;
            }
            grip.Focus();
            _resizeGrip = grip;
            ResizeRevision++;
            _resizeUpdate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _resizePointer = e.Pointer;
            _resizeOriginX = e.GetPosition(DesktopDetailsColumns).X;
            _resizeOriginWidth = DesktopDetailsColumns.GetCardWidth(GripColumn(grip));
            grip.Classes.Add("dragging");
            e.Pointer.Capture(grip);
            e.Handled = true;
        }

        private void OnGripMoved(object? sender, PointerEventArgs e)
        {
            if (e.Pointer != _resizePointer || _resizeGrip is not { } grip)
            {
                return;
            }
            var displacement = e.GetPosition(DesktopDetailsColumns).X - _resizeOriginX;
            var column = GripColumn(grip);
            ResizeFromGrip(column, _resizeOriginWidth, displacement);
            e.Handled = true;
        }

        private void OnGripReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (e.Pointer == _resizePointer)
            {
                e.Pointer.Capture(null);
                e.Handled = true;
            }
        }

        private void OnGripCaptureLost(object? sender, PointerCaptureLostEventArgs e)
        {
            if (e.Pointer == _resizePointer)
            {
                _resizeGrip?.Classes.Remove("dragging");
                _resizeGrip = null;
                _resizePointer = null;
                _resizeUpdate?.TrySetResult();
                _resizeUpdate = null;
            }
        }

        private void OnGripKeyDown(object? sender, KeyEventArgs e)
        {
            if (sender is Border grip && e.Key is Key.Left or Key.Right)
            {
                var column = GripColumn(grip);
                ResizeFromGrip(column, DesktopDetailsColumns.GetCardWidth(column), e.Key == Key.Left ? -12 : 12);
                e.Handled = true;
            }
        }

        private int GripColumn(Border grip) => ReferenceEquals(grip, DesktopLeftDetailsGrip)
            ? DesktopDetailsGrid.LeftCard : DesktopDetailsGrid.RightCard;

        private void ResizeFromGrip(int column, double width, double displacement)
        {
            DesktopDetailsColumns.ResizeCard(column, width + (column == DesktopDetailsGrid.LeftCard ? displacement : -displacement));
        }
    }
}
