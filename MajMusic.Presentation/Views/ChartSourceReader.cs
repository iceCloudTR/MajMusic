#nullable enable

using System.Diagnostics;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Rendering;
using Avalonia.Styling;
using Avalonia.Threading;
using MajMusic.Core.Models;
using MajMusic.Presentation.Theme;
using TKCode.Arc.Motion;

namespace MajMusic.Presentation.Views
{
    /// <summary>Displays Simai source as a fixed-focus, playback-synchronized list.</summary>
    public class ChartSourceReader : Control, ICustomHitTest
    {
        internal const double LineHeight = 44;

        /// <summary>Identifies the radius of the background around the active source line.</summary>
        public static readonly StyledProperty<double> FocusCornerRadiusProperty =
            AvaloniaProperty.Register<ChartSourceReader, double>(nameof(FocusCornerRadius), 10d);

        private const double Inset = 14;
        private const double NoteFadeSeconds = .5;
        private const int MaximumNotePulses = 48;
        private const int PreparedLookAhead = 3;
        private const int RetainedRows = 48;
        private const int RetainedChunks = 192;
        private const int ChunksPerFrame = 4;
        private static readonly MotionSpec NoteFadeClock = MotionSpec.Tween(TimeSpan.FromSeconds(NoteFadeSeconds), new LinearEasing());
        private static readonly IBrush LightFocus = new ImmutableSolidColorBrush(Color.Parse("#12615CCC"));
        private static readonly IBrush DarkFocus = new ImmutableSolidColorBrush(Color.Parse("#1AACA2FF"));
        private static readonly IBrush LightAccent = new ImmutableSolidColorBrush(Color.Parse("#7366CC"));
        private static readonly IBrush DarkAccent = new ImmutableSolidColorBrush(Color.Parse("#ADA4FF"));
        private static readonly IBrush LightScroll = new ImmutableSolidColorBrush(Color.Parse("#4A554681"));
        private static readonly IBrush DarkScroll = new ImmutableSolidColorBrush(Color.Parse("#60B6ACDB"));
        private static readonly MotionSpec VerticalScroll = MotionSpec.Tween(TimeSpan.FromMilliseconds(220), MusicMotion.InOut);
        private static readonly MotionSpec HorizontalScroll = MotionSpec.Tween(TimeSpan.FromMilliseconds(160), new CubicEaseOut());
        private static readonly Lazy<Cursor> NoteCursor = new(() => new Cursor(StandardCursorType.Hand));

        private readonly Dictionary<int, ChartSourceReaderLine> _lines = new();
        private readonly Dictionary<int, double> _lineOffsets = new();
        private readonly List<NotePulse> _notePulses = new();
        private ILookup<int, SimaiSourceNote>? _selection;
        private MotionValue<double>? _verticalMotion;
        private MotionValue<double>? _horizontalMotion;
        private MotionValue<double>? _noteClock;
        private SimaiSourceNote? _lastPulsedNote;
        private int? _activeLine;
        private SimaiSourceNote? _activeNote;
        private NoteHit? _pressedHit;
        private int _difficulty;
        private double _verticalTarget;
        private double _horizontalTarget;
        private int _animatedLine = -1;
        private int _manuallyPannedLine = -1;
        private int _hoveredLine = -1;
        private bool _following = true;
        private bool _hasPosition;
        private bool _dark = true;
        private bool _layoutWarmupQueued;
        private int _layoutGeneration;
        private (int First, int Last)? _lastWarmupBand;
        private IPointer? _pointer;
        private int _dragLine;
        private Point _dragOrigin;
        private Point _lastPointer;
        private PanAxis _panAxis;

        static ChartSourceReader()
        {
            AffectsRender<ChartSourceReader>(FocusCornerRadiusProperty);
        }

        /// <summary>Gets or sets the radius of the background around the active source line.</summary>
        public double FocusCornerRadius
        {
            get => GetValue(FocusCornerRadiusProperty);
            set => SetValue(FocusCornerRadiusProperty, value);
        }

