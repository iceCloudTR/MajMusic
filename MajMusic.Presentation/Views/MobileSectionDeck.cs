#nullable enable

using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using MajMusic.Presentation.Theme;
using TKCode.Arc.Motion;

namespace MajMusic.Presentation.Views
{
    /// <summary>Slides live mobile sections without rasterizing or reattaching their controls.</summary>
    public sealed class MobileSectionDeck : Grid
    {
        private static readonly Transitions LateContentReveal =
        [
            new DoubleTransition
            {
                Property = OpacityProperty,
                Duration = TimeSpan.FromMilliseconds(110),
                Easing = new CubicEaseOut()
            }
        ];
        private readonly Dictionary<Control, Page> _pages = new();
        private readonly Grid _strip = new();
        private readonly TranslateTransform _stripOffset = new();
        private MotionValue<double>? _motion;
        private double _travel;
        private int _sectionIndex;

        /// <summary>Gets the selected section even while its entrance is moving.</summary>
        public Control? ActivePage { get; private set; }

        /// <summary>Gets the eased progress of the most recent section change.</summary>
        public double TransitionProgress { get; private set; } = 1;

        /// <summary>Gets completion of the current slide so optional work can wait for a settled viewport.</summary>
        public Task<bool> TransitionUpdate { get; private set; } = Task.FromResult(true);

        /// <summary>Gets whether the deck can animate a new page in the current viewport.</summary>
        internal bool CanSlide => _motion is not null && Bounds.Width > 0 && IsEffectivelyVisible
            && ArcMotion.GetEffectiveLevel(this) == ArcMotionLevel.Full;

        /// <summary>Clips travelling sections to the unchanged mobile viewport.</summary>
        public MobileSectionDeck()
        {
            ClipToBounds = true;
            _strip.RenderTransform = _stripOffset;
            Children.Add(_strip);
            MusicMotion.SettleTravelWhenReduced(this, () => _motion?.Jump(1));
        }

        /// <summary>Presents the existing section, continuing any interrupted horizontal slide from its current positions.</summary>
        /// <param name="section">The section's original content control.</param>
        /// <param name="index">The section's order in the mobile navigation bar.</param>
        /// <param name="preparing">Whether the entering pane should reserve its space while its content is prepared.</param>
        internal void Present(Control section, int index, bool preparing)
        {
            var entering = Mount(section);
            if (preparing)
            {
                section.IsVisible = false;
            }
            else
            {
                entering.Prepared = true;
                section.IsVisible = true;
            }
            if (ReferenceEquals(section, ActivePage))
            {
                SetInteractive(entering, true);
                return;
            }

            var previous = ActivePage;
            var direction = Math.Sign(index - _sectionIndex);
            _sectionIndex = index;
            ActivePage = section;

            var focusManager = TopLevel.GetTopLevel(this)?.FocusManager;
            if (previous is not null && focusManager?.GetFocusedElement() is Visual focused
                && (ReferenceEquals(focused, previous) || focused.GetVisualAncestors().Contains(previous)))
            {
                focusManager.Focus(null, NavigationMethod.Unspecified, KeyModifiers.None);
            }

            if (previous is null || !CanSlide)
            {
                _motion?.Stop();
                TransitionUpdate = Task.FromResult(true);
                Settle();
                return;
            }

            _motion!.Stop();
            var previousOffset = _travel * TransitionProgress;
            foreach (var page in _pages.Values)
            {
                if (page.Container.IsVisible)
                {
                    page.Start += previousOffset;
                }
            }
            var showing = _pages.Values.Where(page => page.Container.IsVisible && Math.Abs(page.Start) < 1).ToArray();
            if (showing.Length == 0)
            {
                TransitionUpdate = Task.FromResult(true);
                Settle();
                return;
            }
            if (!showing.Contains(entering))
            {
                entering.Start = direction < 0 ? showing.Min(page => page.Start) - 1 : showing.Max(page => page.Start) + 1;
            }

            foreach (var page in _pages.Values)
            {
                var active = ReferenceEquals(page, entering);
                page.Container.IsVisible = active || showing.Contains(page);
                if (page.Container.IsVisible)
                {
                    page.Offset.X = page.Start * Bounds.Width;
                }
                SetInteractive(page, active);
            }
            _travel = -entering.Start;
            _motion.Jump(0);
            ApplyProgress(0);
            TransitionUpdate = _motion.AnimateTo(1, MotionSpec.Tween(MusicMotion.SurfaceDuration, MusicMotion.InOut));
        }

