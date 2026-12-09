#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MajMusic.Core.Abstractions;
using MajMusic.Core.Models;
using MajMusic.Core.Playback;
using MajMusic.Presentation.Theme;
using MajMusic.Presentation.ViewModels;
using MajMusic.Presentation.Views;
using SkiaSharp;
using GlidingIndicator = TKCode.Arc.Primitives.GlidingIndicator;
using SegmentedOption = TKCode.Arc.SegmentedOption;
using Button = Avalonia.Controls.Button;

namespace MajMusic.Tests
{
    /// <summary>Captures the glass shell and measures the painted transport caption in real interaction states.</summary>
    internal static partial class GlassAppearanceTests
    {
        private const string FixtureComment = "很喜欢这一段的切分节奏。";

        /// <summary>Runs glass-appearance in an isolated Skia session and writes full frames and native-pixel crops.</summary>
        public static async Task RunAsync()
        {
            var output = ReviewDirectory();
            var temp = Directory.CreateTempSubdirectory("MajMusic-glass-");
            var night = Path.Combine(temp.FullName, "night.png");
            var tide = Path.Combine(temp.FullName, "tide.png");
            var audio = Path.Combine(temp.FullName, "review.wav");
            try
            {
                DesktopAudioTests.WriteQuietWave(audio, seconds: 120);
                DrawCover(night, new SKColor(39, 48, 101), new SKColor(245, 158, 122));
                DrawCover(tide, new SKColor(13, 80, 94), new SKColor(232, 198, 112));
                await using var session = HeadlessUnitTestSession.StartNew(typeof(AppearanceTestApplication));
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(75));
                await session.Dispatch<bool>(async () =>
                {
                    var findings = new List<string>();
                    foreach (var phone in new[] { false, true })
                    {
                        foreach (var style in new[] { SurfaceStyle.LiquidGlass, SurfaceStyle.GaussianBlur, SurfaceStyle.Maji })
                        {
                            await ReviewLayoutAsync(phone, style, new GlassLibrary(audio, night, tide), output, findings, timeout.Token);
                        }
                    }
                    await ReviewRecommendationShelfAsync(new GlassLibrary(audio, night, tide), output, timeout.Token);
                    // Preserve the whole contact set for review even if one caption or material fails.
                    TestAssert.True(findings.Count == 0, string.Join(Environment.NewLine, findings));
                    return true;
                }, timeout.Token);
            }
            finally
            {
                File.Delete(night);
                File.Delete(tide);
                File.Delete(audio);
                temp.Delete();
            }
        }

