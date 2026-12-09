#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using MajMusic.Core.Playback;
using MajMusic.Presentation.Theme;
using MajMusic.Presentation.ViewModels;
using MajMusic.Presentation.Views;
using TKCode.Arc.Motion;

namespace MajMusic.Tests
{
    internal static partial class SongDetailsLayoutTests
    {
        /// <summary>Checks actual home splitter gestures and the shared inspector's compact baseline.</summary>
        public static Task RunDesktopHomeColumnResizingAsync() =>
            HeadlessProcessIsolation.RunAsync("home-columns", RunHomeColumnsHeadlessAsync);

        private static async Task RunHomeColumnsHeadlessAsync()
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
                const double normalWidth = 1100;
                var window = new Window { Content = main, Width = normalWidth, Height = 760 };
                ArcMotion.SetLevel(window, ArcMotionLevel.Off);
                try
                {
                    window.Show();
                    Layout(window);
                    var library = main.FindControl<DesktopLibraryGrid>("LibraryLayout")!;
                    var tracks = main.FindControl<Border>("LibraryListPanel")!;
                    var inspector = main.FindControl<ContentControl>("DesktopSidebarDetailsSlot")!;
                    var splitter = main.FindControl<GridSplitter>("DesktopLibraryGrip")!;
                    var search = main.FindControl<Control>("DesktopSearchReveal")!;
                    var player = main.FindControl<Border>("PlaybackBar")!;
                    Near(library.RowSpacing, BoundsIn(player, window).Top - BoundsIn(tracks, window).Bottom,
                        "Only one standard gap separates the music panels from the player.");
                    var summary = BoundsIn(main.FindControl<TextBlock>("DesktopBrowseSummary")!, window);
                    TestAssert.True(summary.Top >= BoundsIn(tracks, window).Top
                        && summary.Bottom <= BoundsIn(main.FindControl<BrowseTracksView>("SongBrowser")!, window).Top,
                        "The song count belongs at the top of the list card, outside the scrolling area.");
                    var searchBounds = BoundsIn(search, window);
                    var compact = inspector.Bounds.Width;
                    Near(DesktopLibraryGrid.GetCompactInspectorWidth(library.Bounds.Width), compact, "The home starts at the original compact width.");

                    void Drag(Control grip, double delta)
                    {
                        var start = BoundsIn(grip, window).Center;
                        var end = start + new Vector(delta, 0);
                        window.MouseDown(start, MouseButton.Left);
                        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
                        Layout(window);
                        window.MouseUp(end, MouseButton.Left);
                        Layout(window);
                    }

                    Drag(splitter, -420);
                    Near(inspector.Bounds.Height, inspector.Bounds.Width, "The home inspector reaches its card height when space permits.");
                    TestAssert.True(BoundsIn(search, window) == searchBounds && tracks.Bounds.Width > 280,
                        "Changing card widths must preserve the search toolbar and a usable catalog.");
                    Drag(splitter, 420);
                    Near(compact, inspector.Bounds.Width, "The home inspector stops at its original compact width.");
                    splitter.Focus();
                    window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.None);
                    Layout(window);
                    Near(compact + 12, inspector.Bounds.Width, "Keyboard resizing shares the same desktop splitter.");
                    Drag(splitter, -420);
                    var preferredWidth = inspector.Bounds.Width;

                    window.Width = 720;
                    Layout(window);
                    TestAssert.True(inspector.Bounds.Width < preferredWidth && tracks.Bounds.Width >= 279
                        && BoundsIn(inspector, window).Right < window.ClientSize.Width,
                        "A narrow desktop preserves space for the library without clipping the inspector.");
                    window.Width = normalWidth;
                    Layout(window);
                    Near(preferredWidth, inspector.Bounds.Width, "Returning to the wider desktop restores the chosen sidebar width.");

                    Tap(window, main.FindControl<Control>("DesktopExpandDetailsButton")!);
                    await main.FindControl<SharedSongCardFlight>("DesktopSongCardFlight")!.MoveUpdate.WaitAsync(timeout.Token);
                    await model.SongSocialUpdate.WaitAsync(timeout.Token);
                    Layout(window);
                    var details = main.FindControl<DesktopSongDetailsView>("DesktopSongDetails")!;
                    var rightGrip = details.FindControl<Border>("DesktopRightDetailsGrip")!;
                    Drag(rightGrip, 420);
                    Near(compact, details.FindControl<Border>("DesktopComposerPane")!.Bounds.Width,
                        "Expanded details still use the original compact minimum after resizing the home inspector.");

                    window.Width = 390;
                    Layout(window);
                    TestAssert.True(main.IsMobileLayout && !splitter.IsAttachedToVisualTree(),
                        "Mobile presents its usual navigation without the desktop splitter.");
                }
                finally
                {
                    window.Close();
                }
                return true;
            }, timeout.Token);
        }

        private static void Near(double expected, double actual, string message) =>
            TestAssert.True(Math.Abs(expected - actual) < 1.1, $"{message} Expected {expected}, got {actual}.");
    }
}