        /// <summary>Gives a first-visit page access to its actual theme while keeping it outside rendering and input.</summary>
        /// <param name="section">The next cached section to prepare.</param>
        internal void MountHidden(Control section)
        {
            var page = Mount(section);
            SetInteractive(page, false);
        }

        /// <summary>Checks whether the section can be displayed without first-use preparation.</summary>
        /// <param name="section">A page already built for the active workspace.</param>
        internal bool IsPrepared(Control section) => _pages.TryGetValue(section, out var page) && page.Prepared;

        /// <summary>Finishes layout before exposing the real controls in their existing pane.</summary>
        /// <param name="section">The section whose control templates are ready.</param>
        internal void CompletePreparation(Control section)
        {
            var page = _pages[section];
            var active = ReferenceEquals(section, ActivePage);
            var reveal = active && CanSlide && Math.Abs(page.Start + _travel * TransitionProgress) < .75;
            if (reveal)
            {
                page.Container.Opacity = 0;
            }

            section.IsVisible = true;
            section.Measure(Bounds.Size);
            section.Arrange(new Rect(Bounds.Size));
            page.Prepared = true;
            SetInteractive(page, active);
            if (reveal)
            {
                page.Container.Transitions = LateContentReveal;
                page.Container.Opacity = 1;
            }
        }

        private Page Mount(Control section)
        {
            if (!_pages.TryGetValue(section, out var page))
            {
                page = new Page(section);
                _pages.Add(section, page);
                _strip.Children.Add(page.Container);
            }
            return page;
        }

        /// <summary>Releases the section controls when their workspace is retired.</summary>
        internal void ClearPages()
        {
            _motion?.Stop();
            ActivePage = null;
            TransitionProgress = 1;
            TransitionUpdate = Task.FromResult(true);
            _travel = 0;
            _stripOffset.X = 0;
            _strip.Children.Clear();
            _pages.Clear();
        }

        /// <inheritdoc />
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _motion = new MotionValue<double>(this, 1, MotionVectors.Double);
            _motion.Changed += ApplyProgress;
        }

        /// <inheritdoc />
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            if (_motion is not null)
            {
                _motion.Changed -= ApplyProgress;
                _motion.Dispose();
                _motion = null;
            }
            TransitionUpdate = Task.FromResult(true);
            Settle();
            base.OnDetachedFromVisualTree(e);
        }

        /// <inheritdoc />
        protected override Size ArrangeOverride(Size finalSize)
        {
            var arranged = base.ArrangeOverride(finalSize);
            foreach (var page in _pages.Values)
            {
                if (page.Container.IsVisible)
                {
                    page.Offset.X = page.Start * arranged.Width;
                }
            }
            _stripOffset.X = _travel * TransitionProgress * arranged.Width;
            return arranged;
        }

        private void ApplyProgress(double progress)
        {
            if (progress >= 1)
            {
                Settle();
                return;
            }

            TransitionProgress = progress;
            _stripOffset.X = _travel * progress * Bounds.Width;
        }

        private void Settle()
        {
            TransitionProgress = 1;
            _travel = 0;
            _stripOffset.X = 0;
            foreach (var (control, page) in _pages)
            {
                var active = ReferenceEquals(control, ActivePage);
                page.Container.IsVisible = active;
                SetInteractive(page, active);
                if (active)
                {
                    page.Start = 0;
                    page.Offset.X = 0;
                }
            }
        }

        private static void SetInteractive(Page page, bool interactive)
        {
            interactive &= page.Prepared;
            page.Container.IsHitTestVisible = interactive;
            KeyboardNavigation.SetTabNavigation(page.Container, interactive ? KeyboardNavigationMode.Continue : KeyboardNavigationMode.None);
        }

        private sealed class Page
        {
            internal readonly TranslateTransform Offset = new();
            internal readonly Border Container;
            internal double Start;
            internal bool Prepared;

            internal Page(Control child)
            {
                Container = new Border { Child = child, IsVisible = false, RenderTransform = Offset };
            }
        }
    }
}
