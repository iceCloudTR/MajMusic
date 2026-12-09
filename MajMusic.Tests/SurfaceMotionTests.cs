#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MajMusic.Presentation.Theme;
using TKCode.Arc.Motion;

namespace MajMusic.Tests
{
    /// <summary>Checks deterministic Arc surface timing, snapshot ownership and interruption without real I/O.</summary>
    internal static partial class SurfaceMotionTests
    {
        /// <summary>Checks surface and search motion on the actual production controls using Arc's frame clock.</summary>
        /// <returns>A task representing deterministic surface regressions.</returns>
        public static async Task RunAsync()
        {
            await using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessFullMotionTestApplication));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await session.Dispatch<bool>(async () =>
            {
                var clock = new ManualFrameClock();
                using var installed = clock.Install();
                var source = Page("Previous", Brushes.DarkRed);
                var destination = Page("Current", Brushes.DarkBlue);
                var host = new MusicSurfaceHost { Content = source };
                var search = new SearchRevealPanel
                {
                    Height = 44,
                    Children =
                    {
                        new Border { Background = Brushes.Gray, ClipToBounds = true },
                        new Border { Child = new TextBox { Height = 44 }, ClipToBounds = true },
                        new Button { Content = "Search", Width = 44, Height = 44 },
                        new Button { Content = "Close", Width = 44, Height = 44 }
                    }
                };
                var chrome = new Border { Height = 44, Child = search };
                var player = new Border { Height = 44, Background = Brushes.DarkGray };
                var root = new Grid { RowDefinitions = RowDefinitions.Parse("44,*,44"), Children = { chrome, host, player } };
                Grid.SetRow(host, 1);
                Grid.SetRow(player, 2);
                var window = new Window { Width = 640, Height = 480, Content = root };
                try
                {
                    window.Show();
                    Pump(window);
                    var chromeBounds = chrome.Bounds;
                    var playerBounds = player.Bounds;
                    TestAssert.True(host.TransitionProgress == 1 && !host.HasSnapshot,
                        "A first surface must be immediately stable without retaining a startup snapshot.");

                    host.Content = destination;
                    Pump(window);
                    TestAssert.True(host.HasSnapshot && host.TransitionProgress == 0 && host.IncomingOffset == host.Bounds.Width,
                        "Changing pages must immediately capture the old surface and place the incoming page one viewport to the right.");
                    TestAssert.Equal(1, host.GetVisualDescendants().OfType<Button>().Count(),
                        "The outgoing surface must be a bitmap, not another interactive page tree.");
                    TestAssert.True(ReferenceEquals(destination, host.Content), "Only the newest page may own the live presenter.");
                    var progress = Sample(clock, window, () => host.TransitionProgress, 4, 90);
                    AssertSlowFastSlow(progress, "The actual incoming surface");
                    TestAssert.True(host.TransitionProgress == 1 && !host.HasSnapshot && host.IncomingOffset == 0,
                        "The final Arc frame must restore the live page and release the old bitmap.");
                    TestAssert.True(chrome.Bounds == chromeBounds && player.Bounds == playerBounds,
                        "Whole-page motion must leave navigation and the player at their original layout coordinates.");

                    search.IsExpanded = true;
                    Pump(window);
                    var width = Sample(clock, window, () => search.DisplayedSearchWidth, 4, 65);
                    AssertSlowFastSlow(width, "The actual search extension");
                    TestAssert.True(Math.Abs(search.DisplayedSearchWidth - search.Bounds.Width) <= 1,
                        "The symmetric search motion must reach the complete reserved lane.");

                    host.Content = source;
                    Pump(window);
                    clock.Advance(TimeSpan.FromMilliseconds(110), TimeSpan.FromMilliseconds(10));
                    Pump(window);
                    var interrupted = host.TransitionUpdate;
                    host.Content = destination;
                    Pump(window);
                    TestAssert.True(interrupted.IsCompleted && !await interrupted,
                        "A rapid page reversal must finish the obsolete transition as superseded.");
                    TestAssert.True(host.HasSnapshot && host.GetVisualDescendants().OfType<Button>().Count() == 1,
                        "Rapid navigation must retain at most one outgoing snapshot and one live page.");
                    window.Width = 900;
                    window.Height = 600;
                    Pump(window);
                    clock.Advance(TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(10));
                    Pump(window);
                    TestAssert.True(!host.HasSnapshot && host.TransitionProgress == 1 && ReferenceEquals(host.Content, destination),
                        "Resizing during reversal must settle on the newest content and free the old frame.");

                    host.ChangeVersion++;
                    Pump(window);
                    TestAssert.True(host.HasSnapshot && host.TransitionProgress == 0,
                        "A new browse generation must animate even when its live view object remains unchanged.");
                    var detached = host.TransitionUpdate;
                    window.Content = null;
                    Pump(window);
                    TestAssert.True(detached.IsCompleted && !await detached && !host.HasSnapshot,
                        "Detaching the surface must interrupt its Arc driver and release the native snapshot immediately.");
                    window.Content = root;
                    Pump(window);
                    TestAssert.True(host.TransitionProgress == 1 && !host.HasSnapshot,
                        "Reattaching a cached page must begin from a complete stable surface.");

                    foreach (var level in new[] { ArcMotionLevel.Reduced, ArcMotionLevel.Off })
                    {
                        ArcMotion.SetLevel(window, ArcMotionLevel.Full);
                        host.ChangeVersion++;
                        search.IsExpanded = !search.IsExpanded;
                        clock.Advance(TimeSpan.FromMilliseconds(80), TimeSpan.FromMilliseconds(5));
                        Pump(window);
                        TestAssert.True(host.HasSnapshot && search.RevealProgress is > 0 and < 1,
                            "The section and search field must both be travelling before the policy changes.");
                        ArcMotion.SetLevel(window, level);
                        Pump(window);
                        TestAssert.True(!host.HasSnapshot && host.IncomingOffset == 0 && search.RevealProgress == (search.IsExpanded ? 1 : 0),
                            "Reducing motion mid-navigation must immediately release the old frame and settle search at the latest target.");
                        host.Content = ReferenceEquals(host.Content, source) ? destination : source;
                        Pump(window);
                        TestAssert.True(host.TransitionProgress == 1 && !host.HasSnapshot && host.TransitionUpdate.IsCompleted,
                            "Reduced and disabled motion must install a complete page without snapshots or pending transitions.");
                    }
                }
                finally
                {
                    window.Close();
                }

                ValidateStationaryCrossfade(clock);
                ValidatePixelMatrix(clock);
                await ValidateActualCardsAsync(clock);
                ValidateBoundedCaptureAndLatePublication(clock);
                await ValidateSharedSongCardFlightAsync(clock);
                return true;
            }, timeout.Token);
        }

        /// <summary>Samples the rendered desktop crossfade, including the first frame after a reversal.</summary>
        /// <param name="clock">The deterministic frame clock used by the production animator.</param>
        private static void ValidateStationaryCrossfade(ManualFrameClock clock)
        {
            var red = Page("Previous", Brushes.Red);
            var blue = Page("Current", Brushes.Blue);
            var host = new MusicSurfaceHost { Content = red, FadeInPlace = true };
            var window = new Window { Width = 450, Height = 320, Background = Brushes.Black, Content = host };
            try
            {
                window.Show();
                Pump(window);
                var panelBounds = BoundsIn(host, window);
                var position = panelBounds.Center;
                var sourceColor = ReadCenter();
                host.Content = blue;
                Pump(window);
                var live = host.GetVisualDescendants().OfType<Control>().Single(control => control.Name == "PART_LiveSurface");
                var snapshot = host.GetVisualDescendants().OfType<Control>().Single(control => control.Name == "PART_OutgoingSurface");
                AssertStationary();
                TestAssert.Equal(sourceColor, ReadCenter(), "A fade's first frame must preserve the old page exactly.");
                clock.Advance(TimeSpan.FromMilliseconds(180), TimeSpan.FromMilliseconds(10));
                Pump(window);
                AssertStationary();
                TestAssert.True(live.Opacity is > 0 and < 1 && snapshot.Opacity is > 0 and < 1,
                    "The midpoint must show both stationary layers at intermediate opacity.");
                var midpoint = ReadCenter();
                TestAssert.True(midpoint.Red > 20 && midpoint.Blue > 20,
                    $"The midpoint must paint the two page colors together at the same pixel, got {midpoint}.");
                var interrupted = host.TransitionUpdate;
                host.Content = red;
                Pump(window);
                AssertStationary();
                var reversed = ReadCenter();
                TestAssert.True(interrupted.IsCompletedSuccessfully && !interrupted.Result && Math.Abs(midpoint.Red - reversed.Red) <= 2
                    && Math.Abs(midpoint.Green - reversed.Green) <= 2 && Math.Abs(midpoint.Blue - reversed.Blue) <= 2,
                    $"Reversing the fade must preserve the painted frame while superseding its previous owner. {midpoint} to {reversed}.");
                clock.Advance(TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(10));
                Pump(window);
                TestAssert.True(!host.HasSnapshot && host.TransitionProgress == 1 && ReadCenter() == sourceColor,
                    "The reversal must settle on the selected live page and release its bitmap.");

                void AssertStationary()
                {
                    TestAssert.True(host.IncomingOffset == 0 && BoundsIn(host, window) == panelBounds
                        && (live.RenderTransform?.Value ?? Matrix.Identity) == Matrix.Identity
                        && (snapshot.RenderTransform?.Value ?? Matrix.Identity) == Matrix.Identity,
                        "Crossfade layers must not translate or scale the viewport.");
                }

                SkiaSharp.SKColor ReadCenter()
                {
                    using var frame = HeadlessFrames.Capture(window);
                    return frame.GetPixel((int)Math.Round(position.X * window.RenderScaling), (int)Math.Round(position.Y * window.RenderScaling));
                }
            }
            finally
            {
                window.Close();
            }
        }

        /// <summary>Creates a page whose original controls can be distinguished from its rendered outgoing snapshot.</summary>
        /// <param name="name">The page's action label.</param>
        /// <param name="brush">The page's distinct surface paint.</param>
        /// <returns>A deterministic page with one live action.</returns>
        private static Border Page(string name, IBrush brush)
        {
            return new Border { Background = brush, Child = new Button { Content = name, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left } };
        }

        /// <summary>Samples equal elapsed intervals from Arc's real frame driver.</summary>
        /// <param name="clock">The deterministic Arc frame source.</param>
        /// <param name="window">The live rendering viewport.</param>
        /// <param name="read">The production geometry or progress being observed.</param>
        /// <param name="count">The number of equal intervals.</param>
        /// <param name="milliseconds">The length of each interval.</param>
        /// <returns>The initial value followed by one value per interval.</returns>
        private static double[] Sample(ManualFrameClock clock, Window window, Func<double> read, int count, int milliseconds)
        {
            var samples = new double[count + 1];
            samples[0] = read();
            for (var index = 1; index <= count; index++)
            {
                clock.Advance(TimeSpan.FromMilliseconds(milliseconds), TimeSpan.FromMilliseconds(5));
                Pump(window);
                samples[index] = read();
            }

            return samples;
        }

        /// <summary>Requires a small beginning and ending displacement around a visibly faster middle interval.</summary>
        /// <param name="samples">Five equally spaced production values.</param>
        /// <param name="purpose">The transition described in assertion messages.</param>
        private static void AssertSlowFastSlow(IReadOnlyList<double> samples, string purpose)
        {
            var early = samples[1] - samples[0];
            var middle = samples[2] - samples[1];
            var late = samples[4] - samples[3];
            TestAssert.True(early > 0 && middle > early * 1.4 && middle > late * 1.4,
                $"{purpose} must accelerate and decelerate on the rendered S curve: early {early:0.###}, middle {middle:0.###}, late {late:0.###}.");
        }

        /// <summary>Completes layout and commits actual headless frames without advancing the deterministic Arc clock.</summary>
        /// <param name="window">The rendering viewport.</param>
        private static void Pump(Window window)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }
}