        /// <summary>Creates a reader that accepts keyboard, wheel and pointer navigation.</summary>
        public ChartSourceReader()
        {
            Focusable = true;
            ClipToBounds = true;
            SetValue(IsHoldingEnabledProperty, true);
            AddHandler(HoldingEvent, OnNoteHolding, RoutingStrategies.Bubble);
            ActualThemeVariantChanged += (_, _) => ApplyPalette();
        }

        internal event EventHandler? ManualBrowseStarted;
        internal event Action<SimaiSourceNote, bool>? NoteInvoked;

        internal SimaiSourceDocument? Document { get; private set; }
        internal double CenteredLine { get; private set; }
        internal double GetLineHorizontalOffset(int index) => _lineOffsets.GetValueOrDefault(index);

        private protected virtual bool IsSingleLine => false;
        private double RowPitch => IsSingleLine ? Math.Max(1, Bounds.Height) : LineHeight;
        private int LastLine => (Document?.Lines.Count ?? 0) - 1;
        private double TextWidth => Math.Max(0, Bounds.Width - Inset * 2);
        private bool AnimateScroll => IsEffectivelyVisible && ArcMotion.GetEffectiveLevel(this) == ArcMotionLevel.Full;

        internal void SetDifficulty(int difficulty)
        {
            if (_difficulty != difficulty)
            {
                _difficulty = difficulty;
                _pressedHit = null;
                if (IsSingleLine)
                {
                    // A new difficulty occupies another source block. Position its first line directly.
                    _hasPosition = false;
                    _activeLine = null;
                    _activeNote = null;
                    _verticalMotion?.Stop();
                    StopHorizontalMotion();
                }
                ResetNoteHighlights();
            }
        }

        internal void SetSelectedNotes(IReadOnlySet<SimaiSourceNote>? notes)
        {
            _selection = notes?.ToLookup(note => note.LineIndex);
            InvalidateVisual();
        }

        internal void SetDocument(SimaiSourceDocument? document)
        {
            if (ReferenceEquals(Document, document))
            {
                return;
            }
            ClearLayouts();
            Document = document;
            _pressedHit = null;
            _activeLine = null;
            _activeNote = null;
            ResetNoteHighlights();
            _hasPosition = false;
            _hoveredLine = _manuallyPannedLine = -1;
            StopHorizontalMotion();
            _lineOffsets.Clear();
            MoveCenter(0, animate: false);
        }

        internal void SetCursor(int? line, SimaiSourceNote? note)
        {
            var index = line ?? note?.LineIndex;
            if (index is < 0 || index > LastLine)
            {
                index = null;
            }
            if (note?.LineIndex != index)
            {
                note = null;
            }
            if (_activeLine == index && _activeNote == note)
            {
                return;
            }
            if (_activeLine != index)
            {
                StopHorizontalMotion();
                _manuallyPannedLine = -1;
            }
            _activeLine = index;
            _activeNote = note;
            PulseNote(index, note);

            if (_following && index is { } active)
            {
                MoveCenter(active, _hasPosition);
                FollowNote(_hasPosition);
                _hasPosition = true;
            }
            InvalidateVisual();
        }

        internal void ResetNoteHighlights()
        {
            _notePulses.Clear();
            _lastPulsedNote = null;
            _noteClock?.Stop();
            InvalidateVisual();
        }

        internal double GetNoteHighlightOpacity(SimaiSourceNote note)
        {
            if (!AnimateScroll)
            {
                return _activeLine == note.LineIndex && _activeNote == note ? 1 : 0;
            }
            foreach (var pulse in _notePulses)
            {
                if (pulse.Note == note)
                {
                    return PulseOpacity(pulse, _noteClock?.Value ?? 0);
                }
            }
            return 0;
        }

        private void PulseNote(int? index, SimaiSourceNote? note)
        {
            if (!AnimateScroll || _noteClock is not { } clock || index is null)
            {
                ResetNoteHighlights();
                return;
            }
            if (note is not { } hit)
            {
                return;
            }
            if (_lastPulsedNote is { } last && (hit.Seconds <= last.Seconds || hit.Seconds - last.Seconds > 1))
            {
                ResetNoteHighlights();
            }
            else if (_notePulses.Count == MaximumNotePulses)
            {
                _notePulses.RemoveAt(0);
            }
            _lastPulsedNote = hit;
            var now = clock.Value;
            _notePulses.Add(new NotePulse(hit, now));
            _ = clock.AnimateTo(now + NoteFadeSeconds, NoteFadeClock);
        }

