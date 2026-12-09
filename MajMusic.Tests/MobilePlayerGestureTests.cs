#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MajMusic.Core.Models;
using MajMusic.Core.Playback;
using MajMusic.Presentation.ViewModels;
using MajMusic.Presentation.Views;
using MajMusic.Presentation.Theme;
using SkiaSharp;
using TKCode.Arc.Motion;
using ArcSheet = TKCode.Arc.Mobile.Sheet;
using ArcSlider = TKCode.Arc.Slider;

namespace MajMusic.Tests
{
    /// <summary>Checks that a player-only upward swipe opens the actual loaded song without stealing browser or seek gestures.</summary>
    internal static class MobilePlayerGestureTests
    {
        /// <summary>Runs the actual mobile controls in their own complete application lifetime.</summary>
        /// <returns>A task representing all real gesture and playback-owner assertions.</returns>
        public static Task RunAsync()
        {
            return HeadlessProcessIsolation.RunAsync("mobile-player-gesture", RunHeadlessAsync);
        }

        /// <summary>Exercises player swipes, missing playback, competing browse selection and existing timeline gestures.</summary>
        /// <returns>A task representing the real mobile pointer regressions.</returns>
        private static async Task RunHeadlessAsync()
        {
            await using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessFullMotionTestApplication));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await session.Dispatch<bool>(async () =>
            {
                ValidateRevealLayout();
                ValidateScrimRendering();
                var workspace = new LibraryExperienceTests.ExperienceWorkspace();
                workspace.Library.AddRange(Enumerable.Range(0, 120).Select(index => new MusicTrack
                {
                    Id = "gesture-" + index,
                    Title = "Generated gesture song " + index,
                    Audio = new MediaResource { LocalPath = Path.Combine(Path.GetTempPath(), "generated-gesture-" + index + ".mp3") },
                    Duration = TimeSpan.FromMinutes(2)
                }));
                var backend = new HeadlessTests.TimelineBackend();
                var playback = new PlaybackService(backend, resolveAudioPath: (track, token) => workspace.ResolveAudioAsync(track, false, token));
                await using var model = new MainViewModel(workspace, playback);
                await model.InitializeAsync().WaitAsync(timeout.Token);
                model.ShowLibraryModeCommand.Execute(null);
                await model.HomeUpdate.WaitAsync(timeout.Token);
                var mobile = new MobileMusicView { DataContext = model };
                var window = new Window { Content = mobile, Width = 390, Height = 844 };
                ArcMotion.SetLevel(window, ArcMotionLevel.Off);
                try
                {
                    window.Show();
                    Layout(window);
                    var player = mobile.FindControl<Border>("MobileMiniPlayer")!;
                    var grabber = mobile.FindControl<Border>("MobilePlayerGrabber")!;
                    var sheet = mobile.FindControl<ArcSheet>("MobileTrackSheet")!;
                    Swipe(window, PlayerPoint(player, window), new Vector(0, -90));
                    TestAssert.True(!sheet.IsOpen && model.PlaybackTrack is null && (!grabber.IsEffectivelyVisible || grabber.Opacity == 0),
                        "An empty player's upward swipe cannot open an unrelated browsing selection.");

                    var playing = model.Tracks[0];
                    var selected = model.Tracks[1];
                    model.SelectedTrack = playing;
                    await model.PlaySelectedAsync().WaitAsync(timeout.Token);
                    await WaitAsync(() => model.PlaybackTrack?.Id == playing.Id, timeout.Token);
                    model.SelectedTrack = selected;
                    Layout(window);
                    CheckSingleGrabber(window, mobile, grabber, player);
                    mobile.OpenTrackDetails();
                    await ((InterruptibleSongSheet)sheet).SheetUpdate.WaitAsync(timeout.Token);
                    Layout(window);
                    var separateFace = sheet.GetVisualDescendants().OfType<SongSheetFace>().Single();
                    TestAssert.True(separateFace.Opacity == 1 && separateFace.Background is ISolidColorBrush faceBrush
                        && faceBrush.Color == Color.Parse("#FFFEFB")
                        && mobile.FindControl<ThemeVariantScope>("MobileDrawerTheme")!.ActualThemeVariant == ThemeVariant.Light,
                        "Inspecting another song keeps a separate light card above the existing player.");
                    CheckBackdropAcrossSeam(window, mobile);
                    var separatePlayer = player.TranslatePoint(default, window)!.Value;
                    CheckDetachedBottomOutline(window, separateFace, separatePlayer.Y);
                    var lowerGutter = new Point(separatePlayer.X / 2, separatePlayer.Y + player.Bounds.Height / 2);
                    var backdrop = mobile.FindControl<DrawerScrim>("MobileDrawerBackdrop")!;
                    TestAssert.True(ReferenceEquals(window.InputHitTest(lowerGutter), backdrop),
                        "The full backdrop must accept dismissal next to the lower player card.");
                    Swipe(window, lowerGutter, default);
                    await ((InterruptibleSongSheet)sheet).SheetUpdate.WaitAsync(timeout.Token);
                    Layout(window);
                    TestAssert.True(!sheet.IsOpen && model.PlaybackTrack?.Id == playing.Id,
                        "Dismissing the independent details from the lower gutter must preserve the active track.");
                    await CheckPlayerPullAsync(window, mobile, player, (InterruptibleSongSheet)sheet, timeout.Token);
                    model.SelectedTrack = selected;
                    Swipe(window, CenterInWindow(grabber, window), new Vector(0, -90));
                    await WaitAsync(() => sheet.IsOpen, timeout.Token);
                    await WaitAsync(() => model.IsPlaying, timeout.Token);
                    Layout(window);
                    CheckSingleGrabber(window, mobile, grabber, player);
                    TestAssert.True(model.SelectedTrack?.Id == playing.Id && playback.Queue.Current?.Id == playing.Id
                        && model.IsPlaying && playback.Queue.Tracks.Count == 120,
                        "The player gesture must inspect actual playing A even when browsing selected B, while retaining the loaded queue and transport.");
                    await ValidateSheetDetentsAsync(window, mobile, (InterruptibleSongSheet)sheet, model, playback, timeout.Token);
                    sheet.IsOpen = false;
                    await ((InterruptibleSongSheet)sheet).SheetUpdate.WaitAsync(timeout.Token);
                    Layout(window);

                    foreach (var movement in new[] { new Vector(0, 0), new Vector(0, -20) })
                    {
                        model.SelectedTrack = selected;
                        Swipe(window, PlayerPoint(player, window), movement);
                        await WaitAsync(() => sheet.IsOpen, timeout.Token);
                        await ((InterruptibleSongSheet)sheet).SheetUpdate.WaitAsync(timeout.Token);
                        await WaitAsync(() => model.IsPlaying, timeout.Token);
                        TestAssert.True(!((InterruptibleSongSheet)sheet).IsExpanded && model.SelectedTrack?.Id == playing.Id
                            && playback.Queue.Current?.Id == playing.Id && model.IsPlaying,
                            "Both a player tap and a light upward pull must open compact details for the actual playing song.");
                        sheet.IsOpen = false;
                        await ((InterruptibleSongSheet)sheet).SheetUpdate.WaitAsync(timeout.Token);
                        Layout(window);
                    }

                    var start = PlayerPoint(player, window);
                    Swipe(window, start, new Vector(0, window.ClientSize.Height * 0.47 - start.Y));
                    await ((InterruptibleSongSheet)sheet).SheetUpdate.WaitAsync(timeout.Token);
                    Layout(window);
                    TestAssert.True(((InterruptibleSongSheet)sheet).IsExpanded && model.IsSongDetailsExpanded,
                        "A single pull from the player into the upper half must reach expanded details.");
                    var footer = mobile.FindControl<DrawerPlayerSlot>("MobilePlayerSlot")!;
                    var footerTop = footer.TranslatePoint(new Point(0, -footer.UnreservedReveal), window)!.Value.Y;
                    var sheetBottom = sheet.TranslatePoint(new Point(0, sheet.Clip?.Bounds.Bottom ?? sheet.Bounds.Height), window)!.Value.Y;
                    var playButton = mobile.FindControl<Control>("MobilePlayPauseButton")!;
                    TestAssert.True(sheetBottom <= footerTop + 1 && playButton.IsEffectivelyVisible && CenterInWindow(playButton, window).Y > sheetBottom,
                        "The expanded content must stop above the transport controls inside the shared card.");
                    sheet.IsOpen = false;
                    await ((InterruptibleSongSheet)sheet).SheetUpdate.WaitAsync(timeout.Token);
                    Layout(window);

                    foreach (var movement in new[] { new Vector(100, -30), new Vector(0, 60) })
                    {
                        model.SelectedTrack = selected;
                        Swipe(window, PlayerPoint(player, window), movement);
                        await ((InterruptibleSongSheet)sheet).SheetUpdate.WaitAsync(timeout.Token);
                        TestAssert.True(!sheet.IsOpen && model.SelectedTrack?.Id == selected.Id,
                            "A horizontal or downward player movement cannot replace the inspected song or open the sheet.");
                    }

                    var browser = mobile.GetVisualDescendants().OfType<BrowseTracksView>().Single();
                    var list = browser.ActiveList;
                    var point = list.TranslatePoint(new Point(8, Math.Min(220, list.Bounds.Height * .7)), window)!.Value;
                    window.MouseWheel(point, new Vector(0, -8), RawInputModifiers.None);
                    Layout(window);
                    TestAssert.True(list.GetVisualDescendants().OfType<ScrollViewer>().Any(scroll => scroll.Offset.Y > 0) && !sheet.IsOpen,
                        "Normal song-list vertical scrolling must remain available without invoking the bottom-player gesture.");

                    var timeline = mobile.FindControl<ArcSlider>("MobilePlaybackTimeline")!;
                    var thumb = ArcTestVisuals.SliderThumb(timeline);
                    var thumbPoint = thumb.TranslatePoint(new Point(thumb.Bounds.Width / 2, thumb.Bounds.Height / 2), window)!.Value;
                    var before = backend.SeekCount;
                    Swipe(window, thumbPoint, new Vector(70, 0));
                    await model.TransportUpdate.WaitAsync(timeout.Token);
                    await WaitAsync(() => backend.SeekCount > before, timeout.Token);
                    TestAssert.True(!sheet.IsOpen && model.PlaybackTrack?.Id == playing.Id,
                        "A horizontal touch on the existing timeline must still seek the playing song instead of opening details.");

                    Swipe(window, PlayerPoint(player, window), default);
                    await ((InterruptibleSongSheet)sheet).SheetUpdate.WaitAsync(timeout.Token);
                    foreach (var controlName in new[] { "MobileNextButton", "MobilePreviousButton" })
                    {
                        var control = mobile.FindControl<Control>(controlName)!;
                        Swipe(window, control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value, default);
                        await model.TransportUpdate.WaitAsync(timeout.Token);
                        Layout(window);
                        var switchedAway = controlName == "MobileNextButton";
                        var slot = mobile.FindControl<Control>("MobilePlayerSlot")!;
                        TestAssert.True(sheet.IsOpen && model.SelectedTrack?.Id == playing.Id
                            && model.TransportTrack?.Id == (switchedAway ? selected.Id : playing.Id)
                            && mobile.FindControl<Control>("MobileSongIdentity")!.IsEffectivelyVisible == switchedAway
                            && (player.Bounds.Height > slot.Bounds.Height + 1) != switchedAway,
                            "Skipping away from or back to the inspected song updates both cards without closing the drawer.");
                    }
                    await ValidateScaledDrawerAsync(window, mobile, model, timeout.Token);
                }
                finally
                {
                    window.Close();
                }

                return true;
            }, timeout.Token);
        }

        /// <summary>Checks that opacity can keep moving without remeasuring an unchanged reveal height.</summary>
        private static void ValidateRevealLayout()
        {
            var reveal = new DrawerReveal { Child = new Border { Width = 80, Height = 40 }, Progress = .5 };
            reveal.Measure(new Size(100, 100));
            reveal.Progress = .501;
            TestAssert.True(reveal.IsMeasureValid && reveal.DesiredSize.Height == 20 && reveal.Opacity == .501,
                "A subpixel reveal should keep the existing measured row while continuing the fade.");
            reveal.Progress = .55;
            TestAssert.True(!reveal.IsMeasureValid, "Crossing a physical pixel should invalidate footer measure.");
            reveal.Measure(new Size(100, 100));
            TestAssert.Equal(22d, reveal.DesiredSize.Height, "The revealed row should then claim its new height.");
        }

        /// <summary>Checks that fractional glass travel cannot feed the next layout pass via the footer's measured height.</summary>
        private static async Task ValidateScaledDrawerAsync(Window window, MobileMusicView mobile, MainViewModel model, CancellationToken token)
        {
            var sheet = mobile.FindControl<InterruptibleSongSheet>("MobileTrackSheet")!;
            var glass = mobile.FindControl<Border>("MobileMiniPlayer")!;
            var slot = mobile.FindControl<Control>("MobilePlayerSlot")!;
            var handle = sheet.GetVisualDescendants().OfType<Control>().Single(c => c.Name == "PART_Handle");
            var scrim = mobile.FindControl<DrawerScrim>("MobileDrawerBackdrop")!;
            foreach (var scale in new[] { 1.25, 1.5 })
            {
                sheet.IsOpen = false;
                window.SetRenderScaling(scale);
                window.Width = 421.6;
                window.Height = 759.2;
                Layout(window);
                TestAssert.Equal(scale, window.RenderScaling, "Use the platform's fractional pixel grid.");
                var restingHeight = slot.Bounds.Height;
                var contactPoint = PlayerPoint(glass, window);
                using (var finger = window.TouchBegin(contactPoint, RawInputModifiers.None))
                {
                    foreach (var dy in new[] { 8.2, 9.7, 11.15, 47.35 })
                    {
                        window.TouchMove(finger, contactPoint - new Vector(0, dy), RawInputModifiers.None);
                        Layout(window);
                        TestAssert.True(sheet.TransitionProgress is > 0 and < 1 && Math.Abs(slot.Bounds.Height - restingHeight) < .01,
                            $"A partial glass reveal must leave the measured footer unchanged: {scale}x, pull {dy:F2}, slot {restingHeight:F3} -> {slot.Bounds.Height:F3}.");
                        CheckScrimCutout(glass, scrim);
                    }
                    window.TouchEnd(finger, contactPoint - new Vector(0, 47.35), RawInputModifiers.None);
                }
                await sheet.SheetUpdate.WaitAsync(token);
                Layout(window);
                TestAssert.True(sheet.IsOpen && !sheet.IsExpanded, "Release a short fractional drag at the compact detent.");
                Swipe(window, CenterInWindow(handle, window), new Vector(0, -sheet.PanelOffset * .55));
                await sheet.SheetUpdate.WaitAsync(token);
                window.Height += 1 / scale;
                Layout(window);
                TestAssert.True(sheet.IsExpanded && sheet.PanelOffset < 1, "Resizing a full drawer by one physical pixel must keep it open.");
                Swipe(window, CenterInWindow(handle, window), new Vector(0, 156.35));
                await sheet.SheetUpdate.WaitAsync(token);
                Layout(window);
                foreach (var button in new[] { "MobileNextButton", "MobilePreviousButton" })
                {
                    var previous = model.TransportTrack?.Id;
                    Swipe(window, CenterInWindow(mobile.FindControl<Control>(button)!, window), default);
                    await model.TransportUpdate.WaitAsync(token);
                    Layout(window);
                    TestAssert.True(sheet.IsOpen && !sheet.IsExpanded && model.TransportTrack?.Id != previous,
                        "A transport song change must leave compact details at their original detent.");
                }
            }
        }

        /// <summary>Checks the scrim hit-test at each rounded corner against the arranged player.</summary>
        private static void CheckScrimCutout(Border player, DrawerScrim scrim)
        {
            var viewport = new Rect(scrim.Bounds.Size);
            var cutout = new Rect(player.TranslatePoint(default, scrim)!.Value, player.Bounds.Size);
            var radius = player.CornerRadius.TopLeft;
            var expected = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(viewport),
                new RectangleGeometry(cutout, radius, radius));
            foreach (var x in new[] { cutout.Left - 1, cutout.Left + 1, cutout.Left + radius, cutout.Center.X,
                cutout.Right - radius, cutout.Right - 1, cutout.Right + 1 })
            {
                foreach (var y in new[] { cutout.Top - 1, cutout.Top + 1, cutout.Bottom - 1, cutout.Bottom + 1 })
                {
                    var point = new Point(x, y);
                    if (viewport.Contains(point))
                    {
                        TestAssert.Equal(expected.FillContains(point), scrim.HitTest(point),
                            $"The page scrim must follow the rounded player cutout at {point}.");
                    }
                }
            }
        }

        /// <summary>Compares directly painting the scrim with masking a full rectangle.</summary>
        private static void ValidateScrimRendering()
        {
            var pixels = new PixelSize(244, 310);
            var viewport = new Rect(0, 0, pixels.Width, pixels.Height);
            var brush = new SolidColorBrush(Color.FromArgb(136, 0, 0, 0));
            foreach (var top in new[] { 21.35, 103.2, 198.65, 275.4 })
            {
                const double radius = 21;
                var player = new Rect(12.3, top, viewport.Width - 24.8, viewport.Height - top - 12);
                var masked = new Border { Background = brush, Opacity = .76, Clip = DrawerScrim.MakeOutline(viewport, player, radius) };
                var direct = new DrawerScrim { Background = brush, Opacity = .76 };
                direct.SetAperture(viewport, player, radius);
                using var reference = Rasterize(masked);
                using var actual = Rasterize(direct);
                using var referencePixmap = reference.PeekPixels();
                using var actualPixmap = actual.PeekPixels();
                var first = referencePixmap.GetPixelSpan();
                var second = actualPixmap.GetPixelSpan();
                var changed = 0;
                for (var index = 0; index < first.Length; index++)
                {
                    if (first[index] != second[index])
                    {
                        changed++;
                        var difference = Math.Abs(first[index] - second[index]);
                        TestAssert.True(difference <= 3, $"Scrim edge coverage changed by {difference} at {top}.");
                    }
                }
                TestAssert.True(changed < first.Length / 200,
                    $"Only scrim boundary pixels may differ at {top}: {changed} of {first.Length} channels changed.");
            }

            SKBitmap Rasterize(Control overlay)
            {
                var scene = new Grid { Background = Brushes.Wheat };
                scene.Children.Add(overlay);
                scene.Measure(viewport.Size);
                scene.Arrange(viewport);
                using var bitmap = new RenderTargetBitmap(pixels);
                bitmap.Render(scene);
                using var buffer = new MemoryStream();
                bitmap.Save(buffer, PngBitmapEncoderOptions.Default);
                buffer.Position = 0;
                return SKBitmap.Decode(buffer);
            }
        }

        /// <summary>Checks the glass bounds during direct manipulation, cancellation and animated tap-to-open.</summary>
        /// <param name="window">The touch input and layout root.</param>
        /// <param name="mobile">The shared player and sheet layout.</param>
        /// <param name="player">The original glass surface.</param>
        /// <param name="sheet">The drawer that drives the glass animation.</param>
        /// <param name="token">The fixture timeout.</param>
        /// <returns>A task that completes after the drawer closes again.</returns>
        private static async Task CheckPlayerPullAsync(Window window, MobileMusicView mobile, Border player, InterruptibleSongSheet sheet, CancellationToken token)
        {
            Layout(window);
            var bottom = player.TranslatePoint(new Point(0, player.Bounds.Height), window)!.Value.Y;
            var closedHeight = player.Bounds.Height;
            var grip = mobile.FindControl<Border>("MobilePlayerGrabber")!;
            var start = CenterInWindow(grip, window);
            using (var finger = window.TouchBegin(start, RawInputModifiers.None))
            {
                window.TouchMove(finger, start + new Vector(0, -12), RawInputModifiers.None);
                window.TouchMove(finger, start + new Vector(0, -30), RawInputModifiers.None);
                Layout(window);
                var firstHeight = player.Bounds.Height;
                CheckSingleGrabber(window, mobile, grip, player);
                var presentedOffset = sheet.PanelOffset;
                // Headless TouchMove pumps the dispatcher per injection. Feed this batch to the
                // same sheet entry point used by the player's touch handler without running a frame.
                sheet.UpdateInteractiveOpen(37);
                sheet.UpdateInteractiveOpen(45);
                sheet.UpdateInteractiveOpen(52);
                TestAssert.Equal(presentedOffset, sheet.PanelOffset,
                    "Several touch samples inside one display frame must not rebuild the drawer between samples.");
                Layout(window);
                CheckSingleGrabber(window, mobile, grip, player);
                TestAssert.True(sheet.TransitionProgress is > 0 and < 1 && firstHeight > closedHeight + 3
                    && player.Bounds.Height > firstHeight + 3 && Math.Abs(player.TranslatePoint(new Point(0, player.Bounds.Height), window)!.Value.Y - bottom) <= 1,
                    $"The visible glass must grow with the finger while its bottom stays anchored: {closedHeight}, {firstHeight}, {player.Bounds.Height}.");
                TestAssert.True(Math.Abs(sheet.PanelOffset - presentedOffset + 22) <= 1e-6,
                    "The next display frame must follow the latest touch sample precisely.");
                var owner = (MainViewModel)mobile.DataContext!;
                await WaitAsync(() => !owner.IsPlaying, token);
                TestAssert.True(sheet.IsDragging, "The audio must pause before the player pull releases its contact.");
            }

            await sheet.SheetUpdate.WaitAsync(token);
            await WaitAsync(() => ((MainViewModel)mobile.DataContext!).IsPlaying, token);
            Layout(window);
            TestAssert.True(!sheet.IsOpen && Math.Abs(player.Bounds.Height - closedHeight) <= 1
                && Math.Abs(player.TranslatePoint(new Point(0, player.Bounds.Height), window)!.Value.Y - bottom) <= 1,
                "Cancelling a partial player pull restores the original card without leaving a separate song sheet.");

            ArcMotion.SetLevel(sheet, ArcMotionLevel.Full);
            var sizes = new List<double>();
            void RecordHeight(object? sender, SizeChangedEventArgs e) => sizes.Add(e.NewSize.Height);
            player.SizeChanged += RecordHeight;
            try
            {
                Swipe(window, PlayerPoint(player, window), default);
                while (!sheet.SheetUpdate.IsCompleted)
                {
                    await Task.Delay(10, token);
                    Layout(window);
                }
                Layout(window);
                var openHeight = player.Bounds.Height;
                TestAssert.True(sheet.IsOpen && sizes.Any(height => height > closedHeight + 1 && height < openHeight - 1)
                    && Math.Abs(player.TranslatePoint(new Point(0, player.Bounds.Height), window)!.Value.Y - bottom) <= 1,
                    $"Tapping the player must animate the glass from {closedHeight} through intermediate sizes to {openHeight} while anchored at {bottom}. "
                    + $"Observed heights [{string.Join(", ", sizes)}], open {sheet.IsOpen}, motion {ArcMotion.GetEffectiveLevel(sheet)}.");
            }
            finally
            {
                player.SizeChanged -= RecordHeight;
                ArcMotion.SetLevel(sheet, ArcMotionLevel.Off);
                sheet.IsOpen = false;
                Layout(window);
            }
        }

        /// <summary>Exercises real half-to-full handle dragging and cancellation at both resting points without changing playback.</summary>
        /// <param name="window">The headless native input owner.</param>
        /// <param name="mobile">The player and card sharing the drawer's lower edge.</param>
        /// <param name="sheet">The actual production details sheet.</param>
        /// <param name="model">The inspected-song presentation owner.</param>
        /// <param name="playback">The existing playing queue.</param>
        /// <param name="token">Cancels a missing gesture settlement.</param>
        /// <returns>A task representing direct tracking, expansion and cancellation.</returns>
        private static async Task ValidateSheetDetentsAsync(Window window, MobileMusicView mobile, InterruptibleSongSheet sheet, MainViewModel model,
            PlaybackService playback, CancellationToken token)
        {
            await sheet.SheetUpdate.WaitAsync(token);
            Layout(window);
            var track = playback.Snapshot.Track!.Id;
            var handle = sheet.GetVisualDescendants().OfType<Control>().Single(control => control.Name == "PART_Handle");
            var player = mobile.FindControl<Control>("MobileMiniPlayer")!;
            var slot = mobile.FindControl<Control>("MobilePlayerSlot")!;
            var details = mobile.FindControl<Control>("MobileSongDetails")!;
            var face = sheet.GetVisualDescendants().OfType<SongSheetFace>().Single();
            var compactBounds = new Rect(player.TranslatePoint(default, window)!.Value, player.Bounds.Size);
            void CheckJoinedGlass()
            {
                var glassTop = player.TranslatePoint(default, window)!.Value.Y;
                var handleTop = handle.TranslatePoint(default, window)!.Value.Y;
                var glassBottom = glassTop + player.Bounds.Height;
                TestAssert.True(Math.Abs(glassTop - handleTop) <= 2 && Math.Abs(glassBottom - compactBounds.Bottom) <= 1 && face.Opacity == 0,
                    $"One glass must run from the grabber to the fixed player bottom at expansion {sheet.ExpansionProgress:F2}: glass {glassTop:F1}..{glassBottom:F1}, handle {handleTop:F1}, bottom {compactBounds.Bottom:F1}, sheet face {face.Opacity:F2}.");
                TestAssert.True(handle.Bounds.Height is >= 19 and <= 21,
                    "The drawer keeps a compact grip lane while its 44-DIP action row remains below it.");
            }
            void CheckJoinedColor()
            {
                TestAssert.True(mobile.FindControl<ThemeVariantScope>("MobileDrawerTheme")!.ActualThemeVariant == ThemeVariant.Dark
                    && ((Border)player).Background is ISolidColorBrush brush && brush.Color == Color.Parse("#4B5363"),
                    "Both resting positions must show the shared graphite face with the dark text palette.");
                var playerTop = slot.TranslatePoint(default, window)!.Value;
                using var frame = HeadlessFrames.Capture(window);
                var scale = window.RenderScaling;
                var x = (int)Math.Round((playerTop.X + 9) * scale);
                var seam = (int)Math.Round(playerTop.Y * scale);
                var graphite = new SKColor(0x4B, 0x53, 0x63);
                TestAssert.True(frame.GetPixel(x, seam - 5) == graphite && frame.GetPixel(x, seam + 5) == graphite,
                    "The drawer and player must paint the same graphite pixels above and below the original footer seam.");
            }
            var compactOffset = sheet.PanelOffset;
            TestAssert.True(sheet.IsOpen && !sheet.IsExpanded && compactOffset > 100,
                "A player pull must begin at the compact song-details resting point.");
            ArcMotion.SetLevel(sheet, ArcMotionLevel.Full);
            CheckJoinedGlass();
            CheckJoinedColor();
            CheckBackdropAcrossSeam(window, mobile);
            await TraceHandleReversalAsync(window, handle, details, -compactOffset, CheckJoinedGlass, token);
            Layout(window);
            await sheet.SheetUpdate.WaitAsync(token);
            TestAssert.True(sheet.IsOpen && !sheet.IsExpanded && Math.Abs(sheet.PanelOffset - compactOffset) < 2,
                "Cancelling an upward contact must restore the compact card without expanding or dismissing it.");

            var rest = CenterInWindow(handle, window);
            using (var contact = window.TouchBegin(rest, RawInputModifiers.None))
            {
                window.TouchMove(contact, rest + new Vector(0, -20), RawInputModifiers.None);
                window.TouchMove(contact, rest + new Vector(0, -100), RawInputModifiers.None);
                window.TouchMove(contact, rest, RawInputModifiers.None);
                window.TouchEnd(contact, rest, RawInputModifiers.None);
            }
            await sheet.SheetUpdate.WaitAsync(token);
            Layout(window);
            TestAssert.True(sheet.IsOpen && !sheet.IsExpanded && Math.Abs(sheet.PanelOffset - compactOffset) < 2,
                "Releasing back at the compact starting point must stay there, even after a quick final reversal.");

            var summary = mobile.FindControl<Control>("MobileJoinedSourceAudio")!;
            Swipe(window, CenterInWindow(summary, window), new Vector(0, -90));
            await sheet.SheetUpdate.WaitAsync(token);
            Layout(window);
            TestAssert.True(sheet.IsOpen && sheet.IsExpanded && model.IsSongDetailsExpanded && sheet.PanelOffset < 1,
                "An upward drag on the compact song information must expand the same drawer without aiming for the grabber.");
            CheckJoinedGlass();
            CheckJoinedColor();
            CheckBackdropAcrossSeam(window, mobile);
            await TraceHandleReversalAsync(window, handle, details, compactOffset, CheckJoinedGlass, token);
            Layout(window);
            await sheet.SheetUpdate.WaitAsync(token);
            TestAssert.True(sheet.IsOpen && sheet.IsExpanded && sheet.PanelOffset < 1,
                "Cancelling a downward contact must restore full height instead of retaining the gesture's transient displacement.");
            Swipe(window, CenterInWindow(handle, window), new Vector(0, compactOffset * .7));
            await sheet.SheetUpdate.WaitAsync(token);
            await WaitAsync(() => model.IsPlaying, token);
            Layout(window);
            TestAssert.True(sheet.IsOpen && !sheet.IsExpanded && Math.Abs(sheet.PanelOffset - compactOffset) < 2
                && playback.Snapshot.Track?.Id == track && playback.Queue.Current?.Id == track && model.IsPlaying,
                "Returning to compact details must preserve the original loaded track, queue and playing state.");
            var restored = new Rect(player.TranslatePoint(default, window)!.Value, player.Bounds.Size);
            CheckJoinedGlass();
            TestAssert.True(Math.Abs(restored.Top - compactBounds.Top) <= 1 && Math.Abs(restored.Bottom - compactBounds.Bottom) <= 1
                && restored.Height > slot.Bounds.Height + 40 && !details.IsEffectivelyVisible,
                $"Folding back must restore the original joined glass and fully hide expanded content. Before {compactBounds}, after {restored}.");
            using var frame = HeadlessFrames.Capture(window);
            // The previous footer top cuts across empty glass near its left edge. A second rounded card leaves a seam here.
            var seam = slot.TranslatePoint(new Point(6, 0), window)!.Value * window.RenderScaling;
            var above = frame.GetPixel((int)seam.X, (int)seam.Y - 6);
            var below = frame.GetPixel((int)seam.X, (int)seam.Y + 6);
            TestAssert.True(Math.Abs(above.Red - below.Red) <= 3 && Math.Abs(above.Green - below.Green) <= 3
                && Math.Abs(above.Blue - below.Blue) <= 3,
                $"The restored player must paint one continuous surface across its previous top edge: {above} above, {below} below.");
            ArcMotion.SetLevel(sheet, ArcMotionLevel.Off);
            await CheckContinuousTravelAsync(window, mobile, sheet, model, token);
        }

        /// <summary>Samples the empty page gutters on both sides of the former drawer clipping edge.</summary>
        private static void CheckBackdropAcrossSeam(Window window, MobileMusicView mobile)
        {
            var slot = mobile.FindControl<DrawerPlayerSlot>("MobilePlayerSlot")!;
            var origin = slot.TranslatePoint(default, window)!.Value;
            var oldBoundary = origin.Y - slot.UnreservedReveal - slot.Margin.Top;
            var rightEdge = origin.X + slot.Bounds.Width;
            var scale = window.RenderScaling;
            using var frame = HeadlessFrames.Capture(window);
            foreach (var gutter in new[] { origin.X / 2, (rightEdge + window.ClientSize.Width) / 2 })
            {
                var x = (int)Math.Round(gutter * scale);
                var above = frame.GetPixel(x, (int)Math.Round((oldBoundary - 3) * scale));
                var below = frame.GetPixel(x, (int)Math.Round((oldBoundary + 3) * scale));
                TestAssert.True(above == below && above.Red < 240,
                    $"The page backdrop must cover both sides of the former clipping edge at x={x}: {above}, {below}.");
            }
        }

        /// <summary>Checks that the compact song sheet paints its curved lower edge before the separate player.</summary>
        private static void CheckDetachedBottomOutline(Window window, SongSheetFace face, double playerTop)
        {
            var origin = face.TranslatePoint(face.VisibleBounds.Position, window)!.Value;
            var scale = window.RenderScaling;
            var bottom = origin.Y + face.VisibleBounds.Height;
            TestAssert.True(Math.Abs(playerTop - bottom - 6) <= 1,
                $"The detached song sheet must end 6 DIP before the player, actual gap {playerTop - bottom:F2}.");

            using var frame = HeadlessFrames.Capture(window);
            var center = (int)Math.Round((origin.X + face.VisibleBounds.Width / 2) * scale);
            var edge = (int)Math.Round(bottom * scale) - 1;
            var corner = (int)Math.Round((origin.X + 2) * scale);
            var outside = frame.GetPixel(center, edge + 2);
            var cornerOutside = frame.GetPixel(corner, edge);
            var stroke = frame.GetPixel(center, edge);
            var fill = frame.GetPixel(center, edge - 8);
            TestAssert.True(stroke == SKColor.Parse("#D3D7D8") && stroke != fill && stroke != outside
                && Math.Abs(cornerOutside.Red - outside.Red) <= 2 && Math.Abs(cornerOutside.Green - outside.Green) <= 2
                && Math.Abs(cornerOutside.Blue - outside.Blue) <= 2,
                $"The detached sheet must paint a lower stroke and a rounded corner. Edge {stroke}, fill {fill}, gap {outside}, corner {cornerOutside}.");
            var stitch = Enumerable.Range(center - 24, 48).Select(x => frame.GetPixel(x, edge - 3)).ToArray();
            TestAssert.True(stitch.Contains(fill) && stitch.Contains(SKColor.Parse("#C8CFD3")),
                "The dashed inset must continue across the lower edge with visible gaps.");
        }

        /// <summary>Follows the same painted mark from compact to full and back through compact to closed in a single downward contact.</summary>
        private static async Task CheckContinuousTravelAsync(Window window, MobileMusicView mobile, InterruptibleSongSheet sheet, MainViewModel model, CancellationToken token)
        {
            var grip = mobile.FindControl<Border>("MobilePlayerGrabber")!;
            var player = mobile.FindControl<Control>("MobileMiniPlayer")!;
            var slot = mobile.FindControl<Control>("MobilePlayerSlot")!;
            var compact = CenterInWindow(grip, window);
            var travel = sheet.PanelOffset;
            Swipe(window, compact, new Vector(0, -travel));
            await sheet.SheetUpdate.WaitAsync(token);
            Layout(window);
            TestAssert.True(sheet.IsExpanded && sheet.IsOpen, "One pull on the compact handle must reach full details.");
            CheckSingleGrabber(window, mobile, grip, player);

            var top = CenterInWindow(grip, window);
            using (var contact = window.TouchBegin(top, RawInputModifiers.None))
            {
                void Move(double y)
                {
                    window.TouchMove(contact, new Point(top.X, y), RawInputModifiers.None);
                    Layout(window);
                    CheckSingleGrabber(window, mobile, grip, player);
                }

                Move(top.Y + 12);
                Move(compact.Y);
                // The player's resting edge is settled once its extra chart rows have folded away.
                var closed = slot.TranslatePoint(default, window)!.Value.Y + 8 + grip.Bounds.Height / 2;
                var lower = compact.Y + (closed - compact.Y) * .6;
                Move(lower);
                var lowerMark = CenterInWindow(grip, window).Y;
                TestAssert.True(sheet.ExpansionProgress == 0 && sheet.TransitionProgress is > 0 and < .9 && lowerMark > compact.Y + 15,
                    $"The finger must travel past compact without releasing: compact {compact.Y:F1}, mark {lowerMark:F1}, progress {sheet.TransitionProgress:F2}.");
                Move((top.Y + compact.Y) / 2);
                TestAssert.True(sheet.ExpansionProgress is > .25 and < .8,
                    "Reversing past compact within the same contact must reveal full details again.");
                Move(lower);
                TestAssert.True(Math.Abs(CenterInWindow(grip, window).Y - lowerMark) <= 1,
                    "Returning to a previous drag position must restore the same grip position.");
                Move(closed + 25);
                window.TouchEnd(contact, new Point(top.X, closed + 25), RawInputModifiers.None);
            }
            await sheet.SheetUpdate.WaitAsync(token);
            Layout(window);
            TestAssert.True(!sheet.IsOpen && !model.IsSongDetailsExpanded && sheet.VisiblePanelHeight <= 1,
                "Releasing a full-to-closed drag must close the drawer with one contact.");
            CheckSingleGrabber(window, mobile, grip, player);
        }

        private static void CheckSingleGrabber(Window window, MobileMusicView mobile, Border grip, Control card)
        {
            var marks = mobile.GetVisualDescendants().OfType<Border>().Where(item => item.Classes.Contains("songGrabber")).ToArray();
            var point = grip.TranslatePoint(default, window)!.Value;
            var cardTop = card.TranslatePoint(default, window)!.Value.Y;
            TestAssert.True(marks.Length == 1 && ReferenceEquals(marks[0], grip) && grip.IsEffectivelyVisible && grip.Opacity == 1
                && grip.Bounds is { Width: > 0, Height: > 0 } && Math.Abs(point.Y - cardTop - 8) <= 1
                && Math.Abs(CenterInWindow(grip, window).X - CenterInWindow(card, window).X) <= 1,
                $"The single handle stays centered at a constant inset throughout the drag: count {marks.Length}, mark {point.Y:F1}, card {cardTop:F1}.");
        }

        /// <summary>Holds one finger on the grabber, reverses direction, then cancels from the middle of travel.</summary>
        private static async Task TraceHandleReversalAsync(Window window, Control handle, Control details, double travel, Action checkGlass, CancellationToken token)
        {
            var start = CenterInWindow(handle, window);
            using var finger = window.TouchBegin(start, RawInputModifiers.None);
            (double HandleY, double Opacity) Move(double fraction)
            {
                window.TouchMove(finger, start + new Vector(0, travel * fraction), RawInputModifiers.None);
                Layout(window);
                checkGlass();
                var opacity = details.IsEffectivelyVisible
                    ? details.GetSelfAndVisualAncestors().Aggregate(1d, (value, ancestor) => value * ancestor.Opacity)
                    : 0;
                return (CenterInWindow(handle, window).Y, opacity);
            }

            Move(.02);
            var first = Move(.3);
            var second = Move(.65);
            TestAssert.True(Math.Abs((second.HandleY - first.HandleY) - travel * .35) <= 3,
                $"The grabber must follow the finger in screen coordinates, including changes to footer height: {first.HandleY} to {second.HandleY}, travel {travel * .35}.");
            TestAssert.True(first.Opacity is > 0 and < 1 && second.Opacity is > 0 and < 1
                && (travel < 0 ? second.Opacity > first.Opacity : second.Opacity < first.Opacity),
                $"Expanded detail opacity must follow both directions throughout a single drag: {first.Opacity}, {second.Opacity}, travel {travel}.");
            await Task.Delay(80, token);
            Layout(window);
            TestAssert.True(Math.Abs(CenterInWindow(handle, window).Y - second.HandleY) <= 1,
                "Holding the finger still cannot start a settle or jump the panel to a detent.");
            var back = Move(.3);
            TestAssert.True(Math.Abs(back.HandleY - first.HandleY) <= 1 && Math.Abs(back.Opacity - first.Opacity) <= .015,
                $"Reversing to the same position must restore the same painted frame: {first} versus {back}.");
        }

        private static Point CenterInWindow(Control control, Window window) =>
            control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

        /// <summary>Locates the noninteractive information area inside the persistent player.</summary>
        /// <param name="player">The bottom player panel.</param>
        /// <param name="window">The native input root.</param>
        /// <returns>A point away from transport buttons and the seek slider.</returns>
        private static Point PlayerPoint(Border player, Window window)
        {
            var caption = player.GetVisualDescendants().OfType<TransportCaption>().Single();
            return CenterInWindow(caption, window);
        }

        /// <summary>Sends an actual touch gesture, including movement beyond the initially pressed panel.</summary>
        /// <param name="window">The headless native input root.</param>
        /// <param name="start">The pointer origin in root coordinates.</param>
        /// <param name="movement">The signed final pointer displacement.</param>
        private static void Swipe(Window window, Point start, Vector movement)
        {
            using var touch = window.TouchBegin(start, RawInputModifiers.None);
            window.TouchMove(touch, start + movement * .5, RawInputModifiers.None);
            window.TouchMove(touch, start + movement, RawInputModifiers.None);
            window.TouchEnd(touch, start + movement, RawInputModifiers.None);
            Layout(window);
        }

        /// <summary>Processes templates, bindings and actual compositor input state.</summary>
        /// <param name="window">The currently rendered mobile test window.</param>
        private static void Layout(Window window)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }

        /// <summary>Waits for Core transport notifications while pumping the UI owner.</summary>
        /// <param name="condition">The expected bound result.</param>
        /// <param name="token">Cancels a missing result.</param>
        /// <returns>A task representing the observed UI or transport change.</returns>
        private static async Task WaitAsync(Func<bool> condition, CancellationToken token)
        {
            while (!condition())
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(5, token);
            }

            Dispatcher.UIThread.RunJobs();
        }
    }
}
