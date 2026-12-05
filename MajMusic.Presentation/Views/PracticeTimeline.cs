#nullable enable

using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using MajMusic.Core.Models;
using MajMusic.Presentation.ViewModels;

namespace MajMusic.Presentation.Views
{
    /// <summary>Draws a cached two-lane practice overview and a seek handle on a shared time axis.</summary>
    public sealed class PracticeTimeline : Control
    {
        internal static readonly IBrush[] Types = [Brush("#E95591"), Brush("#ECA347"), Brush("#408DAE"), Brush("#AE7BE8"), Brush("#45B7A2"), Brush("#E86A53")];
        private static readonly IBrush Wave = Brush("#71A8B9"), Rail = Brush("#88939E"), Handle = Brush("#48A6BD");
        private static readonly IBrush ViewerRail = Brush("#A6A6A6"), ViewerHandle = Brush("#EEC9FF");
        private static readonly IPen CursorPen = new Pen(Handle, 1.5).ToImmutable();
        private DrawingGroup? _lanes;
        private MainViewModel? _owner;
        private IPointer? _pointer;
        private bool _vertical;
        private static IBrush Brush(string color) => new SolidColorBrush(Color.Parse(color)).ToImmutable();

        /// <summary>Creates an accessible seek surface backed by a cached chart overview.</summary>
        public PracticeTimeline()
        {
            Focusable = true;
            AutomationProperties.SetName(this, "练习时间轴，波形及音符密度");
            DataContextChanged += (_, _) => Observe(TopLevel.GetTopLevel(this) is not null ? DataContext as MainViewModel : null);
            SizeChanged += (_, _) => InvalidateLanes();
        }

        internal bool Vertical
        {
            get => _vertical;
            set { if (_vertical != value) { _vertical = value; InvalidateLanes(); } }
        }

        /// <summary>Shows the original viewer's compact seek control without waveform lanes.</summary>
        public bool Compact { get; set; }

        /// <inheritdoc />
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            Observe(DataContext as MainViewModel);
        }

