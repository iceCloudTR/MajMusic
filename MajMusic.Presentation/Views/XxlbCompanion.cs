#nullable enable

using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Rendering;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MajMusic.Core.Models;
using MajMusic.Presentation.ViewModels;
using TKCode.Arc.Motion;

namespace MajMusic.Presentation.Views
{
    /// <summary>Draws the List mascot in unused composer space and follows MajView's judgement clock during practice.</summary>
    public sealed partial class XxlbCompanion : Decorator, ICustomHitTest
    {
        private enum CompanionMode { Hidden, Still, List, Game }
        private const int GameSide = 256;
        // Both drawings share the neutral List sole at pixel edge 153 on its 160-pixel canvas.
        private const double FloorFraction = 153d / XxlbArtwork.Side;
        private const double BeatCompression = .05;
        private Visual[] _ancestors = [];
        private TopLevel? _host;
        private MainViewModel? _owner;
        private Bitmap? _gameImage;
        private CompanionMode _clip;
        private int _frame;
        private double _scaleY = 1;

        /// <summary>Creates the chart companion and its native conversation bubble.</summary>
        public XxlbCompanion()
        {
            InitializeInteraction();
            RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
            ArcMotion.SetTracks(this, true);
            Classes.CollectionChanged += (_, _) => Refresh();
            DataContextChanged += (_, _) => ObserveOwner();
            SizeChanged += (_, _) => Refresh();
            PropertyChanged += OnVisibilityChanged;
        }

        private static double SpriteSide(Size available) => Math.Max(0, Math.Min(148, Math.Min(available.Width, available.Height) - 16));

        /// <inheritdoc />
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _host = TopLevel.GetTopLevel(this);
            _ancestors = _host is null ? [] : this.GetVisualAncestors().Append(_host).Distinct().ToArray();
            foreach (var ancestor in _ancestors)
            {
                ancestor.PropertyChanged += OnVisibilityChanged;
            }
            ObserveOwner();
        }

