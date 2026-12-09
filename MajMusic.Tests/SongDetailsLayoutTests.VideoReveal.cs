#nullable enable

using Avalonia.Controls;
using Avalonia.Media.Imaging;
using MajMusic.Core.Models;
using MajMusic.Core.Playback;
using MajMusic.Presentation.ViewModels;
using MajMusic.Presentation.Views;
using MajMusicView;
using SkiaSharp;
using TKCode.Arc.Motion;

namespace MajMusic.Tests
{
    internal static partial class SongDetailsLayoutTests
    {
        /// <summary>Checks the rendered opacity of cached and deferred PV backgrounds in both layouts.</summary>
        /// <param name="token">Cancels a preview whose media does not become ready.</param>
        private static async Task CheckRenderedVideoRevealAsync(CancellationToken token)
        {
            var clock = new ManualFrameClock();
            using var manual = clock.Install();
            foreach (var (deferred, portrait) in new[] { (false, false), (true, false), (true, true) })
            {
                var workspace = new NativeEntryWorkspace();
                await using var owner = new MainViewModel(workspace, new PlaybackService(new LibraryExperienceTests.ExperienceBackend()));
                await owner.InitializeAsync().WaitAsync(token);
                owner.ShowPreviewVideo = true;
                var media = workspace.Media;
                media.AllowOpen.SetResult();
                var assets = new ChartPreviewAssets("&inote_5=(120){4}1,E", "track.mp3", null,
                    deferred ? null : "pv.mp4", [new(5, "12")]);
                await using var session = new MajMusicPreviewSession(assets, () => media, (_, _) =>
                    throw new InvalidOperationException("The fixture has no cover."));
                var download = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
                if (deferred)
                {
                    session.DeferVideo(cancellation => download.Task.WaitAsync(cancellation));
                    session.SetVideoAllowed(true);
                }
                session.SetIntent(new ChartIntent(1, 1, 1, 0, false, new ChartPracticeOptions(), 1, false, Difficulty: 5));
                while (!media.Prepared)
                {
                    await Task.Delay(5, token);
                }

                using var pixels = new SKBitmap(32, 32);
                pixels.Erase(SKColors.Red);
                using var encoded = pixels.Encode(SKEncodedImageFormat.Png, 100);
                using var stream = encoded.AsStream();
                using var video = new Bitmap(stream);
                if (!deferred)
                {
                    media.PresentVideoFrame(video);
                }
                var surface = new NativeChartSurface(owner, session);
                if (portrait)
                {
                    surface.SetDrawerVideo(true, 1);
                }
                var window = new Window { Content = surface, Width = 320, Height = 320 };
                ArcMotion.SetLevel(window, ArcMotionLevel.Full);
                try
                {
                    window.Show();
                    Layout(window);
                    if (deferred)
                    {
                        clock.Advance(TimeSpan.FromMilliseconds(650), TimeSpan.FromMilliseconds(10));
                        TestAssert.Equal((byte)0, ReadVideoRed(window, surface), "A chart must render while its PV download is pending.");
                        download.SetResult("pv.mp4");
                        while (media.VideoStarts == 0)
                        {
                            await Task.Delay(5, token);
                        }
                        media.PresentVideoFrame(video);
                        Layout(window);
                    }
                    TestAssert.Equal((byte)0, ReadVideoRed(window, surface), "A PV must begin transparent on its first decoded frame.");
                    clock.Advance(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(10));
                    var midpoint = ReadVideoRed(window, surface);
                    clock.Advance(TimeSpan.FromMilliseconds(120), TimeSpan.FromMilliseconds(10));
                    var settled = ReadVideoRed(window, surface);
                    TestAssert.True(midpoint > 0 && midpoint < settled,
                        $"The {(deferred ? "deferred" : "cached")} PV must paint an intermediate opacity ({midpoint} before {settled}).");

                    owner.IsChangingResponsiveShell = true;
                    window.Content = null;
                    Layout(window);
                    surface.RestoreDrawerVideo(portrait ? null : (true, 1));
                    window.Content = surface;
                    Layout(window);
                    owner.IsChangingResponsiveShell = false;
                    TestAssert.Equal(settled, ReadVideoRed(window, surface), "Rotation must retain the already visible PV without another fade.");
                }
                finally
                {
                    window.Close();
                }
            }
        }

        private static byte ReadVideoRed(Window window, NativeChartSurface surface)
        {
            Layout(window);
            var bounds = BoundsIn(surface, window);
            using var frame = HeadlessFrames.Capture(window);
            return frame.GetPixel((int)((bounds.X + bounds.Width * .5) * window.RenderScaling),
                (int)((bounds.Y + bounds.Height * .35) * window.RenderScaling)).Red;
        }
    }
}
