#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MajMusic.Core.Abstractions;
using MajMusic.Core.Models;
using MajMusic.Core.Playback;
using MajMusic.Infrastructure.Application;
using MajMusic.Infrastructure.Storage;
using MajMusic.Presentation.Theme;
using MajMusic.Presentation.ViewModels;
using MajMusic.Presentation.Views;
using Microsoft.Data.Sqlite;
using SkiaSharp;
using ArcPage = TKCode.Arc.Mobile.Page;
using ArcSheet = TKCode.Arc.Mobile.Sheet;
using ArcKeyboard = TKCode.Arc.Mobile.KeyboardInsetSource;

namespace MajMusic.Tests
{
    /// <summary>Checks real Arc touch controls and responsive shell ownership using generated local music.</summary>
    internal static class ArcResponsiveLayoutTests
    {
        /// <summary>Renders phone widths, exercises navigation and music actions, and preserves accounts across shell changes.</summary>
        /// <returns>A task representing the responsive Arc interaction checks.</returns>
        public static async Task RunAsync()
        {
            await using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestApplication));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            await session.Dispatch<bool>(async () =>
            {
                var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "MajMusic-arc-responsive-" + Guid.NewGuid().ToString("N")));
                var output = Path.Combine(Environment.CurrentDirectory, ".work");
                Directory.CreateDirectory(root);
                Directory.CreateDirectory(output);
                using var transport = new NoNetworkTransport();
                using var client = new HttpClient(transport);
                using var workspace = new MusicWorkspace(Path.Combine(root, "data"), client, client, credentialStore: new NoCredentials());
                var backend = new HeadlessTests.TimelineBackend();
                var playback = new PlaybackService(backend, resolveAudioPath: (track, token) => workspace.ResolveAudioAsync(track, false, token));
                await using var model = new MainViewModel(workspace, playback);
                var view = new MainView { DataContext = model };
                var window = new Window { Content = view, Width = 390, Height = 844 };
                try
                {
                    await SeedAsync(root, workspace, timeout.Token);
                    await model.InitializeAsync();
                    model.ShowLibraryModeCommand.Execute(null);
                    await model.HomeUpdate;
                    window.Show();
                    Layout(window);
                    foreach (var size in new[] { new Size(360, 640), new Size(390, 844), new Size(430, 932) })
                    {
                        window.Width = size.Width;
                        window.Height = size.Height;
                        Layout(window);
                        TestAssert.True(view.IsMobileLayout, "Phone widths must select the touch presentation of the same workspace.");
                        var mobile = view.GetVisualDescendants().OfType<MobileMusicView>().Single();
                        var page = Find<ArcPage>(mobile, "MobilePage");
                        page.UsePlatformSafeArea = false;
                        page.SafeArea = new Thickness(0, 28, 0, 24);
                        Layout(window);
                        await ValidatePhoneAsync(window, view, mobile, model, playback, backend, output, timeout.Token);
                    }

                    await ValidateShellOwnershipAsync(window, view, model, workspace, transport, timeout.Token);
                    await ValidateViewportAspectRatioAsync(window, model, timeout.Token);
                    await ValidateMobilePageReuseAsync(window, model, timeout.Token);
                    TestAssert.True(!workspace.IsOnline && transport.Requests == 0, "Rendering and touch controls must retain offline permission without remote calls.");
                }
                finally
                {
                    window.Close();
                    await model.DisposeAsync();
                    workspace.Dispose();
                    SqliteConnection.ClearAllPools();
                    var temporary = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    TestAssert.True(root.StartsWith(temporary, StringComparison.OrdinalIgnoreCase)
                        && Path.GetFileName(root).StartsWith("MajMusic-arc-responsive-", StringComparison.Ordinal), "Responsive fixture cleanup must remain under its generated temporary directory.");
                    Directory.Delete(root, true);
                }

