#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Media;
using MajMusic.Core.Playback;
using MajMusic.Presentation.Theme;
using MajMusic.Presentation.ViewModels;
using MajMusic.Presentation.Views;
using SkiaSharp;
using TKCode.Arc.Motion;

namespace MajMusic.Tests
{
    internal static partial class SongDetailsLayoutTests
    {
        internal static async Task RunTabMotionAsync()
        {
            await using var ui = HeadlessUnitTestSession.StartNew(typeof(HeadlessFullMotionTestApplication));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await ui.Dispatch(async () =>
            {
                var clock = new ManualFrameClock();
                using var installed = clock.Install();
                var factory = ChartPreviewPane.CreateChartSurface;
                ChartPreviewPane.CreateChartSurface = _ => new MeasuringDisc
                {
                    Background = Brushes.Fuchsia,
                    Child = new Border { Name = "DiscMarker", Width = 28, Height = 20, Margin = new Thickness(0, 0, 96, 48),
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Lime }
                };
                try
                {
                    await CheckTabMotionAsync(clock, phone: false, timeout.Token);
                    await CheckTabMotionAsync(clock, phone: true, timeout.Token);
                }
                finally
                {
                    ChartPreviewPane.CreateChartSurface = factory;
                }
                return true;
            }, timeout.Token);
        }

        private static async Task CheckTabMotionAsync(ManualFrameClock clock, bool phone, CancellationToken token)
        {
            var workspace = new NativeEntryWorkspace();
            workspace.Media.AllowOpen.SetResult();
            await using var owner = new MainViewModel(workspace, new PlaybackService(new LibraryExperienceTests.ExperienceBackend()));
            await owner.InitializeAsync().WaitAsync(token);
            owner.SelectedTrack = workspace.Library[0];
            owner.IsSongDetailsExpanded = true;
            await owner.EnsureMajViewDifficultiesAsync().WaitAsync(token);
            await owner.SongSocialUpdate.WaitAsync(token);
            UserControl details = phone ? new SongDetailsView() : new DesktopSongDetailsView();
            details.DataContext = owner;
            var window = new Window { Content = details, Width = phone ? 390 : 1100, Height = phone ? 510 : 610 };
            var tabs = phone ? "SongPreviewSegments" : "DesktopSongPreviewTabs";
            try
            {
                window.Show();
                window.SetRenderScaling(phone ? 2.75 : 1.25);
                Layout(window);
                var names = phone ? new[] { "MobileDetailsPaneMotion", "MobileSourceActionMotion" }
                    : ["DesktopDiscussionTransition", "DesktopComposerTransition", "DesktopToolsTransition"];
                var regions = names.Select(name => details.FindControl<DetailPaneTransition>(name)!).ToArray();
                var tabStrip = (SongPreviewTabs)Find(details, tabs);
                var tab = tabStrip.ContainerFromIndex(tabStrip.Items.Count - 1)!;
                var tabBounds = BoundsIn(tab, window);
                var center = BoundsIn(regions[0], window).Center;
                void Advance(int ms)
                {
                    clock.Advance(TimeSpan.FromMilliseconds(ms), TimeSpan.FromMilliseconds(5));
                    Layout(window);
                }
                SKColor ReadDisc()
                {
                    using var frame = HeadlessFrames.Capture(window);
                    return frame.GetPixel((int)(center.X * window.RenderScaling), (int)(center.Y * window.RenderScaling));
                }
                static int Difference(SKColor a, SKColor b) =>
                    Math.Max(Math.Abs(a.Red - b.Red), Math.Max(Math.Abs(a.Green - b.Green), Math.Abs(a.Blue - b.Blue)));
                void CheckMoving(int direction)
                {
                    foreach (var region in regions)
                    {
                        var live = Find(region, "PART_TransitionLive");
                        var origin = live.TranslatePoint(default, region)!.Value;
                        TestAssert.True(region.HasSnapshot && region.TransitionProgress is > 0 and < 1 && live.Opacity is > 0 and < 1,
                            $"{region.Name} must blend the old and new tab between frames.");
                        TestAssert.True(direction == 0 ? Math.Abs(origin.X) < .01 : origin.X * direction > .1,
                            $"{region.Name} used the wrong horizontal motion for this tab or motion policy: {origin.X}.");
                    }
                }
                var comments = ReadDisc();
                TapTab(window, details, tabs, 5);
                TestAssert.True(Difference(comments, ReadDisc()) <= 2, "The first chart-entry frame must still paint the preceding comments.");
                Advance(95);
                CheckMoving(1);
                Advance(300);
                while (workspace.Preview?.Chart is null || !owner.CanSeek)
                {
                    await Task.Delay(5, token);
                    Layout(window);
                }
                Advance(175);
                var chart = ReadDisc();
                TestAssert.True(Difference(chart, SKColors.Fuchsia) < 4, "The settled frame must contain the fixture's playfield pixels.");
                TestAssert.True(BoundsIn(tab, window) == tabBounds, "Revealing chart tools must keep the difficulty tabs in place.");
                var searchArea = BoundsIn(Find(details, "DiscMarker"), window).Inflate(26);
                var marker = ReadMarker(window, searchArea);

                var difficultyMotion = (DetailPaneTransition)Find(details, "DifficultyMotion");
                var surface = ((Decorator)Find(details, "PreviewSurface")).Child;
                TapTab(window, details, tabs, 4);
                Advance(90);
                var liveDisc = Find(difficultyMotion, "PART_TransitionLive");
                TestAssert.True(difficultyMotion.HasSnapshot && liveDisc.TranslatePoint(default, difficultyMotion)!.Value.X < 0
                    && !regions[0].HasSnapshot, "Selecting a lower difficulty should slide only the playfield back.");
                TapTab(window, details, tabs, 5);
                Advance(85);
                TestAssert.True(difficultyMotion.HasSnapshot && liveDisc.TranslatePoint(default, difficultyMotion)!.Value.X > 0,
                    "A higher difficulty should reverse the in-flight transition.");
                Advance(280);
                TestAssert.True(!difficultyMotion.HasSnapshot && ReferenceEquals(surface, ((Decorator)Find(details, "PreviewSurface")).Child),
                    "Switching difficulty keeps the same native surface throughout.");

                TapTab(window, details, tabs, 0);
                TestAssert.True(Difference(chart, ReadDisc()) <= 2, "Closing the renderer must preserve its last painted frame.");
                AssertSameMarker(marker, ReadMarker(window, searchArea), window.RenderScaling);
                Advance(95);
                CheckMoving(-1);
                var reversing = ReadDisc();
                marker = ReadMarker(window, searchArea);
                TestAssert.True(Difference(reversing, chart) > 12 && Difference(reversing, comments) > 12,
                    "The outgoing chart must blend visibly into the comments before either endpoint.");
                TapTab(window, details, tabs, 5);
                TestAssert.True(Difference(reversing, ReadDisc()) <= 3, "A rapid reversal must start from the visible composite.");
                AssertSameMarker(marker, ReadMarker(window, searchArea), window.RenderScaling);
                Advance(65);
                CheckMoving(1);
                Advance(300);
                TestAssert.True(regions.All(region => !region.HasSnapshot), "Completed regions must release the outgoing frames.");

                ArcMotion.SetLevel(window, ArcMotionLevel.Reduced);
                Layout(window);
                TapTab(window, details, tabs, 0);
                Advance(40);
                CheckMoving(0);
                Advance(120);
                TestAssert.True(regions.All(region => !region.HasSnapshot), "Reduced motion must settle promptly.");
                ArcMotion.SetLevel(window, ArcMotionLevel.Off);
                Layout(window);
                TapTab(window, details, tabs, 5);
                TestAssert.True(owner.IsSongChartPreviewSelected && regions.All(region => !region.HasSnapshot && region.TransitionProgress == 1),
                    "Disabling motion must select the chart immediately.");
                if (details is SongDetailsView phoneDetails)
                {
                    ArcMotion.SetLevel(window, ArcMotionLevel.Full);
                    Layout(window);
                    var preview = Find(phoneDetails, "ChartPreviewHost");
                    var toggle = Find(phoneDetails, "MobileSourceToggle");
                    var placement = BoundsIn(preview, window);
                    Tap(window, toggle);
                    Advance(90);
                    CheckMoving(1);
                    TestAssert.True(phoneDetails.TryCloseChartSource(), "Back should dismiss the timing reader during entry.");
                    Advance(75);
                    CheckMoving(-1);
                    Advance(300);
                    TestAssert.True(ReferenceEquals(preview, Find(phoneDetails, "ChartPreviewHost")) && BoundsIn(preview, window) == placement,
                        "Returning from the timing reader restores the original playfield.");
                    TapTab(window, phoneDetails, tabs, 0);
                    Advance(300);
                    TapTab(window, phoneDetails, tabs, -1);
                    Advance(80);
                    TestAssert.True(regions[0].HasSnapshot && regions[0].TransitionProgress is > 0 and < 1 && !regions[1].HasSnapshot,
                        "The overview and comments should exchange only their lower pane.");
                    TapTab(window, phoneDetails, tabs, 0);
                    Advance(65);
                    TestAssert.True(regions[0].TransitionProgress is > 0 and < 1 && Find(phoneDetails, "SongCommentsLayout").IsVisible,
                        "Reversing to comments preserves motion while making the comments interactive.");
                    ArcMotion.SetLevel(window, ArcMotionLevel.Off);
                    TapTab(window, phoneDetails, tabs, -1);
                    TestAssert.True(!regions[0].HasSnapshot && Find(phoneDetails, "SongOverviewPane").IsVisible,
                        "With motion off, the overview is presented immediately.");
                }
            }
            finally
            {
                window.Close();
            }
        }

