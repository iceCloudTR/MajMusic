#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MajMusic.Presentation.Theme;
using MajMusic.Presentation.Views;
using TKCode.Arc.Motion;
using ArcPage = TKCode.Arc.Mobile.Page;

namespace MajMusic.Tests
{
    /// <summary>Checks one-owner mobile insets against real phone scale and subsequent native changes.</summary>
    internal static class MobileSafeAreaTests
    {
        /// <summary>Runs actual Arc safe-area layout in one complete isolated application lifetime.</summary>
        /// <returns>A task representing all scale, system-change and lifetime regressions.</returns>
        public static Task RunAsync()
        {
            return HeadlessProcessIsolation.RunAsync("mobile-safe-area", RunHeadlessAsync);
        }

        /// <summary>Verifies normalized platform values are applied once and refreshed when scale or native bars change.</summary>
        /// <returns>A task representing actual safe-area border and header geometry checks.</returns>
        private static async Task RunHeadlessAsync()
        {
            await using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestApplication));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await session.Dispatch<bool>(() =>
            {
                var navbar = new TKCode.Arc.Mobile.Navbar { Title = "Generated safe-area fixture" };
                var page = new ArcPage { Header = navbar, Content = new Border(), UsePlatformSafeArea = false, SafeArea = new Thickness(0, 140, 0, 0) };
                var root = new UserControl { Content = page };
                var window = new Window { Content = root, Width = 1200d / 3.25, Height = 2670d / 3.25 };
                try
                {
                    window.Show();
                    window.SetRenderScaling(3.25);
                    Layout(window);
                    var insets = new ScaledInsets(window) { PhysicalInsets = new Thickness(0, 140, 0, 0) };
                    using var owner = new PageSafeAreaOwner(window, root, page, insets);
                    Layout(window);
                    TestAssert.True(!TopLevel.GetAutoSafeAreaPadding(root) && !page.UsePlatformSafeArea && insets.DisplayEdgeToEdgePreference,
                        "The explicitly opted-in Android root must have exactly one page-owned safe area while drawing edge to edge.");
                    AssertPadding(page, navbar, window, new Thickness(0, 140d / 3.25, 0, 0));
                    TestAssert.True(Math.Abs(navbar.TranslatePoint(default, window)!.Value.Y * window.RenderScaling - 140) < 1,
                        "The actual header must start at 140 physical pixels, with neither duplicated outer padding nor a second density division.");

                    insets.SetPhysicalInsets(new Thickness(65, 0, 0, 78));
                    Layout(window);
                    AssertPadding(page, navbar, window, new Thickness(20, 0, 0, 24));

                    insets.PhysicalInsets = new Thickness(0, 140, 0, 78);
                    window.SetRenderScaling(2);
                    Layout(window);
                    AssertPadding(page, navbar, window, new Thickness(0, 70, 0, 39));

                    insets.SetPhysicalInsets(default);
                    Layout(window);
                    AssertPadding(page, navbar, window, default);
                    owner.Dispose();
                    insets.SetPhysicalInsets(new Thickness(0, 200, 0, 80));
                    Layout(window);
                    TestAssert.Equal(default(Thickness), page.SafeArea,
                        "Disposing a mobile root must stop subsequent native safe-area callbacks from mutating its former page.");
                    AssertDrawerGutters(window);
                    AssertResponsiveShellInsets(window);
                }
                finally
                {
                    window.Close();
                }

                return true;
            }, timeout.Token);
        }

        /// <summary>Checks that the same owner moves normalized insets between the active landscape and portrait layouts.</summary>
        /// <param name="window">The test window hosting the responsive shell.</param>
        private static void AssertResponsiveShellInsets(Window window)
        {
            var shell = new MainView(useViewportAspectRatio: true);
            ArcMotion.SetLevel(shell, ArcMotionLevel.Off);
            window.Content = shell;
            window.Width = 820;
            window.Height = 460;
            window.SetRenderScaling(2);
            Layout(window);
            TestAssert.True(!shell.IsMobileLayout, "The Android-style shell must start directly in landscape.");
            var desktop = shell.FindControl<Grid>("DesktopLayout")!;
            var desktopOrigin = desktop.TranslatePoint(default, window)!.Value;
            var insets = new ScaledInsets(window) { PhysicalInsets = new Thickness(84, 38, 28, 22) };
            using var owner = new PageSafeAreaOwner(window, shell, insets);
            Layout(window);
            AssertDesktopPadding();

            window.Width = 760;
            window.Height = 980;
            Layout(window);
            TestAssert.True(shell.IsMobileLayout && shell.Padding == default && !desktop.IsEffectivelyVisible,
                "Portrait must transfer insets to the mobile page without retaining desktop outer padding.");
            var mobile = shell.GetVisualDescendants().OfType<MobileMusicView>().Single();
            var page = mobile.FindControl<ArcPage>("MobilePage")!;
            var menuButton = mobile.FindControl<SectionMenuButton>("MobileMenuButton")!;
            var menu = menuButton.Menu;
            TestAssert.True(!page.UsePlatformSafeArea, "The portrait page must use the same native inset owner.");
            TestAssert.True(!mobile.GetVisualDescendants().Any(visual => visual.Name is "MobileNavbar" or "MobileNavigationBar"),
                "Portrait must keep native insets without mounting additional navigation bars.");
            AssertPadding(page, mobile.FindControl<Control>("MobileSectionHost")!, window, insets.Padding, new Thickness(12, 8, 12, 0));
            AssertMenuAnchor();
            var origin = menuButton.TranslatePoint(default, window)!.Value;
            var center = origin + new Vector(menuButton.Bounds.Width / 2, menuButton.Bounds.Height / 2);
            window.MouseDown(center, MouseButton.Left);
            window.MouseUp(center, MouseButton.Left);
            Layout(window);
            TestAssert.True(menu.IsOpen && menuButton.TranslatePoint(default, window)!.Value == origin,
                "The floating menu must leave the safe-area anchor in place.");
            insets.SetPhysicalInsets(new Thickness(0, 52, 0, 28));
            Layout(window);
            AssertPadding(page, mobile.FindControl<Control>("MobileSectionHost")!, window, insets.Padding, new Thickness(12, 8, 12, 0));
            AssertMenuAnchor();
            menu.Close(returnFocus: false);
            Layout(window);

            void AssertMenuAnchor()
            {
                var top = menuButton.TranslatePoint(default, window)!.Value;
                TestAssert.True(menuButton.IsEffectivelyVisible && top.X >= insets.Padding.Left - 1
                    && top.Y >= insets.Padding.Top - 1
                    && top.Y <= insets.Padding.Top + 16
                    && top.X + menuButton.Bounds.Width <= window.ClientSize.Width - insets.Padding.Right + 1
                    && top.Y + menuButton.Bounds.Height <= window.ClientSize.Height - insets.Padding.Bottom + 1,
                    "The portrait hamburger must remain at the top of the current safe area.");
            }

            window.Width = 640;
            window.Height = 360;
            Layout(window);
            AssertDesktopPadding();

            insets.SetPhysicalInsets(new Thickness(84, 38, 28, 22));
            window.Height = 620;
            Layout(window);
            TestAssert.True(shell.IsMobileLayout, "Desktop cutouts can make the usable area taller than a slightly landscape outer viewport.");
            insets.SetPhysicalInsets(default);
            Layout(window);
            TestAssert.True(!shell.IsMobileLayout && shell.Padding == default && desktop.IsEffectivelyVisible,
                "A native inset change must reconsider the usable aspect ratio without a window resize.");

            void AssertDesktopPadding()
            {
                TestAssert.True(!shell.IsMobileLayout && shell.Padding == insets.Padding && !TopLevel.GetAutoSafeAreaPadding(shell),
                    "Landscape must own one safe area outside its desktop layout.");
                var origin = desktop.TranslatePoint(default, window)!.Value;
                TestAssert.True(Math.Abs(origin.X - desktopOrigin.X - insets.Padding.Left) < 1
                    && Math.Abs(origin.Y - desktopOrigin.Y - insets.Padding.Top) < 1,
                    "Desktop content must start after the native cutout and status bar, with one inset applied.");
                var menu = shell.FindControl<SectionMenuButton>("DesktopMenuButton")!;
                var anchor = menu.TranslatePoint(default, window)!.Value;
                TestAssert.True(menu.IsEffectivelyVisible && anchor.Y >= insets.Padding.Top - 1
                    && anchor.Y <= origin.Y + 12 && anchor.X >= insets.Padding.Left - 1
                    && anchor.X + menu.Bounds.Width <= window.ClientSize.Width - insets.Padding.Right + 1,
                    "The landscape hamburger must remain on the top toolbar inside the native safe area.");
            }
        }

        /// <summary>Checks the full drawer's painted outline against the safe viewport with a top or side cutout.</summary>
        /// <param name="window">The real test window hosting the mobile shell.</param>
        private static void AssertDrawerGutters(Window window)
        {
            var mobile = new MobileMusicView();
            window.Content = mobile;
            var page = mobile.FindControl<ArcPage>("MobilePage")!;
            page.UsePlatformSafeArea = false;
            var sheet = mobile.FindControl<InterruptibleSongSheet>("MobileTrackSheet")!;
            ArcMotion.SetLevel(sheet, ArcMotionLevel.Off);
            sheet.IsExpanded = true;
            foreach (var (width, height, safe) in new[]
                {
                    (390, 844, new Thickness(0, 32, 0, 16)),
                    (740, 360, new Thickness(40, 0, 8, 12))
                })
            {
                window.Width = width;
                window.Height = height;
                page.SafeArea = safe;
                Layout(window);
                var panel = sheet.GetVisualDescendants().OfType<Border>().Single(control => control.Name == "PART_Panel");
                var player = mobile.FindControl<Border>("MobileMiniPlayer")!;
                var scrim = mobile.FindControl<DrawerScrim>("MobileDrawerBackdrop")!;
                var origin = panel.TranslatePoint(default, window)!.Value;
                var left = origin.X - safe.Left;
                var right = window.ClientSize.Width - safe.Right - origin.X - panel.Bounds.Width;
                var top = origin.Y - safe.Top;
                var playerBottom = player.TranslatePoint(new Point(0, player.Bounds.Height), window)!.Value.Y;
                var bottom = window.ClientSize.Height - safe.Bottom - playerBottom;
                TestAssert.True(Math.Abs(left - 12) < 1 && Math.Abs(top - left) < 1
                    && Math.Abs(right - left) < 1 && Math.Abs(bottom - left) < 1,
                    $"The open drawer and player must have equal safe-area gutters at {width}×{height}: {left}, {top}, {right}, {bottom}.");
                var gap = new Point(origin.X + panel.Bounds.Width / 2, origin.Y - top / 2);
                // Flush the frame for these bounds before asking the compositor which control receives the tap.
                using var frame = window.CaptureRenderedFrame();
                var gapTarget = window.InputHitTest(gap) as Control;
                TestAssert.True(ReferenceEquals(gapTarget, scrim),
                    $"The gap above the expanded drawer at {gap} must be darkened and dismissible. Hit: {gapTarget?.GetType().Name}#{gapTarget?.Name}.");
            }
        }

        /// <summary>Checks the Arc page padding and root-relative content position.</summary>
        /// <param name="page">The active Arc mobile page.</param>
        /// <param name="content">The control laid out after safe-area padding.</param>
        /// <param name="window">The native test root.</param>
        /// <param name="expected">The expected logical padding reported by the platform.</param>
        /// <param name="margin">The independent content margin inside the safe area.</param>
        private static void AssertPadding(ArcPage page, Control content, Window window, Thickness expected, Thickness margin = default)
        {
            var border = page.GetVisualDescendants().OfType<Border>().Single(control => control.Name == "PART_Safe");
            var origin = content.TranslatePoint(default, window)!.Value;
            TestAssert.True(page.SafeArea == expected && border.Padding == expected
                && Math.Abs(origin.X - expected.Left - margin.Left) < 1 && Math.Abs(origin.Y - expected.Top - margin.Top) < 1,
                "The page, template border and visible content must share one normalized platform safe area.");
        }

        /// <summary>Processes actual template layout after native size, scale or inset changes.</summary>
        /// <param name="window">The headless mobile presentation root.</param>
        private static void Layout(Window window)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }

        /// <summary>Models the actual Android platform contract: raw physical insets are normalized by the current host scale.</summary>
        private sealed class ScaledInsets : PageSafeAreaOwner.ISafeAreaSource
        {
            /// <summary>Provides the current actual renderer scale.</summary>
            private readonly TopLevel _topLevel;
            /// <summary>Creates a deterministic native insets provider.</summary>
            /// <param name="topLevel">The presentation whose scale normalizes native measurements.</param>
            public ScaledInsets(TopLevel topLevel)
            {
                _topLevel = topLevel;
            }

            /// <summary>Gets or sets the measured native physical-pixel padding.</summary>
            public Thickness PhysicalInsets { get; set; }
            /// <inheritdoc />
            public Thickness Padding
            {
                get
                {
                    var scale = _topLevel.RenderScaling;
                    return new Thickness(PhysicalInsets.Left / scale, PhysicalInsets.Top / scale, PhysicalInsets.Right / scale, PhysicalInsets.Bottom / scale);
                }
            }
            /// <summary>Gets whether the host requested edge-to-edge drawing.</summary>
            public bool DisplayEdgeToEdgePreference { get; private set; }
            /// <inheritdoc />
            public event EventHandler? Changed;

            /// <inheritdoc />
            public void EnableEdgeToEdge()
            {
                DisplayEdgeToEdgePreference = true;
            }

            /// <inheritdoc />
            public void Dispose()
            {
            }

            /// <summary>Reports a real system-bar or cutout transition after updating the authoritative current values.</summary>
            /// <param name="physical">The native physical-pixel padding.</param>
            public void SetPhysicalInsets(Thickness physical)
            {
                PhysicalInsets = physical;
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }
}