        private void AdvanceNoteClock(double seconds)
        {
            var expired = 0;
            while (expired < _notePulses.Count && _notePulses[expired].Start + NoteFadeSeconds <= seconds)
            {
                expired++;
            }
            if (expired > 0)
            {
                _notePulses.RemoveRange(0, expired);
            }
            InvalidateVisual();
        }

        private static double PulseOpacity(NotePulse pulse, double time)
        {
            var remaining = Math.Clamp(1 - (time - pulse.Start) / NoteFadeSeconds, 0, 1);
            return remaining * remaining * (3 - 2 * remaining);
        }

        internal void SetFollowing(bool value)
        {
            if (_following == value)
            {
                return;
            }
            _following = value;
            if (value && _activeLine is { } line)
            {
                _manuallyPannedLine = -1;
                MoveCenter(line, _hasPosition);
                FollowNote(_hasPosition);
                _hasPosition = true;
            }
            else if (!value)
            {
                _verticalMotion?.Stop();
                _verticalTarget = CenteredLine;
                StopHorizontalMotion();
            }
            InvalidateVisual();
        }

        /// <inheritdoc />
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _verticalMotion = new MotionValue<double>(this, CenteredLine, MotionVectors.Double);
            _verticalMotion.Changed += ApplyCenter;
            _horizontalMotion = new MotionValue<double>(this, 0, MotionVectors.Double);
            _horizontalMotion.Changed += ApplyAnimatedOffset;
            _noteClock = new MotionValue<double>(this, 0, MotionVectors.Double);
            _noteClock.Changed += AdvanceNoteClock;
            ApplyPalette();
        }