        /// <inheritdoc />
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            foreach (var ancestor in _ancestors)
            {
                ancestor.PropertyChanged -= OnVisibilityChanged;
            }
            _ancestors = [];
            ObservePointer(null);
            _host = null;
            ObserveOwner();
            base.OnDetachedFromVisualTree(e);
        }

        private void OnVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
        {
            if (change.Property == Window.WindowStateProperty || change.Property == IsVisibleProperty)
            {
                // An ancestor raises IsVisible before all its descendants inherit the new visibility.
                Dispatcher.UIThread.Post(Refresh, DispatcherPriority.Loaded);
            }
        }

        private void ObserveOwner()
        {
            var next = _host is null ? null : DataContext as MainViewModel;
            if (_owner != next)
            {
                ResetInteraction();
                if (_owner is { } previous)
                {
                    previous.PropertyChanged -= OnOwnerChanged;
                    previous.TimelineCursor.PropertyChanged -= OnPlayheadChanged;
                }
                _owner = next;
                if (next is not null)
                {
                    next.PropertyChanged += OnOwnerChanged;
                    if (_clip == CompanionMode.Game)
                    {
                        next.TimelineCursor.PropertyChanged += OnPlayheadChanged;
                    }
                }
            }
            Refresh();
        }

        private void OnOwnerChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.SelectedTrack))
            {
                ResetInteraction();
            }
            if (e.PropertyName is nameof(MainViewModel.IsSongChartPreviewSelected) or nameof(MainViewModel.PracticeNoteTimeline)
                or nameof(MainViewModel.SelectedTrack) or nameof(MainViewModel.IsChartFullscreen) or nameof(MainViewModel.IsSongDetailsExpanded))
            {
                Refresh();
            }
        }

        private void Refresh()
        {
            var next = CompanionMode.Hidden;
            if (_host is { IsVisible: true } and not Window { WindowState: WindowState.Minimized } && IsEffectivelyVisible && SpriteSide(Bounds.Size) >= 60
                && _owner is { IsSongDetailsExpanded: true, HasMajNetSelection: true, IsChartFullscreen: false } owner)
            {
                next = owner.IsSongChartPreviewSelected ? CompanionMode.Game : CompanionMode.List;
                if (ArcMotion.GetEffectiveLevel(this) != ArcMotionLevel.Full)
                {
                    next = CompanionMode.Still;
                }
            }
            if (_clip != next)
            {
                SetClip(next);
            }
            if (next == CompanionMode.Game)
            {
                UpdateGamePose();
            }
        }

        private void SetClip(CompanionMode next)
        {
            ResetInteraction();
            ObservePointer(next == CompanionMode.List ? _host : null);
            Focusable = next != CompanionMode.Hidden;
            ReleaseModel();
            if (_owner is not null && _clip == CompanionMode.Game)
            {
                _owner.TimelineCursor.PropertyChanged -= OnPlayheadChanged;
            }
            _clip = next;
            _gameImage?.Dispose();
            _gameImage = null;
            _frame = 0;
            _scaleY = 1;
            if (next == CompanionMode.List)
            {
                _loading = new CancellationTokenSource();
                _ = LoadModelAsync(_loading);
            }
            else if (next == CompanionMode.Game && _owner is not null)
            {
                _gameImage = XxlbArtwork.LoadBitmap("game-dance.webp");
                _owner.TimelineCursor.PropertyChanged += OnPlayheadChanged;
            }
            InvalidateVisual();
        }

        private void OnPlayheadChanged(object? sender, PropertyChangedEventArgs args) => UpdateGamePose();

        private void UpdateGamePose()
        {
            var pose = GamePoseAt(_owner?.PracticeNoteTimeline, _owner?.TimelineCursor.Seconds ?? 0);
            SetPose(pose.Frame, pose.ScaleY);
        }

        /// <summary>Samples Game's perfect-hit sequence and its 100 ms squash directly at the chart playhead.</summary>
        internal static (int Frame, double ScaleY) GamePoseAt(ChartNoteTimeline? timeline, double seconds)
        {
            if (timeline?.StrikeAt(seconds) is not { Count: > 0 } strike)
            {
                return (0, 1);
            }
            var frame = ((strike.Count - 1) % 4) switch { 0 => 1, 2 => 2, _ => 0 };
            const double dip = 1d / 30;
            var age = strike.AgeSeconds;
            var t = age < dip ? age / dip : Math.Clamp((.1 - age) / (.1 - dip), 0, 1);
            return (frame, 1 - BeatCompression * t * t * (3 - 2 * t));
        }

        private void SetPose(int frame, double scaleY)
        {
            if (_frame != frame || _scaleY != scaleY)
            {
                _frame = frame;
                _scaleY = scaleY;
                InvalidateVisual();
            }
        }

        /// <inheritdoc />
        public override void Render(DrawingContext context)
        {
            base.Render(context);
            if (_clip == CompanionMode.Hidden || SpriteSide(Bounds.Size) < 60)
            {
                return;
            }
            var destination = SpriteBounds(Bounds.Size);
            if (_pose is { } pose)
            {
                pose.Draw(context, destination);
            }
            else if (_gameImage is { } game)
            {
                context.DrawImage(game, new Rect(_frame * GameSide, 0, GameSide, GameSide), destination);
            }
            else
            {
                context.DrawImage(XxlbArtwork.Poster, destination);
            }
        }

        private static Rect RestBounds(Size available)
        {
            var side = SpriteSide(available);
            var bottom = available.Height - Math.Clamp((available.Height - side) * .22, 6, 22);
            return new Rect((available.Width - side) / 2, bottom - side, side, side);
        }

        private Rect SpriteBounds(Size available)
        {
            var rest = RestBounds(available);
            var height = rest.Height * _scaleY;
            return new Rect(rest.X, rest.Y + (rest.Height - height) * FloorFraction, rest.Width, height);
        }

        /// <inheritdoc />
        public bool HitTest(Point point)
        {
            if (_clip == CompanionMode.Hidden || SpriteSide(Bounds.Size) < 60)
            {
                return false;
            }
            var destination = SpriteBounds(Bounds.Size);
            if (_pose is { } pose)
            {
                var scale = XxlbArtwork.Side / destination.Width;
                return pose.Contains(new Point((point.X - destination.X) * scale, (point.Y - destination.Y) * scale));
            }
            return XxlbArtwork.Contains(_gameImage is null ? 0 : 1 + _frame, destination, point);
        }
    }
}
