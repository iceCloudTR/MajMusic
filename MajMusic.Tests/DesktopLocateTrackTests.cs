#nullable enable

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MajMusic.Core.Models;
using MajMusic.Core.Playback;
using MajMusic.Presentation.ViewModels;
using MajMusic.Presentation.Views;

namespace MajMusic.Tests
{
    /// <summary>Exercises the desktop transport's locate entry with real input, virtual rows and controlled playback.</summary>
    internal static class DesktopLocateTrackTests
    {
        public static async Task RunAsync()
        {
            await using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestApplication));
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            await session.Dispatch<bool>(async () =>
            {
                await CheckLocateAsync(deadline.Token);
                return true;
            }, deadline.Token);
        }

        private static async Task CheckLocateAsync(CancellationToken token)
        {
            var endpoint = new EndpointConfiguration { Id = "station", Name = "Station", BaseUri = new Uri("https://station.example.invalid/") };
            var workspace = new LibraryExperienceTests.ExperienceWorkspace
            {
                Settings = new AppSettings { OnlineEnabled = true, ActiveEndpointId = endpoint.Id, Endpoints = [endpoint] }
            };
            workspace.Sessions[endpoint.Id] = new EndpointSession { EndpointId = endpoint.Id, Username = "Player", IsLoggedIn = true };
            var songs = Enumerable.Range(0, 120).Select(i => new MusicTrack
            {
                Id = $"chart-{i}", Title = $"练习 {i:D3}", Artist = "Artist", SourceId = "shared-server", EndpointId = endpoint.Id,
                RemoteId = $"chart-{i}", Revision = "revision-1", Audio = new MediaResource { LocalPath = "fixture.audio" }
            }).ToArray();
            var target = songs[^1];
            var other = songs[0];
            workspace.Library.AddRange(songs);
            var playlist = new MusicPlaylist { Id = "practice", Name = "练习歌单", TrackIds = [other.Id, target.Id] };
            workspace.LocalPlaylists[playlist.Id] = playlist;
            workspace.Recommendations[(endpoint.Id, 0)] = songs[..50];
            workspace.Recommendations[(endpoint.Id, 1)] = [target];
            var backend = new LibraryExperienceTests.ExperienceBackend();
            var audioReady = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var playback = new PlaybackService(backend, resolveAudioPath: (track, ct) => track.Id == "pending-audio"
                ? audioReady.Task.WaitAsync(ct) : workspace.ResolveAudioAsync(track, false, ct));
            await using var owner = new MainViewModel(workspace, playback);
            await owner.InitializeAsync();
            await owner.EnsureHomeRecommendationsAsync().WaitAsync(token);
            var view = new MainView { DataContext = owner };
            var window = new Window { Content = view, Width = 1100, Height = 760 };
            try
            {
                window.Show();
                Pump(window);
                var button = view.FindControl<Button>("LocatePlaybackButton")!;
                var browser = view.FindControl<BrowseTracksView>("SongBrowser")!;
                TestAssert.True(!button.IsEnabled, "An empty transport has no song to locate.");
                await playback.SetQueueAsync([target, other], cancellationToken: token);
                await playback.SeekAsync(TimeSpan.FromSeconds(37), token);
                var queue = playback.Queue.Tracks;
                await UntilAsync(window, () => button.IsEnabled && AutomationProperties.GetName(button)?.Contains(target.Title) == true, token);

                // The current page excludes the song, but the same account already supplied its second page.
                var feedRequests = workspace.RecommendationRequests.Count;
                await ActivateAsync(window, view, button, keyboard: false, token);
                TestAssert.True(owner.IsRecommendationsMode && owner.RecommendationPageNumber == 2 && workspace.RecommendationRequests.Count == feedRequests,
                    "Finding another cached recommendation page must retain the account and use the existing feed.");
                AssertRevealed(window, browser, owner, target);

                owner.SelectedHomePlaylist = owner.Playlists.Single(item => item.Id == playlist.Id);
                await UntilAsync(window, () => owner.IsPlaylistsMode && !owner.IsBrowseLoading && owner.Tracks.Count == 2, token);
                owner.SelectedTrack = other;
                await ActivateAsync(window, view, button, keyboard: false, token);
                TestAssert.Equal(playlist.Id, owner.SelectedHomePlaylist?.Id, "A hit must preserve the current playlist.");
                AssertRevealed(window, browser, owner, target);

                owner.BeginSearchCommand.Execute(null);
                owner.SearchText = "练习";
                await UntilAsync(window, () => owner.IsSearching && !owner.IsBrowseLoading && owner.Tracks.Count == songs.Length, token);
                owner.SelectedTrack = other;
                view.NavigateToSection(4);
                Pump(window);
                await ActivateAsync(window, view, button, keyboard: true, token);
                TestAssert.True(view.SelectedSectionIndex == 0 && owner.IsSearching && owner.SearchText == "练习",
                    "Enter from Settings must return to the matching search without replacing the query.");
                AssertRevealed(window, browser, owner, target);

                TestAssert.True(playback.Snapshot.State == PlaybackState.Playing && playback.Snapshot.Position == TimeSpan.FromSeconds(37),
                    "Locating the playing song preserves the backend clock.");
                await playback.PauseAsync(token);
                owner.SearchText = other.Title;
                await UntilAsync(window, () => !owner.IsBrowseLoading && owner.Tracks.Count == 1, token);
                owner.SelectedTrack = other;
                await ActivateAsync(window, view, button, keyboard: false, token);
                TestAssert.True(owner.IsLibraryMode && !owner.IsSearchExpanded, "A search miss with a confirmed indexed song opens the whole library.");
                AssertRevealed(window, browser, owner, target);
                TestAssert.True(backend.OpenCount == 1 && ReferenceEquals(queue, playback.Queue.Tracks) && playback.Queue.Current == target
                    && playback.Snapshot.State == PlaybackState.Paused && playback.Snapshot.Position == TimeSpan.FromSeconds(37),
                    "Every locate preserves the loaded audio, queue owner and exact playhead.");

                owner.SelectedTrack = other;
                await CheckPendingQueryAsync(window, view, button, owner, workspace, other, target, token);
                owner.IsSongChartPreviewSelected = true;
                Pump(window);
                TestAssert.True(!button.IsEnabled, "The chart owns its transport while it is selected.");
                Tap(window, button);
                TestAssert.True(owner.IsSongChartPreviewSelected && Matches(owner.SelectedTrack, other), "The playback bar cannot exit or retarget a chart.");
                owner.IsSongChartPreviewSelected = false;

                await CheckCanceledReadsAsync(window, view, owner, workspace, playback, button, other, target, token);

                // A playing revision that is no longer indexed must not match a same-id card from another endpoint or revision.
                foreach (var missing in new[] { target with { EndpointId = "another-station", Title = "已移除的接入点" }, target with { Revision = "retired", Title = "旧版本" } })
                {
                    await playback.PlayAsync(missing, token);
                    await UntilAsync(window, () => button.IsEnabled && owner.PlaybackTrack == missing, token);
                    owner.SelectedTrack = other;
                    view.NavigateToSection(4);
                    await ActivateAsync(window, view, button, keyboard: true, token);
                    TestAssert.True(view.SelectedSectionIndex == 4 && owner.SearchText == other.Title && Matches(owner.SelectedTrack, other)
                        && owner.Status.Contains(missing.Title) && owner.Status.Contains("找不到") && playback.Snapshot.Track == missing,
                        "A missing exact identity must preserve the current section, query, selection and playback and report the miss.");
                }

                var pending = playback.PlayAsync(target with { Id = "pending-audio" }, token);
                try
                {
                    await UntilAsync(window, () => playback.Snapshot.State == PlaybackState.Loading && !button.IsEnabled, token);
                    Tap(window, button);
                    TestAssert.True(view.SelectedSectionIndex == 4 && Matches(owner.SelectedTrack, other),
                        "While replacement audio loads the previous transport label cannot navigate.");
                }
                finally
                {
                    audioReady.TrySetResult("fixture.audio");
                    await pending.WaitAsync(token);
                }
            }
            finally
            {
                window.Close();
            }
        }

        /// <summary>A click during search waits for that query to publish before attempting a library fallback.</summary>
        private static async Task CheckPendingQueryAsync(Window window, MainView view, Button button, MainViewModel owner,
            LibraryExperienceTests.ExperienceWorkspace workspace, MusicTrack other, MusicTrack target, CancellationToken token)
        {
            var queryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var results = new TaskCompletionSource<IReadOnlyList<MusicTrack>>(TaskCreationOptions.RunContinuationsAsynchronously);
            workspace.SearchOverride = (query, ct) =>
            {
                if (query == "读取中")
                {
                    queryStarted.TrySetResult();
                    return results.Task.WaitAsync(ct);
                }
                return Task.FromResult<IReadOnlyList<MusicTrack>>(workspace.Library.ToArray());
            };
            try
            {
                owner.BeginSearchCommand.Execute(null);
                owner.SearchText = "读取中";
                await queryStarted.Task.WaitAsync(token);
                Tap(window, button);
                TestAssert.True(!view.LocatePlaybackUpdate.IsCompleted && Matches(owner.SelectedTrack, other), "Loading rows must never be selected.");
                results.TrySetResult([target]);
                await UntilAsync(window, () => view.LocatePlaybackUpdate.IsCompleted && Matches(owner.SelectedTrack, target), token);
                TestAssert.True(owner.IsSearching && owner.SearchText == "读取中", "The incoming matching search must be preserved.");
            }
            finally
            {
                workspace.SearchOverride = null;
                results.TrySetResult([]);
            }
            owner.SelectedTrack = other;
        }

        /// <summary>Finishes a stale local read after a track switch, a section change, or detachment of the wide shell.</summary>
        private static async Task CheckCanceledReadsAsync(Window window, MainView view, MainViewModel owner,
            LibraryExperienceTests.ExperienceWorkspace workspace, PlaybackService playback, Button button, MusicTrack other, MusicTrack target,
            CancellationToken token)
        {
            owner.BeginSearchCommand.Execute(null);
            owner.SearchText = other.Title;
            await UntilAsync(window, () => owner.IsSearching && !owner.IsBrowseLoading && owner.Tracks.Count == 1, token);
            owner.SelectedTrack = other;
            foreach (var interrupt in new[] { "track", "section", "narrow" })
            {
                await playback.PlayAsync(target, token);
                await UntilAsync(window, () => button.IsEnabled && owner.PlaybackTrack == target, token);
                var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
                var release = new TaskCompletionSource<IReadOnlyList<MusicTrack>>(TaskCreationOptions.RunContinuationsAsynchronously);
                workspace.SearchOverride = (query, ct) =>
                {
                    if (query is not null)
                    {
                        return Task.FromResult<IReadOnlyList<MusicTrack>>([other]);
                    }
                    entered.TrySetResult(ct);
                    return release.Task;
                };
                var section = view.SelectedSectionIndex;
                try
                {
                    Tap(window, button);
                    var readToken = await entered.Task.WaitAsync(token);
                    if (interrupt == "track")
                    {
                        await playback.PlayAsync(target with { EndpointId = "other-endpoint" }, token);
                    }
                    else if (interrupt == "section")
                    {
                        section = 4;
                        view.NavigateToSection(section);
                    }
                    else
                    {
                        window.Width = 390;
                    }
                    await UntilAsync(window, () => readToken.IsCancellationRequested, token);
                }
                finally
                {
                    workspace.SearchOverride = null;
                    release.TrySetResult(workspace.Library.ToArray());
                }
                await view.LocatePlaybackUpdate.WaitAsync(token);
                Pump(window);
                TestAssert.True(Matches(owner.SelectedTrack, other) && owner.IsSearching && owner.SearchText == other.Title && view.SelectedSectionIndex == section,
                    "Late catalog work must not move focus, selection or navigation after " + interrupt);
                window.Width = 1100;
                view.NavigateToSection(0);
                await UntilAsync(window, () => !view.IsMobileLayout && button.IsEffectivelyVisible, token);
            }
        }

        private static void AssertRevealed(Window window, BrowseTracksView browser, MainViewModel owner, MusicTrack target)
        {
            Pump(window);
            var list = browser.ActiveList;
            var index = owner.GetBrowseCardIndex(owner.SelectedBrowseCard);
            TestAssert.True(Matches(owner.SelectedTrack, target)
                && index >= 0 && !owner.IsSongChartPreviewSelected && !owner.IsSongDetailsExpanded,
                "Only the requested playable version should be inspected in the browser.");
            var row = index / owner.BrowseColumns;
            var container = list.ContainerFromIndex(row);
            TestAssert.True(ReferenceEquals(list.SelectedItem, owner.BrowseRows[row]) && container is not null
                && container.TranslatePoint(default, list) is { } top && top.Y < list.Bounds.Height && top.Y + container.Bounds.Height > 0,
                "The selected virtual row must actually intersect the visible list viewport.");
        }

        private static bool Matches(MusicTrack? actual, MusicTrack expected) => actual is not null
            && (actual.Id, actual.SourceId, actual.EndpointId, actual.Revision) == (expected.Id, expected.SourceId, expected.EndpointId, expected.Revision);

        private static async Task ActivateAsync(Window window, MainView view, Button button, bool keyboard, CancellationToken token)
        {
            if (keyboard)
            {
                TestAssert.True(button.Focus(NavigationMethod.Tab), "The transport title must take keyboard focus.");
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            }
            else
            {
                Tap(window, button);
            }
            await UntilAsync(window, () => view.LocatePlaybackUpdate.IsCompleted, token);
            await view.LocatePlaybackUpdate;
        }

        private static void Tap(Window window, Control control)
        {
            var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Pump(window);
        }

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
    }
}
