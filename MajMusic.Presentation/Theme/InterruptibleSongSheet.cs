#nullable enable

using System.Collections.Specialized;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MajMusic.Presentation.Views;
using TKCode.Arc.Gestures;
using TKCode.Arc.Mobile;
using TKCode.Arc.Motion;

namespace MajMusic.Presentation.Theme
{
    /// <summary>Uses Arc's song sheet template with one reversible position for opening, dismissal and dragging.</summary>
    /// <remarks>One position drives the closed, compact and expanded resting points.</remarks>
    public sealed class InterruptibleSongSheet : Sheet
    {
        /// <summary>Reserves the measured navigation area below the sheet's own clipped viewport.</summary>
        public static readonly StyledProperty<double> BottomInsetProperty = AvaloniaProperty.Register<InterruptibleSongSheet, double>(
            nameof(BottomInset), coerce: (_, value) => double.IsFinite(value) ? Math.Max(0, value) : 0);
        /// <summary>Aligns the visible sheet with the player while the scrim still covers the page.</summary>
        public static readonly StyledProperty<Thickness> PanelGutterProperty =
            AvaloniaProperty.Register<InterruptibleSongSheet, Thickness>(nameof(PanelGutter), new Thickness(12, 0));
        /// <summary>Gets or sets the space outside the rounded panel in the sheet viewport.</summary>
        public Thickness PanelGutter
        {
            get => GetValue(PanelGutterProperty);
            set => SetValue(PanelGutterProperty, value);
        }
        /// <summary>Identifies the expanded resting point while retaining the inherited open state.</summary>
        public static readonly StyledProperty<bool> IsExpandedProperty = AvaloniaProperty.Register<InterruptibleSongSheet, bool>(
            nameof(IsExpanded), defaultBindingMode: BindingMode.TwoWay);
        /// <summary>Identifies expanded content during an upward preview as well as at its committed resting point.</summary>
        public static readonly DirectProperty<InterruptibleSongSheet, bool> ShowsExpandedContentProperty =
            AvaloniaProperty.RegisterDirect<InterruptibleSongSheet, bool>(nameof(ShowsExpandedContent), sheet => sheet.ShowsExpandedContent);
        /// <summary>Identifies the visible travel from the compact detent to the full detent.</summary>
        public static readonly DirectProperty<InterruptibleSongSheet, double> ExpansionProgressProperty =
            AvaloniaProperty.RegisterDirect<InterruptibleSongSheet, double>(nameof(ExpansionProgress), sheet => sheet.ExpansionProgress);
        /// <summary>Keeps the closed panel's outline beyond the viewport.</summary>
        private const double ClosedGap = 24;
        /// <summary>Finishes a tapped or released sheet promptly without changing direct pointer tracking.</summary>
        private static readonly TimeSpan SettleDuration = TimeSpan.FromMilliseconds(230);
        /// <summary>Starts each released transition quickly and eases smoothly into its resting position.</summary>
        private static readonly Easing SettleEaseOut = new SplineEasing(0.16, 1, 0.3, 1);
        /// <summary>Applies the shared position to the official panel without changing its layout.</summary>
        private readonly TranslateTransform _translation = new();
        /// <summary>Retains the content-sized panel from the Arc template.</summary>
        private Border? _panel;
        private SongSheetFace? _surface;

        /// <summary>Updates the transport from the same position used for touch and release motion.</summary>
        internal event Action? PositionChanged;

        internal double VisiblePanelHeight => Math.Max(0, PositionedPanelHeight - PanelOffset);
        internal double CompactHeight => CompactPanelHeight;

        private double _unreservedFooter;

        /// <summary>Moves the sheet's visible bottom to the player's top without resizing its body.</summary>
        internal void SetUnreservedFooter(double height)
        {
            if (_unreservedFooter == height)
            {
                return;
            }
            _unreservedFooter = height;
            UpdateViewportClip();
            if (_motion is { } motion)
            {
                UpdatePanelOffset(motion.Value);
                UpdateVisibleFace();
                PositionChanged?.Invoke();
            }
        }

        private double VisibleViewportHeight => Math.Max(0, Bounds.Height - _unreservedFooter);

        private void UpdateViewportClip()
        {
            var bounds = new Rect(0, 0, Bounds.Width, VisibleViewportHeight);
            if (_unreservedFooter <= 0)
            {
                Clip = null;
            }
            else if (Clip is not RectangleGeometry current || current.Rect != bounds)
            {
                Clip = new RectangleGeometry(bounds);
            }
        }

