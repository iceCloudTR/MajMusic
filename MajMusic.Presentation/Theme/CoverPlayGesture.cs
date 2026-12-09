#nullable enable

using System.Collections.Specialized;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Rendering;
using Avalonia.VisualTree;
using MajMusic.Core.Models;
using MajMusic.Presentation.Views;
using TKCode.Arc.Motion;

namespace MajMusic.Presentation.Theme
{
    /// <summary>Plays a captured song after a reversible cover-corner gesture without moving its card or intercepting the rest of its artwork.</summary>
    public sealed class CoverPlayGesture : Control, ICustomHitTest
    {
        /// <summary>Identifies the square cover's fraction of the surrounding card width.</summary>
        public static readonly StyledProperty<double> CoverFractionProperty = AvaloniaProperty.Register<CoverPlayGesture, double>(nameof(CoverFraction), .5);
        /// <summary>Identifies the current theme's restrained interaction accent.</summary>
        public static readonly StyledProperty<IBrush?> AccentProperty = AvaloniaProperty.Register<CoverPlayGesture, IBrush?>(nameof(Accent), Brushes.MediumPurple);
        /// <summary>Identifies the theme-aware background underneath the translucent play glyph.</summary>
        public static readonly StyledProperty<IBrush?> SurfaceBrushProperty = AvaloniaProperty.Register<CoverPlayGesture, IBrush?>(nameof(SurfaceBrush), Brushes.Black);
        /// <summary>Identifies the already decoded cover shared with the image below the lens.</summary>
        public static readonly StyledProperty<IImage?> ArtworkProperty = AvaloniaProperty.Register<CoverPlayGesture, IImage?>(nameof(Artwork));
        /// <summary>Chooses the material painted over the album artwork.</summary>
        public static readonly StyledProperty<SurfaceStyle> ArtworkMaterialProperty =
            AvaloniaProperty.Register<CoverPlayGesture, SurfaceStyle>(nameof(ArtworkMaterial), SurfaceStyle.LiquidGlass);
        private Bitmap? _frostedCover;
        /// <summary>Identifies the directional edge highlight around the lens.</summary>
        public static readonly StyledProperty<IBrush?> RimBrushProperty = AvaloniaProperty.Register<CoverPlayGesture, IBrush?>(nameof(RimBrush));
        /// <summary>Identifies the theme-aware play-glyph and focus-ring color.</summary>
        public static readonly StyledProperty<IBrush?> GlyphBrushProperty = AvaloniaProperty.Register<CoverPlayGesture, IBrush?>(nameof(GlyphBrush), Brushes.White);
        /// <summary>Exposes the real reversible paint progress without changing layout.</summary>
        public static readonly DirectProperty<CoverPlayGesture, double> ProgressProperty = AvaloniaProperty.RegisterDirect<CoverPlayGesture, double>(nameof(Progress), control => control.Progress);
        /// <summary>Retains a centered play shape on this control's dispatcher without allocating during an animation.</summary>
        private readonly Geometry _playGlyph = Geometry.Parse("M -2.7,-4.55 C -3.15,-4.8 -3.65,-4.5 -3.65,-3.98 L -3.65,3.98 C -3.65,4.5 -3.15,4.8 -2.7,4.55 L 4.35,.65 C 4.86,.36 4.86,-.36 4.35,-.65 Z");
        /// <summary>Caps the actual speed of both the moving center and growing button edges in logical pixels per second.</summary>
        private const double MaximumEdgeSpeed = 2200;
        /// <summary>Prevents small cards from traversing the complete path too quickly.</summary>
        private const double MaximumProgressSpeed = 8;
        /// <summary>Follows the remaining physical distance with immediate response and a fast-to-slow finish.</summary>
        private const double ResponseRate = 30;
        /// <summary>Finishes the subpixel tail without extending an imperceptible animation.</summary>
        private const double FinishDistance = .12;
        /// <summary>Defines the deliberate horizontal travel required before a release commits playback.</summary>
        private const double CommitProgress = .62;
        /// <summary>Defines the travel before a pending press becomes a horizontal or vertical gesture.</summary>
        private const double DirectionSlop = 8;
        /// <summary>Keeps a successful exit absent while the playback interface responds.</summary>
        private const double RestoreDelaySeconds = .12;
        /// <summary>Restores the resting affordance through opacity without replaying its travel.</summary>
        private const double RestoreDurationSeconds = .14;
        /// <summary>Retains the latest finger or automatic destination independently of the displayed progress.</summary>
        private double _targetProgress;
        /// <summary>Owns one versioned display-frame callback until the current target is reached.</summary>
        private Action<TimeSpan>? _frameCallback;
        /// <summary>Records the previous display timestamp without accumulating time while idle.</summary>
        private TimeSpan? _lastFrameTime;
        /// <summary>Prevents duplicate animation-frame registrations for a single control.</summary>
        private bool _framePending;
        /// <summary>Completes one release or automatic action when its visible trajectory finishes.</summary>
        private TaskCompletionSource<bool>? _transitionCompletion;
        /// <summary>Retains the actual reversible progress along the complete trajectory.</summary>
        private double _progress;
        /// <summary>Restores an exited button independently of its already reset geometry.</summary>
        private bool _restoring;
        /// <summary>Retains display-frame time spent in the finite restore delay and fade.</summary>
        private double _restoreElapsed;
        /// <summary>Hides the geometric reset and fades the button back at its resting location.</summary>
        private double _restoreOpacity = 1;
        /// <summary>Tracks the pointer whose initial press hit the cover-corner circle.</summary>
        private IPointer? _pointer;
        /// <summary>Tracks the resident page's input gate only while a pointer is held.</summary>
        private Control? _pointerPage;
        /// <summary>Stores the pointer's initial position independently of the animated circle.</summary>
        private Point _pressPosition;
        /// <summary>Distinguishes a deliberate horizontal drag from an ordinary click.</summary>
        private bool _dragging;
        /// <summary>Rejects another activation while a release or click is settling.</summary>
        private bool _settling;
        /// <summary>Retains a committed activation across a change of the effective motion policy.</summary>
        private bool _commitPending;
        /// <summary>Suppresses repeated keyboard activations until the original key is released.</summary>
        private bool _keyHeld;
        /// <summary>Rejects completion belonging to a recycled, canceled or detached card.</summary>
        private long _version;
        /// <summary>Identifies a currently rendered card that can request playback.</summary>
        private bool _attached;
        /// <summary>Retains the effective Arc motion preference used for the current paint.</summary>
        private ArcMotionLevel _level;
        /// <summary>Caches the glass edge independently of frame-by-frame geometry.</summary>
        private Pen? _edgePen;
        /// <summary>Caches the keyboard focus outline independently of frame-by-frame geometry.</summary>
        private Pen? _focusPen;
        /// <summary>Exposes the currently observed completion or rollback.</summary>
        private Task _transitionUpdate = Task.CompletedTask;