        /// <inheritdoc />
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            if (_pointer is { } pointer)
            {
                _pointer = null;
                _owner?.CancelSeek();
                pointer.Capture(null);
            }
            Observe(null);
            base.OnDetachedFromVisualTree(e);
        }

        private void Observe(MainViewModel? owner)
        {
            if (_owner is not null)
            {
                _owner.PropertyChanged -= OnOwnerChanged;
                _owner.TimelineCursor.PropertyChanged -= OnCursorChanged;
            }

            _owner = owner;
            if (owner is not null)
            {
                owner.PropertyChanged += OnOwnerChanged;
                owner.TimelineCursor.PropertyChanged += OnCursorChanged;
            }

            InvalidateLanes();
        }

        private void OnOwnerChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(MainViewModel.ChartWaveform) or nameof(MainViewModel.ChartDensity)
                or nameof(MainViewModel.DurationSeconds) or nameof(MainViewModel.SeekMinimumSeconds) or nameof(MainViewModel.SeekMaximumSeconds))
            {
                InvalidateLanes();
            }
        }

        private void OnCursorChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (IsEffectivelyVisible)
            {
                InvalidateVisual();
            }
        }

        private void InvalidateLanes() { _lanes = null; InvalidateVisual(); }
        private const double TimeInset = 8;
        private const double LaneInset = 6;
        private double Length => Math.Max(1, (Vertical ? Bounds.Height : Bounds.Width) - 2 * TimeInset);
        private double Cross => Math.Max(1, (Vertical ? Bounds.Width : Bounds.Height) - 2 * LaneInset);
        private Point At(double time, double lane) => Vertical ? new Point(LaneInset + lane, TimeInset + time)
            : new Point(TimeInset + time, LaneInset + lane);
        private Rect Bar(double time, double lane, double width, double height) => new(At(time, lane), At(time + width, lane + height));

        /// <inheritdoc />
        public override void Render(DrawingContext context)
        {
            context.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));
            if (_owner is null || Bounds.Width < 16 || Bounds.Height < 16)
            {
                return;
            }

            var start = _owner.SeekMinimumSeconds;
            var span = _owner.SeekMaximumSeconds - start;
            var cursor = span > 0 ? Length * Math.Clamp((_owner.TimelineCursor.Seconds - start) / span, 0, 1) : 0;
            if (Compact)
            {
                var mid = Bounds.Height / 2;
                context.DrawRectangle(ViewerRail, null, new Rect(TimeInset, mid - 4, Length, 8), 3, 3);
                context.DrawRectangle(ViewerHandle, null, new Rect(TimeInset + cursor - 7, mid - 7, 14, 14), 5, 5);
                return;
            }

            if (_lanes is null)
            {
                _lanes = new DrawingGroup();
                using var draw = _lanes.Open();
                DrawLanes(draw, _owner);
            }
            _lanes.Draw(context);
            context.DrawLine(CursorPen, At(cursor, 0), At(cursor, Cross));
            context.DrawEllipse(Handle, null, At(cursor, Cross - 1), 4.5, 4.5);
        }

        private void DrawLanes(DrawingContext draw, MainViewModel owner)
        {
            const int binCount = ChartNoteTimeline.BinCount;
            var begin = owner.SeekMinimumSeconds / owner.DurationSeconds * binCount;
            var end = owner.SeekMaximumSeconds / owner.DurationSeconds * binCount;
            if (end <= begin)
            {
                return;
            }
            var width = Length / (end - begin);
            var firstBin = (int)Math.Floor(begin);
            var lastBin = Math.Min(binCount, (int)Math.Ceiling(end));
            var density = owner.ChartDensity;
            var waveform = owner.ChartWaveform;
            var peak = waveform is { Count: binCount } ? Math.Max(1, waveform.Max()) : 1;
            var max = 1;
            if (density is { Count: ChartNoteTimeline.BinCount * ChartNoteTimeline.TypeCount })
            {
                for (var i = 0; i < density.Count; i += ChartNoteTimeline.TypeCount)
                {
                    var total = 0;
                    for (var type = 0; type < ChartNoteTimeline.TypeCount; type++)
                    {
                        total += density[i + type];
                    }
                    max = Math.Max(max, total);
                }
            }
            for (var i = firstBin; i < lastBin; i++)
            {
                var time = (i - begin) * width;
                var start = Math.Max(0, time);
                var waveWidth = Math.Min(Length, time + width * 0.88) - start;
                var noteWidth = Math.Min(Length, time + width * 0.84) - start;
                if (waveform is { Count: binCount } && waveWidth > 0)
                {
                    var amplitude = waveform[i] / (double)peak * Cross * 0.16;
                    draw.DrawRectangle(Wave, null, Bar(start, Cross * 0.17 - amplitude, waveWidth, 2 * amplitude));
                }
                if (noteWidth <= 0 || density is not { Count: binCount * ChartNoteTimeline.TypeCount })
                {
                    continue;
                }

                var bottom = Cross * 0.83;
                for (var t = 0; t < ChartNoteTimeline.TypeCount; t++)
                {
                    var height = Cross * 0.45 * density[i * ChartNoteTimeline.TypeCount + t] / max;
                    if (height <= 0)
                    {
                        continue;
                    }

                    bottom -= height;
                    draw.DrawRectangle(Types[t], null, Bar(start, bottom, noteWidth, height));
                }
            }
            draw.DrawLine(new Pen(Rail, 2), At(0, Cross - 1), At(Length, Cross - 1));
        }

        /// <inheritdoc />
        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            if (_pointer is not null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || _owner?.BeginSeek() != true)
            {
                return;
            }

            _pointer = e.Pointer;
            e.Pointer.Capture(this);
            Focus();
            Move(e);
        }

        private void Move(PointerEventArgs e)
        {
            var point = e.GetPosition(this);
            if (_owner is not null)
            {
                var fraction = Math.Clamp(((Vertical ? point.Y : point.X) - TimeInset) / Length, 0, 1);
                _owner.PositionSeconds = _owner.SeekMinimumSeconds + fraction * (_owner.SeekMaximumSeconds - _owner.SeekMinimumSeconds);
            }

            e.PreventGestureRecognition();
            e.Handled = true;
        }

        /// <inheritdoc />
        protected override void OnPointerMoved(PointerEventArgs e)
        {
            if (e.Pointer == _pointer)
            {
                Move(e);
            }
        }

        /// <inheritdoc />
        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            if (e.Pointer != _pointer)
            {
                return;
            }

            Move(e);
            _pointer = null;
            _ = _owner?.CommitSeekAsync();
            e.Pointer.Capture(null);
        }

        /// <inheritdoc />
        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            if (e.Pointer == _pointer)
            { _pointer = null; _owner?.CancelSeek(); }
        }

        /// <inheritdoc />
        protected override void OnKeyDown(KeyEventArgs e)
        {
            var delta = e.Key switch { Key.Left or Key.Up => -1, Key.Right or Key.Down => 1, _ => 0 };
            if (delta == 0 || _owner?.BeginSeek(keepPlayingOnCommit: true) != true)
            {
                return;
            }

            _owner.PositionSeconds += delta * (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10 : 1);
            _ = _owner.CommitSeekAsync();
            e.Handled = true;
        }
    }
}