        /// <summary>Uses the raised player's face as the drawer background when they share a card.</summary>
        /// <param name="joined">Whether the drawer belongs to the playing track.</param>
        internal void SetPlayerJoined(bool joined)
        {
            if (_surface is not null)
            {
                _surface.Opacity = joined ? 0 : 1;
            }
        }
        /// <summary>Retains the title and grabber gesture surface.</summary>
        private Control? _handle;
        /// <summary>Retains the original scrollable content surface.</summary>
        private ScrollViewer? _body;
        /// <summary>Retains the content control under the initial contact for nested scrolling arbitration.</summary>
        private Control? _bodyGestureSource;
        /// <summary>Owns the sole animated progress for the attached template.</summary>
        private MotionValue<double>? _motion;
        /// <summary>Owns a drag beginning on the title or grabber.</summary>
        private DragTracker? _handleDrag;
        /// <summary>Owns a downward pull beginning at the top of the content.</summary>
        private DragTracker? _bodyDrag;
        /// <summary>Retains the current operation instead of an unobserved completion continuation.</summary>
        private Task<bool> _sheetUpdate = Task.FromResult(true);
        private TaskCompletionSource? _dragUpdate;
        private double _expansionProgress;
        /// <summary>Retains the measured padded body height used at the compact resting point.</summary>
        private double _compactContentHeight;
        /// <summary>Coalesces detent adjustments until the current layout pass completes.</summary>
        private bool _compactLayoutQueued;
        /// <summary>Retains the panel position at the start of a pointer drag.</summary>
        private double _dragOrigin;
        /// <summary>Indicates that the sheet must remain present through an unfinished exit.</summary>
        private bool _present;
        /// <summary>Indicates that the finger currently owns the position.</summary>
        private bool _dragging;
        /// <summary>Distinguishes a player-originated opening pull from a drag inside the sheet.</summary>
        private bool _interactiveOpening;
        /// <summary>Retains the displayed offset caught by an external opening pull.</summary>
        private double _interactiveOriginOffset;
        /// <summary>Retains the previous resting target for an interrupted external pull.</summary>
        private bool _interactiveOriginOpen;
        /// <summary>Retains the external gesture's expanded resting point for cancellation.</summary>
        private bool _interactiveOriginExpanded;
        /// <summary>Retains the sheet gesture's original expanded resting point.</summary>
        private bool _dragOriginExpanded;
        /// <summary>Suppresses intermediate retargets while committing two related public properties.</summary>
        private bool _committingDetent;
        /// <summary>Retains whether the actual translated pane has entered its expanded-content region.</summary>
        private bool _showsExpandedContent;
        /// <summary>Retains the installed motion policy for immediate settling when that policy changes.</summary>
        private ArcMotionLevel _level;

        /// <summary>Creates an overlay whose moving content cannot paint or catch touches below its viewport.</summary>
        public InterruptibleSongSheet()
        {
            ClipToBounds = true;
            ArcMotion.SetTracks(this, true);
            Classes.CollectionChanged += OnMotionPolicyChanged;
        }

        /// <summary>Gets or sets the measured distance from the overlay's bottom to the navigation bar's top.</summary>
        public double BottomInset
        {
            get => GetValue(BottomInsetProperty);
            set => SetValue(BottomInsetProperty, value);
        }

        /// <summary>Gets or sets whether the open pane rests at full height.</summary>
        public bool IsExpanded
        {
            get => GetValue(IsExpandedProperty);
            set => SetValue(IsExpandedProperty, value);
        }
        /// <summary>Supplies the content measured for the compact resting point before the template is applied.</summary>
        internal Control? CompactContent { get; set; }
        /// <summary>Gets whether a full-content preview is visible while dragging or expanded.</summary>
        public bool ShowsExpandedContent => _showsExpandedContent;

        /// <summary>Gets the fraction from compact to full using the displayed position, including during a reversed drag.</summary>
        public double ExpansionProgress => _expansionProgress;
        /// <summary>Gets whether a captured pointer currently controls the sheet.</summary>
        internal bool IsDragging => _dragging;
        /// <summary>Gets whether the released sheet has reached the expanded resting edge.</summary>
        internal bool IsFullyExpanded => IsOpen && IsExpanded && !IsDragging && ExpansionProgress == 1 && PanelOffset <= .001;