        /// <summary>Creates a theme-aware, keyboard-accessible overlay that reserves no layout space of its own.</summary>
        public CoverPlayGesture()
        {
            Focusable = true;
            ClipToBounds = true;
            ArcMotion.SetTracks(this, true);
            SetValue(IsHoldingEnabledProperty, false);
            AutomationProperties.SetName(this, "播放这首");
            Classes.CollectionChanged += OnMotionPolicyChanged;
            DataContextChanged += OnSourceChanged;
            AddHandler(TappedEvent, OnTapHandled, RoutingStrategies.Tunnel);
            AddHandler(DoubleTappedEvent, OnTapHandled, RoutingStrategies.Tunnel);
            AddHandler(ContextRequestedEvent, OnContextHandled, RoutingStrategies.Tunnel);
            RefreshPens();
        }

        /// <summary>Occurs once after an explicitly completed click or drag has finished its outgoing animation.</summary>
        public event EventHandler? PlayRequested;
        /// <summary>Gets or sets the cover-width fraction; loose and small cards use one half, compact cards one third.</summary>
        public double CoverFraction
        {
            get => GetValue(CoverFractionProperty);
            set => SetValue(CoverFractionProperty, value);
        }
        /// <summary>Gets or sets the current theme's interaction accent.</summary>
        public IBrush? Accent
        {
            get => GetValue(AccentProperty);
            set => SetValue(AccentProperty, value);
        }
        /// <summary>Gets or sets the current theme's translucent play-button surface.</summary>
        public IBrush? SurfaceBrush
        {
            get => GetValue(SurfaceBrushProperty);
            set => SetValue(SurfaceBrushProperty, value);
        }
        /// <summary>Gets or sets the active cover shortcut material.</summary>
        public SurfaceStyle ArtworkMaterial
        {
            get => GetValue(ArtworkMaterialProperty);
            set => SetValue(ArtworkMaterialProperty, value);
        }
        /// <summary>Gets or sets the cached artwork painted underneath this control.</summary>
        public IImage? Artwork
        {
            get => GetValue(ArtworkProperty);
            set => SetValue(ArtworkProperty, value);
        }
        /// <summary>Gets or sets the lens rim drawn on top of the tinted cover.</summary>
        public IBrush? RimBrush
        {
            get => GetValue(RimBrushProperty);
            set => SetValue(RimBrushProperty, value);
        }
        /// <summary>Gets or sets the current theme's play-glyph color.</summary>
        public IBrush? GlyphBrush
        {
            get => GetValue(GlyphBrushProperty);
            set => SetValue(GlyphBrushProperty, value);
        }
        /// <summary>Gets the actual position along the reversible growth and exit trajectory.</summary>
        public double Progress => _progress;
        /// <summary>Gets completion of the current click, committed drag or rollback.</summary>
        public Task TransitionUpdate => _transitionUpdate;

