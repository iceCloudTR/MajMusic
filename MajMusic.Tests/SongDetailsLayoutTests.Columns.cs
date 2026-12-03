#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using MajMusic.Core.Playback;
using MajMusic.Presentation.ViewModels;
using MajMusic.Presentation.Views;
using TKCode.Arc.Motion;

namespace MajMusic.Tests
{
    internal static partial class SongDetailsLayoutTests
    {
        /// <summary>Checks the desktop detail column limits through the real layout and resize gestures.</summary>
        public static Task RunDesktopColumnResizingAsync() => HeadlessProcessIsolation.RunAsync("song-details-columns", RunColumnResizingHeadlessAsync);

        private static async Task RunColumnResizingHeadlessAsync()
        {
            await using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessFullMotionTestApplication));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await session.Dispatch<bool>(async () =>
            {
                var workspace = new ChartSourceWorkspace();
                await using var model = new MainViewModel(workspace, new PlaybackService(new LibraryExperienceTests.ExperienceBackend()));
                await model.InitializeAsync().WaitAsync(timeout.Token);
                model.ShowLibraryModeCommand.Execute(null);
                await model.HomeUpdate.WaitAsync(timeout.Token);
                model.SelectedTrack = workspace.Library[0];
                var main = new MainView { DataContext = model };
                const double wideWidth = 1560;
                var window = new Window { Content = main, Width = wideWidth, Height = 800 };
                ArcMotion.SetLevel(window, ArcMotionLevel.Off);
                var originalFactory = ChartPreviewPane.CreateChartSurface;
                ChartPreviewPane.CreateChartSurface = _ => new MeasuringDisc();
                try
                {
                    window.Show();
                    Layout(window);
                    var compact = main.FindControl<ContentControl>("DesktopSidebarDetailsSlot")!;
                    var leftCard = main.FindControl<Border>("LibraryDetails")!;
                    var details = main.FindControl<DesktopSongDetailsView>("DesktopSongDetails")!;
                    var middleCard = details.FindControl<Border>("DesktopDiscussionPane")!;
                    var rightCard = details.FindControl<Border>("DesktopComposerPane")!;
                    var leftGrip = details.FindControl<Border>("DesktopLeftDetailsGrip")!;
                    var rightGrip = details.FindControl<Border>("DesktopRightDetailsGrip")!;
                    var wideCompactWidth = compact.Bounds.Width;
                    Tap(window, main.FindControl<Control>("DesktopExpandDetailsButton")!);
                    await model.EnsureMajViewDifficultiesAsync().WaitAsync(timeout.Token);
                    await model.SelectMajViewDifficultyAsync(5).WaitAsync(timeout.Token);
                    workspace.Preview!.Seek(2);
                    Layout(window);
                    TestAssert.True(leftCard.Background is not null && Equals(leftCard.Background, rightCard.Background)
                        && leftCard.CornerRadius == rightCard.CornerRadius && leftCard.Bounds.Height == rightCard.Bounds.Height,
                        "The sidebar frames must share the same appearance and height.");
                    TestAssert.True(leftGrip.IsEffectivelyVisible && rightGrip.IsEffectivelyVisible,
                        "Both gutters must accept resizing in normal preview mode.");

                    void Drag(Border grip, double delta)
                    {
                        var start = BoundsIn(grip, window).Center;
                        var end = start + new Vector(delta, 0);
                        window.MouseDown(start, MouseButton.Left);
                        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
                        Layout(window);
                        window.MouseUp(end, MouseButton.Left);
                        Layout(window);
                    }

                    void CheckTabSwitch(double width)
                    {
                        window.Width = width;
                        Layout(window);
                        var columns = (BoundsIn(leftCard, window), BoundsIn(middleCard, window), BoundsIn(rightCard, window));
                        foreach (var tab in new[] { 0, 5 })
                        {
                            TapTab(window, details, "DesktopSongPreviewTabs", tab);
                            TestAssert.Equal(tab == 5, model.IsSongChartPreviewSelected, "The requested detail tab must open.");
                            TestAssert.Equal(columns, (BoundsIn(leftCard, window), BoundsIn(middleCard, window), BoundsIn(rightCard, window)),
                                "Comments and chart preview must occupy the same three rectangles on each tab change.");
                        }
                        window.Width = wideWidth;
                        Layout(window);
                    }

                    CheckTabSwitch(960);

                    var originalLeftWidth = leftCard.Bounds.Width;
                    Drag(rightGrip, 175);
                    TestAssert.True(Math.Abs(rightCard.Bounds.Width - wideCompactWidth) < 1
                        && Math.Abs(leftCard.Bounds.Width - originalLeftWidth) < 1,
                        "The right card stops at the measured compact width and leaves the left card in place.");
                    Drag(leftGrip, 600);
                    TestAssert.True(Math.Abs(leftCard.Bounds.Width - leftCard.Bounds.Height) < 1
                        && Math.Abs(rightCard.Bounds.Width - wideCompactWidth) < 1,
                        "An independent left drag stops at the height of the card when the square preview still fits.");

                    Drag(rightGrip, -600);
                    TestAssert.True(Math.Abs(middleCard.Bounds.Width - middleCard.Bounds.Height) < 1
                        && rightCard.Bounds.Width > wideCompactWidth,
                        $"The center stops at a square while the sidebar grows: center={middleCard.Bounds.Size}, right={rightCard.Bounds.Size}.");
                    rightGrip.Focus();
                    var draggedWidth = rightCard.Bounds.Width;
                    window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
                    Layout(window);
                    TestAssert.True(rightCard.Bounds.Width < draggedWidth && middleCard.Bounds.Width > middleCard.Bounds.Height,
                        "Keyboard resizing shrinks the right card in the direction of the rightward divider movement.");

                    CheckTabSwitch(1120);

                    window.Width = 720;
                    Layout(window);
                    var narrowCompact = compact.Bounds.Width;
                    TestAssert.True(Math.Abs(leftCard.Bounds.Width - narrowCompact) < 1 && Math.Abs(rightCard.Bounds.Width - narrowCompact) < 1
                        && middleCard.Bounds.Width > 180 && middleCard.Bounds.Width < middleCard.Bounds.Height,
                        "A narrow window keeps both side minima and lets the center use the remaining width.");
                    AssertContained(rightCard, details, "The narrow window must keep the right card and grips in the viewport.");

                    window.Width = wideWidth;
                    Layout(window);
                    TestAssert.True(Math.Abs(rightCard.Bounds.Width - (draggedWidth - 12)) < 1
                        && middleCard.Bounds.Width >= middleCard.Bounds.Height,
                        "Resizing the window back restores the chosen layout and the center square.");
                    model.IsChartFullscreen = true;
                    Layout(window);
                    TestAssert.True(!leftGrip.IsEffectivelyVisible && !rightGrip.IsEffectivelyVisible
                        && Math.Abs(middleCard.Bounds.Width - details.Bounds.Width) < 1,
                        "Full-screen practice spans the detail viewport without resize grips.");
                }
                finally
                {
                    window.Close();
                    ChartPreviewPane.CreateChartSurface = originalFactory;
                }
                return true;
            }, timeout.Token);
        }
    }
}