        /// <summary>Drives one responsive shell through empty, playing, paused, detail and navigation states.</summary>
        private static async Task ReviewLayoutAsync(bool phone, SurfaceStyle style, GlassLibrary library, string output, List<string> findings, CancellationToken token)
        {
            var backend = new LibraryExperienceTests.ExperienceBackend();
            var playback = new PlaybackService(backend, resolveAudioPath: (track, ct) => library.ResolveAudioAsync(track, false, ct));
            await using var owner = new MainViewModel(library, playback);
            await owner.InitializeAsync().WaitAsync(token);
            owner.MaterialPreference = style;
            await owner.AppearanceSettingsUpdate.WaitAsync(token);
            owner.ShowLibraryModeCommand.Execute(null);
            await owner.HomeUpdate.WaitAsync(token);
            var song = library.Library[0];
            owner.SelectedTrack = song;
            await owner.LoadCoverAsync().WaitAsync(token);
            var main = new MainView { DataContext = owner };
            var window = new Window { Content = main, Width = phone ? 390 : 1100, Height = phone ? 844 : 760, Title = "MajMusic" };
            var layoutName = (phone ? "phone" : "desktop") + (style switch
            {
                SurfaceStyle.Maji => "-maji",
                SurfaceStyle.GaussianBlur => "-gaussian",
                _ => "-glass"
            });
            try
            {
                window.Show();
                window.SetRenderScaling(phone ? 2 : 1.25);
                Pump(window);
                TestAssert.Equal(phone, main.IsMobileLayout, "The rendering fixture must mount the requested production shell.");
                var bar = Visible<Border>(main, phone ? "MobileMiniPlayer" : "PlaybackBar");
                var review = new Review(window, bar, style, output, findings);
                TestAssert.True(playback.Snapshot.Track is null && owner.Cover is not null,
                    "Browsing a song with decoded cover art must start with an empty transport.");
                review.Capture(layoutName + "-empty", null, full: false);
                await owner.PlaySelectedAsync().WaitAsync(token);
                TestAssert.True(backend.OpenCount == 1 && playback.Snapshot is { State: PlaybackState.Playing, Track: { } loaded } && loaded.Id == song.Id,
                    "The production playback service must open the fixture track and publish a playing snapshot.");
                review.Capture(layoutName + "-playing", song, full: false);
                await playback.SeekAsync(TimeSpan.FromSeconds(37), song.Id, token);
                await playback.PauseAsync(token);
                Pump(window);

                var darkLuminance = 0d;
                foreach (var appearance in new[] { AppearancePreference.Dark, AppearancePreference.Light })
                {
                    owner.ThemePreference = appearance;
                    await owner.AppearanceSettingsUpdate.WaitAsync(token);
                    main.NavigateToSection(0);
                    Pump(window);
                    var isMaji = style == SurfaceStyle.Maji;
                    var useDark = !isMaji && appearance == AppearancePreference.Dark;
                    TestAssert.Equal(useDark ? ThemeVariant.Dark : ThemeVariant.Light, bar.ActualThemeVariant,
                        "The transport must follow adaptive appearances and keep the fixed MAJI palette.");
                    TestAssert.Equal(PlaybackState.Paused, playback.Snapshot.State, "The primary comparison frames use the same parked audio.");
                    await playback.SeekAsync(TimeSpan.FromSeconds(37), song.Id, token);
                    var scene = layoutName + (useDark ? "-dark" : appearance == AppearancePreference.Dark ? "-fixed" : "-light");
                    var luminance = phone
                        ? await CapturePhoneHomeAsync(window, main, owner, playback, review, scene, song, token)
                        : await CaptureDesktopDetailsAsync(window, main, owner, playback, review, scene, song, token);
                    if (appearance == AppearancePreference.Dark)
                    {
                        darkLuminance = luminance;
                    }
                    else if (isMaji ? Math.Abs(luminance - darkLuminance) > .01 : luminance - darkLuminance < .20)
                    {
                        findings.Add($"{scene}: unexpected player surface luminance after changing the appearance ({darkLuminance:F3} → {luminance:F3}).");
                    }
                    await CheckNavigationMaterialsAsync(scene);
                    main.NavigateToSection(4);
                    var pickerName = phone ? "MobileAppearancePicker" : "AppearancePicker";
                    await UntilAsync(window, () => main.GetVisualDescendants().OfType<Control>().Any(node => node.Name == pickerName && node.IsEffectivelyVisible), token);
                    review.Capture(scene + "-settings", song);
                    await CheckNavigationMaterialsAsync(scene + "-settings");
                    var chooser = Visible<MaterialPicker>(main, phone ? "MobileMaterialPicker" : "DesktopMaterialPicker");
                    review.CapturePicker(scene, chooser);
                    var appearancePicker = Visible<TKCode.Arc.Select>(main, pickerName);
                    TestAssert.Equal(!isMaji, appearancePicker.IsEffectivelyEnabled, "The appearance picker must be disabled only while MAJI is active.");
                    var select = isMaji
                        ? main.GetVisualDescendants().OfType<TKCode.Arc.Select>().Single(item => item.IsEffectivelyVisible
                            && ReferenceEquals(item.ItemsSource, owner.SearchSourcePriorityChoices))
                        : appearancePicker;
                    select.IsOpen = true;
                    try
                    {
                        await UntilAsync(window, () => select.GetVisualDescendants().OfType<TKCode.Arc.Primitives.ArcPopup>().Any(p => p.Surface is Border b && b.IsAttachedToVisualTree()), token);
                        var surface = (Border)select.GetVisualDescendants().OfType<TKCode.Arc.Primitives.ArcPopup>().Single(p => p.Surface is Border).Surface!;
                        review.CheckPopup(scene, surface);
                    }
                    finally
                    {
                        select.IsOpen = false;
                        Pump(window);
                    }
                }

                await CheckChartOwnerAsync(window, main, owner, playback, review, layoutName, song, library.Library[1], token);

                async Task CheckNavigationMaterialsAsync(string scene)
                {
                    var revealName = phone ? "MobileFooterReveal" : "DesktopNavigationReveal";
                    var reveal = main.GetVisualDescendants().OfType<NavigationReveal>().Single(node => node.Name == revealName);
                    main.IsNavigationExpanded = true;
                    try
                    {
                        await UntilAsync(window, () => reveal.RevealProgress == 1 && reveal.Bounds.Height > 0, token);
                        review.CheckMaterials(scene, Visible<Control>(main, phone ? "MobileNavigationBar" : "DesktopTopNavigation"));
                    }
                    finally
                    {
                        main.IsNavigationExpanded = false;
                    }
                    await UntilAsync(window, () => reveal.RevealProgress == 0, token);
                }
            }
            finally
            {
                window.Close();
            }
        }

