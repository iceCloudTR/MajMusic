#nullable enable

using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MajMusic.Presentation.Theme;
using MajMusic.Presentation.ViewModels;
using global::MajMusicView;
using TKCode.Arc.Motion;

namespace MajMusic.Presentation.Views
{
    /// <summary>Displays a lightweight placeholder until the chart or its retry action is ready.</summary>
    public sealed class ChartPreviewSlot : Border
    {
        private readonly Panel _placeholder;
        private readonly ChartLoadIndicator _loadIndicator = new();
        private readonly TextBlock _placeholderStatus = new()
        {
            Text = "正在准备谱面",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            MaxWidth = 300,
            Margin = new Thickness(8)
        };
        private MainViewModel? _owner;
        private bool _allowDrawerScore;
        private (bool Enabled, double Expansion)? _drawerVideo;

        /// <summary>Retains a single placeholder and one instance of the full practice controls.</summary>
        public ChartPreviewSlot()
        {
            _placeholderStatus.Classes.Add("detailMuted");
            _placeholder = new Panel { Children = { _placeholderStatus, _loadIndicator } };
            Child = _placeholder;
            DataContextChanged += (_, _) =>
            {
                if (TopLevel.GetTopLevel(this) is not null)
                {
                    ObserveOwner(DataContext as MainViewModel);
                }
            };
        }

        internal Task DifficultyUpdate => (Child as ChartPreviewPane)?.DifficultyUpdate ?? Task.CompletedTask;

        internal void SetDrawerVideo(bool enabled, double expansion)
        {
            if (_drawerVideo == (enabled, expansion))
            {
                return;
            }
            _drawerVideo = (enabled, expansion);
            (Child as ChartPreviewPane)?.SetDrawerVideo(enabled, expansion);
        }

        internal bool AllowDrawerScore
        {
            set
            {
                _allowDrawerScore = value;
                (Child as ChartPreviewPane)?.SetDrawerScoreVisible(value);
            }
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

        private void ObserveOwner(MainViewModel? owner)
        {
            if (ReferenceEquals(owner, _owner))
            {
                return;
            }
            if (_owner is not null)
            {
                _owner.PropertyChanged -= OnPreviewChanged;
            }
            _owner = owner;
            if (owner is not null)
            {
                owner.PropertyChanged += OnPreviewChanged;
                UpdateContent();
            }
        }

        private void OnPreviewChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(MainViewModel.MajViewAddress) or nameof(MainViewModel.MajViewStatus)
                or nameof(MainViewModel.DrawerPreviewSession) or nameof(MainViewModel.CanRetryMajView) or nameof(MainViewModel.ChartLoadQuietInterval))
            {
                UpdateContent();
            }
        }