        /// <summary>Gets the opaque strip across the expanded sheet, excluding corners and the footer clip.</summary>
        internal Rect OpaqueBodyBounds(Visual relativeTo, bool opaquePlayer)
        {
            if (!IsFullyExpanded || _surface is not { } surface
                || !(opaquePlayer || surface is { Opacity: 1, Background: ISolidColorBrush { Opacity: 1, Color.A: 255 } })
                || surface.TranslatePoint(surface.VisibleBounds.Position, relativeTo) is not { } bodyOrigin
                || this.TranslatePoint(default, relativeTo) is not { } viewportOrigin)
            {
                return default;
            }
            var corners = surface.CornerRadius;
            var inner = new Rect(bodyOrigin, surface.VisibleBounds.Size).Deflate(new Thickness(
                0, Math.Max(corners.TopLeft, corners.TopRight) + 1,
                0, Math.Max(corners.BottomLeft, corners.BottomRight) + 1));
            return inner.Intersect(new Rect(viewportOrigin, new Size(Bounds.Width, VisibleViewportHeight)));
        }

        /// <summary>Notifies the host before the first frame of a captured drag.</summary>
        internal event Action? DragStarted;
        /// <summary>Notifies the host once the new resting target and its settle task are available.</summary>
        internal event Action? Settling;

        /// <summary>Gets opening progress from zero when closed to one at either open resting point.</summary>
        public double TransitionProgress => Math.Clamp((ClosedOffset - PanelOffset) / (CompactPanelHeight + ClosedGap), 0, 1);
        /// <summary>Gets the actual panel offset below its expanded resting point, in device-independent pixels.</summary>
        public new double PanelOffset => _translation.Y;
        /// <summary>Gets completion of the current transition; false means that another target interrupted it.</summary>
        public Task<bool> SheetUpdate => _sheetUpdate;
        /// <summary>Completes when the finger releases the sheet or the template is removed.</summary>
        internal Task DragUpdate => _dragUpdate?.Task ?? Task.CompletedTask;
        /// <summary>Identifies a new gesture or a new resting target, even when motion is disabled.</summary>
        internal int MotionRevision { get; private set; }
        /// <summary>Gets the distance required to move the complete panel beyond the bottom edge.</summary>
        private double ClosedOffset => PositionedPanelHeight + ClosedGap;
        /// <summary>Gets the stable full-height pane size used for all three resting points.</summary>
        private double FullPanelHeight => Math.Max(0, Bounds.Height - PanelGutter.Top - PanelGutter.Bottom)
            * Math.Clamp(MaxHeightFraction, 0.1, 1);

        /// <summary>Gets the height between the handle's upper resting edge and the visibly moving footer.</summary>
        private double PositionedPanelHeight => Math.Max(0, VisibleViewportHeight - PanelGutter.Top - PanelGutter.Bottom)
            * Math.Clamp(MaxHeightFraction, 0.1, 1);
        /// <summary>Gets the frame height above and below the compact body.</summary>
        private double FrameHeight => _practiceFullscreen ? 0 : (_handle is { Bounds.Height: > 0 } handle
            ? handle.Bounds.Height + handle.Margin.Top + handle.Margin.Bottom : 20)
            + BorderThickness.Top + BorderThickness.Bottom;
        private bool _practiceFullscreen;

        /// <summary>Gives the practice surface the space normally reserved for the sheet grabber.</summary>
        internal void SetPracticeFullscreen(bool fullscreen)
        {
            _practiceFullscreen = fullscreen;
            if (_handle is not null)
            {
                _handle.IsVisible = !fullscreen;
            }
            UpdatePanelSize();
        }

        /// <summary>Gets the height of the song information, actions and grabber.</summary>
        private double CompactPanelHeight => Math.Min(FullPanelHeight, FrameHeight +
            (_compactContentHeight > 0 ? _compactContentHeight : 172));
        /// <summary>Gets the compact pane's distance below the expanded resting point.</summary>
        private double CompactOffset => Math.Max(0, PositionedPanelHeight - CompactPanelHeight);
        // The animation's three stops stay fixed when the footer resizes; pointer travel is measured in pixels.
        private double TargetPosition => IsOpen ? IsExpanded ? 2 : 1 : 0;
        private double _dragOffset;
        private double _dragCompactOffset;
        private double _dragClosedOffset;
        private double _releaseCorrection;
        private double _releasePosition;
        private double? _pendingDragOffset;
        private Action<TimeSpan>? _pointerFrame;
        private bool _pointerFramePending;
        private int _templateRevision;