                return true;
            }, timeout.Token);
        }

        /// <summary>Exercises the actual phone navigation, expanded search, artwork inspector and transport controls.</summary>
        /// <param name="window">The real scaled headless window.</param>
        /// <param name="view">The responsive shell.</param>
        /// <param name="mobile">The active Arc mobile presentation.</param>
        /// <param name="model">The unchanged shared music presentation owner.</param>
        /// <param name="playback">The authoritative queue and loaded-track owner.</param>
        /// <param name="backend">The controlled audio clock observing actual seek commits.</param>
        /// <param name="output">The ignored diagnostic image directory.</param>
        /// <param name="token">Cancels a missing interaction result.</param>
        /// <returns>A task representing the phone workflow checks.</returns>
        private static async Task ValidatePhoneAsync(Window window, MainView view, MobileMusicView mobile,
            MainViewModel model, PlaybackService playback, HeadlessTests.TimelineBackend backend, string output, CancellationToken token)
        {
            var toggleMenu = Find<SectionMenuButton>(mobile, "MobileMenuButton");
            var modes = Find<TKCode.Arc.Mobile.Segmented>(mobile, "MobileHomeModes");
            var menu = toggleMenu.Menu;
            var player = Find<PlaybackGlass>(mobile, "MobileMiniPlayer");
            var restingPlayer = BoundsInWindow(player, window);
            var menuAnchor = BoundsInWindow(toggleMenu, window);
            var modesBounds = BoundsInWindow(modes, window);
            AssertTouchTarget(toggleMenu, window);
            TestAssert.True(menuAnchor.Left >= modesBounds.Right - 1 && Math.Abs(menuAnchor.Center.Y - modesBounds.Center.Y) <= 1,
                "The phone hamburger is aligned immediately after the home tabs on the top toolbar.");
            TestAssert.True(!menu.IsOpen && !mobile.GetVisualDescendants().Any(control => control.Name is "MobileNavbar" or "MobileNavigationBar"),
                "The phone keeps one hamburger and never mounts separate navigation strips.");
            await OpenMenuAsync();
            var entries = menu.Items.OfType<TKCode.Arc.MenuEntry>().ToArray();
            TestAssert.True(entries.Select(entry => entry.Header?.ToString()).SequenceEqual(new[] { "主页", "歌单", "媒体库", "账号", "设置" }),
                "The mobile popup must expose the five named destinations in order.");
            TestAssert.Equal(TKCode.Arc.MenuSide.Bottom, menu.Side, "The menu opens below the top toolbar.");
            Tap(window, toggleMenu);
            await AssertMenuClosedAsync();
            foreach (var (index, section, mode) in new (int, int, HomeBrowseMode?)[]
                { (1, 1, null), (2, 2, null), (3, 3, null), (4, 4, null), (0, 0, HomeBrowseMode.Recommendations) })
            {
                await OpenMenuAsync();
                TapMenuEntry(entries[index]);
                await WaitAsync(() => view.SelectedSectionIndex == section && (mode is null || model.HomeMode == mode), token);
                await AssertMenuClosedAsync();
                AssertHorizontalBounds(mobile, window);
                SaveFrame(window, Path.Combine(output, $"ui-arc-phone-{window.Width:0}-{index}.png"));
                if (index == 2)
                {
                    TestAssert.True(Find<Control>(mobile, "MobileMediaStoragePathBox").IsEffectivelyVisible
                        && Find<Control>(mobile, "MobileDirectoriesList").IsEffectivelyVisible,
                        "The media library menu must open the original storage path and directory management page.");
                }
                if (index == 4)
                {
                    await OpenMenuAsync();
                    var back = new RoutedEventArgs(TopLevel.BackRequestedEvent);
                    window.RaiseEvent(back);
                    await AssertMenuClosedAsync();
                    TestAssert.True(back.Handled && view.SelectedSectionIndex == section,
                        "Back dismisses the portrait popup before changing the page.");
                }
            }
            Tap(window, modes.ContainerFromIndex((int)HomeBrowseMode.Library)!);
            await model.HomeUpdate.WaitAsync(token);
            Layout(window);
            var picker = Find<TKCode.Arc.Select>(mobile, "MobileBrowseLayoutPicker");
            AssertTouchTarget(picker, window);
            TestAssert.Equal(SongCardLayout.Small, (picker.SelectedItem as CardLayoutOption)?.Value,
                "The library toolbar must display the saved small layout when the phone page opens.");
            TestAssert.Equal(2, model.BrowseColumns, "Small fits two cards across the tested phone widths.");
            if (window.Width == 390)
            {
                picker.SelectedItem = model.CardLayoutChoices.Single(option => option.Value == SongCardLayout.Loose);
                await model.CardLayoutSettingsUpdate;
                Layout(window);
                TestAssert.Equal(1, model.BrowseColumns, "Choosing loose directly in the library switches to one card per row.");
                picker.SelectedItem = model.CardLayoutChoices.Single(option => option.Value == SongCardLayout.Small);
                await model.CardLayoutSettingsUpdate;
                Layout(window);
                TestAssert.Equal(2, model.BrowseColumns, "Choosing small restores two cards per row immediately.");
            }
            var search = Find<Control>(mobile, "MobileSearchButton");
            AssertTouchTarget(search, window);
            Tap(window, search);
            await model.HomeUpdate;
            Layout(window);
            var input = Find<TextBox>(mobile, "MobileSearchBox");
            TestAssert.True(model.IsSearchExpanded && input.IsFocused, "Touch search must expand and focus the real input.");
            input.Text = "Local";
            await model.HomeUpdate;
            Layout(window);
            TestAssert.True(model.IsSearching && model.Tracks.Count > 0 && model.Tracks.All(track => track.Title.Contains("Local", StringComparison.Ordinal))
                && modes.SelectedIndex == (int)HomeBrowseMode.Library,
                "Phone search results must keep the library segment selected.");
            var page = Find<ArcPage>(mobile, "MobilePage");
            var keyboard = new ArcKeyboard();
            ArcPage.SetKeyboardInsetSource(mobile, keyboard);
            keyboard.Set(280, TimeSpan.Zero);
            Layout(window);
            TestAssert.Equal(280d, page.KeyboardInset, "The touch page must observe the host keyboard inset.");
            var inputOrigin = input.TranslatePoint(default, window)!.Value;
            TestAssert.True(inputOrigin.Y >= 28 && inputOrigin.Y + input.Bounds.Height <= window.ClientSize.Height - 280 + 1,
                "The focused search field must stay above the keyboard and below the safe top edge.");
            SaveFrame(window, Path.Combine(output, $"ui-arc-phone-keyboard-{window.Width:0}.png"));
            keyboard.Set(0, TimeSpan.Zero);
            Tap(window, modes.ContainerFromIndex((int)HomeBrowseMode.Library)!);
            await model.HomeUpdate;
            Layout(window);
            TestAssert.True(!model.IsSearchExpanded && model.IsLibraryMode && !input.IsFocused,
                "Tapping the selected library segment must clear the search and release the input.");
            var browser = Find<BrowseTracksView>(mobile, "MobileSongBrowser");
            var list = browser.ActiveList;
            var viewer = ViewportOf(list);
            var presenter = viewer.GetVisualDescendants().OfType<ScrollContentPresenter>()
                .Single(control => ReferenceEquals(control.TemplatedParent, viewer));
            TestAssert.True(Enum.GetValues<HomeBrowseMode>().All(mode =>
                    ScrollViewer.GetVerticalScrollBarVisibility(browser.GetResidentList(mode)) == ScrollBarVisibility.Hidden)
                && browser.FindControl<ScrollViewer>("BrowseSkeletonScroll")!.VerticalScrollBarVisibility == ScrollBarVisibility.Hidden
                && viewer.VerticalScrollBarVisibility == ScrollBarVisibility.Hidden
                && Math.Abs(presenter.Bounds.Width - viewer.Bounds.Width) <= 1
                && !viewer.GetVisualDescendants().OfType<ScrollBar>().Any(bar => bar.Orientation == Avalonia.Layout.Orientation.Vertical && bar.IsEffectivelyVisible),
                "Portrait browse pages and loading cards must share the full-width viewport without a vertical track.");
            var firstRow = list.GetVisualDescendants().OfType<SongCardRowView>().First(row => row.Bounds.Height > 0 && row.IsEffectivelyVisible);
            var firstCard = firstRow.Children[0];
            var lastCard = firstRow.Children[model.BrowseColumns - 1];
            var left = firstCard.TranslatePoint(default, presenter)!.Value.X;
            var right = presenter.Bounds.Width - lastCard.TranslatePoint(new Point(lastCard.Bounds.Width, 0), presenter)!.Value.X;
            TestAssert.True(Math.Abs(left - right) <= 1, $"The two portrait card columns must have equal outer margins. Left {left}, right {right}.");
            viewer.Offset = default;
            Layout(window);
            var scrollPoint = viewer.TranslatePoint(new Point(viewer.Bounds.Width / 2, viewer.Bounds.Height / 2), window)!.Value;
            window.MouseWheel(scrollPoint, new Vector(0, -3), RawInputModifiers.None);
            await WaitAsync(() => viewer.Offset.Y > 0, token);
            viewer.Offset = default;
            Layout(window);
            var cards = list.GetVisualDescendants().OfType<SongCard>().Where(card => card.IsEffectivelyVisible && card.Bounds.Height > 0).ToArray();
            TestAssert.True(cards.Length > 0 && cards.Length < model.CardTracks.Count, "Phone artwork must remain virtualized instead of constructing the whole library.");
            var card = cards.First(item => ((SongCardViewModel)item.DataContext!).Track.Id != model.TransportTrack?.Id && item.TranslatePoint(default, list) is { Y: >= 0 } origin && origin.Y + item.Bounds.Height <= list.Bounds.Height + 1);
            Tap(window, card);
            Layout(window);
            var sheet = Find<InterruptibleSongSheet>(mobile, "MobileTrackSheet");
            TestAssert.True(sheet.IsOpen && model.SelectedBrowseTrack is not null, "Touching a song must select it and open its actual detail sheet.");
            await sheet.SheetUpdate.WaitAsync(token);
            Layout(window);
            await AssertInspectedCoverAsync(window, mobile, model.SelectedTrack!, token);
            var likedBefore = model.IsSelectedFavorite;
            var like = Find<Control>(window, "MobileDetailLikeButton");
            var play = Find<Control>(window, "MobileDetailPlayButton");
            AssertSheetTouchTarget(like, window);
            AssertSheetTouchTarget(play, window);
            TestAssert.True(play.TranslatePoint(new Point(0, play.Bounds.Height), window)!.Value.Y <= window.ClientSize.Height - 24 + 1,
                "The detail sheet's primary action must remain above the home-indicator safe area.");
            var more = Find<Control>(window, "MobileMoreSongActions");
            var playlist = Find<Control>(window, "MobileDetailAddButton");
            AssertSheetTouchTarget(more, window);
            AssertSheetTouchTarget(playlist, window);
            var shuffledBefore = model.IsShuffle;
            TapMenuCommand(window, more, item => item.Command == model.ToggleShuffleCommand);
            await WaitAsync(() => !model.IsBusy && model.IsShuffle != shuffledBefore, token);
            var repeatBefore = model.RepeatModeText;
            TapMenuCommand(window, more, item => item.Command == model.CycleRepeatModeCommand);
            await WaitAsync(() => !model.IsBusy && model.RepeatModeText != repeatBefore, token);
            var selectedId = model.SelectedTrack!.Id;
            TapMenuCommand(window, playlist, item => item.Header?.ToString()?.StartsWith("Practice ·", StringComparison.Ordinal) == true);
            await WaitAsync(() => !model.IsBusy && model.Playlists.Single(list => list.Id == "phone-practice").TrackIds.Contains(selectedId), token);
            Tap(window, like);
            await WaitAsync(() => !model.IsBusy && model.IsSelectedFavorite != likedBefore, token);
            Layout(window);
            TestAssert.Equal("我喜欢已更新", model.Status, "A favorite change must still publish the operation notice.");
            Tap(window, play);
            await model.TransportUpdate.WaitAsync(token);
            await WaitAsync(() => model.IsPlaying, token);
            mobile.OpenTrackDetails();
            Layout(window);
            await sheet.SheetUpdate.WaitAsync(token);
            Layout(window);
            TestAssert.True(!play.IsEffectivelyVisible, "The inspected transport owner must have a single playback control in the player.");
            TestAssert.True(!Find<Control>(mobile, "MobileSongIdentity").IsEffectivelyVisible
                && !Find<Border>(mobile, "MobileDetailCover").IsEffectivelyVisible
                && Find<TextBlock>(mobile, "TransportCaptionTitle").Text == model.SelectedTrack!.Title,
                "Inspecting the loaded song keeps just the transport's title, artist and artwork.");
            AssertSheetTouchTarget(like, window);
            AssertSheetTouchTarget(Find<Control>(mobile, "MobilePlayPauseButton"), window);
            backend.SetPosition(TimeSpan.FromSeconds(16));
            await WaitAsync(() => model.PositionSeconds == 16, token);
            await HeadlessTests.CheckRenderedPlayheadAsync(window, Find<TKCode.Arc.Slider>(mobile, "MobilePlaybackTimeline"), model, backend);
            SaveFrame(window, Path.Combine(output, $"ui-arc-phone-selected-{window.Width:0}.png"));
            sheet.IsOpen = false;
            Layout(window);
            var toggle = Find<Control>(mobile, "MobilePlayPauseButton");
            AssertTouchTarget(toggle, window);
            AssertTouchTarget(Find<Control>(mobile, "MobilePreviousButton"), window);
            AssertTouchTarget(Find<Control>(mobile, "MobileNextButton"), window);
            Tap(window, toggle);
            await model.TransportUpdate.WaitAsync(token);
            await WaitAsync(() => !model.IsPlaying, token);
            await ValidateSelectedPlaybackAsync(window, mobile, model, playback, output, token);
            await ValidatePhoneSeekAsync(window, mobile, model, backend, token);
            AssertHorizontalBounds(mobile, window);

            async Task OpenMenuAsync()
            {
                Tap(window, toggleMenu);
                await WaitAsync(() => menu.IsOpen && menu.Items.OfType<TKCode.Arc.MenuEntry>().All(entry =>
                    entry.IsAttachedToVisualTree() && entry.Bounds.Height > 0), token);
                AssertCurrentMenuRow(menu, view.SelectedSectionIndex);
                AssertPlayerPosition();
            }

            async Task AssertMenuClosedAsync()
            {
                await WaitAsync(() => !menu.IsOpen, token);
                AssertPlayerPosition();
            }

            void AssertPlayerPosition()
            {
                Layout(window);
                TestAssert.Equal(restingPlayer, BoundsInWindow(player, window),
                    "Opening the floating navigation menu must not move or resize the player.");
                TestAssert.Equal(menuAnchor, BoundsInWindow(toggleMenu, window), "The phone menu anchor stays fixed across pages and popup states.");
            }
        }

        /// <summary>Checks the menu's current-page marker independently of keyboard focus.</summary>
        /// <param name="menu">The freshly opened navigation popup.</param>
        /// <param name="section">The actual active shell section index.</param>
        private static void AssertCurrentMenuRow(TKCode.Arc.MenuSurface menu, int section)
        {
            var entries = menu.Items.OfType<TKCode.Arc.MenuEntry>().ToArray();
            TestAssert.True(entries.All(entry => entry.ToggleType == TKCode.Arc.MenuEntryToggleType.Radio)
                && entries.Where(entry => entry.IsChecked).SequenceEqual(new[] { entries[section] }),
                $"Only the current section {entries[section].Header} should be marked in the navigation popup.");
            TestAssert.True(entries.All(entry => !entry.IsFocused),
                "Opening navigation should leave keyboard focus off all individual destinations until the user moves it.");
        }

        /// <summary>Starts the inspected song explicitly while an earlier queue entry is paused.</summary>
        /// <param name="window">The rendered pointer input target.</param>
        /// <param name="mobile">The active mobile view.</param>
        /// <param name="model">The shared browsing and transport presentation.</param>
        /// <param name="playback">The authoritative loaded resource and queue.</param>
        /// <param name="output">The generated screenshot directory.</param>
        /// <param name="token">Cancels a missing playback result.</param>
        /// <returns>A task representing paused-A to selected-B playback.</returns>
        private static async Task ValidateSelectedPlaybackAsync(Window window, MobileMusicView mobile, MainViewModel model,
            PlaybackService playback, string output, CancellationToken token)
        {
            var paused = playback.Snapshot.Track!;
            TestAssert.Equal(PlaybackState.Paused, playback.Snapshot.State, "The selection regression must begin with a real paused queue entry.");
            var glass = Find<PlaybackGlass>(mobile, "MobileMiniPlayer");
            var original = new Rect(glass.TranslatePoint(default, window)!.Value, glass.Bounds.Size);
            var next = model.CardTracks.First(card => card.Track.Cover?.LocalPath != paused.Cover?.LocalPath);
            var row = model.BrowseRows.Single(row => row.Tracks.Contains(next));
            var browser = Find<BrowseTracksView>(mobile, "MobileSongBrowser");
            var list = browser.ActiveList;
            list.ScrollIntoView(row);
            Layout(window);
            var target = list.GetVisualDescendants().OfType<SongCard>().Single(card => ReferenceEquals(card.DataContext, next));
            Tap(window, target);
            TestAssert.True(Find<ArcSheet>(mobile, "MobileTrackSheet").IsOpen && model.SelectedBrowseTrack?.Id == next.Track.Id,
                "Selecting another song while paused must inspect that song without resuming the earlier entry.");
            await Find<InterruptibleSongSheet>(mobile, "MobileTrackSheet").SheetUpdate.WaitAsync(token);
            await AssertInspectedCoverAsync(window, mobile, next.Track, token);
            await WaitAsync(() => glass.Artwork is not null, token);
            AssertCoverPixels(window, Find<Border>(glass, "TransportCover"), paused);
            var sheet = Find<InterruptibleSongSheet>(mobile, "MobileTrackSheet");
            TestAssert.True(original == new Rect(glass.TranslatePoint(default, window)!.Value, glass.Bounds.Size)
                && sheet.TranslatePoint(new Point(0, sheet.Bounds.Height), window)!.Value.Y <= original.Top,
                "Inspecting another song must keep the glass player inside its original slot beneath a separate sheet.");
            SaveFrame(window, Path.Combine(output, $"ui-arc-phone-other-song-{window.Width:0}.png"));
            Tap(window, Find<Control>(window, "MobileDetailPlayButton"));
            await model.TransportUpdate.WaitAsync(token);
            await WaitAsync(() => model.IsPlaying, token);
            TestAssert.True(playback.Snapshot.Track?.Id == next.Track.Id && playback.Queue.Current?.Id == next.Track.Id,
                "Play this song must load the inspected B and replace paused A as the actual resource and queue owner.");
            Find<ArcSheet>(mobile, "MobileTrackSheet").IsOpen = false;
            Layout(window);
            Tap(window, Find<Control>(mobile, "MobilePlayPauseButton"));
            await model.TransportUpdate.WaitAsync(token);
            await WaitAsync(() => !model.IsPlaying, token);
        }

        /// <summary>Checks the selected song's thumbnail, independently of the real or empty transport.</summary>
        /// <param name="window">The rendered window.</param>
        /// <param name="mobile">The active mobile view.</param>
        /// <param name="selected">The inspected fixture song.</param>
        /// <param name="token">The fixture timeout.</param>
        /// <returns>A task that completes after the inspected artwork has rendered.</returns>
        private static async Task AssertInspectedCoverAsync(Window window, MobileMusicView mobile, MusicTrack selected, CancellationToken token)
        {
            var image = Find<Image>(mobile, "MobileDetailCoverImage");
            await WaitAsync(() => image.Source is not null, token);
            Layout(window);
            var cover = Find<Border>(mobile, "MobileDetailCover");
            TestAssert.True(cover.IsEffectivelyVisible && image.IsEffectivelyVisible && cover.Bounds.Width is >= 28 and <= 44
                && cover.Bounds.Width == cover.Bounds.Height && cover.CornerRadius.TopLeft > 0 && cover.ClipToBounds,
                "The independently inspected song must show a small, rounded square cover.");
            AssertCoverPixels(window, cover, selected);
        }

        /// <summary>Checks the artwork displayed in this layer against the fixture song's distinct source PNG.</summary>
        /// <param name="window">The headless compositor's window.</param>
        /// <param name="cover">The thumbnail to sample.</param>
        /// <param name="track">The expected artwork owner.</param>
        private static void AssertCoverPixels(Window window, Control cover, MusicTrack track)
        {
            using var source = SKBitmap.Decode(track.Cover!.LocalPath!);
            using var display = HeadlessFrames.Capture(window);
            var center = cover.TranslatePoint(new Point(cover.Bounds.Width / 2, cover.Bounds.Height / 2), window)!.Value;
            var actual = display.GetPixel((int)(center.X * window.RenderScaling), (int)(center.Y * window.RenderScaling));
            var expected = source.GetPixel(0, 0);
            TestAssert.True(Math.Abs(actual.Red - expected.Red) <= 8 && Math.Abs(actual.Green - expected.Green) <= 8
                && Math.Abs(actual.Blue - expected.Blue) <= 8,
                $"{cover.Name} must paint the artwork for {track.Id}, expected {expected}, got {actual}.");
        }

        /// <summary>Preserves backend-clock, keyboard preview, pointer preview and cancellation behavior on the actual Arc phone slider.</summary>
        /// <param name="window">The rendered input window.</param>
        /// <param name="mobile">The current phone presentation.</param>
        /// <param name="model">The shared transport owner.</param>
        /// <param name="backend">The controlled native-clock substitute.</param>
        /// <param name="token">Cancels a missing transport result.</param>
        /// <returns>A task representing phone seek input checks.</returns>
        private static async Task ValidatePhoneSeekAsync(Window window, MobileMusicView mobile, MainViewModel model,
            HeadlessTests.TimelineBackend backend, CancellationToken token)
        {
            var slider = Find<TKCode.Arc.Slider>(mobile, "MobilePlaybackTimeline");
            var initialSeeks = backend.SeekCount;
            backend.SetPosition(TimeSpan.FromSeconds(20));
            await WaitAsync(() => model.PositionSeconds == 20, token);
            Layout(window);
            TestAssert.True(slider.IsEnabled && slider.Maximum == 120 && slider.Value == 20 && backend.SeekCount == initialSeeks,
                "The real phone slider must follow the loaded backend clock without creating a seek.");
            ArcTestVisuals.SliderThumb(slider).Focus();
            window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
            TestAssert.True(model.IsSeeking && backend.SeekCount == initialSeeks, "Phone keyboard navigation must preview without seeking on key-down.");
            var proposed = slider.Value;
            window.KeyReleaseQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
            await model.TransportUpdate.WaitAsync(token);
            TestAssert.True(backend.SeekCount == initialSeeks + 1 && backend.Snapshot.Position == TimeSpan.FromSeconds(proposed),
                "Phone key release must commit exactly one preview value.");
            var start = slider.TranslatePoint(new Point(slider.Bounds.Width * 0.4, slider.Bounds.Height / 2), window)!.Value;
            var end = slider.TranslatePoint(new Point(slider.Bounds.Width * 0.7, slider.Bounds.Height / 2), window)!.Value;
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            TestAssert.True(model.IsSeeking && backend.SeekCount == initialSeeks + 1, "Phone pointer motion must not flood the audio owner with seeks.");
            proposed = slider.Value;
            window.MouseUp(end, MouseButton.Left);
            await model.TransportUpdate.WaitAsync(token);
            TestAssert.True(backend.SeekCount == initialSeeks + 2 && backend.Snapshot.Position == TimeSpan.FromSeconds(proposed),
                "Phone pointer release must commit the displayed preview exactly once.");
            ArcTestVisuals.SliderThumb(slider).Focus();
            window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
            Layout(window);
            TestAssert.True(!model.IsSeeking && backend.SeekCount == initialSeeks + 2, "Escape must cancel the phone's pending keyboard seek.");
        }

        /// <summary>Keeps account and Guest choices stable while controls detach and reattach across responsive breakpoints.</summary>
        /// <param name="window">The shared rendering window.</param>
        /// <param name="view">The responsive view host.</param>
        /// <param name="model">The shared account editor owner.</param>
        /// <param name="workspace">The real local preference workspace.</param>
        /// <param name="transport">The isolated transport counting accidental authentication.</param>
        /// <param name="token">Cancels an incomplete shell transition.</param>
        /// <returns>A task representing detach and reattach ownership checks.</returns>
        private static async Task ValidateShellOwnershipAsync(Window window, MainView view, MainViewModel model,
            MusicWorkspace workspace, NoNetworkTransport transport, CancellationToken token)
        {
            foreach (var account in new string?[] { "render-account", null })
            {
                var endpoint = (await workspace.LoadSettingsAsync(token)).Endpoints.Single();
                await workspace.SelectAccountAsync(endpoint, account, token);
                await model.InitializeAsync();
                foreach (var width in new[] { 1100d, 390d, 1100d, 430d, 720d })
                {
                    window.Width = width;
                    window.Height = width < 680 ? 844 : 760;
                    view.NavigateToSection(3);
                    Layout(window);
                    await WaitAsync(() => model.EndpointCards.All(card => card.IsIdle), token);
                    TestAssert.Equal(account, (await workspace.LoadSettingsAsync(token)).Endpoints.Single().SelectedAccountId,
                        "Responsive account pickers cannot replace the saved account or Guest choice while their templates mount.");
                    TestAssert.True(view.IsMobileLayout == (width < 680), "Only the viewport chooses the active presentation.");
                }
            }

            TestAssert.Equal(0, transport.Requests, "Repeated shell transitions must not authenticate or synchronize implicitly.");
        }

        private static void AssertLandscapeFadePosition(Window window, BrowseTracksView browser, Control player, double height)
        {
            var fade = browser.FindControl<Border>("BrowseBottomFade")!;
            var fadeTop = fade.TranslatePoint(default, window)!.Value.Y;
            var playerTop = player.TranslatePoint(default, window)!.Value.Y;
            TestAssert.True(fade.Bounds.Height == height && Math.Abs(fadeTop + height - playerTop) <= 1,
                $"The {window.Width}×{window.Height} touch viewport must anchor a {height}-DIP fade to the resting playback card.");
        }

        /// <summary>Checks the phone and tablet layout policy with real shells and a single music workspace.</summary>
        private static async Task ValidateViewportAspectRatioAsync(Window window, MainViewModel model, CancellationToken token)
        {
            model.ShowLibraryModeCommand.Execute(null);
            await model.HomeUpdate.WaitAsync(token);
            var selectedSong = model.CardTracks[0].Track;
            model.SelectedTrack = selectedSong;
            var shell = new MainView(useViewportAspectRatio: true) { DataContext = model };
            window.Width = 640;
            window.Height = 320;
            window.Content = shell;
            Layout(window);
            TestAssert.True(!shell.IsMobileLayout && Find<Border>(shell, "LibraryListPanel").Bounds.Height >= 100,
                "A short phone in landscape must keep the desktop library and reserve usable scrolling space.");
            var browser = Find<BrowseTracksView>(shell, "SongBrowser");
            TestAssert.Equal(ScrollBarVisibility.Visible, ViewportOf(browser.ActiveList).VerticalScrollBarVisibility,
                "The landscape browser must retain its desktop scrollbar.");
            var menuButton = Find<SectionMenuButton>(shell, "DesktopMenuButton");
            var menu = menuButton.Menu;
            TestAssert.True(!menu.IsOpen && menuButton.IsEffectivelyVisible
                && !shell.GetVisualDescendants().Any(control => control.Name is "DesktopBrand" or "DesktopTopNavigation"),
                "Landscape must have one visible navigation hamburger and no wordmark or top navigation bar.");
            var player = Find<Control>(shell, "PlaybackBar");
            var restingPlayer = BoundsInWindow(player, window);
            var menuAnchor = BoundsInWindow(menuButton, window);
            var modesBounds = BoundsInWindow(Find<Control>(shell, "HomeModeSegments"), window);
            var searchBounds = BoundsInWindow(Find<Control>(shell, "BeginSearchButton"), window);
            TestAssert.True(menuAnchor.Left >= modesBounds.Right - 1 && menuAnchor.Right <= searchBounds.Left + 1
                && Math.Abs(menuAnchor.Center.Y - modesBounds.Center.Y) <= 1 && Math.Abs(menuAnchor.Center.Y - searchBounds.Center.Y) <= 1,
                "The landscape hamburger is on the same toolbar, between the home tabs and search.");
            await OpenLandscapeMenuAsync();
            var entries = menu.Items.OfType<TKCode.Arc.MenuEntry>().ToArray();
            TestAssert.True(entries.Select(entry => entry.Header?.ToString()).SequenceEqual(new[] { "主页", "歌单", "媒体库", "账号", "设置" }),
                "Landscape must use the same five menu destinations as portrait.");
            Tap(window, menuButton);
            await WaitAsync(() => !menu.IsOpen, token);
            Layout(window);
            TestAssert.Equal(restingPlayer, BoundsInWindow(player, window), "Closing the landscape popup must leave the player in place.");
            var pageBounds = Find<TabControl>(shell, "MainTabs").Bounds;
            TestAssert.True(player.Bounds.Height <= 80 && Math.Abs(player.Bounds.Top - pageBounds.Bottom) < 1
                && Find<Border>(shell, "LibraryListPanel").BorderThickness == default && browser.BottomFadeBrush is not null,
                "A short landscape phone must keep its list borderless and adjacent to the playback card.");
            AssertLandscapeFadePosition(window, browser, player, 12);
            foreach (var name in new[] { "PlaybackBar", "TransportButton", "PlaybackTimeline" })
            {
                var control = Find<Control>(shell, name);
                var origin = control.TranslatePoint(default, window)!.Value;
                TestAssert.True(control.IsEffectivelyVisible && control.Bounds.Width > 0 && control.Bounds.Height > 0
                    && origin.X >= -1 && origin.Y >= -1 && origin.X + control.Bounds.Width <= window.ClientSize.Width + 1
                    && origin.Y + control.Bounds.Height <= window.ClientSize.Height + 1,
                    $"The desktop {name} must stay visible inside a 640×320 landscape viewport.");
            }

            await OpenLandscapeMenuAsync();
            TapMenuEntry(entries[2]);
            await WaitAsync(() => shell.SelectedSectionIndex == 2 && !menu.IsOpen, token);
            Layout(window);
            TestAssert.True(Find<ListBox>(shell, "DirectoryList").Bounds.Height > 25
                && Find<Control>(shell, "DesktopDirectoryEditor").IsEffectivelyVisible
                && Find<Control>(shell, "MediaStoragePathBox").IsEffectivelyVisible,
                "The media library menu must open the original editable directory page in landscape.");
            await OpenLandscapeMenuAsync();
            var menuBack = new RoutedEventArgs(TopLevel.BackRequestedEvent);
            window.RaiseEvent(menuBack);
            await WaitAsync(() => !menu.IsOpen, token);
            Layout(window);
            TestAssert.True(menuBack.Handled && shell.SelectedSectionIndex == 2,
                "Back dismisses the landscape popup before changing the page.");
            var back = new RoutedEventArgs(TopLevel.BackRequestedEvent);
            window.RaiseEvent(back);
            Layout(window);
            TestAssert.True(back.Handled && shell.SelectedSectionIndex == 0,
                "Back in the mobile host's landscape shell must return to Home from the directory page.");
            await OpenLandscapeMenuAsync();
            TapMenuEntry(entries[0]);
            await WaitAsync(() => shell.SelectedSectionIndex == 0 && model.IsRecommendationsMode && !menu.IsOpen, token);
            foreach (var sectionIndex in new[] { 1, 3, 4, 0 })
            {
                await OpenLandscapeMenuAsync();
                TapMenuEntry(entries[sectionIndex]);
                await WaitAsync(() => shell.SelectedSectionIndex == sectionIndex && !menu.IsOpen, token);
            }

            await OpenLandscapeMenuAsync();
            Tap(window, menuButton);
            await WaitAsync(() => !menu.IsOpen, token);

            async Task OpenLandscapeMenuAsync()
            {
                var anchor = BoundsInWindow(menuButton, window);
                Tap(window, menuButton);
                await WaitAsync(() => menu.IsOpen && menu.Items.OfType<TKCode.Arc.MenuEntry>().All(entry =>
                    entry.IsAttachedToVisualTree() && entry.Bounds.Height > 0), token);
                Layout(window);
                AssertCurrentMenuRow(menu, shell.SelectedSectionIndex);
                TestAssert.Equal(restingPlayer, BoundsInWindow(player, window), "Opening a floating menu must leave landscape chrome in place.");
                TestAssert.Equal(anchor, BoundsInWindow(menuButton, window), "Opening the popup must keep the landscape menu anchor in place.");
            }
            window.Width = 1200;
            window.Height = 900;
            Layout(window);
            AssertLandscapeFadePosition(window, browser, player, 24);

            const int section = 3;
            shell.NavigateToSection(section);

            Control? desktop = null;
            Control? mobile = null;
            foreach (var (width, height, touch) in new[]
            {
                (640, 360, false), (360, 640, true),
                (850, 380, false), (380, 850, true),
                (1200, 900, false), (920, 1160, true),
                (920, 860, false), (920, 920, true),
                (640, 360, false)
            })
            {
                window.Width = width;
                window.Height = height;
                Layout(window);
                var dimensions = $"{width}×{height}";
                TestAssert.Equal(touch, shell.IsMobileLayout, $"The {dimensions} viewport must select its shell by aspect ratio.");
                TestAssert.Equal(section, shell.SelectedSectionIndex, $"Rotation to {dimensions} must keep the current section.");
                TestAssert.True(ReferenceEquals(model, shell.DataContext) && model.SelectedTrack?.Id == selectedSong.Id,
                    $"Rotation to {dimensions} must keep the workspace and selected song.");
                if (touch)
                {
                    var attached = shell.GetVisualDescendants().OfType<MobileMusicView>().Single();
                    mobile ??= attached;
                    TestAssert.True(ReferenceEquals(mobile, attached) && ReferenceEquals(model, attached.DataContext)
                        && attached.SelectedSectionIndex == section && attached.IsEffectivelyVisible,
                        $"The {dimensions} touch shell must restore its active section on the shared workspace.");
                }
                else
                {
                    var tabs = Find<TabControl>(shell, "MainTabs");
                    desktop ??= tabs;
                    TestAssert.True(ReferenceEquals(desktop, tabs) && ReferenceEquals(model, tabs.DataContext)
                        && tabs.SelectedIndex == section && tabs.IsEffectivelyVisible,
                        $"The {dimensions} desktop shell must restore its active section on the shared workspace.");
                }
            }

            window.Width = 710;
            window.Height = 700;
            var sideInsets = new Thickness(28, 0, 12, 0);
            shell.SetResponsiveSafeArea(sideInsets);
            Layout(window);
            var page = Find<ArcPage>(shell, "MobilePage");
            TestAssert.True(shell.IsMobileLayout && shell.Padding == default && page.SafeArea == sideInsets,
                "When side insets make the usable viewport portrait, only the mobile page owns the insets.");

            var topAndBottomInsets = new Thickness(4, 10, 4, 10);
            shell.SetResponsiveSafeArea(topAndBottomInsets);
            Layout(window);
            TestAssert.True(!shell.IsMobileLayout && shell.Padding == topAndBottomInsets
                && ReferenceEquals(desktop, Find<TabControl>(shell, "MainTabs")),
                "A native inset change can restore the same desktop shell even when the window size stays fixed.");

            var portraitStart = new MainView(useViewportAspectRatio: true) { DataContext = model };
            window.Width = 390;
            window.Height = 844;
            window.Content = portraitStart;
            Layout(window);
            model.BeginSearchCommand.Execute(null);
            const string query = "Local";
            model.SearchText = query;
            await model.HomeUpdate.WaitAsync(token);
            TestAssert.True(portraitStart.IsMobileLayout && model.IsSearching,
                "The rotation fixture must begin in portrait with an active search.");
            window.Width = 844;
            window.Height = 390;
            Layout(window);
            TestAssert.True(!portraitStart.IsMobileLayout && model.IsSearchExpanded && model.SearchText == query
                && model.IsSearching,
                $"The first landscape mount must keep the active portrait search and typed query. Touch={portraitStart.IsMobileLayout}, expanded={model.IsSearchExpanded}, query='{model.SearchText}'.");
            window.Width = 390;
            window.Height = 844;
            Layout(window);
            TestAssert.True(portraitStart.IsMobileLayout && model.IsSearching && model.SearchText == query,
                "Returning to portrait must keep the search field expanded and retain its query.");
            model.CancelSearchCommand.Execute(null);
            await model.HomeUpdate.WaitAsync(token);
        }

        /// <summary>Exercises all five pages when the app starts in portrait, including revisits and workspace retirement.</summary>
        private static async Task ValidateMobilePageReuseAsync(Window window, MainViewModel model, CancellationToken token)
        {
            model.ShowLibraryModeCommand.Execute(null);
            await model.HomeUpdate;
            window.Width = 390;
            window.Height = 844;
            var shell = new MainView(useViewportAspectRatio: true) { DataContext = model };
            window.Content = shell;
            Layout(window);
            var mobile = shell.GetVisualDescendants().OfType<MobileMusicView>().Single();
            var host = Find<MobileSectionDeck>(mobile, "MobileSectionHost");
            TestAssert.True(shell.IsMobileLayout && host.TransitionProgress == 1, "Cold mobile launch must paint home without transitioning from a blank page.");
            var browser = Find<BrowseTracksView>(mobile, "MobileSongBrowser");
            var library = browser.ActiveList;
            TestAssert.True(browser.IsBrowseWarmupAllowed, "The exposed home page must prepare resident cards.");
            var detaches = 0;
            library.DetachedFromVisualTree += (_, _) => detaches++;
            library.ScrollIntoView(library.Items.Count / 2);
            Layout(window);
            var scroller = library.GetVisualDescendants().OfType<ScrollViewer>().First();
            var scrollOffset = scroller.Offset.Y;
            TestAssert.True(scrollOffset > 0, "The library fixture must start away from the first row.");
            await WaitAsync(() => host.GetVisualDescendants().OfType<ListBox>().Any(list => list.Name == "MobilePlaylistsList"), token);
            var preparedPlaylist = Find<ListBox>(host, "MobilePlaylistsList");
            TestAssert.True(!preparedPlaylist.IsEffectivelyVisible,
                "Idle preparation must keep the next page outside the visible surface and preserve the selected tab.");
            var pages = new Control[5];
            for (var index = 0; index < pages.Length; index++)
            {
                shell.NavigateToSection(index);
                Layout(window);
                pages[index] = host.ActivePage!;
                TestAssert.True(mobile.SelectedSectionIndex == index && pages[index].IsVisible && pages[index].Bounds.Width > 0,
                    "Each touch destination must have an arranged, visible page.");
                TestAssert.Equal(index == 0, browser.IsBrowseWarmupAllowed, "Only the exposed home page can prepare offscreen cards.");
            }
            TestAssert.Equal(pages.Length, pages.Distinct().Count(), "Each section must own a distinct page.");
            TestAssert.True(ReferenceEquals(preparedPlaylist, Find<ListBox>(pages[1], "MobilePlaylistsList")),
                "The first visit must use the page that was prepared while idle.");
            for (var index = pages.Length - 2; index >= 0; index--)
            {
                shell.NavigateToSection(index);
                Layout(window);
                TestAssert.True(ReferenceEquals(host.ActivePage, pages[index]), "Revisiting a mobile section must reuse its original controls.");
            }
            await host.TransitionUpdate.WaitAsync(token);
            await WaitAsync(() => browser.IsBrowseWarmupAllowed, token);
            TestAssert.True(Math.Abs(scroller.Offset.Y - scrollOffset) < 1,
                $"Returning to the touch library must keep its reading position ({scrollOffset} to {scroller.Offset.Y}).");
            TestAssert.Equal(0, detaches, "Mobile section changes must keep prepared home cards mounted.");

            foreach (var (width, height) in new[] { (844, 390), (390, 844), (844, 390), (390, 844) })
            {
                window.Width = width;
                window.Height = height;
                Layout(window);
            }
            TestAssert.True(mobile.IsEffectivelyVisible && ReferenceEquals(host.ActivePage, pages[0])
                && ReferenceEquals(library, browser.ActiveList), "Rapid tablet rotation must reuse the prepared portrait library.");
            TestAssert.Equal(0, detaches, "Rotation must keep the portrait library attached once it has been built.");
            TestAssert.True(Math.Abs(scroller.Offset.Y - scrollOffset) < 1,
                $"Returning to the previous portrait size must preserve its scroll position ({scrollOffset} to {scroller.Offset.Y}).");

            window.Width = 844;
            window.Height = 390;
            Layout(window);
            var landscapeLibrary = Find<BrowseTracksView>(shell, "SongBrowser").ActiveList;
            landscapeLibrary.ScrollIntoView(landscapeLibrary.Items.Count / 2);
            Layout(window);
            var landscapeScroller = landscapeLibrary.GetVisualDescendants().OfType<ScrollViewer>().First();
            var landscapeOffset = landscapeScroller.Offset.Y;
            TestAssert.True(landscapeOffset > 0, "The landscape fixture must start away from the first row.");
            window.Width = 390;
            window.Height = 844;
            Layout(window);
            window.Width = 844;
            window.Height = 390;
            Layout(window);
            TestAssert.True(Math.Abs(landscapeScroller.Offset.Y - landscapeOffset) < 1,
                $"Returning to the previous landscape size must preserve its scroll position ({landscapeOffset} to {landscapeScroller.Offset.Y}).");
            window.Width = 390;
            window.Height = 844;
            Layout(window);
            var rotationDetaches = detaches;

            model.SelectedTrack = model.CardTracks[0].Track;
            var sheet = Find<InterruptibleSongSheet>(mobile, "MobileTrackSheet");
            sheet.IsOpen = true;
            await sheet.SheetUpdate.WaitAsync(token);
            TestAssert.True(browser.IsBrowseWarmupAllowed, "The compact drawer leaves the browser exposed.");
            sheet.IsExpanded = true;
            await sheet.SheetUpdate.WaitAsync(token);
            TestAssert.True(!browser.IsBrowseWarmupAllowed && sheet.ShowsExpandedContent,
                "The expanded drawer must suspend optional browser preparation.");
            sheet.IsExpanded = false;
            await sheet.SheetUpdate.WaitAsync(token);
            await WaitAsync(() => browser.IsBrowseWarmupAllowed, token);
            sheet.IsOpen = false;
            TestAssert.Equal(rotationDetaches, detaches, "Opening and collapsing the drawer must retain the already mounted library.");

            shell.DataContext = null;
            Layout(window);
            TestAssert.True(host.ActivePage is null && pages.All(page => page.DataContext is null),
                "A retired workspace must be released by every cached touch page.");
            shell.DataContext = model;
            Layout(window);
            TestAssert.True(host.ActivePage is Control home && !ReferenceEquals(home, pages[0]) && ReferenceEquals(home.DataContext, model),
                "A replacement workspace must get its own home controls.");
            var replacementBrowser = Find<BrowseTracksView>(mobile, "MobileSongBrowser");
            var replacementViewer = ViewportOf(replacementBrowser.ActiveList);
            replacementViewer.Offset = default;
            Layout(window);
            var point = replacementViewer.TranslatePoint(new Point(replacementViewer.Bounds.Width / 2, replacementViewer.Bounds.Height / 2), window)!.Value;
            using var contact = window.TouchBegin(point, RawInputModifiers.None);
            window.TouchMove(contact, point - new Vector(0, 20), RawInputModifiers.None);
            window.TouchMove(contact, point - new Vector(0, 70), RawInputModifiers.None);
            Layout(window);
            TestAssert.True(replacementViewer.Offset.Y > 0, "Dragging the portrait browser must still scroll while its vertical bar is hidden.");
            window.TouchEnd(contact, point - new Vector(0, 70), RawInputModifiers.None);
        }

        /// <summary>Seeds generated local files, metadata and a remembered nonsecret account choice.</summary>
        /// <param name="root">The explicit generated fixture directory.</param>
        /// <param name="workspace">The real local workspace.</param>
        /// <param name="token">Cancels generated local writes.</param>
        /// <returns>A task representing fixture setup.</returns>
        private static async Task SeedAsync(string root, MusicWorkspace workspace, CancellationToken token)
        {
            var settings = await workspace.LoadSettingsAsync(token);
            await workspace.SavePlaylistAsync(new MusicPlaylist { Id = "phone-favorites", Name = "Favorites", IsFavorite = true }, token);
            await workspace.SavePlaylistAsync(new MusicPlaylist { Id = "phone-practice", Name = "Practice" }, token);
            await workspace.SaveSettingsAsync(settings with
            {
                Endpoints = [new EndpointConfiguration
                {
                    Id = "render-endpoint", Name = "Render source", BaseUri = new Uri("https://render.example.invalid/api/"),
                    Accounts = [new SavedEndpointAccount { Id = "render-account", Username = "Render account" }], SelectedAccountId = "render-account"
                }]
            }, token);
            var audio = Path.Combine(root, "generated-audio.mp3");
            await File.WriteAllTextAsync(audio, "Generated playback fixture", token);
            var covers = new[] { Path.Combine(root, "teal.png"), Path.Combine(root, "coral.png") };
            var colors = new[] { new SKColor(46, 124, 146), new SKColor(223, 104, 91) };
            for (var i = 0; i < covers.Length; i++)
            {
                using var bitmap = new SKBitmap(128, 128);
                bitmap.Erase(colors[i]);
                using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                await File.WriteAllBytesAsync(covers[i], data.ToArray(), token);
            }

            var library = new SqliteLibraryRepository(Path.Combine(workspace.DataDirectory, "library.db"));
            await library.UpsertTracksAsync(Enumerable.Range(1, 80).Select(index => new MusicTrack
            {
                Id = "phone-" + index,
                Title = index % 2 == 0 ? "Local · 星の旅 " + index : "Local · A Journey Beyond the Horizon " + index,
                Artist = "Generated artist",
                Audio = new MediaResource { LocalPath = audio },
                Cover = new MediaResource { LocalPath = covers[index % 2] },
                Duration = TimeSpan.FromMinutes(2),
                AudioInfo = new AudioStreamInfo { BitrateBitsPerSecond = 320000, SampleRateHz = 44100 }
            }).ToArray(), token);
        }

        /// <summary>Finds a named realized control across template and overlay name scopes.</summary>
        /// <typeparam name="T">The expected control type.</typeparam>
        /// <param name="root">The active visual tree root.</param>
        /// <param name="name">The stable application control name.</param>
        /// <returns>The single realized named control.</returns>
        private static T Find<T>(Control root, string name) where T : Control
        {
            return root.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
        }

        /// <summary>Finds the native scroll viewer that owns a browse list's viewport.</summary>
        /// <param name="list">The browser's active list.</param>
        /// <returns>The viewer supplied by the list template.</returns>
        private static ScrollViewer ViewportOf(ListBox list) => list.GetVisualDescendants().OfType<ScrollViewer>()
            .Single(viewer => ReferenceEquals(viewer.TemplatedParent, list));

        /// <summary>Checks a visible phone action has a complete minimum-size touch region.</summary>
        /// <param name="control">The actual pointer target.</param>
        /// <param name="window">The common rendering and hit-test owner.</param>
        private static void AssertTouchTarget(Control control, Window window)
        {
            var origin = control.TranslatePoint(default, window)!.Value;
            TestAssert.True(control.IsEffectivelyVisible && control.Bounds.Width >= 44 && control.Bounds.Height >= 44
                && origin.X >= -1 && origin.Y >= -1 && origin.X + control.Bounds.Width <= window.ClientSize.Width + 1
                && origin.Y + control.Bounds.Height <= window.ClientSize.Height + 1,
                $"{control.Name} needs a visible 44-DIP touch target. Bounds {new Rect(origin, control.Bounds.Size)}, visible {control.IsEffectivelyVisible}, viewport {window.ClientSize}.");
        }

        /// <summary>Checks that the settled sheet receives input across the full 44-DIP target.</summary>
        private static void AssertSheetTouchTarget(Control button, Window window)
        {
            AssertTouchTarget(button, window);
            var center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
            foreach (var offset in new[] { new Vector(-21, 0), new Vector(21, 0), new Vector(0, -21), new Vector(0, 21) })
            {
                var hit = window.InputHitTest(center + offset) as Visual;
                TestAssert.True(hit == button || hit?.GetVisualAncestors().Contains(button) == true,
                    $"{button.Name} must receive the touch at {center + offset} in {window.ClientSize}.");
            }
        }

        /// <summary>Checks effective controls remain inside the phone width without a horizontal scroller.</summary>
        /// <param name="mobile">The active phone visual tree.</param>
        /// <param name="window">The window defining the usable width.</param>
        private static void AssertHorizontalBounds(MobileMusicView mobile, Window window)
        {
            foreach (var control in mobile.GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible
                && control.Bounds.Width > 0 && control is Button or TextBox or TKCode.Arc.Select or TKCode.Arc.Mobile.Picker))
            {
                var origin = control.TranslatePoint(default, window)!.Value;
                TestAssert.True(origin.X >= -1 && origin.X + control.Bounds.Width <= window.ClientSize.Width + 1,
                    "A phone input or action must remain within the viewport width: " + (control.Name ?? control.GetType().Name));
            }

            foreach (var card in mobile.GetVisualDescendants().OfType<SongCard>().Where(card => card.IsEffectivelyVisible && card.Bounds.Width > 0))
            {
                var origin = card.TranslatePoint(default, window)!.Value;
                TestAssert.True(origin.X >= -1 && origin.X + card.Bounds.Width <= window.ClientSize.Width + 1,
                    $"A complete phone song card must fit the viewport: {origin.X:0.##}+{card.Bounds.Width:0.##} within {window.ClientSize.Width:0.##}.");
                var pane = card.FindControl<Grid>("CardInformationPane")!;
                var paneOrigin = pane.TranslatePoint(default, card)!.Value;
                TestAssert.True(Math.Abs(paneOrigin.X - card.Bounds.Width / 2) <= 2
                    && Math.Abs(pane.Bounds.Width - card.Bounds.Width / 2) <= 2
                    && paneOrigin.X + pane.Bounds.Width <= card.Bounds.Width + 1,
                    $"Artwork and metadata must fill equal complete card halves: card={card.Bounds}, information={paneOrigin}/{pane.Bounds}.");
                foreach (var text in pane.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible && !string.IsNullOrEmpty(text.Text)))
                {
                    var textOrigin = text.TranslatePoint(default, pane)!.Value;
                    TestAssert.True(textOrigin.X >= -1 && textOrigin.X + text.Bounds.Width <= pane.Bounds.Width + 1,
                        $"Song title and metadata must fit the phone information panel: {text.Text} at {textOrigin.X:0.##}+{text.Bounds.Width:0.##} within {pane.Bounds.Width:0.##}.");
                }
            }
        }

        /// <summary>Opens the sheet action and taps a real row in its popup root.</summary>
        private static void TapMenuCommand(Window window, Control trigger, Func<TKCode.Arc.MenuEntry, bool> match)
        {
            Tap(window, trigger);
            var menu = MusicContextMenus.GetOpenMenu(trigger)!;
            TapMenuEntry(menu.Items.OfType<TKCode.Arc.MenuEntry>().Single(match));
            Layout(window);
        }

        private static Rect BoundsInWindow(Control control, Window window) =>
            new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);

        private static void TapMenuEntry(TKCode.Arc.MenuEntry entry)
        {
            var popup = TopLevel.GetTopLevel(entry)!;
            var point = entry.TranslatePoint(new Point(entry.Bounds.Width / 2, entry.Bounds.Height / 2), popup)!.Value;
            popup.MouseDown(point, MouseButton.Left);
            popup.MouseUp(point, MouseButton.Left);
        }

        /// <summary>Sends an actual left-button tap to a realized control's visual center.</summary>
        /// <param name="window">The headless input target.</param>
        /// <param name="control">The rendered control being exercised.</param>
        private static void Tap(Window window, Control control)
        {
            var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Layout(window);
        }

        /// <summary>Runs queued bindings and real layout before assertions and input.</summary>
        /// <param name="window">The rendered window.</param>
        private static void Layout(Window window)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }

        /// <summary>Waits for observed asynchronous user-action state while continuing the UI dispatcher.</summary>
        /// <param name="condition">The required visible result.</param>
        /// <param name="token">Cancels a missing result.</param>
        /// <returns>A task representing the observed result.</returns>
        private static async Task WaitAsync(Func<bool> condition, CancellationToken token)
        {
            while (!condition())
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(5, token);
            }

            Dispatcher.UIThread.RunJobs();
        }

        /// <summary>Saves an actual rendered Arc frame for independent visual review.</summary>
        /// <param name="window">The rendered window.</param>
        /// <param name="path">The ignored diagnostic image destination.</param>
        private static void SaveFrame(Window window, string path)
        {
            Layout(window);
            using var bitmap = new RenderTargetBitmap(new PixelSize((int)Math.Round(window.Width * window.RenderScaling), (int)Math.Round(window.Height * window.RenderScaling)),
                new Vector(96 * window.RenderScaling, 96 * window.RenderScaling));
            bitmap.Render(window);
            bitmap.Save(path, PngBitmapEncoderOptions.Default);
        }

        /// <summary>Rejects accidental network traffic from local responsive rendering and input checks.</summary>
        private sealed class NoNetworkTransport : HttpMessageHandler
        {
            /// <summary>Gets the number of attempted requests.</summary>
            public int Requests { get; private set; }
            /// <inheritdoc />
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Requests++;
                throw new InvalidOperationException("Responsive local fixtures cannot contact a server.");
            }
        }

        /// <summary>Rejects accidental operating-system credential reads during visual account restoration.</summary>
        private sealed class NoCredentials : ICredentialStore
        {
            /// <inheritdoc />
            public Task<string?> ReadAsync(string key, CancellationToken cancellationToken = default)
            {
                throw new InvalidOperationException("Responsive fixtures cannot read credentials.");
            }
            /// <inheritdoc />
            public Task WriteAsync(string key, string secret, CancellationToken cancellationToken = default)
            {
                throw new InvalidOperationException("Responsive fixtures cannot store credentials.");
            }
            /// <inheritdoc />
            public Task DeleteAsync(string key, CancellationToken cancellationToken = default)
            {
                throw new InvalidOperationException("Responsive fixtures cannot remove credentials.");
            }
        }
    }
}
