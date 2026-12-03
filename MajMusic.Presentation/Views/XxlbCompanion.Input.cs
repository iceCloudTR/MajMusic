#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace MajMusic.Presentation.Views
{
    public sealed partial class XxlbCompanion
    {
        private TopLevel? _pointerHost;
        private IPointer? _pressedPointer;
        private Point _pressOrigin;
        /// <summary>Gets the smoothed eye direction in model coordinates.</summary>
        internal Vector Gaze { get; private set; }
        private Vector _targetGaze;

        private void ObservePointer(TopLevel? host)
        {
            if (_pointerHost == host)
            {
                return;
            }
            if (_pointerHost is { } previous)
            {
                previous.RemoveHandler(PointerMovedEvent, OnHostPointerMoved);
                previous.PointerExited -= OnHostPointerExited;
                if (previous is Window window)
                {
                    window.Deactivated -= OnHostDeactivated;
                }
            }
            _pointerHost = host;
            if (host is not null)
            {
                host.AddHandler(PointerMovedEvent, OnHostPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
                host.PointerExited += OnHostPointerExited;
                if (host is Window window)
                {
                    window.Deactivated += OnHostDeactivated;
                }
            }
        }

        private void OnHostPointerMoved(object? sender, PointerEventArgs e)
        {
            if (e.Pointer.Type == PointerType.Mouse && IsEffectivelyVisible)
            {
                var sprite = SpriteBounds(Bounds.Size);
                var delta = e.GetPosition(this) - sprite.Center;
                var radius = sprite.Width * .65;
                var length = Math.Sqrt(delta.X * delta.X + delta.Y * delta.Y + radius * radius);
                if (length > 0)
                {
                    _targetGaze = new Vector(delta.X / length, delta.Y / length);
                }
            }
        }

        private void OnHostPointerExited(object? sender, PointerEventArgs e)
        {
            if (e.Pointer.Type == PointerType.Mouse && e.Source == _pointerHost)
            {
                _targetGaze = default;
            }
        }

        private void OnHostDeactivated(object? sender, EventArgs args) => _targetGaze = default;

        /// <inheritdoc />
        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            var point = e.GetCurrentPoint(this);
            if (_pressedPointer is not null || !point.Properties.IsLeftButtonPressed || !HitTest(point.Position))
            {
                return;
            }
            _pressedPointer = e.Pointer;
            _pressOrigin = point.Position;
            e.Pointer.Capture(this);
            e.Handled = true;
        }

        /// <inheritdoc />
        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (e.Pointer == _pressedPointer && ((Vector)(e.GetPosition(this) - _pressOrigin)).Length > 6)
            {
                ReleasePress();
            }
        }

        /// <inheritdoc />
        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (e.Pointer != _pressedPointer || e.InitialPressMouseButton != MouseButton.Left)
            {
                return;
            }
            var point = e.GetPosition(this);
            var tap = ((Vector)(point - _pressOrigin)).Length <= 6 && HitTest(point);
            ReleasePress();
            e.Handled = true;
            if (tap)
            {
                Poke();
            }
        }

        /// <inheritdoc />
        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            if (e.Pointer == _pressedPointer)
            {
                _pressedPointer = null;
            }
        }

        private void ReleasePress()
        {
            var pointer = _pressedPointer;
            _pressedPointer = null;
            if (pointer?.Captured == this)
            {
                pointer.Capture(null);
            }
        }

        /// <inheritdoc />
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Key is Key.Enter or Key.Space)
            {
                Poke();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && (_interaction is not null || _pose?.IsReacting(AnimationSeconds) == true))
            {
                ResetInteraction(easeOut: true);
                e.Handled = true;
            }
        }
    }
}