        private void BeginPointerTracking()
        {
            _dragOffset = PanelOffset;
            _pendingDragOffset = null;
            // From full height the footer still contains chart information. Both lower stops are
            // measured against the viewport they will occupy after those rows have folded away.
            var footer = _unreservedFooter * Math.Clamp(MaxHeightFraction, 0.1, 1);
            _dragCompactOffset = CompactOffset + footer;
            _dragClosedOffset = ClosedOffset + footer;
            _releaseCorrection = 0;
            _dragging = true;
            MotionRevision++;
            _dragUpdate ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            DragStarted?.Invoke();
            PositionChanged?.Invoke();
        }

        /// <summary>Retains the latest contact for the next display frame.</summary>
        private void MoveToPointer(double offset)
        {
            var next = Math.Clamp(offset, 0, _dragClosedOffset);
            _pendingDragOffset = next == _dragOffset ? null : next;
            if (_pendingDragOffset is null || _pointerFramePending)
            {
                return;
            }
            if (TopLevel.GetTopLevel(this) is { } host && _pointerFrame is { } callback)
            {
                _pointerFramePending = true;
                host.RequestAnimationFrame(callback);
            }
            else
            {
                ApplyPointerPosition();
            }
        }

        /// <summary>Commits one actual pointer location without easing or changing the release coordinate space.</summary>
        private void ApplyPointerPosition()
        {
            var offset = _pendingDragOffset;
            _pendingDragOffset = null;
            if (!_dragging || _motion is null || offset is not { } next)
            {
                return;
            }
            _dragOffset = next;
            var position = _dragOffset >= _dragCompactOffset
                ? (_dragClosedOffset - _dragOffset) / (_dragClosedOffset - _dragCompactOffset)
                : 2 - _dragOffset / _dragCompactOffset;
            _motion.Jump(position);
        }

        /// <summary>Catches the current position for a pull beginning on the player.</summary>
        /// <returns>Whether the attached sheet is ready to follow the pointer.</returns>
        public bool BeginInteractiveOpen()
        {
            ApplyTemplate();
            if (_motion is null || _panel is null)
            {
                return false;
            }

            _motion.Stop();
            _interactiveOriginOpen = IsOpen;
            _interactiveOriginExpanded = IsExpanded;
            _interactiveOpening = true;
            BeginPointerTracking();
            _present = true;
            _panel.IsVisible = true;
            IsHitTestVisible = true;
            UpdatePanelSize();
            _panel.UpdateLayout();
            MeasureCompactContent();
            ApplyPosition(_motion.Value);
            _interactiveOriginOffset = Math.Min(PanelOffset, FullPanelHeight);
            return true;
        }

        /// <summary>Moves the panel by the finger's actual travel, without easing or a speed limit.</summary>
        /// <param name="upwardDistance">Upward travel from the original player contact, in logical pixels.</param>
        public void UpdateInteractiveOpen(double upwardDistance)
        {
            if (_interactiveOpening && _motion is not null && double.IsFinite(upwardDistance))
            {
                var offset = _interactiveOriginOffset - upwardDistance;
                MoveToPointer(_interactiveOriginOpen && !IsDismissible ? Math.Min(offset, _dragCompactOffset) : offset);
            }
        }

        /// <summary>Settles an external pull from its current position after release or cancellation.</summary>
        /// <param name="upwardVelocity">The final upward pointer velocity, in logical pixels per second.</param>
        /// <param name="cancelled">Whether capture, viewport or playback ownership invalidated the gesture.</param>
        /// <param name="reachedUpperHalf">Whether release reached the upper half of the mobile screen.</param>
        public void EndInteractiveOpen(double upwardVelocity, bool cancelled = false, bool reachedUpperHalf = false)
        {
            if (!_interactiveOpening)
            {
                return;
            }

            _interactiveOpening = false;
            if (cancelled)
            {
                CommitDetent(_interactiveOriginOpen, _interactiveOriginExpanded);
                return;
            }
            ApplyPointerPosition();
            if (_interactiveOriginOpen)
            {
                SettleOpenDrag(_interactiveOriginOffset, _interactiveOriginExpanded, -upwardVelocity);
                return;
            }
            var distance = _interactiveOriginOffset - PanelOffset;
            var open = distance >= 8 || TransitionProgress >= 0.5 || upwardVelocity > 500 && distance >= 6;
            var expanded = open && (reachedUpperHalf && distance > 32 || ExpansionProgress > 0.5);
            CommitDetent(open, expanded);
        }

