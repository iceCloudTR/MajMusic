#nullable enable

using System.Diagnostics;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using MajMusic.Presentation.ViewModels;
using TKCode.Arc.Motion;

namespace MajMusic.Presentation.Views
{
    /// <summary>Paints the timed preview wait at the center of the disc without moving the layout.</summary>
    public sealed class ChartLoadIndicator : Control
    {
        private static readonly StyledProperty<IBrush?> TrackProperty =
            AvaloniaProperty.Register<ChartLoadIndicator, IBrush?>(nameof(Track));
        private static readonly StyledProperty<IBrush?> FillProperty =
            AvaloniaProperty.Register<ChartLoadIndicator, IBrush?>(nameof(Fill));
        private static readonly StyledProperty<IBrush?> AccentProperty =
            AvaloniaProperty.Register<ChartLoadIndicator, IBrush?>(nameof(Accent));
        private static readonly LinearEasing Linear = new();
        private ChartLoadInterval? _interval;
        private MotionValue<double>? _motion;

        static ChartLoadIndicator()
        {
            AffectsRender<ChartLoadIndicator>(TrackProperty, FillProperty, AccentProperty);
        }

        /// <summary>Starts hidden and takes its colors from the current app palette.</summary>
        public ChartLoadIndicator()
        {
            Width = Height = 34;
            HorizontalAlignment = HorizontalAlignment.Center;
            VerticalAlignment = VerticalAlignment.Center;
            IsHitTestVisible = false;
            IsVisible = false;
            AutomationProperties.SetName(this, "谱面准备进度");
            this[!TrackProperty] = new DynamicResourceExtension("MusicMutedBrush");
            this[!FillProperty] = new DynamicResourceExtension("MusicFloatingBrush");
            this[!AccentProperty] = new DynamicResourceExtension("MusicAccentBrush");
        }

        private IBrush? Track => GetValue(TrackProperty);
        private IBrush? Fill => GetValue(FillProperty);
        private IBrush? Accent => GetValue(AccentProperty);

        internal double Progress => _motion?.Value ?? 0;

        /// <summary>Shows the elapsed part of the model's current wait, including after a layout switch.</summary>
        internal void SetInterval(ChartLoadInterval? interval)
        {
            if (_interval != interval)
            {
                _interval = interval;
                IsVisible = interval is not null;
                UpdateMotion();
            }
        }

        /// <inheritdoc />
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            UpdateMotion();
        }

        /// <inheritdoc />
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            _motion?.Dispose();
            _motion = null;
            base.OnDetachedFromVisualTree(e);
        }

        private void UpdateMotion()
        {
            if (_interval is not { } interval)
            {
                _motion?.Stop();
                return;
            }
            if (VisualRoot is null)
            {
                return;
            }
            if (_motion is null)
            {
                _motion = new MotionValue<double>(this, 0, MotionVectors.Double);
                _motion.Changed += _ => InvalidateVisual();
            }
            var remaining = interval.Duration - Stopwatch.GetElapsedTime(interval.StartedAt);
            _motion.Jump(Math.Clamp(1 - remaining / interval.Duration, 0, 1));
            if (remaining > TimeSpan.Zero)
            {
                _ = _motion.AnimateTo(1, MotionSpec.Tween(remaining, Linear));
            }
        }

        /// <inheritdoc />
        public override void Render(DrawingContext context)
        {
            var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
            const double radius = 11;
            context.DrawEllipse(Fill, null, center, 16, 16);
            using (context.PushOpacity(.25))
            {
                context.DrawEllipse(null, new Pen(Track, 2), center, radius, radius);
            }
            var progress = Progress;
            if (progress <= 0 || Accent is not { } accent)
            {
                return;
            }
            var progressPen = new Pen(accent, 2.4, lineCap: PenLineCap.Round);
            if (progress >= 1)
            {
                context.DrawEllipse(null, progressPen, center, radius, radius);
                return;
            }
            var (sin, cos) = Math.SinCos(Math.Tau * progress);
            var arc = new StreamGeometry();
            using (var segment = arc.Open())
            {
                segment.BeginFigure(center - new Vector(0, radius), isFilled: false);
                segment.ArcTo(center + new Vector(sin * radius, -cos * radius),
                    new Size(radius, radius), 0, progress > .5, SweepDirection.Clockwise);
                segment.EndFigure(isClosed: false);
            }
            context.DrawGeometry(null, progressPen, arc);
        }
    }
}
