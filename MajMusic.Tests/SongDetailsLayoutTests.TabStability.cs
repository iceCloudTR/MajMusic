#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using MajMusic.Core.Models;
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
        /// <summary>Samples the original desktop cards and their painted artwork across interrupted tab transitions.</summary>
        internal static async Task RunTabStabilityAsync()
        {
            await using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessFullMotionTestApplication));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await session.Dispatch<bool>(async () =>
            {
                var clock = new ManualFrameClock();
                using var installed = clock.Install();
                var workspace = new NativeEntryWorkspace();
                var coverPath = Path.Combine(Path.GetTempPath(), $"MajMusic-tab-cover-{Guid.NewGuid():N}.png");
                var colors = new[] { SKColors.Gold, SKColors.SteelBlue, SKColors.Teal, SKColors.Crimson };
                using (var pattern = new SKBitmap(2, 2))
                {
                    pattern.Pixels = colors;
                    using var file = File.Create(coverPath);
                    pattern.Encode(file, SKEncodedImageFormat.Png, 100);
                }
                var track = workspace.Library[0] with { Cover = new MediaResource { LocalPath = coverPath } };
                workspace.Library[0] = track;
                workspace.ResolveCoverOverride = (item, _) => Task.FromResult(item.Cover?.LocalPath);
                var playback = new PlaybackService(new LibraryExperienceTests.ExperienceBackend(),
                    resolveAudioPath: (item, token) => workspace.ResolveAudioAsync(item, false, token));
                await using var model = new MainViewModel(workspace, playback);
                var main = new MainView { DataContext = model };
                var window = new Window { Content = main, Width = 1100, Height = 760 };
                try
                {
                    await model.InitializeAsync();
                    model.ShowLibraryModeCommand.Execute(null);
                    await model.HomeUpdate;
                    model.SelectedTrack = track;
                    await model.LoadCoverAsync();
                    await model.PlaySelectedAsync();
                    window.Show();
                    Layout(window);
                    void Advance(int milliseconds)
                    {
                        clock.Advance(TimeSpan.FromMilliseconds(milliseconds), TimeSpan.FromMilliseconds(5));
                        Layout(window);
                    }
                    var pages = Find(main, "MainTabs");
                    var pageSize = pages.Bounds.Size;
                    Tap(window, main.FindControl<Control>("DesktopExpandDetailsButton")!);
                    TestAssert.True(pages.Opacity == 1, "The list must remain visible through the start of the overlay reveal.");
                    Advance(600);
                    TestAssert.True(pages.IsVisible && pages.Bounds.Size == pageSize && pages.Opacity == 0,
                        "An opaque details panel must stop drawing the covered pages without changing their layout.");
                    await model.EnsureMajViewDifficultiesAsync().WaitAsync(timeout.Token);
                    Layout(window);
                    var details = main.FindControl<DesktopSongDetailsView>("DesktopSongDetails")!;
                    TapTab(window, details, "DesktopSongPreviewTabs", 0);
                    var left = main.FindControl<Border>("LibraryDetails")!;
                    var right = details.FindControl<Border>("DesktopComposerPane")!;
                    var cover = main.FindControl<Viewbox>("DesktopDetailsCover")!;
                    var thumbnail = Find(main, "TransportCover");
                    var title = Find(main, "TransportCaptionTitle");
                    Advance(600);
                    var leftFrame = BoundsIn(left, window);
                    var rightFrame = BoundsIn(right, window);
                    var large = BoundsIn(cover, window);
                    var small = BoundsIn(thumbnail, window);
                    var titleFrame = BoundsIn(title, window);
                    TestAssert.True(large.Width > 64 && small.Width > 12 && thumbnail.IsEffectivelyVisible,
                        "Both the selected cover and the playing thumbnail must be visible before switching.");
                    SKColor[] ArtworkPixels(SKBitmap frame) =>
                        (from bounds in new[] { large, small }
                         from y in new[] { .2, .8 }
                         from x in new[] { .2, .8 }
                         select frame.GetPixel((int)(bounds.X + x * bounds.Width), (int)(bounds.Y + y * bounds.Height))).ToArray();
                    using var first = HeadlessFrames.Capture(window);
                    var reference = ArtworkPixels(first);
                    TestAssert.True(reference.Take(4).Distinct().Count() == 4 && reference.Skip(4).Distinct().Count() == 4,
                        "Both reference covers must contain the four painted quadrants.");
                    var moved = 0;
                    var changed = 0;
                    var frames = 0;
                    void Sample()
                    {
                        using var frame = HeadlessFrames.Capture(window);
                        frames++;
                        if (leftFrame != BoundsIn(left, window) || rightFrame != BoundsIn(right, window))
                        {
                            moved++;
                        }
                        if (!SameArtwork(first, frame, large) || !SameArtwork(first, frame, small))
                        {
                            changed++;
                        }
                    }
                    foreach (var slot in new[] { 5, 0, 4, 0, 5, 0 })
                    {
                        TapTab(window, details, "DesktopSongPreviewTabs", slot);
                        TestAssert.Equal(slot > 0, model.IsSongChartPreviewSelected, "The pointer must activate the requested tab.");
                        TestAssert.Equal(titleFrame, BoundsIn(title, window), "The song title must keep its position when the same track changes mode.");
                        foreach (var delay in new[] { 0, 16, 32, 48 })
                        {
                            if (delay > 0)
                            {
                                Advance(delay);
                            }
                            Sample();
                        }
                        if (slot > 0)
                        {
                            workspace.Media.AllowOpen.TrySetResult();
                            Advance(300);
                            while (workspace.Preview?.Chart is null || !model.CanSeek)
                            {
                                await Task.Delay(5, timeout.Token);
                            }
                            Layout(window);
                            Sample();
                        }
                    }
                    TestAssert.True(moved == 0 && changed == 0,
                        $"Switching tabs moved a sidebar in {moved}/{frames} frames and changed same-song artwork in {changed}/{frames} frames.");
                    Tap(window, Find(details, "CloseExpandedSongDetailsButton"));
                    Advance(48);
                    TestAssert.True(pages.Opacity == 1 && pages.IsHitTestVisible,
                        "The existing pages must return as the details panel fades out.");
                }
                finally
                {
                    window.Close();
                    File.Delete(coverPath);
                }
                return true;
            }, timeout.Token);
        }

        private static bool SameArtwork(SKBitmap reference, SKBitmap current, Rect cover)
        {
            // Sample the image interior, clear of the rounded outline and surrounding material.
            var interior = cover.Deflate(4);
            var x = (int)Math.Ceiling(interior.X);
            var length = ((int)interior.Right - x) * reference.BytesPerPixel;
            for (var y = (int)Math.Ceiling(interior.Y); y < (int)interior.Bottom; y++)
            {
                var start = y * reference.RowBytes + x * reference.BytesPerPixel;
                if (!reference.GetPixelSpan().Slice(start, length).SequenceEqual(current.GetPixelSpan().Slice(start, length)))
                {
                    return false;
                }
            }
            return true;
        }
    }
}
