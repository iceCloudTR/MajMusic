#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using MajMusic.Presentation.Theme;
using TKCode.Arc.Motion;

namespace MajMusic.Presentation.Views
{
    /// <summary>Crossfades the resident mobile pages in a fixed viewport.</summary>
    public sealed class MobileSectionDeck : Grid
    {
        private readonly Dictionary<Control, Page> _pages = new();
        private MotionValue<double>? _motion;

        /// <summary>Gets the selected page, including while its controls are being prepared.</summary>
        public Control? ActivePage { get; private set; }

        /// <summary>Gets the eased progress of the most recent fade.</summary>
        public double TransitionProgress { get; private set; } = 1;

        /// <summary>Gets completion of the current fade so optional work can wait for the settled viewport.</summary>
        public Task<bool> TransitionUpdate { get; private set; } = Task.FromResult(true);

        /// <summary>Gets whether the current viewport supports animated page changes.</summary>
        internal bool CanCrossfade => _motion is not null && Bounds.Width > 0 && IsEffectivelyVisible
            && ArcMotion.GetEffectiveLevel(this) == ArcMotionLevel.Full;

        /// <summary>Clips the live pages to their common viewport and follows the motion preference.</summary>
        public MobileSectionDeck()
        {
            ClipToBounds = true;
            MusicMotion.SettleTravelWhenReduced(this, () => _motion?.Jump(1));
        }

        /// <summary>Selects the next page, leaving the previous page painted until the destination is ready.</summary>
        /// <param name="section">The destination's resident control.</param>
        /// <param name="preparing">Whether first-use preparation must finish before the fade.</param>
        internal void Present(Control section, bool preparing)
        {
            var entering = Mount(section);
            if (!preparing)
            {
                entering.Prepared = true;
                section.IsVisible = true;
            }
            else
            {
                section.IsVisible = false;
            }

            if (ReferenceEquals(section, ActivePage))
            {
                if (!preparing && !entering.Container.IsVisible)
                {
                    Snap();
                }
                return;
            }

            var previous = ActivePage;
            ActivePage = section;
            if (previous is not null)
            {
                SetInteractive(_pages[previous], false);
                var focusManager = TopLevel.GetTopLevel(this)?.FocusManager;
                if (focusManager?.GetFocusedElement() is Visual focused
                    && (ReferenceEquals(focused, previous) || focused.GetVisualAncestors().Contains(previous)))
                {
                    focusManager.Focus(null, NavigationMethod.Unspecified, KeyModifiers.None);
                }
            }

            _motion?.Stop();
            if (previous is null || !CanCrossfade)
            {
                Snap();
            }
            else if (!preparing)
            {
                Crossfade();
            }
        }

        /// <summary>Mounts a section so its templates can resolve resources during idle preparation.</summary>
        /// <param name="section">The next cached section to prepare.</param>
        internal void MountHidden(Control section) => SetInteractive(Mount(section), false);

        /// <summary>Checks whether a section can be shown without first-use preparation.</summary>
        /// <param name="section">A page built for the current workspace.</param>
        internal bool IsPrepared(Control section) => _pages.TryGetValue(section, out var page) && page.Prepared;

        /// <summary>Finishes the first layout before fading in a requested page.</summary>
        /// <param name="section">The section whose templates are ready.</param>
        internal void CompletePreparation(Control section)
        {
            var page = _pages[section];
            section.IsVisible = true;
            section.Measure(Bounds.Size);
            section.Arrange(new Rect(Bounds.Size));
            page.Prepared = true;
            if (!ReferenceEquals(section, ActivePage))
            {
                return;
            }

            if (CanCrossfade)
            {
                Crossfade();
            }
            else
            {
                Snap();
            }
        }

        /// <summary>Releases the resident pages when their workspace is retired.</summary>
        internal void ClearPages()
        {
            _motion?.Stop();
            ActivePage = null;
            Children.Clear();
            _pages.Clear();
            Snap();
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
            Snap();
            base.OnDetachedFromVisualTree(e);
        }

        private Page Mount(Control section)
        {
            if (!_pages.TryGetValue(section, out var page))
            {
                page = new Page(section);
                _pages.Add(section, page);
                Children.Add(page.Container);
            }
            return page;
        }

        private void Crossfade()
        {
            foreach (var (section, page) in _pages)
            {
                var active = ReferenceEquals(section, ActivePage);
                page.StartOpacity = page.Container.Opacity;
                page.Container.IsVisible = active || page.StartOpacity > 0;
                SetInteractive(page, active);
            }

            if (_pages[ActivePage!].StartOpacity >= 1)
            {
                Snap();
                return;
            }

            // Start from the painted opacities so a quick reversal can reuse both live pages.
            _motion!.Jump(0);
            ApplyProgress(0);
            TransitionUpdate = _motion.AnimateTo(1, MotionSpec.Tween(MusicMotion.SurfaceDuration, MusicMotion.InOut));
        }

        private void ApplyProgress(double progress)
        {
            if (progress >= 1)
            {
                Settle();
                return;
            }

            TransitionProgress = progress;
            foreach (var (section, page) in _pages)
            {
                if (page.Container.IsVisible)
                {
                    var destination = ReferenceEquals(section, ActivePage) ? 1 : 0;
                    page.Container.Opacity = page.StartOpacity + (destination - page.StartOpacity) * progress;
                }
            }
        }

        private void Snap()
        {
            TransitionUpdate = Task.FromResult(true);
            Settle();
        }

        private void Settle()
        {
            TransitionProgress = 1;
            foreach (var (section, page) in _pages)
            {
                var active = ReferenceEquals(section, ActivePage);
                page.Container.Opacity = active ? 1 : 0;
                page.Container.IsVisible = active;
                SetInteractive(page, active);
            }
        }

        private static void SetInteractive(Page page, bool interactive)
        {
            interactive &= page.Prepared;
            page.Container.IsHitTestVisible = interactive;
            KeyboardNavigation.SetTabNavigation(page.Container, interactive ? KeyboardNavigationMode.Continue : KeyboardNavigationMode.None);
        }

        private sealed class Page(Control child)
        {
            internal readonly Border Container = new() { Child = child, IsVisible = false, Opacity = 0 };
            internal double StartOpacity;
            internal bool Prepared;
        }
    }
}
