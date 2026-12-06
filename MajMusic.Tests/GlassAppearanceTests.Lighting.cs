#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MajMusic.Core.Models;
using MajMusic.Core.Playback;
using MajMusic.Presentation.Theme;
using MajMusic.Presentation.ViewModels;
using MajMusic.Presentation.Views;
using SkiaSharp;
using TKCode.Arc.Motion;
using TKCode.Arc.Primitives;

namespace MajMusic.Tests
{
    internal static partial class GlassAppearanceTests
    {
        /// <summary>Checks the painted player tint and the motion of production rims on both responsive shells.</summary>
        public static async Task RunLightingAsync()
        {
            var temp = Directory.CreateTempSubdirectory("MajMusic-lighting-");
            var wave = Path.Combine(temp.FullName, "review.wav");
            var yellow = Path.Combine(temp.FullName, "yellow.png");
            try
            {
                DesktopAudioTests.WriteQuietWave(wave, seconds: 5);
                DrawCover(yellow, new SKColor(255, 210, 87), new SKColor(192, 28, 67));
                var sleeve = Environment.GetEnvironmentVariable("MAJMUSIC_REVIEW_SLEEVES") is { } covers ? Path.Combine(covers, "00.png") : yellow;
                await using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessFullMotionTestApplication));
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(55));
                await session.Dispatch<bool>(async () =>
                {
                    var clock = new ManualFrameClock();
                    using var installed = clock.Install();
                    foreach (var phone in new[] { false, true })
                    {
                        await CheckLightingAsync(new GlassLibrary(wave, sleeve, yellow), phone, clock, timeout.Token);
                    }
                    return true;
                }, timeout.Token);
            }
            finally
            {
                File.Delete(wave);
                File.Delete(yellow);
                temp.Delete();
            }
        }

        private static double Glint(LinearGradientBrush rim) => rim.GradientStops[1].Offset;

        private static bool Near(double a, double b) => Math.Abs(a - b) < .00001;

        /// <summary>Checks the ambient floor, peak contrast and common light axis on the actual shell brushes.</summary>
        private static void CheckSoftRims(MainView main, PlaybackGlass bar)
        {
            var panel = (LinearGradientBrush)bar.BorderBrush!;
            var face = bar.Body!.Color;
            static double Brightness(Color color) => .2126 * color.R + .7152 * color.G + .0722 * color.B;
            foreach (var key in new[] { "MusicRimLeading", "MusicRimTrailing", "MusicRimLowerLeading", "MusicRimLowerTrailing", "MusicOpticalEdgeBrush" })
            {
                TestAssert.True(main.TryFindResource(key, bar.ActualThemeVariant, out var value), $"Missing {key}.");
                var rim = (LinearGradientBrush)value!;
                var start = rim.StartPoint.Point;
                var end = rim.EndPoint.Point;
                TestAssert.True(start.X is >= 0 and <= .12 && start.Y is >= 0 and <= .10 && end.X >= .88 && end.Y >= .90
                    && ((Vector)(start - panel.StartPoint.Point)).Length <= .02 && ((Vector)(end - panel.EndPoint.Point)).Length <= .02,
                    $"{key} must keep its reflection near the common upper-left axis.");
                TestAssert.True(ReferenceEquals(panel.GradientStops, rim.GradientStops) && Glint(rim) is >= .18999 and <= .21001,
                    $"{key} must use the window's shared reflection within its two-percent travel range.");
                var limits = rim.GradientStops.Select(stop => (Brightness(stop.Color) - Brightness(face))
                    * stop.Color.A / 255 * rim.Opacity * (face.R < 128 ? 1 : -1)).ToArray();
                TestAssert.True(limits.Min() >= 8 && limits.Max() - limits.Min() <= 26,
                    $"{key} must retain a visible line on every side with a modest peak in {bar.ActualThemeVariant}.");
            }
        }

        private static async Task CheckLightingAsync(GlassLibrary library, bool phone, ManualFrameClock clock, CancellationToken token)
        {
            var output = Environment.GetEnvironmentVariable("MAJMUSIC_LIGHT_REVIEW");
            var prefix = phone ? "phone" : "desktop";
            var playback = new PlaybackService(new LibraryExperienceTests.ExperienceBackend(), resolveAudioPath: (track, ct) => library.ResolveAudioAsync(track, false, ct));
            await using var model = new MainViewModel(library, playback);
            await model.InitializeAsync().WaitAsync(token);
            model.MaterialPreference = SurfaceStyle.LiquidGlass;
            model.ThemePreference = AppearancePreference.Dark;
            model.ShowLibraryModeCommand.Execute(null);
            await model.HomeUpdate.WaitAsync(token);
            model.SelectedTrack = library.Library[0];
            await model.LoadCoverAsync().WaitAsync(token);
            await model.PlaySelectedAsync().WaitAsync(token);
            TestAssert.True(playback.Snapshot.Track?.Id == library.Library[0].Id, $"The light fixture must have an active song ({playback.Snapshot.Track?.Id}, expected {library.Library[0].Id}, {model.Status}).");
            await playback.PauseAsync(token);
            var main = new MainView { DataContext = model };
            var window = new Window { Content = main, Width = phone ? 390 : 1100, Height = phone ? 844 : 760 };
            try
            {
                window.Show();
                window.SetRenderScaling(phone ? 2 : 1.25);
                var barName = phone ? "MobileMiniPlayer" : "PlaybackBar";
                await UntilAsync(window, () => main.GetVisualDescendants().OfType<PlaybackGlass>().Any(p => p.IsEffectivelyVisible && p.Artwork != null), token);
                var bar = Visible<PlaybackGlass>(main, barName);
                void Advance(int ms)
                {
                    clock.Advance(TimeSpan.FromMilliseconds(ms), TimeSpan.FromMilliseconds(8));
                    Pump(window);
                }
                void Capture(string name)
                {
                    if (output is null)
                    {
                        return;
                    }
                    Directory.CreateDirectory(output);
                    using var frame = Pixels(window);
                    using var crop = new SKBitmap();
                    TestAssert.True(frame.ExtractSubset(crop, PixelBounds(bar, window, frame)), "The rendered transport must be on screen.");
                    SavePng(crop, Path.Combine(output, $"{prefix}-{name}.png"));
                }

                Advance(650);
                var rim = (LinearGradientBrush)bar.BorderBrush!;
                CheckSoftRims(main, bar);
                var axis = (rim.StartPoint, rim.EndPoint);
                var home = Glint(rim);
                var second = new Window { Content = new MainView(), Width = 800, Height = 600 };
                try
                {
                    second.Show();
                    Pump(second);
                    var independent = (LinearGradientBrush)Visible<PlaybackGlass>(second, "PlaybackBar").BorderBrush!;
                    var untouched = Glint(independent);
                    TestAssert.True(!ReferenceEquals(rim, independent), "Two windows must not share a writable light.");
                    model.ShowPlaylistsModeCommand.Execute(null);
                    await model.HomeUpdate.WaitAsync(token);
                    Advance(145);
                    var inFlight = Glint(rim);
                    TestAssert.True(home != inFlight, "Switching library category must shift the highlight on the actual player rim.");
                    main.NavigateToSection(2);
                    TestAssert.Equal(inFlight, Glint(rim), "Rapid retargeting must preserve the last displayed highlight.");
                    Advance(430);
                    TestAssert.True(inFlight != Glint(rim) && untouched == Glint(independent), "Only the active shell may finish the retargeted sweep.");
                }
                finally
                {
                    second.Close();
                }

                main.NavigateToSection(0);
                model.ShowLibraryModeCommand.Execute(null);
                await model.HomeUpdate.WaitAsync(token);
                Advance(650);
                var card = main.GetVisualDescendants().OfType<SongCard>().First(c => c.IsEffectivelyVisible && c.DataContext is SongCardViewModel);
                var libraryLight = Glint(rim);
                MusicContextMenus.OpenTrack(card, model, library.Library[0], null);
                Advance(450);
                var actions = MusicContextMenus.GetOpenMenu(card)!;
                TestAssert.True(ReferenceEquals(rim, actions.BorderBrush) && libraryLight != Glint(rim),
                    "The song action menu must reflect the same light as the shell on desktop and mobile.");
                actions.Close(returnFocus: false);
                Advance(450);
                Advance(420);
                TestAssert.True(Near(libraryLight, Glint(rim)), "Light dismissal must return to the library's direction.");

                main.NavigateToSection(4);
                Advance(600);
                var settings = Glint(rim);
                var pickerName = phone ? "MobileAppearancePicker" : "AppearancePicker";
                await UntilAsync(window, () => main.GetVisualDescendants().OfType<TKCode.Arc.Select>()
                    .Any(control => control.Name == pickerName && control.IsEffectivelyVisible), token);
                var picker = Visible<TKCode.Arc.Select>(main, pickerName);
                picker.IsOpen = true;
                Pump(window);
                var popup = picker.GetVisualDescendants().OfType<ArcPopup>().Single(p => p.IsOpen);
                var panel = (Border)popup.Surface!;
                TestAssert.True(ReferenceEquals(rim, panel.BorderBrush), "A picker surface must render its parent window's moving rim, including in a separate popup root.");
                Capture("menu-00");
                for (var i = 1; i <= 15; i++)
                {
                    Advance(24);
                    CheckSoftRims(main, bar);
                    TestAssert.Equal(axis, (rim.StartPoint, rim.EndPoint), "A menu transition must leave the light axis fixed.");
                    Capture($"menu-{i:D2}");
                }
                var menuGlint = Glint(rim);
                TestAssert.True(settings != menuGlint, "Opening the settings picker must shift the highlight.");
                Advance(500);
                TestAssert.Equal(menuGlint, Glint(rim), "The light must rest while a menu stays open.");
                picker.IsOpen = false;
                for (var i = 1; i <= 30; i++)
                {
                    Advance(24);
                    Capture($"dismiss-{i:D2}");
                }
                TestAssert.True(Near(settings, Glint(rim)), "Closing the menu must restore the current page reflection.");

                main.NavigateToSection(3);
                Advance(90);
                ArcMotion.SetLevel(main, ArcMotionLevel.Reduced);
                Pump(window);
                var reduced = Glint(rim);
                Advance(210);
                TestAssert.Equal(reduced, Glint(rim), "Reducing motion mid-sweep must settle the light immediately.");
                main.NavigateToSection(4);
                Pump(window);
                TestAssert.True(Near(settings, Glint(rim)), "Reduced motion must install the destination without waiting for a frame.");
                var previewVideo = model.ShowPreviewVideo;
                model.ShowPreviewVideo = !previewVideo;
                Pump(window);
                TestAssert.True(!Near(settings, Glint(rim)), "Committing an inline setting must redirect the light without opening a popup.");
                model.ShowPreviewVideo = previewVideo;
                if (phone)
                {
                    main.OpenTrackDetails();
                    Pump(window);
                    TestAssert.True(settings != Glint(rim), "A compact mobile sheet must have its own light before it expands.");
                    Visible<InterruptibleSongSheet>(main, "MobileTrackSheet").IsOpen = false;
                    Pump(window);
                    TestAssert.True(Near(settings, Glint(rim)), "Dismissing the sheet must restore the page light.");
                }

                Capture("glass-Dark");
                model.ThemePreference = AppearancePreference.Light;
                await model.AppearanceSettingsUpdate.WaitAsync(token);
                Pump(window);
                CheckSoftRims(main, bar);
                var lightRim = (LinearGradientBrush)bar.BorderBrush!;
                TestAssert.True(Near(settings, Glint(lightRim)) && axis == (lightRim.StartPoint, lightRim.EndPoint),
                    "The light palette must retain the same highlight position as the dark palette.");
                Capture("glass-Light");
                model.MaterialPreference = SurfaceStyle.GaussianBlur;
                foreach (var appearance in new[] { AppearancePreference.Dark, AppearancePreference.Light })
                {
                    model.ThemePreference = appearance;
                    await model.AppearanceSettingsUpdate.WaitAsync(token);
                    Pump(window);
                    TestAssert.True(bar.BorderBrush is ISolidColorBrush, "Frosted mode must relinquish animated rims.");
                    var source = (Bitmap)((ImageBrush)bar.Background!).Source!;
                    using var encoded = new MemoryStream();
                    source.Save(encoded, PngBitmapEncoderOptions.Default);
                    encoded.Position = 0;
                    using var pixels = SKBitmap.Decode(encoded);
                    var baseline = bar.Body!.Color;
                    var far = pixels.GetPixel(pixels.Width - 1, pixels.Height / 2);
                    TestAssert.True(far.Red == baseline.R && far.Green == baseline.G && far.Blue == baseline.B,
                        "The far end of a bright yellow sleeve must return exactly to the player surface.");
                    var near = pixels.GetPixel(0, pixels.Height / 2);
                    var dr = near.Red - baseline.R;
                    var dg = near.Green - baseline.G;
                    var db = near.Blue - baseline.B;
                    var drift = .2126 * dr + .7152 * dg + .0722 * db;
                    TestAssert.True(Math.Abs(drift) < 19 && dr > db && Math.Max(dr, dg) - db <= 25,
                        $"The yellow sleeve must leave a restrained, visible reflection in {appearance}: {near} over {baseline}.");
                    Capture($"frost-{appearance}");
                }
            }
            finally
            {
                window.Close();
            }
        }
    }
}