        /// <inheritdoc />
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            _verticalMotion?.Dispose();
            _horizontalMotion?.Dispose();
            ResetNoteHighlights();
            _noteClock?.Dispose();
            _noteClock = null;
            _verticalMotion = _horizontalMotion = null;
            _animatedLine = -1;
            _pressedHit = null;
            ClearLayouts();
            base.OnDetachedFromVisualTree(e);
        }

        /// <inheritdoc />
        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == BoundsProperty && change.OldValue is Rect previous && previous.Width != Bounds.Width && _following)
            {
                FollowNote(animate: false);
            }
            if (change.Property == IsVisibleProperty && !IsVisible)
            {
                ResetNoteHighlights();
            }
        }

        /// <inheritdoc />
        bool ICustomHitTest.HitTest(Point point) => LastLine >= 0 && TextWidth > 0
            && (!IsSingleLine || _activeLine is not null) && new Rect(Bounds.Size).Contains(point);

        /// <inheritdoc />
        public override void Render(DrawingContext context)
        {
            base.Render(context);
            var viewport = new Rect(Bounds.Size);
            if (LastLine < 0 || TextWidth <= 0 || viewport.Height <= 0 || (IsSingleLine && _activeLine is null))
            {
                return;
            }
            var middle = viewport.Height / 2;
            var (first, last) = GetVisibleRows();
            var warmup = _lastWarmupBand != (first, last);
            var animateNotes = AnimateScroll;
            var singleLine = IsSingleLine;
            var cullClippedRows = !singleLine && ClipToBounds;
            var rowPitch = RowPitch;
            var halfRow = rowPitch / 2;

            if (_following && _activeLine is not null)
            {
                DrawFocus(context, middle, viewport.Width);
            }
            for (var index = first; index <= last; index++)
            {
                var y = middle + (index - CenteredLine) * rowPitch;
                // Keep the rounded-out range for layout warmup, but skip rows wholly outside the clip.
                if (cullClippedRows && (y + halfRow <= 0 || y - halfRow >= viewport.Height))
                {
                    continue;
                }
                var active = _activeLine == index;
                if (!_following && active)
                {
                    DrawFocus(context, y, viewport.Width);
                }
                var distance = Math.Abs(y - middle) / Math.Max(1, middle);
                var opacity = singleLine ? Math.Max(0, 1 - Math.Abs(index - CenteredLine)) :
                    active ? 1 : Math.Clamp(0.82 - distance * 0.64, 0.18, 0.78);
                if (opacity == 0)
                {
                    continue;
                }
                using var fade = context.PushOpacity(opacity);
                var line = GetLine(index);
                var offset = GetLineHorizontalOffset(index);
                warmup |= line.NeedsPreparation(offset + TextWidth);
                if (line.Width > offset || line.IsComplete)
                {
                    DrawLine(context, index, y, active, animateNotes, line, offset);
                }
                else
                {
                    var width = Math.Min(TextWidth * .65, Document!.Lines[index].Text.Length * 6.0);
                    context.DrawRectangle(_dark ? DarkScroll : LightScroll, null,
                        new Rect(Inset, y - 4, width, 8), 4, 4);
                }
            }
            if (warmup)
            {
                QueueLayoutWarmup();
            }
        }

        private (int First, int Last) GetVisibleRows()
        {
            var halfRows = Bounds.Height / (2 * RowPitch);
            return (Math.Max(0, (int)Math.Floor(CenteredLine - halfRows - .5)),
                Math.Min(LastLine, (int)Math.Ceiling(CenteredLine + halfRows + .5)));
        }

        private void QueueLayoutWarmup()
        {
            if (_layoutWarmupQueued || TopLevel.GetTopLevel(this) is not { } topLevel)
            {
                return;
            }
            _layoutWarmupQueued = true;
            var generation = _layoutGeneration;
            topLevel.RequestAnimationFrame(_ => Dispatcher.UIThread.Post(() => WarmLayouts(generation), DispatcherPriority.Background));
        }

        private void WarmLayouts(int generation)
        {
            if (generation != _layoutGeneration)
            {
                return;
            }
            _layoutWarmupQueued = false;
            if (!IsEffectivelyVisible || TextWidth <= 0 || Bounds.Height <= 0 || LastLine < 0 || IsSingleLine && _activeLine is null)
            {
                return;
            }

            var (first, last) = GetVisibleRows();
            _lastWarmupBand = (first, last);
            var ready = true;
            var chunks = 0;
            var started = Stopwatch.GetTimestamp();
            var center = Math.Clamp((int)Math.Round(CenteredLine), first, last);
            for (var distance = 0; ready && distance <= Math.Max(center - first, last - center); distance++)
            {
                ready = (center - distance < first || WarmRow(center - distance))
                    && (distance == 0 || center + distance > last || WarmRow(center + distance));
            }
            for (var extra = 1; ready && extra <= PreparedLookAhead && !IsSingleLine; extra++)
            {
                ready = (first - extra < 0 || WarmRow(first - extra)) && (last + extra > LastLine || WarmRow(last + extra));
            }
            TrimLayouts(first, last);
            if (chunks != 0)
            {
                InvalidateVisual();
            }
            if (!ready)
            {
                QueueLayoutWarmup();
            }

            bool WarmRow(int index)
            {
                var line = GetLine(index);
                var right = GetLineHorizontalOffset(index) + TextWidth;
                while (line.NeedsPreparation(right))
                {
                    // Shape only a small prefix per frame, even if the file contains one enormous physical line.
                    if (chunks >= ChunksPerFrame || (chunks != 0 && Stopwatch.GetElapsedTime(started).TotalMilliseconds >= 1.5))
                    {
                        return false;
                    }
                    line.PrepareNextChunk();
                    chunks++;
                }
                return true;
            }
        }

        private void TrimLayouts(int first, int last)
        {
            if (_lines.Count <= last - first + 1 + RetainedRows && _lines.Values.Sum(line => line.PreparedChunkCount) <= RetainedChunks)
            {
                return;
            }
            foreach (var (index, line) in _lines)
            {
                if (index != _activeLine && (index < first - PreparedLookAhead || index > last + PreparedLookAhead))
                {
                    line.Dispose();
                    _lines.Remove(index);
                }
            }
        }

        private void DrawFocus(DrawingContext context, double y, double width)
        {
            var height = Math.Min(34, RowPitch);
            var radius = Math.Clamp(FocusCornerRadius, 0, height / 2);
            var inset = IsSingleLine ? 0 : 2;
            context.DrawRectangle(_dark ? DarkFocus : LightFocus, null, new Rect(inset, y - height / 2, width - inset * 2, height), radius, radius);
            context.DrawRectangle(_dark ? DarkAccent : LightAccent, null, new Rect(4, y - 7, 2, 14), 1, 1);
        }

        private void DrawLine(DrawingContext context, int index, double y, bool active, bool animateNotes,
            ChartSourceReaderLine line, double offset)
        {
            var clipped = new Rect(Inset, y - RowPitch / 2, TextWidth, RowPitch);
            var estimatedWidth = line.EstimatedWidth;
            var overflow = Math.Max(0, estimatedWidth - clipped.Width);
            if (line.IsComplete)
            {
                offset = Math.Min(offset, overflow);
            }
            var origin = new Point(Inset - offset, y - line.Height / 2);
            var marksClip = new Rect(clipped.X - 3, clipped.Y, clipped.Width + 6, clipped.Height);
            using (context.PushClip(marksClip))
            {
                if (animateNotes)
                {
                    var now = _noteClock?.Value ?? 0;
                    foreach (var pulse in _notePulses)
                    {
                        if (pulse.Note.LineIndex == index)
                        {
                            line.DrawHighlight(context, origin, clipped, pulse.Note, PulseOpacity(pulse, now));
                        }
                    }
                }
                else if (active && _activeNote is { } note && note.LineIndex == index)
                {
                    line.DrawHighlight(context, origin, clipped, note, 1);
                }
                if (_selection is not null)
                {
                    foreach (var selected in _selection[index])
                    {
                        line.DrawSelection(context, origin, clipped, selected);
                    }
                }
            }
            using (context.PushClip(clipped))
            {
                line.DrawText(context, origin, clipped);
            }

            if (overflow > 0 && (_hoveredLine == index || (_panAxis == PanAxis.Horizontal && _dragLine == index)))
            {
                var width = Math.Clamp(clipped.Width * clipped.Width / estimatedWidth, Math.Min(16, clipped.Width), clipped.Width);
                var x = Inset + (clipped.Width - width) * Math.Min(offset / overflow, 1);
                context.DrawRectangle(_dark ? DarkScroll : LightScroll, null, new Rect(x, y + 14, width, 2), 1, 1);
            }
        }

        private ChartSourceReaderLine GetLine(int index)
        {
            if (!_lines.TryGetValue(index, out var line))
            {
                line = new ChartSourceReaderLine(Document!.Lines[index], _dark, deferLayout: true);
                _lines.Add(index, line);
            }
            return line;
        }

        private void ClearLayouts()
        {
            _layoutGeneration++;
            _layoutWarmupQueued = false;
            _lastWarmupBand = null;
            foreach (var line in _lines.Values)
            {
                line.Dispose();
            }
            _lines.Clear();
        }

        private void ApplyPalette()
        {
            _dark = ActualThemeVariant != ThemeVariant.Light;
            ClearLayouts();
            InvalidateVisual();
        }

        private void MoveCenter(double target, bool animate)
        {
            target = Math.Clamp(target, 0, Math.Max(0, LastLine));
            if (animate && AnimateScroll && _verticalMotion is { } motion)
            {
                if (_verticalTarget != target)
                {
                    // A seek to a distant part of the chart settles from the nearest visible rows.
                    if (Math.Abs(target - CenteredLine) > Math.Max(3, Bounds.Height / RowPitch))
                    {
                        motion.Jump(target - Math.Sign(target - CenteredLine) * 3);
                    }
                    _verticalTarget = target;
                    _ = motion.AnimateTo(target, VerticalScroll);
                }
                return;
            }
            _verticalTarget = target;
            _verticalMotion?.Jump(target);
            ApplyCenter(target);
        }

        private void ApplyCenter(double value)
        {
            CenteredLine = value;
            InvalidateVisual();
        }

        private void FollowNote(bool animate)
        {
            if (_activeLine is not { } index || _activeNote is not { } note || note.LineIndex != index
                || TextWidth <= 0 || _manuallyPannedLine == index)
            {
                return;
            }
            var line = GetLine(index);
            var priorTarget = _animatedLine == index ? _horizontalTarget : GetLineHorizontalOffset(index);
            var target = line.GetFollowOffset(note, priorTarget, TextWidth);
            if (animate && AnimateScroll && _horizontalMotion is { } motion)
            {
                if (Math.Abs(priorTarget - target) < 0.5)
                {
                    return;
                }
                if (_animatedLine != index)
                {
                    _animatedLine = index;
                    motion.Jump(GetLineHorizontalOffset(index));
                }
                _horizontalTarget = target;
                _ = motion.AnimateTo(target, HorizontalScroll);
            }
            else
            {
                StopHorizontalMotion();
                SetHorizontalOffset(index, target);
            }
        }

        private void ApplyAnimatedOffset(double offset)
        {
            if (_animatedLine >= 0)
            {
                SetHorizontalOffset(_animatedLine, offset);
            }
        }

        private void StopHorizontalMotion()
        {
            _horizontalMotion?.Stop();
            _animatedLine = -1;
        }

        private void SetHorizontalOffset(int index, double offset)
        {
            if (offset > 0)
            {
                _lineOffsets[index] = offset;
            }
            else
            {
                _lineOffsets.Remove(index);
            }
            InvalidateVisual();
        }

        private bool PanLine(int index, double delta)
        {
            if (index < 0 || index > LastLine)
            {
                return false;
            }
            var line = GetLine(index);
            var target = Math.Max(0, GetLineHorizontalOffset(index) + delta);
            line.PrepareToWidth(target + TextWidth);
            var maximum = line.Width - TextWidth;
            if (maximum <= 0)
            {
                return false;
            }
            if (_animatedLine == index)
            {
                StopHorizontalMotion();
            }
            if (_activeLine == index)
            {
                _manuallyPannedLine = index;
            }
            SetHorizontalOffset(index, Math.Min(target, maximum));
            return true;
        }

        private void BrowseTo(double target, bool animate = true)
        {
            if (_following)
            {
                SetFollowing(false);
                ManualBrowseStarted?.Invoke(this, EventArgs.Empty);
            }
            MoveCenter(target, animate);
        }

        private int LineAt(Point point) => (int)Math.Floor(CenteredLine + (point.Y - Bounds.Height / 2) / RowPitch + .5);

        private NoteHit? GetNoteHit(Point point)
        {
            var index = LineAt(point);
            if (index < 0 || index > LastLine || point.X < Inset || point.X >= Bounds.Width - Inset)
            {
                return null;
            }
            var rowCenter = Bounds.Height / 2 + (index - CenteredLine) * RowPitch;
            return new NoteHit(index, new Point(point.X - Inset, point.Y - rowCenter), GetLineHorizontalOffset(index), TextWidth);
        }

        private SimaiSourceNote? NoteAt(NoteHit hit)
        {
            var line = GetLine(hit.LineIndex);
            var offset = hit.HorizontalOffset;
            line.PrepareToWidth(offset + hit.TextWidth);
            if (line.IsComplete)
            {
                offset = Math.Min(offset, Math.Max(0, line.Width - hit.TextWidth));
            }
            var textPoint = new Point(hit.Position.X + offset, hit.Position.Y + line.Height / 2);
            return line.HitTestColumn(textPoint) is { } column ? Document!.GetNoteAtColumn(_difficulty, hit.LineIndex, column) : null;
        }

        /// <inheritdoc />
        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            if (LastLine < 0)
            {
                return;
            }
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) || Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y))
            {
                var horizontal = e.Delta.X != 0 ? e.Delta.X : e.Delta.Y;
                e.Handled = PanLine(LineAt(e.GetPosition(this)), -horizontal * 52);
            }
            else if (e.Delta.Y != 0 && !IsSingleLine)
            {
                BrowseTo(_verticalTarget - e.Delta.Y * 2.5);
                e.Handled = true;
            }
        }

        /// <inheritdoc />
        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            var point = e.GetCurrentPoint(this);
            if (_pointer is not null || LastLine < 0 || (e.Pointer.Type == PointerType.Mouse && !point.Properties.IsLeftButtonPressed))
            {
                return;
            }
            Focus();
            _pointer = e.Pointer;
            _dragOrigin = _lastPointer = point.Position;
            _dragLine = LineAt(point.Position);
            // Playback can move the rows during a tap. Capture the row position now and shape text only if it is tapped or held.
            _pressedHit = GetNoteHit(point.Position);
            _panAxis = PanAxis.None;
            e.Pointer.Capture(this);
            e.Handled = true;
        }

        /// <inheritdoc />
        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            var point = e.GetPosition(this);
            var hover = LineAt(point);
            if (_hoveredLine != hover)
            {
                _hoveredLine = hover;
                InvalidateVisual();
            }
            if (e.Pointer != _pointer)
            {
                if (_pointer is null && e.Pointer.Type == PointerType.Mouse)
                {
                    Cursor = GetNoteHit(point) is { } hit && NoteAt(hit) is not null ? NoteCursor.Value : null;
                }
                return;
            }
            if (_panAxis == PanAxis.None)
            {
                var total = point - _dragOrigin;
                if (Math.Abs(total.X) < 5 && Math.Abs(total.Y) < 5)
                {
                    return;
                }
                _panAxis = Math.Abs(total.X) > Math.Abs(total.Y) ? PanAxis.Horizontal : PanAxis.Vertical;
                _pressedHit = null;
                Cursor = null;
            }
            var delta = point - _lastPointer;
            _lastPointer = point;
            if (_panAxis == PanAxis.Horizontal)
            {
                PanLine(_dragLine, -delta.X);
            }
            else if (!IsSingleLine)
            {
                BrowseTo(CenteredLine - delta.Y / RowPitch, animate: false);
            }
            e.Handled = true;
        }

        /// <inheritdoc />
        protected override void OnPointerExited(PointerEventArgs e)
        {
            base.OnPointerExited(e);
            _hoveredLine = -1;
            Cursor = null;
            InvalidateVisual();
        }

        private void OnNoteHolding(object? sender, HoldingRoutedEventArgs e)
        {
            if (e.HoldingState == HoldingState.Started && e.PointerType != PointerType.Mouse
                && _pressedHit is { } hit && NoteAt(hit) is { } note)
            {
                _pressedHit = null;
                e.Handled = true;
                NoteInvoked?.Invoke(note, true);
            }
        }

        /// <inheritdoc />
        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (_pointer == e.Pointer)
            {
                var position = e.GetPosition(this);
                var travel = new Vector(position.X - _dragOrigin.X, position.Y - _dragOrigin.Y);
                var clicked = _pressedHit is { } hit && travel.Length < 5 ? NoteAt(hit) : null;
                _pointer = null;
                _pressedHit = null;
                _panAxis = PanAxis.None;
                e.Pointer.Capture(null);
                InvalidateVisual();
                e.Handled = true;
                if (clicked is { } note)
                {
                    var additive = (e.KeyModifiers & KeyModifiers.Shift) != 0;
                    NoteInvoked?.Invoke(note, additive);
                }
            }
        }

        /// <inheritdoc />
        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            if (_pointer == e.Pointer)
            {
                _pointer = null;
                _pressedHit = null;
                _panAxis = PanAxis.None;
                InvalidateVisual();
            }
        }

        /// <inheritdoc />
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (LastLine < 0)
            {
                return;
            }
            var page = Math.Max(1, Math.Floor(Bounds.Height / RowPitch) - 1);
            double? destination = e.Key switch
            {
                Key.Home => 0,
                Key.End => LastLine,
                Key.Up => _verticalTarget - 1,
                Key.Down => _verticalTarget + 1,
                Key.PageUp => _verticalTarget - page,
                Key.PageDown => _verticalTarget + page,
                _ => null
            };
            if (!IsSingleLine && destination is { } target)
            {
                BrowseTo(target);
                e.Handled = true;
            }
            else if (e.Key is Key.Left or Key.Right)
            {
                e.Handled = PanLine((int)Math.Round(CenteredLine), e.Key == Key.Left ? -48 : 48);
            }
        }

        private readonly record struct NotePulse(SimaiSourceNote Note, double Start);

        private readonly record struct NoteHit(int LineIndex, Point Position, double HorizontalOffset, double TextWidth);

        private enum PanAxis { None, Horizontal, Vertical }
    }
}