        private void UpdateContent()
        {
            if (!ReferenceEquals(Child, _placeholder) || _owner is not { } owner)
            {
                return;
            }
            _loadIndicator.SetInterval(owner.IsSongChartPreviewSelected ? owner.ChartLoadQuietInterval : null);
            _placeholderStatus.IsVisible = !_loadIndicator.IsVisible;
            _placeholderStatus.Text = string.IsNullOrEmpty(owner.MajViewStatus) ? "正在准备谱面" : owner.MajViewStatus;
            if (owner.MajViewAddress is null && !owner.CanRetryMajView && owner.DrawerPreviewSession is null)
            {
                return;
            }

            var pane = new ChartPreviewPane();
            pane.SetDrawerScoreVisible(_allowDrawerScore);
            if (_drawerVideo is { } video)
            {
                pane.SetDrawerVideo(video.Enabled, video.Expansion);
            }
            pane.SetWaitingFrameShown(_placeholder.IsEffectivelyVisible && _placeholder.Bounds is { Width: > 0, Height: > 0 });
            Child = pane;
        }
    }

    /// <summary>Hosts the selected chart preview and practice controls.</summary>
    public partial class ChartPreviewPane : UserControl
    {
        // A detached renderer can wait for its new pane without extending the preview session's lifetime.
        private static readonly ConditionalWeakTable<MajMusicPreviewSession, NativeChartSurface> TransferringSurfaces = new();
        private readonly Decorator _surface;
        private readonly StackPanel _setup;
        private readonly List<Visual> _ancestors = new();
        private MainViewModel? _owner;
        private Uri? _displayedAddress;
        private object? _displayedSession;
        private bool _waitingFrameShown;
        private bool _allowDrawerScore;
        private (bool Enabled, double Expansion)? _drawerVideo;
        private MotionValue<double>? _surfaceReveal;
        private readonly EllipseGeometry _entryAperture = new();

        internal static Func<MainViewModel, Control> CreateChartSurface { get; set; } = owner =>
            new NativeChartSurface(owner, owner.NativeChartPreview ?? throw new InvalidOperationException("谱面预览会话不可用。"));

        internal Task DifficultyUpdate => DifficultyMotion.TransitionUpdate;

        internal void SetWaitingFrameShown(bool shown) => _waitingFrameShown = shown;

        /// <summary>Initializes the shared desktop and mobile preview entry.</summary>
        public ChartPreviewPane()
        {
            InitializeComponent();
            _surface = this.FindControl<Decorator>("PreviewSurface")!;
            _surface.SizeChanged += (_, _) =>
            {
                if (_surface.Clip == _entryAperture)
                {
                    UpdateEntryAperture(_surfaceReveal!.Value);
                }
            };
            _setup = this.FindControl<StackPanel>("PreviewSetup")!;
            InitializePracticeLayout();
            DataContextChanged += (_, _) =>
            {
                if (TopLevel.GetTopLevel(this) is not null)
                {
                    ObserveOwner(DataContext as MainViewModel);
                }
            };
        }

        /// <inheritdoc />
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            ConnectPracticeInput();
            _ancestors.AddRange(this.GetVisualAncestors());
            foreach (var ancestor in _ancestors)
            {
                ancestor.PropertyChanged += OnVisibilityChanged;
            }
            ObserveOwner(DataContext as MainViewModel);
        }

        /// <inheritdoc />
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            DisconnectPracticeInput();
            ObserveOwner(null);
            foreach (var ancestor in _ancestors)
            {
                ancestor.PropertyChanged -= OnVisibilityChanged;
            }
            _ancestors.Clear();
            _surfaceReveal?.Dispose();
            _surfaceReveal = null;
            base.OnDetachedFromVisualTree(e);
        }

        /// <inheritdoc />
        public override void Render(DrawingContext context)
        {
            base.Render(context);
            _waitingFrameShown = _surface.Child is null && _owner is { } owner &&
                (_allowDrawerScore || IsPaneActive(owner));
        }

        /// <inheritdoc />
        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == IsVisibleProperty && _owner is not null)
            {
                UpdatePreview();
            }
        }

        private async void OnRetryMajView(object? sender, RoutedEventArgs args)
        {
            if (_owner is { } owner && IsPaneActive(owner))
            {
                await owner.OpenDefaultMajViewAsync();
            }
        }

        private void ObserveOwner(MainViewModel? owner)
        {
            if (ReferenceEquals(_owner, owner))
            {
                return;
            }
            if (_owner is not null)
            {
                _owner.ChartDifficultyChanging -= OnDifficultyChanging;
                _owner.PropertyChanged -= OnOwnerChanged;
                CloseOwnedPreview();
            }
            _owner = owner;
            ArrangePractice();
            UpdateNoteLegend();
            UpdateSpeedPresetClasses();
            if (owner is not null)
            {
                owner.ChartDifficultyChanging += OnDifficultyChanging;
                owner.PropertyChanged += OnOwnerChanged;
            }
            UpdatePreview();
        }

        private void OnDifficultyChanging(bool forward)
        {
            if (_displayedSession is not null && _surface.IsEffectivelyVisible)
            {
                DifficultyMotion.Start(forward);
            }
        }

        private void OnOwnerChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName is nameof(MainViewModel.MajViewStatus) or nameof(MainViewModel.ChartLoadQuietInterval))
            {
                UpdateSetupStatus();
            }
            if (args.PropertyName == nameof(MainViewModel.IsChartFullscreen))
            {
                ArrangePractice();
            }
            if (args.PropertyName is nameof(MainViewModel.ChartNotes) or nameof(MainViewModel.IsChartFullscreen))
            {
                UpdateNoteLegend();
            }
            if (args.PropertyName == nameof(MainViewModel.ChartOptions))
            {
                UpdateSpeedPresetClasses();
            }
            if (args.PropertyName == nameof(MainViewModel.IsPracticeLocked) && _owner?.IsPracticeLocked == true)
            {
                PracticeLock.Focus();
            }
            if (args.PropertyName is nameof(MainViewModel.MajViewAddress) or nameof(MainViewModel.IsSongChartPreviewSelected)
                or nameof(MainViewModel.IsSongDetailsExpanded) or nameof(MainViewModel.DrawerPreviewSession) or nameof(MainViewModel.CanRetryMajView))
            {
                UpdatePreview();
            }
        }

        private void OnVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
        {
            if (args.Property == IsVisibleProperty)
            {
                UpdatePreview();
            }
        }

        private bool IsPaneActive(MainViewModel owner) =>
            IsEffectivelyVisible && owner.IsSongChartPreviewSelected && owner.IsSongDetailsExpanded;

        internal void SetDrawerScoreVisible(bool visible)
        {
            if (_allowDrawerScore != visible)
            {
                _allowDrawerScore = visible;
                UpdatePreview();
            }
        }

        internal void SetDrawerVideo(bool enabled, double expansion)
        {
            _drawerVideo = (enabled, expansion);
            (_surface.Child as NativeChartSurface)?.SetDrawerVideo(enabled, expansion);
        }

        private void UpdateSetupStatus()
        {
            var status = _owner?.MajViewStatus;
            ChartQuietProgress.SetInterval(_owner is { } owner && IsPaneActive(owner) ? owner.ChartLoadQuietInterval : null);
            PreviewStatus.IsVisible = !ChartQuietProgress.IsVisible;
            PreviewStatus.Text = _allowDrawerScore && string.IsNullOrEmpty(status) ? "正在准备谱面" : status;
        }

        private void UpdatePreview()
        {
            if (_owner is not { } owner || !IsEffectivelyVisible)
            {
                CloseOwnedPreview();
                return;
            }
            var active = IsPaneActive(owner);
            if (!active && !_allowDrawerScore)
            {
                CloseOwnedPreview();
                return;
            }
            UpdateSetupStatus();
            var address = active ? owner.MajViewAddress : null;
            var session = address is not null ? owner.ActiveChartSession :
                _allowDrawerScore && !owner.CanRetryMajView ? owner.DrawerPreviewSession : null;
            if (session is null)
            {
                ClearSurface();
                InvalidateVisual();
                return;
            }
            if (_displayedAddress == address && ReferenceEquals(_displayedSession, session))
            {
                return;
            }
            if (!ReferenceEquals(_displayedSession, session))
            {
                var reveal = _waitingFrameShown && !_ancestors.OfType<DetailPaneTransition>().Any(host => host.TransitionProgress == 0);
                _waitingFrameShown = false;
                ClearSurface();
                Control surface;
                if (session is MajMusicPreviewSession nativeSession && TransferringSurfaces.Remove(nativeSession, out var transferred))
                {
                    transferred.RestoreDrawerVideo(_allowDrawerScore ? (true, 1) : null);
                    surface = transferred;
                    reveal = false;
                }
                else
                {
                    surface = address is null && session is MajMusicPreviewSession staged
                        ? new NativeChartSurface(owner, staged) : CreateChartSurface(owner);
                    if (surface is NativeChartSurface native && _drawerVideo is { } video)
                    {
                        native.SetDrawerVideo(video.Enabled, video.Expansion);
                    }
                }
                _surface.Child = surface;
                _surface.IsVisible = true;
                _setup.IsVisible = false;
                _displayedSession = session;
                if (reveal)
                {
                    RevealLoadedSurface();
                }
            }
            _displayedAddress = address;
            if (address is not null)
            {
                owner.SetChartTheme(ActualThemeVariant == ThemeVariant.Light);
            }
        }

        private void CloseOwnedPreview()
        {
            _waitingFrameShown = false;
            var owned = _displayedSession is not null && ReferenceEquals(_displayedSession, _owner?.ActiveChartSession);
            if (owned && _owner?.IsChangingResponsiveShell == true && _surface.Child is NativeChartSurface native)
            {
                TransferringSurfaces.AddOrUpdate(native.Session, native);
            }
            ClearSurface();
            if (owned && _owner is { IsChangingResponsiveShell: false } owner)
            {
                owner.CloseMajView();
            }
        }

        private void RevealLoadedSurface()
        {
            var level = ArcMotion.GetEffectiveLevel(this);
            if (level == ArcMotionLevel.Off || TopLevel.GetTopLevel(this) is not { } host)
            {
                return;
            }
            if (_surfaceReveal is null)
            {
                _surfaceReveal = new MotionValue<double>(this, 1, MotionVectors.Double);
                _surfaceReveal.Changed += progress =>
                {
                    _surface.Opacity = progress;
                    if (_surface.Clip == _entryAperture)
                    {
                        UpdateEntryAperture(progress);
                    }
                };
            }
            if (level == ArcMotionLevel.Full)
            {
                _surface.Clip = _entryAperture;
            }
            var motion = _surfaceReveal;
            var surface = _surface.Child;
            motion.Jump(0);
            var duration = TimeSpan.FromMilliseconds(level == ArcMotionLevel.Reduced ? 80 : 220);
            // The first layout can spend time setting up the native playfield. Start the tween after that frame.
            host.RequestAnimationFrame(time => Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_surface.Child, surface) && ReferenceEquals(_surfaceReveal, motion))
                {
                    _ = motion.AnimateTo(1, MotionSpec.Tween(duration, MusicMotion.InOut));
                }
            }, DispatcherPriority.Background));
        }

        private void UpdateEntryAperture(double progress)
        {
            if (progress >= 1)
            {
                _surface.Clip = null;
                return;
            }
            var size = _surface.Bounds.Size;
            var diameter = Math.Min(size.Width, size.Height);
            var initial = Math.Min(diameter, 24);
            var visible = initial + (diameter - initial) * progress;
            _entryAperture.Rect = new Rect((size.Width - visible) / 2, (size.Height - visible) / 2, visible, visible);
        }

        private void ClearSurface()
        {
            DifficultyMotion.Settle();
            _surfaceReveal?.Jump(1);
            ResetFullscreenMotion();
            DismissPracticeSpeed();
            DismissPracticeSettings();
            _displayedSession = null;
            _displayedAddress = null;
            _surface.Child = null;
            _surface.IsVisible = false;
            _setup.IsVisible = true;
            UpdateSetupStatus();
        }
    }
}