        /// <summary>Captures the phone library and exercises the mini-player through a complete play/pause cycle.</summary>
        private static async Task<double> CapturePhoneHomeAsync(Window window, MainView main, MainViewModel owner, PlaybackService playback,
            Review review, string scene, MusicTrack song, CancellationToken token)
        {
            await UntilAsync(window, () => main.GetVisualDescendants().OfType<SongCard>().Any(card => card.IsEffectivelyVisible
                && card.DataContext is SongCardViewModel { Cover: not null }), token);
            var loadedCard = main.GetVisualDescendants().OfType<SongCard>().First(card => card.IsEffectivelyVisible
                && card.DataContext is SongCardViewModel { Cover: not null });
            review.CheckCoverLens(scene, loadedCard);
            var luminance = review.Capture(scene, song);
            var play = Visible<Button>(main, "MobilePlayPauseButton");
            PressForCapture(window, play, () => review.Capture(scene + "-pressed", song, full: false), activate: true);
            await owner.TransportUpdate.WaitAsync(token);
            TestAssert.Equal(PlaybackState.Playing, playback.Snapshot.State, "Releasing the pressed mini-player button must resume this song.");
            Click(window, play);
            await owner.TransportUpdate.WaitAsync(token);
            TestAssert.Equal(PlaybackState.Paused, playback.Snapshot.State, "The same mini-player button must pause the loaded song again.");
            return luminance;
        }

        /// <summary>Exercises the desktop hit target, then checks its inactive rendering against the original reported scene.</summary>
        private static async Task<double> CaptureDesktopDetailsAsync(Window window, MainView main, MainViewModel owner, PlaybackService playback,
            Review review, string scene, MusicTrack song, CancellationToken token)
        {
            var locate = Visible<Button>(main, "LocatePlaybackButton");
            window.MouseMove(Center(window, locate));
            Pump(window);
            TestAssert.True(locate.IsEffectivelyEnabled && locate.IsPointerOver, "The loaded desktop entry must receive pointer input in the library.");
            review.Capture(scene + "-hover", song, full: false);
            window.MouseMove(new Point(1, 1));
            TestAssert.True(locate.Focus(NavigationMethod.Tab), "The loaded desktop entry must accept keyboard focus.");
            review.Capture(scene + "-focus", song, full: false);
            PressForCapture(window, locate, () => review.Capture(scene + "-pressed", song, full: false), activate: false);

            Click(window, Visible<Control>(main, "DesktopExpandDetailsButton"));
            await Visible<SharedSongCardFlight>(main, "DesktopSongCardFlight").MoveUpdate.WaitAsync(token);
            owner.ShowSongCommentsCommand.Execute(null);
            await owner.SongSocialUpdate.WaitAsync(token);
            Pump(window);
            TestAssert.True(owner.IsSongDetailsExpanded && !owner.IsSongChartPreviewSelected && !locate.IsEffectivelyEnabled
                && Visible<ListBox>(main, "SongCommentsList").GetVisualDescendants().OfType<TextBlock>()
                    .Any(text => text.IsEffectivelyVisible && text.Text == FixtureComment),
                "The details capture requires the active comment tab, a source-confirmed row and a disabled locate action.");
            var locateRequest = main.LocatePlaybackUpdate;
            Click(window, locate);
            TestAssert.True(ReferenceEquals(locateRequest, main.LocatePlaybackUpdate) && owner.IsSongDetailsExpanded && playback.Snapshot.Track?.Id == song.Id,
                "A click on inactive metadata must leave the comment page and the parked song in place.");
            var luminance = review.Capture(scene, song);
            review.CheckInactiveFill(scene, locate);
            review.CheckArtwork(scene, Visible<Control>(main, "DesktopDetailsCover"), new SKColor(245, 158, 122));
            return luminance;
        }

        /// <summary>Switches actual difficulty and comment tabs while keeping a different song in the audio backend.</summary>
        private static async Task CheckChartOwnerAsync(Window window, MainView main, MainViewModel owner, PlaybackService playback, Review review,
            string layoutName, MusicTrack song, MusicTrack chart, CancellationToken token)
        {
            main.NavigateToSection(0);
            Pump(window);
            owner.SelectedTrack = chart;
            main.OpenTrackDetails();
            owner.OpenExpandedSongDetailsCommand.Execute(null);
            await owner.EnsureMajViewDifficultiesAsync().WaitAsync(token);
            owner.ShowSongCommentsCommand.Execute(null);
            Pump(window);
            if (main.IsMobileLayout)
            {
                await Visible<InterruptibleSongSheet>(main, "MobileTrackSheet").SheetUpdate.WaitAsync(token);
            }
            var glass = Visible<PlaybackGlass>(main, main.IsMobileLayout ? "MobileMiniPlayer" : "PlaybackBar");
            var musicCover = glass.Artwork;
            TestAssert.True(musicCover is not null && glass.Track?.Id == song.Id,
                "Inspecting a different song's comments must not retint the player with that song's cover.");
            var tabs = Visible<SongPreviewTabs>(main, main.IsMobileLayout ? "SongPreviewSegments" : "DesktopSongPreviewTabs");
            var slot = tabs.Items.OfType<SegmentedOption>().Single(item => Equals(item.Value, 5));
            Click(window, tabs.ContainerFromIndex(tabs.Items.IndexOf(slot))!);
            TestAssert.True(owner.IsSongChartPreviewSelected && owner.SelectedMajViewDifficulty == 5 && playback.Snapshot.Track?.Id == song.Id,
                "A real difficulty tab must hand the caption to the inspected chart while the other song stays loaded.");
            await UntilAsync(window, () => glass.Track?.Id == chart.Id && glass.Artwork is not null && !ReferenceEquals(glass.Artwork, musicCover), token);
            review.CheckArtwork(layoutName + "-chart", Visible<Control>(glass, "TransportCover"), new SKColor(232, 198, 112));
            review.Capture(layoutName + "-chart", chart, full: false);
            var comments = tabs.Items.OfType<SegmentedOption>().Single(item => Equals(item.Value, 0));
            Click(window, tabs.ContainerFromIndex(tabs.Items.IndexOf(comments))!);
            await UntilAsync(window, () => glass.Track?.Id == song.Id && ReferenceEquals(glass.Artwork, musicCover), token);
            review.CheckArtwork(layoutName + "-return", Visible<Control>(glass, "TransportCover"), new SKColor(245, 158, 122));
            review.Capture(layoutName + "-return", song, full: false);
        }