        /// <inheritdoc />
        protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
        {
            // Sheet's template hook installs its private spring and drag writers. ContentControl has no
            // template hook of its own; its presenter registers independently, so only that private engine is replaced.
            DisconnectTemplate();
            _panel = e.NameScope.Find<Border>("PART_Panel");
            _surface = e.NameScope.Find<SongSheetFace>("PART_Surface");
            _handle = e.NameScope.Find<Control>("PART_Handle");
            if (_handle is not null)
            {
                _handle.IsVisible = !_practiceFullscreen;
            }
            _body = e.NameScope.Find<ScrollViewer>("PART_Body");
            if (e.NameScope.Find<TextBlock>("PART_Title") is { } title)
            {
                title.IsVisible = false;
            }
            ConnectTemplate();
        }

        /// <inheritdoc />
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            ConnectTemplate();
        }

        /// <inheritdoc />
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            DisconnectTemplate();
            base.OnDetachedFromVisualTree(e);
        }

        /// <inheritdoc />
        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            if (change.Property == IsOpenProperty || change.Property == IsExpandedProperty)
            {
                // Keep the inherited public property and its bindings, without starting the private Arc spring.
                if (!_committingDetent)
                {
                    if (change.Property == IsOpenProperty && !IsOpen && IsExpanded)
                    {
                        CommitDetent(false, false);
                    }
                    else if (change.Property == IsExpandedProperty && IsExpanded && !IsOpen)
                    {
                        CommitDetent(true, true);
                    }
                    else
                    {
                        UpdatePanelSize();
                        TransitionToTarget();
                    }
                }
                return;
            }

            base.OnPropertyChanged(change);
            if (change.Property == BottomInsetProperty)
            {
                SetCurrentValue(MarginProperty, new Thickness(Margin.Left, Margin.Top, Margin.Right, BottomInset));
                if (BottomInset > 0)
                {
                    SetCurrentValue(SafeAreaBottomProperty, 0d);
                }
                else
                {
                    ClearValue(SafeAreaBottomProperty);
                }
            }

            if (change.Property == BoundsProperty || change.Property == MaxHeightFractionProperty || change.Property == PanelGutterProperty)
            {
                if (change.Property == BoundsProperty)
                {
                    UpdateViewportClip();
                }
                UpdatePanelSize();
                RetargetLayout();
            }
        }

        /// <summary>Attaches one motion driver and the original template's gesture surfaces.</summary>
        private void ConnectTemplate()
        {
            if (_panel is null || _motion is not null)
            {
                return;
            }

            _panel.RenderTransform = _translation;
            _panel.SizeChanged += OnPanelSizeChanged;
            _level = ArcMotion.GetEffectiveLevel(this);
            var revision = ++_templateRevision;
            _pointerFrame = _ =>
            {
                if (revision == _templateRevision)
                {
                    _pointerFramePending = false;
                    ApplyPointerPosition();
                }
            };
            _motion = new MotionValue<double>(this, TargetPosition, MotionVectors.Double);
            _motion.Changed += ApplyPosition;
            _present = IsOpen;
            UpdatePanelSize();
            ApplyPosition(TargetPosition);
            if (_handle is not null)
            {
                _handle.SizeChanged += OnCompactLayoutChanged;
                _handleDrag = CreateDrag(_handle, false);
            }

            if (CompactContent is { } compact)
            {
                compact.SizeChanged += OnCompactLayoutChanged;
            }

            if (_body is not null)
            {
                _bodyDrag = CreateDrag(_body, true);
                _bodyDrag.Starting += OnBodyDragStarting;
                _body.AddHandler(PointerPressedEvent, OnBodyPointerPressed, RoutingStrategies.Tunnel, true);
            }
        }

        /// <summary>Stops all template work before detach or template replacement.</summary>
        private void DisconnectTemplate()
        {
            _templateRevision++;
            _pointerFrame = null;
            _pointerFramePending = false;
            _pendingDragOffset = null;
            _interactiveOpening = false;
            _dragging = false;
            _bodyGestureSource = null;
            if (_handle is not null)
            {
                _handle.SizeChanged -= OnCompactLayoutChanged;
            }
            if (CompactContent is { } compact)
            {
                compact.SizeChanged -= OnCompactLayoutChanged;
            }
            _body?.RemoveHandler(PointerPressedEvent, OnBodyPointerPressed);
            _handleDrag?.Dispose();
            _handleDrag = null;
            _bodyDrag?.Dispose();
            _bodyDrag = null;
            if (_motion is not null)
            {
                _motion.Changed -= ApplyPosition;
                _motion.Dispose();
                _motion = null;
            }

            if (_panel is not null)
            {
                _panel.SizeChanged -= OnPanelSizeChanged;
            }

            _sheetUpdate = Task.FromResult(true);
            FinishDragUpdate();
        }

        /// <summary>Retargets from the currently displayed position without carrying the old direction's velocity.</summary>
        private void TransitionToTarget()
        {
            var wasDragging = _dragging;
            _dragging = false;
            _pendingDragOffset = null;
            AnimateToTarget();
            FinishDragUpdate();
            if (wasDragging)
            {
                PositionChanged?.Invoke();
            }
            Settling?.Invoke();
        }

        private void FinishDragUpdate()
        {
            MotionRevision++;
            _dragUpdate?.TrySetResult();
            _dragUpdate = null;
        }

        private void AnimateToTarget()
        {
            if (_motion is null || _panel is null)
            {
                ApplyPosition(TargetPosition);
                return;
            }

            var displayedOffset = PanelOffset;
            _interactiveOpening = false;
            _motion.Stop();
            _releasePosition = _motion.Value;
            _releaseCorrection = displayedOffset - OffsetForPosition(_releasePosition);
            if (IsOpen)
            {
                _present = true;
                _panel.IsVisible = true;
                IsHitTestVisible = true;
                UpdatePanelSize();
                _panel.UpdateLayout();
                MeasureCompactContent();
                ApplyPosition(_motion.Value);
                if (!IsKeyboardFocusWithin)
                {
                    Focus();
                }
            }

            var target = TargetPosition;
            if (Math.Abs(_motion.Value - target) < 0.000001 || !IsEffectivelyVisible ||
                ArcMotion.GetEffectiveLevel(this) != ArcMotionLevel.Full)
            {
                _motion.Jump(target);
                _sheetUpdate = Task.FromResult(true);
                return;
            }

            _sheetUpdate = _motion.AnimateTo(target, MotionSpec.Tween(SettleDuration, SettleEaseOut));
        }

        /// <summary>Keeps a grabbed edge under the pointer and leaves a released tween on its original clock.</summary>
        private void RetargetLayout()
        {
            if (_motion is null)
            {
                return;
            }
            ApplyPosition(_motion.Value);
        }

        private double OffsetForPosition(double position) => position <= 1
            ? ClosedOffset - Math.Max(0, position) * (ClosedOffset - CompactOffset)
            : CompactOffset * (2 - Math.Min(position, 2));

        /// <summary>Projects the same displayed position onto the drawer and its contents.</summary>
        /// <param name="position">The position along the closed (0), compact (1) and full (2) detents.</param>
        private void ApplyPosition(double position)
        {
            var expansion = Math.Clamp(position - 1, 0, 1);
            UpdatePanelOffset(position);
            SetAndRaise(ExpansionProgressProperty, ref _expansionProgress, expansion);
            SetAndRaise(ShowsExpandedContentProperty, ref _showsExpandedContent,
                IsExpanded || expansion > 0);
            UpdateBodySize();
            if (!IsOpen && !_dragging && position <= 0)
            {
                _present = false;
            }

            IsHitTestVisible = IsOpen || _present;
            if (_panel is not null)
            {
                _panel.IsVisible = IsOpen || _present;
            }
            UpdateVisibleFace();
            PositionChanged?.Invoke();
        }

        /// <summary>Retargets the position after footer layout without republishing the reveal or detent.</summary>
        private void UpdatePanelOffset(double position)
        {
            // Rounded footer heights do not feed back into the stationary pointer coordinate system.
            var remaining = TargetPosition != _releasePosition
                ? Math.Clamp((TargetPosition - position) / (TargetPosition - _releasePosition), 0, 1) : 0;
            var offset = _dragging ? _dragOffset : OffsetForPosition(position) + _releaseCorrection * remaining;
            _translation.Y = Math.Clamp(offset, 0, ClosedOffset);
        }

        /// <summary>Closes the rounded stroke at the viewport edge of the translated drawer.</summary>
        private void UpdateVisibleFace()
        {
            var width = Math.Max(0, Bounds.Width - PanelGutter.Left - PanelGutter.Right);
            var height = Math.Max(0, Bounds.Height - PanelGutter.Top - PanelGutter.Bottom);
            var top = height - FullPanelHeight + PanelOffset;
            var bottom = height - _unreservedFooter;
            _surface?.SetVisibleBounds(new Rect(0, top, width, Math.Max(0, bottom - top)));
        }

        /// <summary>Keeps one full-size pane within the current page so translation alone defines its resting point.</summary>
        private void UpdatePanelSize()
        {
            if (_panel is not null)
            {
                _panel.MaxHeight = FullPanelHeight;
                _panel.Height = FullPanelHeight;
                UpdateBodySize();
            }
        }

        /// <summary>Fits the live body to the visible detent while keeping its fixed actions above the lower viewport edge.</summary>
        private void UpdateBodySize()
        {
            if (_body is null)
            {
                return;
            }
            var height = ShowsExpandedContent ? FullPanelHeight : CompactPanelHeight;
            _body.Height = Math.Max(0, height - FrameHeight);
            _body.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
            _body.VerticalScrollBarVisibility = ShowsExpandedContent ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Hidden;
        }

        /// <summary>Updates the compact resting point after the body or grabber has been measured.</summary>
        /// <param name="sender">The measured grabber or song information.</param>
        /// <param name="e">Its updated measured size.</param>
        private void OnCompactLayoutChanged(object? sender, SizeChangedEventArgs e)
        {
            if (_compactLayoutQueued || !IsOpen || IsExpanded)
            {
                return;
            }
            _compactLayoutQueued = true;
            Dispatcher.UIThread.Post(() =>
            {
                _compactLayoutQueued = false;
                if (_motion is not null && IsOpen && !IsExpanded && !_dragging)
                {
                    MeasureCompactContent();
                    RetargetLayout();
                }
            }, DispatcherPriority.Render);
        }

        /// <summary>Measures the compact content while its full set of actions is available.</summary>
        private void MeasureCompactContent()
        {
            if (!IsExpanded && ExpansionProgress <= 0 && CompactContent is { Bounds.Height: > 0 } compact)
            {
                _compactContentHeight = compact.Bounds.Height + compact.Margin.Top + compact.Margin.Bottom;
            }
        }

        /// <summary>Commits a resting point atomically before starting one reversible settle.</summary>
        /// <param name="open">Whether at least the compact pane remains open.</param>
        /// <param name="expanded">Whether the pane rests at full height.</param>
        private void CommitDetent(bool open, bool expanded)
        {
            _committingDetent = true;
            try
            {
                SetCurrentValue(IsExpandedProperty, open && expanded);
                SetCurrentValue(IsOpenProperty, open);
            }
            finally
            {
                _committingDetent = false;
            }
            UpdatePanelSize();
            TransitionToTarget();
        }

        /// <summary>Settles to the committed resting point when inherited motion is reduced or disabled.</summary>
        /// <param name="sender">The Arc policy classes.</param>
        /// <param name="e">The updated motion classification.</param>
        private void OnMotionPolicyChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            var level = ArcMotion.GetEffectiveLevel(this);
            if (_level != level)
            {
                _level = level;
                if (!_dragging)
                {
                    TransitionToTarget();
                }
            }
        }

        /// <summary>Recomputes only the pixel offset when content or the viewport changes size.</summary>
        /// <param name="sender">The Arc panel.</param>
        /// <param name="e">Its new measured size.</param>
        private void OnPanelSizeChanged(object? sender, SizeChangedEventArgs e)
        {
            RetargetLayout();
        }

        /// <summary>Creates the same axis-locked recognizer for the grip and non-interactive drawer content.</summary>
        /// <param name="surface">The existing template gesture surface.</param>
        /// <param name="content">Whether touches must defer to content scrolling.</param>
        /// <returns>The owned gesture recognizer.</returns>
        private DragTracker CreateDrag(Control surface, bool content)
        {
            var tracker = new DragTracker(surface, new DragOptions
            {
                Axis = DragAxis.Vertical,
                Threshold = content ? 4 : 3,
                RejectCrossAxis = content,
                HandledEventsToo = content,
            })
            {
                CanBegin = _ => DataContext is not MajMusic.Presentation.ViewModels.MainViewModel { IsChartFullscreen: true } &&
                    DataContext is not MajMusic.Presentation.ViewModels.MainViewModel { IsPracticeLocked: true } && IsOpen,
            };
            tracker.Started += OnDragStarted;
            tracker.Moved += OnDragMoved;
            tracker.Completed += OnDragCompleted;
            tracker.Cancelled += OnDragCancelled;
            return tracker;
        }

        /// <summary>Leaves ordinary scrolling with the content until a downward pull reaches its top.</summary>
        /// <param name="sender">The content recognizer.</param>
        /// <param name="e">The proposed content drag.</param>
        private void OnBodyDragStarting(object? sender, DragGestureEventArgs e)
        {
            for (Visual? element = _bodyGestureSource; element is not null && element != _body; element = element.GetVisualParent())
            {
                if (element is TextBox or Avalonia.Controls.Button or RangeBase or GridSplitter
                    or PracticeTimeline or ChartSourcePane or Border { Child: ChartSourcePane })
                {
                    e.Cancel = true;
                    return;
                }
                if (element is ScrollViewer scroll && scroll.Extent.Height > scroll.Viewport.Height + 1
                    && (scroll.Offset.Y > 0.5 || e.Offset.Y < 0))
                {
                    e.Cancel = true;
                    return;
                }
            }
        }

        /// <summary>Remembers nested comment scrolling before Arc claims a vertical gesture.</summary>
        /// <param name="sender">The outer sheet body.</param>
        /// <param name="e">The original contact.</param>
        private void OnBodyPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            _bodyGestureSource = e.Source as Control;
        }

        /// <summary>Catches the displayed position without first moving to the previous animation target.</summary>
        /// <param name="sender">The active recognizer.</param>
        /// <param name="e">The pointer's accumulated displacement.</param>
        private void OnDragStarted(object? sender, DragGestureEventArgs e)
        {
            _motion?.Stop();
            BeginPointerTracking();
            _dragOrigin = PanelOffset;
            _dragOriginExpanded = IsExpanded;
        }

        /// <summary>Tracks the full travel since contact, including the movement which crossed the drag threshold.</summary>
        /// <param name="sender">The active recognizer.</param>
        /// <param name="e">The pointer's accumulated displacement.</param>
        private void OnDragMoved(object? sender, DragGestureEventArgs e)
        {
            if (_dragging && _motion is not null)
            {
                MoveFromGrip(e.Offset.Y);
            }
        }

        /// <summary>Tracks the grip across every available stop using the same pointer origin.</summary>
        /// <param name="displacement">Downward travel from the original contact, in logical pixels.</param>
        private void MoveFromGrip(double displacement)
        {
            var limit = IsDismissible ? _dragClosedOffset : _dragCompactOffset;
            MoveToPointer(Math.Min(_dragOrigin + displacement, limit));
        }

        /// <summary>Closes a downward flick or settles the caught panel from its actual release position.</summary>
        /// <param name="sender">The completing recognizer.</param>
        /// <param name="e">The pointer's release velocity.</param>
        private void OnDragCompleted(object? sender, DragGestureEventArgs e)
        {
            if (!_dragging)
            {
                return;
            }

            MoveFromGrip(e.Offset.Y);
            ApplyPointerPosition();
            SettleOpenDrag(_dragOrigin, _dragOriginExpanded, e.Velocity.Y);
        }

        /// <summary>Chooses a stop from the released finger position in the gesture's original coordinate space.</summary>
        /// <param name="originOffset">The panel offset when the finger caught it.</param>
        /// <param name="fromExpanded">Whether the gesture started with the expanded stop selected.</param>
        /// <param name="velocity">The final downward pointer velocity in logical pixels per second.</param>
        private void SettleOpenDrag(double originOffset, bool fromExpanded, double velocity)
        {
            if (Math.Abs(_dragOffset - originOffset) < 8)
            {
                CommitDetent(true, fromExpanded);
                return;
            }
            // Even a fast release at the compact edge should rest there. Limit momentum to less
            // than half the distance to the next stop, allowing a longer drag to cross it freely.
            var compactTravel = _dragClosedOffset - _dragCompactOffset;
            var maxProjection = Math.Min(64, compactTravel / 3);
            var projected = _dragOffset + Math.Clamp(velocity * 0.12, -maxProjection, maxProjection);
            var dismiss = IsDismissible && (projected >= _dragCompactOffset + compactTravel / 2 ||
                !fromExpanded && projected > originOffset + 48);
            var expand = projected < _dragCompactOffset / 2;
            if (fromExpanded && projected > originOffset + 36)
            {
                expand = false;
            }
            else if (!fromExpanded && projected < originOffset - 36)
            {
                expand = true;
            }
            CommitDetent(!dismiss, expand);
        }

        /// <summary>Settles a cancelled gesture from its current position without retaining pointer velocity.</summary>
        /// <param name="sender">The cancelled recognizer.</param>
        /// <param name="e">The last pointer state.</param>
        private void OnDragCancelled(object? sender, DragGestureEventArgs e)
        {
            if (_dragging)
            {
                CommitDetent(true, _dragOriginExpanded);
            }
        }
    }
}