        private static PixelRect ReadMarker(Window window, Rect area)
        {
            using var frame = HeadlessFrames.Capture(window);
            var areaPx = PixelRect.FromRect(area, window.RenderScaling);
            var left = areaPx.Right;
            var right = areaPx.X;
            var top = areaPx.Bottom;
            var bottom = areaPx.Y;
            for (var y = areaPx.Y; y < areaPx.Bottom; y++)
            {
                for (var x = areaPx.X; x < areaPx.Right; x++)
                {
                    var color = frame.GetPixel(x, y);
                    if (color.Green - Math.Max(color.Red, color.Blue) > 64)
                    {
                        left = Math.Min(x, left);
                        right = Math.Max(x, right);
                        top = Math.Min(y, top);
                        bottom = Math.Max(y, bottom);
                    }
                }
            }
            TestAssert.True(left < right && top < bottom, $"The disc marker disappeared at {window.RenderScaling}×.");
            return new PixelRect(left, top, right - left + 1, bottom - top + 1);
        }

        private static void AssertSameMarker(PixelRect before, PixelRect after, double scale)
        {
            TestAssert.True(Math.Abs(before.X - after.X) <= 1 && Math.Abs(before.Right - after.Right) <= 1
                && Math.Abs(before.Y - after.Y) <= 1 && Math.Abs(before.Bottom - after.Bottom) <= 1,
                $"A {scale}× snapshot changed the marker's physical position or size: {before} -> {after}.");
        }
    }
}