        /// <summary>Keeps the quick-play target within the artwork, with room for a fingertip even on small cards.</summary>
        /// <param name="point">The point relative to this full-card overlay.</param>
        /// <returns>Whether this point belongs to the initial play affordance.</returns>
        public bool HitTest(Point point)
        {
            if (!IsEffectivelyEnabled || _restoring && _restoreOpacity <= .01 || Bounds.Width <= 0 || Bounds.Height <= 0)
            {
                return false;
            }

            var (center, halfSize) = InitialButton(out var cover);
            // Keep a small gutter at the artwork seam: a rounded pointer coordinate on the title side still opens details.
            var area = cover.Deflate(Math.Min(3, cover.Width / 4));
            var side = Math.Min(area.Width, Math.Max(44, 2 * halfSize));
            var left = Math.Clamp(center.X - side / 2, area.Left, Math.Max(area.Left, area.Right - side));
            var top = Math.Clamp(center.Y - side / 2, area.Top, Math.Max(area.Top, area.Bottom - side));
            return new Rect(left, top, side, side).Contains(point);
        }

        /// <inheritdoc />
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _attached = true;
            RefreshFrost();
            _level = ArcMotion.GetEffectiveLevel(this);
            ResetGesture();
        }

        /// <inheritdoc />
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            _attached = false;
            RefreshFrost();
            ResetGesture();
            base.OnDetachedFromVisualTree(e);
        }

        /// <inheritdoc />
        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == AccentProperty || change.Property == RimBrushProperty)
            {
                RefreshPens();
            }

            if (change.Property == CoverFractionProperty || change.Property == BoundsProperty
                || change.Property == IsEffectivelyEnabledProperty && !IsEffectivelyEnabled
                || change.Property == IsVisibleProperty && !IsVisible)
            {
                ResetGesture();
            }

            if (change.Property == ArtworkProperty || change.Property == ArtworkMaterialProperty || change.Property == IsVisibleProperty)
            {
                RefreshFrost();
            }
            if (change.Property == ArtworkMaterialProperty || change.Property == ArtworkProperty || change.Property == RimBrushProperty || change.Property == AccentProperty
                || change.Property == SurfaceBrushProperty || change.Property == GlyphBrushProperty
                || change.Property == CoverFractionProperty || change.Property == IsFocusedProperty)
            {
                InvalidateVisual();
            }
        }

        /// <inheritdoc />
        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (!HitTest(e.GetPosition(this)) || e.Pointer.Type == PointerType.Mouse && !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                return;
            }

            e.Handled = true;
            if (!_attached || _settling || _pointer is not null)
            {
                return;
            }

            if (_restoring)
            {
                ResetGesture();
            }
            _version++;
            _frameCallback = null;
            _framePending = false;
            _lastFrameTime = null;
            _targetProgress = _progress;
            _pressPosition = e.GetPosition(this);
            _pointer = e.Pointer;
            _dragging = false;
            _pointerPage = this.GetVisualAncestors().OfType<Control>()
                .FirstOrDefault(ancestor => ancestor.GetVisualParent() is ResidentBrowseStrip);
            if (_pointerPage is not null)
            {
                _pointerPage.PropertyChanged += OnPointerPageChanged;
            }
            Focus(NavigationMethod.Pointer);
            e.Pointer.Capture(this);
        }

        /// <inheritdoc />
        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (!ReferenceEquals(_pointer, e.Pointer))
            {
                return;
            }

            var distance = e.GetPosition(this) - _pressPosition;
            if (!_dragging)
            {
                if (Math.Abs(distance.Y) >= DirectionSlop && Math.Abs(distance.Y) > Math.Abs(distance.X))
                {
                    ResetGesture();
                    return;
                }

                if (Math.Abs(distance.X) < DirectionSlop || Math.Abs(distance.X) < Math.Abs(distance.Y) * 1.25)
                {
                    return;
                }

                _dragging = true;
            }

            e.Handled = true;
            e.PreventGestureRecognition();
            var (center, _) = InitialButton(out _);
            var travel = Math.Max(72, Bounds.Width - center.X);
            _targetProgress = Math.Clamp(distance.X / travel, 0, 1);
            RequestNextFrame();
        }

        /// <inheritdoc />
        protected override async void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (!ReferenceEquals(_pointer, e.Pointer))
            {
                return;
            }

            e.Handled = true;
            e.PreventGestureRecognition();
            var delta = e.GetPosition(this) - _pressPosition;
            var click = !_dragging && Math.Abs(delta.X) < DirectionSlop && Math.Abs(delta.Y) < DirectionSlop;
            var (start, _) = InitialButton(out _);
            var releasedTarget = Math.Clamp(delta.X / Math.Max(72, Bounds.Width - start.X), 0, 1);
            var commit = click || _dragging && releasedTarget >= CommitProgress;
            ReleasePointer();
            _transitionUpdate = SettleAsync(commit);
            await _transitionUpdate;
        }

        /// <inheritdoc />
        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            if (ReferenceEquals(_pointer, e.Pointer))
            {
                RollBackPointerGesture();
            }
        }

        /// <inheritdoc />
        protected override async void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Key == Key.Escape && (_pointer is not null || _settling))
            {
                e.Handled = true;
                ResetGesture();
            }
            else if (e.Key is Key.Enter or Key.Space && IsEffectivelyEnabled && _attached)
            {
                e.Handled = true;
                if (!_keyHeld && !_settling && (!_restoring || _restoreOpacity > .01) && _pointer is null)
                {
                    if (_restoring)
                    {
                        ResetGesture();
                    }
                    _keyHeld = true;
                    _transitionUpdate = SettleAsync(true);
                    await _transitionUpdate;
                }
            }
        }

        /// <inheritdoc />
        protected override void OnKeyUp(KeyEventArgs e)
        {
            base.OnKeyUp(e);
            if (e.Key is Key.Enter or Key.Space)
            {
                _keyHeld = false;
                e.Handled = true;
            }
        }

        /// <inheritdoc />
        public override void Render(DrawingContext context)
        {
            base.Render(context);
            if (Bounds.Width <= 0 || Bounds.Height <= 0)
            {
                return;
            }

            var (start, initialRadius) = InitialButton(out var cover);
            var center = start;
            var radius = initialRadius;
            var opacity = (IsEffectivelyEnabled ? 1 : .4) * _restoreOpacity;
            if (_level == ArcMotionLevel.Full)
            {
                var pose = new CoverPlayTrajectory(Bounds.Size, start, initialRadius).GetPose(_progress);
                center = pose.Center;
                radius = pose.HalfSide;
            }
            else if (_level == ArcMotionLevel.Reduced)
            {
                opacity *= 1 - _progress;
            }

            using (context.PushClip(new RoundedRect(new Rect(Bounds.Size), 12)))
            using (context.PushOpacity(opacity))
            {
                var rect = new Rect(center.X - radius, center.Y - radius, radius * 2, radius * 2);
                var shape = new RoundedRect(rect, radius * .56);
                var material = ArtworkMaterial;
                if (material != SurfaceStyle.Maji)
                {
                    ArtworkLens.Draw(context, Artwork, _frostedCover, material == SurfaceStyle.LiquidGlass, cover, rect, radius * .56);
                }
                context.DrawRectangle(SurfaceBrush, _edgePen, shape);

                if (IsFocused && Classes.Contains(":focus-visible") && _progress == 0)
                {
                    context.DrawRectangle(null, _focusPen, new RoundedRect(rect.Inflate(2), radius * .56 + 2));
                }

                var scale = radius / 10;
                using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(center.X + scale * .65, center.Y)))
                {
                    context.DrawGeometry(GlyphBrush, null, _playGlyph);
                }
            }
        }

        private void RefreshFrost()
        {
            _frostedCover?.Dispose();
            _frostedCover = _attached && IsVisible && ArtworkMaterial == SurfaceStyle.GaussianBlur && Artwork is Bitmap bitmap
                ? FrostedArtwork.CreateImage(bitmap) : null;
        }

        /// <summary>Places the button with identical right and bottom clearances inside the actual square artwork.</summary>
        /// <param name="cover">The square artwork in card-local coordinates.</param>
        /// <returns>The button center and half its side length in card-local logical pixels.</returns>
        private (Point Center, double HalfSize) InitialButton(out Rect cover)
        {
            var fraction = double.IsFinite(CoverFraction) ? Math.Clamp(CoverFraction, .1, 1) : .5;
            var outline = MusicGeometry.OutlineWidth;
            var edge = Math.Max(1, Math.Min(Bounds.Height - outline * 2, (Bounds.Width - outline * 2) * fraction));
            cover = new Rect(outline, outline, edge, edge);
            var halfSize = edge / 6;
            var inset = Math.Clamp(edge * .06, 4, 10);
            return (new Point(cover.Right - inset - halfSize, cover.Bottom - inset - halfSize), halfSize);
        }

        /// <summary>Completes or reverses the current path and emits playback only for the same committed card.</summary>
        /// <param name="commit">Whether this explicit gesture has crossed the playback threshold.</param>
        /// <returns>A task representing the finite animation and its safe return to the corner.</returns>
        private Task SettleAsync(bool commit)
        {
            if (!_attached || !IsEffectivelyEnabled)
            {
                ResetGesture();
                return Task.CompletedTask;
            }

            _transitionCompletion?.TrySetResult(false);
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _transitionCompletion = completion;
            _settling = true;
            _commitPending = commit;
            _level = ArcMotion.GetEffectiveLevel(this);
            _targetProgress = commit ? 1 : 0;
            if (_level == ArcMotionLevel.Off)
            {
                ApplyProgress(_targetProgress);
                FinishTransition();
            }
            else
            {
                RequestNextFrame();
            }
            return completion.Task;
        }

        /// <summary>Schedules one display-synchronized frame without a polling timer or a second easing animation.</summary>
        private void RequestNextFrame()
        {
            if (_framePending)
            {
                return;
            }
            if (TopLevel.GetTopLevel(this) is not { } host || !_attached)
            {
                ResetGesture();
                return;
            }
            if (_frameCallback is null)
            {
                var version = _version;
                _lastFrameTime = null;
                _frameCallback = timestamp => OnAnimationFrame(timestamp, version);
            }
            _framePending = true;
            host.RequestAnimationFrame(_frameCallback);
        }

        /// <summary>Follows the current target with a physical ease-out response and a speed ceiling.</summary>
        /// <param name="timestamp">The current platform display-frame time.</param>
        /// <param name="version">The attachment and gesture lifetime owning this callback chain.</param>
        private void OnAnimationFrame(TimeSpan timestamp, long version)
        {
            if (version != _version)
            {
                return;
            }
            _framePending = false;
            if (!_attached || !IsEffectivelyVisible || !IsEffectivelyEnabled)
            {
                ResetGesture();
                return;
            }

            var elapsed = _lastFrameTime is { } previous ? (timestamp - previous).TotalSeconds : 0;
            _lastFrameTime = timestamp;
            if (_restoring)
            {
                AdvanceRestoration(elapsed);
                return;
            }
            if (elapsed > 0)
            {
                var seconds = Math.Min(elapsed, 1d / 30);
                var error = _targetProgress - _progress;
                var direction = Math.Sign(error);
                if (direction != 0)
                {
                    var reduced = _level != ArcMotionLevel.Full;
                    var maximumRate = reduced ? 1d / .12 : MaximumProgressSpeed;
                    var step = Math.Min(Math.Abs(error), maximumRate * seconds);
                    if (!reduced)
                    {
                        var (start, halfSide) = InitialButton(out _);
                        var path = new CoverPlayTrajectory(Bounds.Size, start, halfSide);
                        var current = path.GetPose(_progress);
                        var target = path.GetPose(_targetProgress);
                        var displacement = target.Center - current.Center;
                        var remainingDistance = Math.Sqrt(displacement.X * displacement.X + displacement.Y * displacement.Y)
                            + Math.Sqrt(2) * Math.Abs(target.HalfSide - current.HalfSide);
                        var easedDistance = remainingDistance * (1 - Math.Exp(-ResponseRate * seconds));
                        var distanceBudget = Math.Min(MaximumEdgeSpeed * seconds, Math.Max(FinishDistance, easedDistance));
                        step = LimitStep(path, _progress, direction, step, distanceBudget);
                    }
                    ApplyProgress(_progress + direction * step);
                }
            }

            if (Math.Abs(_targetProgress - _progress) <= .000001)
            {
                ApplyProgress(_targetProgress);
                _frameCallback = null;
                _lastFrameTime = null;
                if (_settling)
                {
                    FinishTransition();
                }
            }
            else
            {
                RequestNextFrame();
            }
        }

        /// <summary>Bounds center and size movement along any forward or reverse part of the same curve.</summary>
        /// <param name="path">The current card's continuous trajectory.</param>
        /// <param name="progress">The actual displayed position.</param>
        /// <param name="direction">The requested travel direction.</param>
        /// <param name="step">The candidate progress distance toward the current target.</param>
        /// <param name="maximumDistance">The largest permitted movement of any visible button edge this frame.</param>
        /// <returns>A safe progress step whose full curve interval respects the physical speed ceiling.</returns>
        private static double LimitStep(CoverPlayTrajectory path, double progress, int direction, double step, double maximumDistance)
        {
            if (step * path.GetMaximumEdgeDerivative(progress, progress + direction * step) <= maximumDistance)
            {
                return step;
            }
            var lower = 0d;
            var upper = step;
            for (var index = 0; index < 10; index++)
            {
                var candidate = (lower + upper) / 2;
                if (candidate * path.GetMaximumEdgeDerivative(progress, progress + direction * candidate) <= maximumDistance)
                {
                    lower = candidate;
                }
                else
                {
                    upper = candidate;
                }
            }
            return lower;
        }

        /// <summary>Completes playback only after the visible exit, or restores the corner after a rollback.</summary>
        private void FinishTransition()
        {
            var completion = _transitionCompletion;
            var commit = _commitPending;
            var version = _version;
            _transitionCompletion = null;
            _settling = false;
            _commitPending = false;
            _dragging = false;
            _frameCallback = null;
            _lastFrameTime = null;
            if (commit)
            {
                _restoreOpacity = 0;
            }
            try
            {
                if (commit && _attached && IsEffectivelyEnabled)
                {
                    PlayRequested?.Invoke(this, EventArgs.Empty);
                }
            }
            finally
            {
                if (version == _version)
                {
                    _targetProgress = 0;
                    ApplyProgress(0);
                    if (commit && _attached && IsEffectivelyEnabled && _level == ArcMotionLevel.Full)
                    {
                        _restoring = true;
                        _restoreElapsed = 0;
                        RequestNextFrame();
                    }
                    else
                    {
                        _restoreOpacity = 1;
                        InvalidateVisual();
                    }
                }
                completion?.TrySetResult(true);
            }
        }

        /// <summary>Restores only the resting button's opacity after a finite display-clock pause.</summary>
        /// <param name="elapsed">Seconds since the preceding display frame, or zero on the first restore frame.</param>
        private void AdvanceRestoration(double elapsed)
        {
            _restoreElapsed += Math.Clamp(elapsed, 0, 1d / 30);
            var progress = Math.Clamp((_restoreElapsed - RestoreDelaySeconds) / RestoreDurationSeconds, 0, 1);
            _restoreOpacity = MusicMotion.InOut.Ease(progress);
            InvalidateVisual();
            if (progress >= 1)
            {
                _restoring = false;
                _frameCallback = null;
                _lastFrameTime = null;
            }
            else
            {
                RequestNextFrame();
            }
        }

        /// <summary>Releases pointer ownership before the resulting capture notification can cancel a valid release.</summary>
        private void ReleasePointer()
        {
            if (_pointerPage is not null)
            {
                _pointerPage.PropertyChanged -= OnPointerPageChanged;
                _pointerPage = null;
            }
            var pointer = _pointer;
            _pointer = null;
            if (pointer is not null && ReferenceEquals(pointer.Captured, this))
            {
                pointer.Capture(null);
            }
        }

        /// <summary>Rolls an uncommitted drag back along its path when navigation takes input away from its page.</summary>
        /// <param name="sender">The resident page that owned the active drag.</param>
        /// <param name="change">The page's current input gate.</param>
        private void OnPointerPageChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
        {
            if (change.Property == IsHitTestVisibleProperty && _pointerPage is { IsHitTestVisible: false })
            {
                RollBackPointerGesture();
            }
        }

        /// <summary>Releases the held pointer and preserves the painted pose until the next animation frame.</summary>
        private void RollBackPointerGesture()
        {
            ReleasePointer();
            if (_progress > 0 && IsEffectivelyVisible)
            {
                _transitionUpdate = SettleAsync(false);
            }
            else
            {
                ResetGesture();
            }
        }

        /// <summary>Cancels a recycled or interrupted card without ever treating cancellation as a completed gesture.</summary>
        private void ResetGesture()
        {
            _version++;
            _frameCallback = null;
            _framePending = false;
            _lastFrameTime = null;
            _targetProgress = 0;
            _restoring = false;
            _restoreElapsed = 0;
            _restoreOpacity = 1;
            _transitionCompletion?.TrySetResult(false);
            _transitionCompletion = null;
            ReleasePointer();
            _dragging = false;
            _settling = false;
            _commitPending = false;
            _keyHeld = false;
            ApplyProgress(0);
        }

        /// <summary>Publishes paint-only progress while preserving the surrounding card's measurement.</summary>
        /// <param name="value">The normalized position along the shared reversible trajectory.</param>
        private void ApplyProgress(double value)
        {
            SetAndRaise(ProgressProperty, ref _progress, Math.Clamp(value, 0, 1));
            InvalidateVisual();
        }

        /// <summary>Rebuilds theme-dependent pens only when their source brushes change.</summary>
        private void RefreshPens()
        {
            _edgePen = RimBrush is { } rim ? new Pen(rim, 1) : null;
            _focusPen = Accent is { } accent ? new Pen(accent, 1.25) : null;
        }

        /// <summary>Cancels any pending action when a virtualized overlay is assigned another song.</summary>
        /// <param name="sender">The recycled overlay.</param>
        /// <param name="e">The changed source notification.</param>
        private void OnSourceChanged(object? sender, EventArgs e)
        {
            ResetGesture();
        }

        /// <summary>Retargets an authorized release when Arc's effective motion policy changes mid-animation.</summary>
        /// <param name="sender">The updated Arc tracking classes.</param>
        /// <param name="e">The changed class collection.</param>
        private async void OnMotionPolicyChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            var level = ArcMotion.GetEffectiveLevel(this);
            if (_level == level)
            {
                return;
            }

            _level = level;
            if (_restoring)
            {
                ResetGesture();
            }
            else if (_settling)
            {
                var commit = _commitPending;
                _transitionUpdate = SettleAsync(commit);
                await _transitionUpdate;
            }
            else
            {
                InvalidateVisual();
            }
        }

        /// <summary>Stops gesture-generated taps from opening the song inspector underneath this independent affordance.</summary>
        /// <param name="sender">The play overlay.</param>
        /// <param name="e">The completed tap or double-tap.</param>
        private void OnTapHandled(object? sender, TappedEventArgs e)
        {
            e.Handled = true;
        }

        /// <summary>Keeps a long press on the dedicated play affordance out of the song-context menu.</summary>
        /// <param name="sender">The play overlay.</param>
        /// <param name="e">The local context request.</param>
        private void OnContextHandled(object? sender, ContextRequestedEventArgs e)
        {
            e.Handled = true;
        }
    }
}
