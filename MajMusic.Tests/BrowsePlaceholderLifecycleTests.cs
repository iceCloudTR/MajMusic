#nullable enable

using System.Net;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MajMusic.Core.Models;
using MajMusic.Core.Playback;
using MajMusic.Presentation.Commands;
using MajMusic.Presentation.Theme;
using MajMusic.Presentation.ViewModels;
using MajMusic.Presentation.Views;
using SkiaSharp;
using TKCode.Arc;
using TKCode.Arc.Motion;

namespace MajMusic.Tests
{
    /// <summary>Checks the transition from pending songs to current content or an actionable empty page.</summary>
    internal static class BrowsePlaceholderLifecycleTests
    {
        /// <summary>Exercises slow, rejected and empty targets, retained refresh snapshots and superseded requests using actual frames.</summary>
        /// <returns>A task representing the rendered placeholder lifecycle.</returns>
        public static async Task RunAsync()
        {
            await using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessFullMotionTestApplication));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await session.Dispatch<bool>(async () =>
            {
                var clock = new ManualFrameClock();
                using var installed = clock.Install();
                await ValidateLifecycleAsync(clock, timeout.Token);
                await ValidateCatalogEmptyActionsAsync(clock, timeout.Token);
                await ValidateRevokedRecommendationAsync(timeout.Token);
                return true;
            }, timeout.Token);
        }

        /// <summary>Observes the real browser through the same home-mode actions used by desktop navigation.</summary>
        /// <param name="clock">The production Arc frame source.</param>
        /// <param name="token">Cancels a stalled fixture.</param>
        /// <returns>A task representing completed lifecycle and pixel assertions.</returns>
        private static async Task ValidateLifecycleAsync(ManualFrameClock clock, CancellationToken token)
        {
            var root = Path.Combine(Path.GetTempPath(), "MajMusic-placeholder-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var redPath = Path.Combine(root, "old-red.png");
            var greenPath = Path.Combine(root, "ready-green.png");
            WriteCover(redPath, new SKColor(230, 24, 36));
            WriteCover(greenPath, new SKColor(24, 190, 60));
            var first = Endpoint("placeholder-a", "Alice");
            var second = Endpoint("placeholder-b", "Bob");
            var workspace = new LibraryExperienceTests.ExperienceWorkspace
            {
                Settings = new AppSettings { ActiveEndpointId = first.Id, Endpoints = [first, second] },
                ResolveCoverOverride = (track, _) => Task.FromResult(track.Cover?.LocalPath)
            };
            foreach (var endpoint in new[] { first, second })
            {
                workspace.Sessions[endpoint.Id] = new EndpointSession { EndpointId = endpoint.Id, Username = endpoint.Accounts[0].Username, IsLoggedIn = true };
            }

            workspace.Library.AddRange(Enumerable.Range(0, 24).Select(index => Track("local-" + index, redPath)));
            await using var model = new MainViewModel(workspace, new PlaybackService(new UnavailablePlaybackBackend()));
            var view = new MainView { DataContext = model };
            var window = new Window { Content = view, Width = 1100, Height = 760 };
            var pending = new TaskCompletionSource<IReadOnlyList<MusicTrack>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var obsolete = new TaskCompletionSource<IReadOnlyList<MusicTrack>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var refresh = new TaskCompletionSource<IReadOnlyList<MusicTrack>>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                await model.InitializeAsync();
                model.ShowLibraryModeCommand.Execute(null);
                await model.HomeUpdate.WaitAsync(token);
                window.Show();
                window.SetRenderScaling(1.25);
                await AdvanceAsync(clock, window, 500, token);
                await model.BrowsePreloadUpdate.WaitAsync(token);
                var browser = view.GetVisualDescendants().OfType<BrowseTracksView>().Single();
                var list = browser.GetResidentList(HomeBrowseMode.Recommendations);
                var overlay = browser.FindControl<Grid>("BrowseSkeletonPresentation")!;
                var skeleton = browser.FindControl<BrowseSkeletonView>("BrowseSkeletonSurface")!;
                TestAssert.True(CountColor(window, browser, true) > 500, "The source fixture must actually paint old red artwork before navigation.");
                model.OnlineEnabled = true;
                await model.AutomaticLogin.WaitAsync(token);
                workspace.RecommendationOverride = (_, _, _) => pending.Task;
                TapMode(window, view, 0);
                var update = model.HomeUpdate;
                for (var frame = 0; frame < 12; frame++)
                {
                    await AdvanceAsync(clock, window, 36, token);
                    AssertPlaceholder(model, browser, overlay, skeleton, list);
                    TestAssert.Equal(0, CountColor(window, browser, true, true), "The visible incoming placeholder pane cannot expose old red cover fragments during its horizontal transition.");
                }

                Save(window, "ui-browse-placeholder-pending.png");
                pending.TrySetException(new HttpRequestException("Generated source rejection.", null, HttpStatusCode.Forbidden));
                await update.WaitAsync(token);
                await AdvanceAsync(clock, window, 600, token);
                AssertEmpty(model, browser, "推荐加载失败", "重试", model.RecommendationsCommand);
                TestAssert.Equal(0, CountColor(window, browser, true), "A rejected target must release its skeleton without exposing the outgoing library's covers.");
                Save(window, "ui-browse-placeholder-rejected.png");

                workspace.RecommendationOverride = (_, _, _) => Task.FromResult<IReadOnlyList<MusicTrack>>([]);
                var rejectedAttempts = workspace.RecommendationRequests.Count;
                TapEmptyAction(window, browser);
                await WaitUntilAsync(() => workspace.RecommendationRequests.Count > rejectedAttempts && model.IsIdle, clock, window, token);
                AssertEmpty(model, browser, "暂时没有推荐歌曲", "刷新推荐", model.RecommendationsCommand);

                var ready = Enumerable.Range(0, 8).Select(index => Track("ready-" + index, greenPath, first)).ToArray();
                workspace.RecommendationOverride = (_, _, _) => Task.FromResult<IReadOnlyList<MusicTrack>>(ready);
                var started = workspace.RecommendationRequests.Count;
                TapEmptyAction(window, browser);
                await WaitUntilAsync(() => workspace.RecommendationRequests.Count > started && model.CardTracks.Count == ready.Length, clock, window, token);
                await model.RecommendationBatchUpdate.WaitAsync(token);
                await AdvanceAsync(clock, window, 450, token);
                TestAssert.True(!model.IsBrowsePlaceholderVisible && list.IsVisible && skeleton.PlaceholderCount == 0
                    && CountColor(window, browser, false) > 500, "Only a complete real current-target snapshot may replace the persistent placeholders.");

                var refreshStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                workspace.RecommendationOverride = (_, _, _) =>
                {
                    refreshStarted.TrySetResult();
                    return refresh.Task;
                };
                model.RecommendationsCommand.Execute(null);
                await WaitUntilAsync(() => refreshStarted.Task.IsCompleted, clock, window, token);
                await AdvanceAsync(clock, window, 450, token);
                TestAssert.True(!model.IsBrowsePlaceholderVisible && list.IsVisible && skeleton.PlaceholderCount == 0,
                    "Refreshing the same populated target must retain its existing cards without a placeholder flash.");
                refresh.TrySetException(new HttpRequestException("Generated refresh rejection.", null, HttpStatusCode.Forbidden));
                await model.RecommendationBatchUpdate.WaitAsync(token);
                await AdvanceAsync(clock, window, 100, token);
                TestAssert.True(model.CardTracks.Select(card => card.Track.Id).SequenceEqual(ready.Select(track => track.Id))
                    && !model.IsBrowsePlaceholderVisible && !browser.FindControl<Grid>("BrowseEmptyPresentation")!.IsVisible
                    && list.IsVisible && CountColor(window, browser, false) > 500,
                    "A failed same-account refresh must leave the original songs and artwork on screen.");

                workspace.RecommendationOverride = (_, _, _) => obsolete.Task;
                model.SelectedEndpointProfile = model.EndpointProfiles.Single(profile => profile.Configuration.Id == second.Id);
                var superseded = model.HomeUpdate;
                await AdvanceAsync(clock, window, 120, token);
                AssertPlaceholder(model, browser, overlay, skeleton, list);
                TestAssert.Equal(0, CountColor(window, browser, false, true), "Another account's incoming placeholder pane cannot reveal the previous account's green artwork.");
                TapMode(window, view, 2);
                for (var frame = 0; frame < 6; frame++)
                {
                    await AdvanceAsync(clock, window, 24, token);
                    TestAssert.Equal(0, CountColor(window, browser, false, true),
                        "The incoming library pane cannot contain the previous recommendation account's covers during a rapid return.");
                }

                await AdvanceAsync(clock, window, 450, token);
                await model.HomeUpdate.WaitAsync(token);
                obsolete.TrySetResult([Track("late-other-owner", greenPath, second)]);
                await superseded.WaitAsync(token);
                await AdvanceAsync(clock, window, 450, token);
                TestAssert.True(model.IsLibraryMode && !model.IsBrowsePlaceholderVisible && browser.ActiveList.IsVisible && skeleton.PlaceholderCount == 0,
                    "An old recommendation request finishing after navigation cannot restore its placeholders or replace the library.");
                TestAssert.Equal(0, CountColor(window, browser, false), "A settled library viewport cannot retain obsolete recommendation artwork.");

                model.SelectedEndpointProfile = model.EndpointProfiles.Single(profile => profile.Configuration.Id == first.Id);
                model.ShowRecommendationsModeCommand.Execute(null);
                await SettleHomeAsync(model, clock, window, token);
                TestAssert.True(model.Tracks.Select(track => track.Id).SequenceEqual(ready.Select(track => track.Id)),
                    "Returning to the original account must restore its own successful snapshot.");
                workspace.RecommendationOverride = (_, _, _) => Task.FromResult<IReadOnlyList<MusicTrack>>([]);
                model.RecommendationsCommand.Execute(null);
                await WaitUntilAsync(() => model.IsIdle && model.RecommendationTotalCount == 0, clock, window, token);
                AssertEmpty(model, browser, "暂时没有推荐歌曲", "刷新推荐", model.RecommendationsCommand);
            }
            finally
            {
                pending.TrySetResult([]);
                obsolete.TrySetResult([]);
                refresh.TrySetResult([]);
                window.Close();
                await model.DisposeAsync();
                var parent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (!Path.GetFullPath(root).StartsWith(parent, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(root).StartsWith("MajMusic-placeholder-", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("Refusing to remove files outside the generated placeholder fixture.");
                }

                Directory.Delete(root, true);
            }
        }

        /// <summary>Exercises the real empty-page buttons across a desktop-to-phone resize and out-of-order searches.</summary>
        private static async Task ValidateCatalogEmptyActionsAsync(ManualFrameClock clock, CancellationToken token)
        {
            var workspace = new LibraryExperienceTests.ExperienceWorkspace();
            var playlist = new MusicPlaylist { Id = "empty-practice", Name = "Practice", TrackIds = [] };
            workspace.LocalPlaylists.Add(playlist.Id, playlist);
            await using var model = new MainViewModel(workspace, new PlaybackService(new UnavailablePlaybackBackend()));
            await model.InitializeAsync();
            var view = new MainView { DataContext = model };
            var window = new Window { Content = view, Width = 1100, Height = 760 };
            var obsolete = new TaskCompletionSource<IReadOnlyList<MusicTrack>>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                window.Show();
                await AdvanceAsync(clock, window, 420, token);
                var browser = view.GetVisualDescendants().OfType<BrowseTracksView>().Single();
                AssertEmpty(model, browser, "当前为离线模式", "去曲库", model.ShowLibraryModeCommand);
                model.OnlineEnabled = true;
                AssertEmpty(model, browser, "登录接入点后可查看推荐", "去曲库", model.ShowLibraryModeCommand);
                model.OnlineEnabled = false;
                TapEmptyAction(window, browser);
                var surface = browser.FindControl<MusicSurfaceHost>("BrowseSurfaceTransition")!;
                TestAssert.True(surface.HasSnapshot && surface.TransitionProgress == 0,
                    "Leaving the offline prompt must retain its painted frame while the next page slides in.");
                await SettleHomeAsync(model, clock, window, token);
                AssertEmpty(model, browser, "曲库里还没有歌曲", "添加音乐目录", model.NewDirectoryCommand);

                window.Width = 390;
                window.Height = 844;
                await AdvanceAsync(clock, window, 450, token);
                browser = view.GetVisualDescendants().OfType<BrowseTracksView>().Single();
                AssertEmpty(model, browser, "曲库里还没有歌曲", "添加音乐目录", model.NewDirectoryCommand);
                model.DirectoryPath = "old-directory-draft";
                TapEmptyAction(window, browser);
                await WaitUntilAsync(() => view.SelectedSectionIndex == 2, clock, window, token);
                TestAssert.True(model.DirectoryPath.Length == 0 && model.SelectedDirectoryKind.Kind == LocalDirectoryKind.MusicLibrary,
                    "Adding a music directory must open the existing directory editor with a fresh music-library draft.");
                view.NavigateToSection(0);
                await AdvanceAsync(clock, window, 450, token);
                browser = view.GetVisualDescendants().OfType<BrowseTracksView>().Single();
                model.SelectedHomePlaylist = model.Playlists.Single(item => item.Id == playlist.Id);
                await SettleHomeAsync(model, clock, window, token);
                AssertEmpty(model, browser, "这个歌单里还没有可显示的歌曲", "去曲库", model.ShowLibraryModeCommand);

                var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var match = new MusicTrack { Id = "one-match", Title = "One match", Audio = new MediaResource() };
                workspace.SearchOverride = (query, _) =>
                {
                    if (query == "slow")
                    {
                        started.TrySetResult();
                        return obsolete.Task;
                    }
                    if (query == "broken")
                    {
                        return Task.FromException<IReadOnlyList<MusicTrack>>(new IOException("Current query failed."));
                    }
                    return Task.FromResult<IReadOnlyList<MusicTrack>>(query == "match" ? [match] : []);
                };
                model.BeginSearchCommand.Execute(null);
                model.SearchText = "match";
                await SettleHomeAsync(model, clock, window, token);
                TestAssert.Equal(match.Id, model.Tracks.Single().Id, "The first search must publish its own song.");
                model.SearchText = "slow";
                TestAssert.True(browser.ActiveList.IsVisible && !model.IsBrowsePlaceholderVisible && model.Tracks.Single().Id == match.Id,
                    "Typing must keep the last rendered frame until the debounced query actually starts.");
                await WaitUntilAsync(() => started.Task.IsCompleted, clock, window, token);
                var superseded = model.HomeUpdate;
                TestAssert.True(model.IsBrowsePlaceholderVisible && model.CardTracks.Count == 0 && !browser.ActiveList.IsVisible,
                    "An outstanding query must hide the previous query's rows and disable their actions.");
                model.SearchText = "missing";
                await SettleHomeAsync(model, clock, window, token);
                AssertEmpty(model, browser, "没有找到匹配的歌曲", "清除搜索", model.CancelSearchCommand);
                var status = model.Status;
                obsolete.TrySetException(new IOException("Superseded query failed."));
                await superseded.WaitAsync(token);
                TestAssert.Equal(status, model.Status, "A late rejection may not publish an error for a different query.");
                AssertEmpty(model, browser, "没有找到匹配的歌曲", "清除搜索", model.CancelSearchCommand);

                model.SearchText = "broken";
                await SettleHomeAsync(model, clock, window, token);
                AssertEmpty(model, browser, "歌曲列表读取失败", "重试", model.SearchCommand);
                workspace.SearchOverride = null;
                TapEmptyAction(window, browser);
                await WaitUntilAsync(() => model.IsIdle && model.GetBrowseEmptyPrompt()?.Action == model.CancelSearchCommand, clock, window, token);
                TapEmptyAction(window, browser);
                await SettleHomeAsync(model, clock, window, token);
                AssertEmpty(model, browser, "曲库里还没有歌曲", "添加音乐目录", model.NewDirectoryCommand);
                TestAssert.True(model.SearchText.Length == 0 && !model.IsSearchExpanded, "Clearing the search must restore the unfiltered library.");
            }
            finally
            {
                obsolete.TrySetResult([]);
                window.Close();
            }
        }

        /// <summary>Re-enables the same source after an offline switch and checks late failures against a second account.</summary>
        private static async Task ValidateRevokedRecommendationAsync(CancellationToken token)
        {
            var first = Endpoint("revoked", "Alice");
            var second = Endpoint(first.Id, "Bob");
            var workspace = new LibraryExperienceTests.ExperienceWorkspace
            {
                Settings = new AppSettings { OnlineEnabled = true, ActiveEndpointId = first.Id, Endpoints = [first] }
            };
            workspace.Sessions[first.Id] = new EndpointSession { EndpointId = first.Id, Username = "Alice", IsLoggedIn = true };
            var revoked = new TaskCompletionSource<IReadOnlyList<MusicTrack>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var replaced = new TaskCompletionSource<IReadOnlyList<MusicTrack>>(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var model = new MainViewModel(workspace, new PlaybackService(new UnavailablePlaybackBackend()));
            try
            {
                await model.InitializeAsync();
                workspace.RecommendationOverride = (_, _, _) => revoked.Task;
                var firstRead = model.EnsureHomeRecommendationsAsync();
                TestAssert.True(model.IsBrowseLoading && model.IsBrowsePlaceholderVisible, "A directly requested first page must show pending work.");
                model.OnlineEnabled = false;
                TestAssert.True(!model.IsBrowseLoading && !model.IsBrowsePlaceholderVisible && model.GetBrowseEmptyPrompt()?.Action == model.ShowLibraryModeCommand,
                    "Going offline must immediately release the skeleton even for a provider that ignores cancellation.");
                model.OnlineEnabled = true;
                workspace.RecommendationOverride = (_, _, _) => replaced.Task;
                var secondRead = model.EnsureHomeRecommendationsAsync();
                TestAssert.Equal(2, workspace.RecommendationRequests.Count, "Reconnecting must not join an already revoked request for the same account.");
                revoked.TrySetException(new IOException("Late offline rejection."));
                await firstRead.WaitAsync(token);
                TestAssert.True(model.IsBrowsePlaceholderVisible && model.GetBrowseEmptyPrompt() is null, "The revoked request cannot settle its replacement.");

                await model.OnlineSettingsUpdate.WaitAsync(token);
                var session = new EndpointSession { EndpointId = second.Id, Username = "Bob", IsLoggedIn = true };
                workspace.Settings = workspace.Settings with { Endpoints = [second] };
                workspace.Sessions[second.Id] = session;
                workspace.RecommendationOverride = (_, _, _) => Task.FromResult<IReadOnlyList<MusicTrack>>([]);
                model.SelectedEndpointProfile = new EndpointProfile(second, session);
                await model.HomeUpdate.WaitAsync(token);
                replaced.TrySetResult([new MusicTrack { Id = "private-a", Title = "Alice only", Audio = new MediaResource() }]);
                await secondRead.WaitAsync(token);
                TestAssert.True(model.RecommendationTotalCount == 0 && model.CardTracks.Count == 0 && !model.IsBrowsePlaceholderVisible
                    && model.GetBrowseEmptyPrompt()?.Title == "暂时没有推荐歌曲",
                    "A canceled account's successful response cannot replace the other user's empty feed on the very same endpoint.");
            }
            finally
            {
                revoked.TrySetResult([]);
                replaced.TrySetResult([]);
            }
        }

        /// <summary>Checks the visible message, the bound action and the complete retirement of loading controls.</summary>
        private static void AssertEmpty(MainViewModel model, BrowseTracksView browser, string title, string label, AsyncCommand command)
        {
            var panel = browser.FindControl<Grid>("BrowseEmptyPresentation")!;
            var action = browser.FindControl<TKCode.Arc.Button>("BrowseEmptyAction")!;
            TestAssert.True(panel.IsEffectivelyVisible && !model.IsBrowseLoading && !model.IsBrowsePlaceholderVisible && model.CardTracks.Count == 0
                && !browser.FindControl<Grid>("BrowseSkeletonPresentation")!.IsVisible
                && browser.FindControl<BrowseSkeletonView>("BrowseSkeletonSurface")!.PlaceholderCount == 0,
                $"A settled '{title}' page must show its prompt and release every visible placeholder.");
            TestAssert.True(browser.FindControl<TextBlock>("BrowseEmptyTitle")!.Text == title && Equals(action.Content, label)
                && ReferenceEquals(command, action.Command) && action.IsEffectivelyEnabled,
                $"The '{title}' page must offer the enabled '{label}' action.");
        }

        /// <summary>Activates the real empty-state action through pointer input.</summary>
        private static void TapEmptyAction(Window window, BrowseTracksView browser)
        {
            var action = browser.FindControl<TKCode.Arc.Button>("BrowseEmptyAction")!;
            var point = action.TranslatePoint(new Point(action.Bounds.Width / 2, action.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }

        /// <summary>Advances actual frames while navigation or a debounced query waits for the current surface.</summary>
        private static async Task SettleHomeAsync(MainViewModel model, ManualFrameClock clock, Window window, CancellationToken token)
        {
            var update = model.HomeUpdate;
            var browser = window.GetVisualDescendants().OfType<BrowseTracksView>().Single();
            var surface = browser.FindControl<MusicSurfaceHost>("BrowseSurfaceTransition")!;
            await WaitUntilAsync(() => update.IsCompleted && browser.ResidentTransitionUpdate.IsCompleted && surface.TransitionUpdate.IsCompleted,
                clock, window, token);
            await update.WaitAsync(token);
            await AdvanceAsync(clock, window, 24, token);
        }

        /// <summary>Checks the actual full-viewport placeholder surface independently of pending network work.</summary>
        /// <param name="model">The current shared presentation.</param>
        /// <param name="browser">The fixed browsing rectangle.</param>
        /// <param name="overlay">The complete incoming placeholder pane inside the translated card host.</param>
        /// <param name="skeleton">The bounded placeholder panel.</param>
        /// <param name="list">The old interactive card tree.</param>
        private static void AssertPlaceholder(MainViewModel model, BrowseTracksView browser, Grid overlay, BrowseSkeletonView skeleton, ListBox list)
        {
            TestAssert.True(model.IsBrowsePlaceholderVisible && overlay.IsEffectivelyVisible && browser.FindControl<Grid>("BrowseSurface")!.Background is not null
                && skeleton.PlaceholderCount > 0 && !list.IsVisible && overlay.RenderTransform is null,
                "An incomplete target must retain a complete placeholder pane on an opaque incoming surface while its old interactive cards remain hidden.");
            TestAssert.True(Math.Abs(overlay.Bounds.Width - browser.Bounds.Width) < 1 && Math.Abs(overlay.Bounds.Height - browser.Bounds.Height) < 1,
                "The placeholder must cover the entire existing browser viewport rather than only its first columns.");
        }

        /// <summary>Counts distinctive old or ready artwork in the actual composited browsing viewport.</summary>
        /// <param name="window">The real rendering owner.</param>
        /// <param name="browser">The browser region to inspect.</param>
        /// <param name="red">Whether to detect obsolete red covers rather than ready green covers.</param>
        /// <param name="incomingOnly">Whether to inspect only the actual visible incoming pane, allowing the outgoing page to slide away normally.</param>
        /// <returns>The number of matching pixels inside the browser.</returns>
        private static int CountColor(Window window, BrowseTracksView browser, bool red, bool incomingOnly = false)
        {
            using var frame = window.CaptureRenderedFrame()!;
            using var stream = new MemoryStream();
            frame.Save(stream, PngBitmapEncoderOptions.Default);
            using var pixels = SKBitmap.Decode(stream.ToArray());
            var origin = browser.TranslatePoint(default, window)!.Value;
            var scale = window.RenderScaling;
            var offset = incomingOnly ? browser.FindControl<MusicSurfaceHost>("BrowseSurfaceTransition")!.IncomingOffset : 0;
            var left = Math.Max(origin.X, origin.X + offset);
            var right = Math.Min(origin.X + browser.Bounds.Width, origin.X + browser.Bounds.Width + offset);
            var count = 0;
            for (var y = (int)Math.Ceiling(origin.Y * scale); y < (int)Math.Floor((origin.Y + browser.Bounds.Height) * scale); y++)
            {
                for (var x = (int)Math.Ceiling(left * scale); x < (int)Math.Floor(right * scale); x++)
                {
                    var color = pixels.GetPixel(x, y);
                    if (red ? color.Red > 180 && color.Green < 100 && color.Blue < 100 : color.Green > 150 && color.Red < 100 && color.Blue < 140)
                    {
                        count++;
                    }
                }
            }

            return count;
        }

        /// <summary>Creates complete synthetic song metadata with generated artwork and no native playback.</summary>
        /// <param name="id">The deterministic entry identity.</param>
        /// <param name="path">The generated image path.</param>
        /// <param name="endpoint">The optional source owner.</param>
        /// <returns>The complete fixture song.</returns>
        private static MusicTrack Track(string id, string path, EndpointConfiguration? endpoint = null)
        {
            return new MusicTrack
            {
                Id = id,
                Title = id,
                SourceId = endpoint?.Id ?? "local",
                EndpointId = endpoint?.Id,
                RemoteId = endpoint is null ? null : id,
                Audio = new MediaResource(),
                Cover = new MediaResource { LocalPath = path },
                Duration = TimeSpan.FromMinutes(3),
                AudioInfo = new AudioStreamInfo { BitrateBitsPerSecond = 320000 }
            };
        }

        /// <summary>Creates a synthetic selected account without reading any credentials.</summary>
        /// <param name="id">The source slot identity.</param>
        /// <param name="username">The synthetic session label.</param>
        /// <returns>The saved fake endpoint.</returns>
        private static EndpointConfiguration Endpoint(string id, string username)
        {
            return new EndpointConfiguration
            {
                Id = id,
                Name = id,
                BaseUri = new Uri("https://" + id + ".example.invalid/api/"),
                Accounts = [new SavedEndpointAccount { Id = id + "-account", Username = username }],
                SelectedAccountId = id + "-account"
            };
        }

        /// <summary>Creates bounded real artwork for pixel-level old-content detection.</summary>
        /// <param name="path">The generated image destination.</param>
        /// <param name="color">The opaque fixture color.</param>
        private static void WriteCover(string path, SKColor color)
        {
            using var bitmap = new SKBitmap(64, 64);
            bitmap.Erase(color);
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(path, data.ToArray());
        }

        /// <summary>Selects a real segmented mode option using pointer input.</summary>
        /// <param name="window">The input owner.</param>
        /// <param name="view">The shared desktop shell.</param>
        /// <param name="index">The target mode index.</param>
        private static void TapMode(Window window, MainView view, int index)
        {
            var selector = view.FindControl<SegmentedControl>("HomeModeSegments")!;
            var option = (Control)selector.ContainerFromIndex(index)!;
            var point = option.TranslatePoint(new Point(option.Bounds.Width / 2, option.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }

        /// <summary>Waits for a controlled operation while continuing real layout and motion.</summary>
        /// <param name="ready">The operation boundary to observe.</param>
        /// <param name="clock">The production Arc clock.</param>
        /// <param name="window">The current rendering owner.</param>
        /// <param name="token">Cancels a stalled fixture.</param>
        /// <returns>A task representing the completed wait.</returns>
        private static async Task WaitUntilAsync(Func<bool> ready, ManualFrameClock clock, Window window, CancellationToken token)
        {
            while (!ready())
            {
                await AdvanceAsync(clock, window, 24, token);
            }
        }

        /// <summary>Advances Arc and the actual compositor without using an implementation-specific timer.</summary>
        /// <param name="clock">The production Arc clock.</param>
        /// <param name="window">The rendering owner.</param>
        /// <param name="milliseconds">The observation period.</param>
        /// <param name="token">Cancels a stalled fixture.</param>
        /// <returns>A task representing all rendered frames.</returns>
        private static async Task AdvanceAsync(ManualFrameClock clock, Window window, int milliseconds, CancellationToken token)
        {
            for (var elapsed = 0; elapsed < milliseconds; elapsed += 12)
            {
                clock.Advance(TimeSpan.FromMilliseconds(12), TimeSpan.FromMilliseconds(4));
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(1, token);
            }
        }

        /// <summary>Saves a real intermediate frame under the ignored work directory.</summary>
        /// <param name="window">The current rendering owner.</param>
        /// <param name="name">The generated screenshot filename.</param>
        private static void Save(Window window, string name)
        {
            var output = Path.Combine(Environment.CurrentDirectory, ".work");
            Directory.CreateDirectory(output);
            using var frame = window.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(output, name), PngBitmapEncoderOptions.Default);
        }
    }
}