        /// <summary>Samples the actual down state before either activating or cancelling the release.</summary>
        private static void PressForCapture(Window window, Button button, Action capture, bool activate)
        {
            var center = Center(window, button);
            window.MouseMove(center);
            window.MouseDown(center, MouseButton.Left);
            try
            {
                Pump(window);
                TestAssert.True(button.IsPressed, button.Name + " must receive a real pointer press before its caption is measured.");
                capture();
            }
            finally
            {
                var release = activate ? center : new Point(1, 1);
                window.MouseMove(release, RawInputModifiers.LeftMouseButton);
                window.MouseUp(release, MouseButton.Left);
                Pump(window);
            }
        }

        private static void Click(Window window, Control target)
        {
            var point = Center(window, target);
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Pump(window);
        }

        private static Point Center(Window window, Control target) => target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window)
            ?? throw new InvalidOperationException(target.Name + " has no window coordinates.");

        private static T Visible<T>(Visual root, string name) where T : Control => root.GetVisualDescendants().OfType<T>()
            .Single(control => control.Name == name && control.IsEffectivelyVisible);

        private static async Task UntilAsync(Window window, Func<bool> ready, CancellationToken token)
        {
            Pump(window);
            while (!ready())
            {
                await Task.Delay(8, token);
                Pump(window);
            }
        }

        private static void Pump(Window window)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
        /// <summary>Owns the screenshot coordinates and collects visual failures across both palettes.</summary>
        private sealed class Review(Window window, Border bar, SurfaceStyle style, string output, List<string> findings)
        {
            /// <summary>Saves one untouched compositor frame and measures each label against its own background.</summary>
            public double Capture(string scene, MusicTrack? track, bool full = true)
            {
                using var frame = Pixels(window);
                var bounds = PixelBounds(bar, window, frame);
                using var crop = new SKBitmap();
                TestAssert.True(frame.ExtractSubset(crop, bounds), scene + " has no visible player bounds.");
                SavePng(crop, Path.Combine(output, scene + "-player.png"));
                if (full)
                {
                    SavePng(frame, Path.Combine(output, scene + ".png"));
                }
                if (style == SurfaceStyle.Maji)
                {
                    var slate = ((ISolidColorBrush)bar.Background!).Color;
                    var body = new SKColor(slate.R, slate.G, slate.B);
                    var sample = Enumerable.Range(crop.Width / 4, crop.Width / 2);
                    var scale = window.RenderScaling;
                    var solidRow = crop.Height - (int)Math.Ceiling(2 * scale);
                    var firstDashRow = crop.Height - (int)Math.Ceiling(5 * scale);
                    var dashRows = Enumerable.Range(firstDashRow, (int)Math.Ceiling(3 * scale));
                    if (sample.Count(x => crop.GetPixel(x, solidRow) == body) < crop.Width * .425
                        || !dashRows.Any(y => sample.Count(x => crop.GetPixel(x, y).Red > slate.R + 30) > crop.Width * .1
                            && sample.Count(x => crop.GetPixel(x, y) == body) > crop.Width * .1))
                    {
                        findings.Add($"{scene}: MAJI should paint the slate face and its dashed outline down to the bottom edge.");
                    }
                    var action = bar.GetVisualDescendants().OfType<Button>()
                        .Single(button => button.Name is "TransportButton" or "MobilePlayPauseButton");
                    if (!action.IsEffectivelyEnabled)
                    {
                        var glyph = action.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>()
                            .First(path => path.Classes.Contains("transportActionGlyph") && path.IsEffectivelyVisible);
                        if (!bar.TryFindResource("MusicPlayerSecondaryBrush", bar.ActualThemeVariant, out var ink)
                            || ink is not ISolidColorBrush || !Equals(glyph.Fill, ink))
                        {
                            findings.Add($"{scene}: the disabled MAJI play glyph needs light ink against the graphite face.");
                        }
                    }
                }
                var caption = bar.GetVisualDescendants().OfType<TransportCaption>().Single(control => control.IsEffectivelyVisible);
                var textRows = caption.GetVisualDescendants().OfType<TextBlock>().Where(line => line.IsEffectivelyVisible);
                if (textRows.Any(line => line.Name is not ("TransportCaptionTitle" or "TransportCaptionArtist")))
                {
                    findings.Add($"{scene}: the player caption should only show the song title and credit.");
                }
                CheckText(scene, caption, "TransportCaptionTitle", track?.Title ?? "尚未播放", frame);
                if (track is not null)
                {
                    var credit = string.IsNullOrWhiteSpace(track.Designer) ? track.Artist : track.Designer;
                    CheckText(scene, caption, "TransportCaptionArtist", credit, frame);
                    if (bar.Name == "MobileMiniPlayer" && caption.FindControl<Border>("TransportCover") is { IsEffectivelyVisible: true } cover)
                    {
                        var title = caption.FindControl<TextBlock>("TransportCaptionTitle")!;
                        var top = title.TranslatePoint(default, cover)!.Value.Y;
                        if (Math.Abs(top) > 1)
                        {
                            findings.Add($"{scene}: the title starts {top:F1} DIP from the top of the artwork.");
                        }
                        var grip = window.GetVisualDescendants().OfType<Border>().Single(item => item.Name == "MobilePlayerGrabber");
                        if (grip.IsEffectivelyVisible && title.TranslatePoint(default, grip)!.Value.Y < grip.Bounds.Height)
                        {
                            findings.Add($"{scene}: the grabber overlaps the title row for long song names.");
                        }
                    }
                }
                var samples = new List<double>();
                for (var y = 4; y < crop.Height; y += 9)
                {
                    for (var x = 4; x < crop.Width; x += 13)
                    {
                        samples.Add(Luminance(crop.GetPixel(x, y)));
                    }
                }
                TestAssert.True(samples.Count > 0, scene + " did not paint a measurable player surface.");
                samples.Sort();
                return samples[samples.Count / 2];
            }

            public void CapturePicker(string scene, MaterialPicker chooser)
            {
                using var painted = Pixels(window);
                using var crop = new SKBitmap();
                TestAssert.True(painted.ExtractSubset(crop, PixelBounds(chooser, window, painted)), "The style choices must be visible at normal settings entry.");
                SavePng(crop, Path.Combine(output, scene + "-picker.png"));
                var selected = chooser.FindControl<RadioButton>(style switch
                {
                    SurfaceStyle.Maji => "MajiOption",
                    SurfaceStyle.GaussianBlur => "GaussianOption",
                    _ => "GlassOption"
                });
                TestAssert.True(selected?.IsChecked == true, "The setting must mark the active material.");
            }

            public void CheckPopup(string scene, Border surface)
            {
                TestAssert.True(surface.TryFindResource("MusicPopupBrush", surface.ActualThemeVariant, out var face)
                    && Equals(face, surface.Background) && (style == SurfaceStyle.LiquidGlass) == (surface.BorderBrush is IGradientBrush)
                    && (style != SurfaceStyle.Maji || surface.Background is ISolidColorBrush { Color.A: 255, Opacity: 1 }),
                    $"{scene}: a detached picker must paint the selected material, got {surface.Background} / {surface.BorderBrush}.");
                using var screenshot = TopLevel.GetTopLevel(surface)!.CaptureRenderedFrame()!;
                screenshot.Save(Path.Combine(output, scene + "-menu.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }

            private void CheckText(string scene, TransportCaption caption, string name, string expected, SKBitmap painted)
            {
                var text = caption.FindControl<TextBlock>(name) ?? throw new InvalidOperationException("Missing caption element " + name);
                if (!text.IsEffectivelyVisible || text.Text != expected || text.Bounds.Width <= 0 || text.Bounds.Height <= 0)
                {
                    findings.Add($"{scene}/{name}: expected visible '{expected}', got '{text.Text}' in {text.Bounds}.");
                    return;
                }

                // Remove only this glyph run without changing its measurement, focus, pointer state or parent opacity.
                // Sampling the same physical pixels accounts for gradient fills, overlays and inherited disabled styles.
                using var transparent = text.SetValue(Visual.OpacityProperty, 0d, BindingPriority.Animation);
                using var background = Pixels(window);
                var rect = PixelBounds(text, window, painted);
                var player = PixelBounds(bar, window, painted);
                if (rect.Width <= 0 || rect.Height <= 0 || !player.Contains(rect))
                {
                    findings.Add($"{scene}/{name} lies outside the visible player ({rect} inside {player}).");
                    return;
                }
                var strongPixels = 0;
                var strongest = 1d;
                for (var y = rect.Top; y < rect.Bottom; y++)
                {
                    for (var x = rect.Left; x < rect.Right; x++)
                    {
                        var actual = Luminance(painted.GetPixel(x, y));
                        var bare = Luminance(background.GetPixel(x, y));
                        var ratio = (Math.Max(actual, bare) + 0.05) / (Math.Min(actual, bare) + 0.05);
                        strongest = Math.Max(strongest, ratio);
                        if (ratio >= 4.5)
                        {
                            strongPixels++;
                        }
                    }
                }
                // Antialiased edges blend with glass. Require multiple legible ink pixels, not a lucky outlier.
                if (strongPixels < Math.Max(6, expected.Length))
                {
                    findings.Add($"{scene}/{name} '{expected}': only {strongPixels} ink pixels reached 4.5:1, peak {strongest:F2}:1. See {scene}-player.png.");
                }
            }

            /// <summary>Checks that magnification reuses the current cover and changes just the small lens area.</summary>
            public void CheckCoverLens(string scene, SongCard card)
            {
                var lens = card.FindControl<CoverPlayGesture>("CardQuickPlay")!;
                if (card.DataContext is not SongCardViewModel { Cover: { } cover } || !ReferenceEquals(cover, lens.Artwork))
                {
                    findings.Add(scene + ": the lens must borrow the card's already decoded cover.");
                    return;
                }
                TestAssert.Equal(style, lens.ArtworkMaterial, "The real cover shortcut must receive the selected material.");
                using var painted = Pixels(window);
                using var noMagnification = lens.SetValue(CoverPlayGesture.ArtworkProperty, null, BindingPriority.Animation);
                using var flat = Pixels(window);
                var region = PixelBounds(card, window, painted);
                using var crop = new SKBitmap();
                TestAssert.True(painted.ExtractSubset(crop, region), "The card comparison needs visible artwork.");
                SavePng(crop, Path.Combine(output, scene + "-card.png"));
                var changed = 0;
                for (var y = region.Top; y < region.Bottom; y++)
                {
                    for (var x = region.Left; x < region.Right; x++)
                    {
                        var a = painted.GetPixel(x, y);
                        var b = flat.GetPixel(x, y);
                        if (Math.Abs(a.Red - b.Red) + Math.Abs(a.Green - b.Green) + Math.Abs(a.Blue - b.Blue) >= 9)
                        {
                            changed++;
                        }
                    }
                }
                if (style == SurfaceStyle.Maji)
                {
                    TestAssert.True(changed == 0 && lens.SurfaceBrush is ISolidColorBrush { Color.A: 255, Opacity: 1 }
                        && lens.GlyphBrush is ISolidColorBrush, $"{scene}: the MAJI shortcut must remain a flat, opaque button without sampling the cover.");
                }
                else if (changed < 12 || changed > region.Width * region.Height / 8)
                {
                    findings.Add($"{scene}: expected refraction confined to the cover shortcut, found {changed} altered card pixels.");
                }
            }

            /// <summary>Checks the actual filled border, selected navigation lens and active blur effects.</summary>
            public void CheckMaterials(string scene, Control navigation)
            {
                bool Uses(IBrush? brush, string key) => bar.TryFindResource(key, bar.ActualThemeVariant, out var token)
                    && token is IBrush && brush is not null && Equals(brush, token);
                var graphite = style == SurfaceStyle.Maji;
                if (bar is not PlaybackGlass glass
                    || !Uses(glass.Body, graphite ? "MusicTransportBodyBrush" : "MusicFloatingBrush")
                    || !Uses(bar.BorderBrush, graphite ? "MusicMajiGraphiteEdgeBrush" : "MusicOpticalEdgeBrush")
                    || glass.Material != style || glass.Artwork is null || !MatchesPlayerMaterial(glass))
                {
                    findings.Add($"{scene}: the transport must use the active {style} surface while retaining the cover thumbnail.");
                }
                var transport = bar.GetVisualDescendants().OfType<Button>().First(b => b.Name is "TransportButton" or "MobilePlayPauseButton");
                var playFace = style == SurfaceStyle.Maji ? "MusicTransportPlayFace" : "MusicPrimaryFace";
                if (!Uses(transport.Background, playFace) || transport.BorderThickness.Left < 1)
                {
                    findings.Add($"{scene}: actual play button lost its material face; classes {string.Join(' ', transport.Classes)}, background {transport.Background}, border {transport.BorderBrush}.");
                }
                if (graphite && bar is PlaybackGlass stitched
                    && (!Uses(stitched.InsetOutlineBrush, "MusicMajiGraphiteStitchBrush")
                        || !Uses(Visible<TextBlock>(bar, "TransportCaptionTitle").Foreground, "MusicTransportInkBrush")
                        || bar.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Classes.Contains("transportReadout")
                            && label.IsEffectivelyVisible && !Uses(label.Foreground, "MusicPlayerSecondaryBrush"))))
                {
                    findings.Add($"{scene}: the graphite transport needs an inset stitch and light text throughout.");
                }
                var panels = window.GetVisualDescendants().OfType<Border>().Where(panel => panel.IsEffectivelyVisible
                    && (panel.Classes.Contains("card") || panel.Classes.Contains("mobilePanel")));
                if (panels.Any(panel => panel.Background is IGradientBrush || panel.BorderBrush is IGradientBrush))
                {
                    findings.Add(scene + ": reading and settings panels must keep their matte faces and edges.");
                }
                var lenses = navigation.GetVisualDescendants().OfType<GlidingIndicator>().Where(lens => lens.IsEffectivelyVisible);
                if (!lenses.Any(lens => Uses(lens.Fill, "MusicSelectionFace") && lens.StrokeThickness == 1 && (style == SurfaceStyle.LiquidGlass) == (lens.Stroke is IGradientBrush)))
                {
                    findings.Add(scene + ": the selected navigation item must use the current optical face and rim.");
                }
                var blur = window.GetVisualDescendants().Where(visual => visual.IsEffectivelyVisible)
                    .FirstOrDefault(visual => visual is ExperimentalAcrylicBorder || visual.Effect is IBlurEffect { Radius: > 0 });
                if (blur is not null || window.TransparencyLevelHint.Any(level => level == WindowTransparencyLevel.Blur
                    || level == WindowTransparencyLevel.AcrylicBlur || level == WindowTransparencyLevel.Mica))
                {
                    findings.Add($"{scene}: an active backdrop or blur pass was requested at {blur?.GetType().Name ?? "the window"}.");
                }

                bool MatchesPlayerMaterial(PlaybackGlass glass) => style switch
                {
                    SurfaceStyle.Maji => ReferenceEquals(glass.Background, glass.Body)
                         && glass.Body is { Color.A: 255, Opacity: 1 } && bar.BorderBrush is ISolidColorBrush,
                    SurfaceStyle.GaussianBlur => glass.Background is ImageBrush { Source: not null } && bar.BorderBrush is ISolidColorBrush,
                    _ => glass.Background is ILinearGradientBrush && bar.BorderBrush is IGradientBrush
                };
            }

            /// <summary>Detects the solid disabled button rectangle even if its text colours still pass contrast.</summary>
            public void CheckInactiveFill(string scene, Button locate)
            {
                using var painted = Pixels(window);
                var region = PixelBounds(locate, window, painted);
                using var hidden = locate.SetValue(Visual.OpacityProperty, 0d, BindingPriority.Animation);
                using var bare = Pixels(window);
                var filled = 0;
                var samples = 0;
                for (var y = region.Top; y < region.Bottom; y += 2)
                {
                    for (var x = region.Left; x < region.Right; x += 2)
                    {
                        var a = painted.GetPixel(x, y);
                        var b = bare.GetPixel(x, y);
                        if (Math.Max(Math.Abs(a.Red - b.Red), Math.Max(Math.Abs(a.Green - b.Green), Math.Abs(a.Blue - b.Blue))) >= 16)
                        {
                            filled++;
                        }
                        samples++;
                    }
                }
                // Glyphs, a thin rim and subtle tint fit comfortably below half of the hit area.
                if (samples == 0 || filled > samples / 2)
                {
                    findings.Add($"{scene}: the disabled locate action paints a conspicuous block behind the song ({filled}/{samples} samples).");
                }
            }

            /// <summary>Checks a known patch in the artwork inside the actual expanded summary card.</summary>
            public void CheckArtwork(string scene, Control control, SKColor sun)
            {
                using var frame = Pixels(window);
                var area = PixelBounds(control, window, frame);
                var sample = frame.GetPixel(area.Left + area.Width * 2 / 3, area.Top + area.Height / 3);
                if (Math.Abs(sample.Red - sun.Red) > 8 || Math.Abs(sample.Green - sun.Green) > 8 || Math.Abs(sample.Blue - sun.Blue) > 8)
                {
                    findings.Add($"{scene}: the expected cover is missing from the displayed artwork ({sample}, expected {sun}).");
                }
            }
        }

        /// <summary>Returns a physical-pixel copy of the current headless display independent of its surface lifetime.</summary>
        private static SKBitmap Pixels(Window window)
        {
            Pump(window);
            return HeadlessFrames.Capture(window);
        }

        /// <summary>Converts the transformed layout rectangle to clipped physical display pixels.</summary>
        private static SKRectI PixelBounds(Control control, Window window, SKBitmap frame)
        {
            var top = control.TranslatePoint(default, window) ?? throw new InvalidOperationException("Detached " + control.Name);
            var end = control.TranslatePoint(new Point(control.Bounds.Width, control.Bounds.Height), window)!.Value;
            var scale = window.RenderScaling;
            return new SKRectI(Math.Clamp((int)Math.Floor(top.X * scale), 0, frame.Width), Math.Clamp((int)Math.Floor(top.Y * scale), 0, frame.Height),
                Math.Clamp((int)Math.Ceiling(end.X * scale), 0, frame.Width), Math.Clamp((int)Math.Ceiling(end.Y * scale), 0, frame.Height));
        }

        /// <summary>Uses linearized sRGB channels for the relative-luminance contrast calculation.</summary>
        private static readonly double[] Linear = Enumerable.Range(0, 256).Select(value => value / 255d)
            .Select(value => value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4)).ToArray();

        private static double Luminance(SKColor pixel) => 0.2126 * Linear[pixel.Red] + 0.7152 * Linear[pixel.Green] + 0.0722 * Linear[pixel.Blue];

        private static void SavePng(SKBitmap image, string path)
        {
            using var stream = File.Create(path);
            TestAssert.True(image.Encode(stream, SKEncodedImageFormat.Png, 100), "Failed to encode " + path);
        }

        /// <summary>Uses an explicit capture directory or finds the checkout from the test executable.</summary>
        private static string ReviewDirectory()
        {
            if (Environment.GetEnvironmentVariable("MAJMUSIC_REVIEW_OUTPUT") is { Length: > 0 } output)
            {
                return Directory.CreateDirectory(output).FullName;
            }
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "MajMusic.Tests", "MajMusic.Tests.csproj")))
                {
                    return Directory.CreateDirectory(Path.Combine(dir.FullName, ".work", "material-styles")).FullName;
                }
            }
            throw new DirectoryNotFoundException("Cannot locate the MajMusic checkout for glass-review frames.");
        }

        /// <summary>Draws original two-tone record artwork with a recognizable, sampleable sun.</summary>
        private static void DrawCover(string path, SKColor sky, SKColor sun)
        {
            using var bitmap = new SKBitmap(300, 300);
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(sky);
            using var paint = new SKPaint { Color = sun, IsAntialias = true };
            canvas.DrawCircle(200, 100, 59, paint);
            paint.Style = SKPaintStyle.Stroke;
            paint.StrokeWidth = 2;
            paint.Color = sun.WithAlpha(132);
            canvas.DrawCircle(200, 100, 70, paint);
            for (var i = 0; i < 13; i++)
            {
                using var wave = new SKPath();
                var y = 169 + i * 8;
                wave.MoveTo(-5, y + 25);
                wave.CubicTo(73, y - 47, 121, y + 54, 192, y + 3);
                wave.QuadTo(255, y - 26, 305, y - 6);
                canvas.DrawPath(wave, paint);
            }
            SavePng(bitmap, path);
        }

        /// <summary>Supplies in-memory comments and one real selectable difficulty without a network or audio device.</summary>
        private sealed class GlassLibrary : SocialPresentationTests.SocialWorkspace, IChartPreviewWorkspace
        {
            private static readonly ChartPreviewDifficulty[] Difficulties = [new(5, "13+")];

            public GlassLibrary(string audio, string night, string tide)
            {
                var wave = new MediaResource { LocalPath = audio };
                var pcm = new AudioStreamInfo { SampleRateHz = 44100, BitrateBitsPerSecond = 1411200 };
                Library[0] = Library[0] with { Title = "夜航信号", Artist = "Mira & Rei", Designer = " ", Audio = wave, AudioInfo = pcm, Cover = new MediaResource { LocalPath = night } };
                Library[1] = Library[1] with { Title = "潮汐电台", Artist = "sora", Designer = "Nagi", Audio = wave, AudioInfo = pcm, Cover = new MediaResource { LocalPath = tide } };
                ResolveCoverOverride = (track, _) => Task.FromResult(track.Cover?.LocalPath);
                CommentsOverride = (track, account, page, _) => Task.FromResult(Page(track, account, page) with
                {
                    Items = [Comment(track, account) with { Body = FixtureComment }]
                });
            }

            public Task<IReadOnlyList<ChartPreviewDifficulty>> GetChartPreviewDifficultiesAsync(MusicTrack track, CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult<IReadOnlyList<ChartPreviewDifficulty>>(Difficulties);
            }

            public Task<ChartPreviewAssets> ResolveChartPreviewAsync(MusicTrack track, bool includeVideo, CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult(new ChartPreviewAssets("&lv_5=13+\n&inote_5=(120){4}1,2,3,4,E", track.Audio.LocalPath!, track.Cover?.LocalPath, null, Difficulties));
            }
        }
    }
}
