#nullable enable

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading.Channels;
using MajMusic.Core.Abstractions;
using MajMusic.Core.Models;
using MajMusic.Core.Playback;
using MajMusic.Infrastructure.Preview;
using MajMusic.Presentation.ViewModels;

namespace MajMusic.Tests
{
    internal static class MajViewSessionTests
    {
        public static async Task RunAsync()
        {
            var audio = Enumerable.Range(0, 120).Select(value => (byte)value).ToArray();
            const string maidata = "&title=Fixture\n&inote_2=(120){4}1,2,E\n&inote_5=(120){4}8,7,E\n";
            var assets = new ChartPreviewAssets(maidata, "granted-track", null, "granted-video",
                [new(2, "6"), new(5, "12+")]);
            var loader = MajViewRuntime.Files.Single(file => file.Name == "Build.loader.js");
            var loaderBytes = new byte[loader.Length];
            Array.Fill(loaderBytes, (byte)42);
            var runtime = new MajViewRuntime("unused", _ => new PackageAssetStream(loaderBytes));
            await using var preview = new MajViewPreviewSession(runtime, "题目 <script>", assets,
                (path, _) => Task.FromResult<Stream>(path is "granted-track" or "granted-video"
                    ? new MemoryStream(audio, false) : throw new FileNotFoundException()));
            using var handler = new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false };
            using var client = new HttpClient(handler) { BaseAddress = preview.Address, Timeout = TimeSpan.FromSeconds(5) };
            TestAssert.True(preview.Address.IsLoopback, "The viewer must bind only to the loopback interface.");
            TestAssert.Equal(maidata, await client.GetStringAsync("chart"), "Unity must receive the complete original chart text.");
            using var cachedTrack = await client.GetAsync("track");
            var cache = cachedTrack.Headers.CacheControl;
            TestAssert.True(cache?.Private == true && cache.Extensions.Any(item => string.Equals(item.Name, "immutable", StringComparison.OrdinalIgnoreCase)) && cache.MaxAge == TimeSpan.FromMinutes(3),
                "A same-session difficulty reload must be able to reuse its immutable song media.");
            var index = await client.GetStringAsync("");
            foreach (var asset in new[] { "tempo-worklet.js", "track-audio.js" })
            {
                using var script = await client.GetAsync(asset);
                TestAssert.True(index.Contains($"src=\"{asset}\"", StringComparison.Ordinal) && script.IsSuccessStatusCode
                    && script.Content.Headers.ContentType?.MediaType == "application/javascript" && script.Content.Headers.ContentLength > 0,
                    $"The embedded preview must load {asset} from its own session on both platforms.");
            }
            using var renderer = await client.GetAsync("runtime/Build.loader.js");
            TestAssert.True(renderer.Content.Headers.ContentLength == loaderBytes.Length
                && (await renderer.Content.ReadAsByteArrayAsync()).SequenceEqual(loaderBytes),
                "Unity must receive the renderer bytes and length even when the package asset does not support seeking.");
            using var metadata = JsonDocument.Parse(await client.GetStringAsync("song.json"));
            TestAssert.Equal(MajViewRuntime.EmbeddedViewport, metadata.RootElement.GetProperty("embeddedViewport").GetBoolean(),
                "The viewer must receive the viewport mode of the packaged renderer.");
            TestAssert.True(metadata.RootElement.GetProperty("difficulties").EnumerateArray()
                .Select(level => level.GetProperty("number").GetInt32()).SequenceEqual([2, 5]),
                "The browser must receive the real sparse difficulty numbers.");
            using var range = new HttpRequestMessage(HttpMethod.Get, "video.mp4");
            range.Headers.Range = new RangeHeaderValue(50, 59);
            using var video = await client.SendAsync(range);
            TestAssert.True(video.StatusCode == HttpStatusCode.PartialContent && video.Content.Headers.ContentRange?.Length == audio.Length
                && (await video.Content.ReadAsByteArrayAsync()).SequenceEqual(audio[50..60]),
                "Video seeks must return exactly the requested byte interval.");
            using var unknown = await client.GetAsync("runtime/anything-else");
            TestAssert.Equal(HttpStatusCode.NotFound, unknown.StatusCode, "Only declared routes may expose files.");
            using var foreign = await client.GetAsync(new Uri(preview.Address, "/other-session/track"));
            TestAssert.Equal(HttpStatusCode.NotFound, foreign.StatusCode, "Another session token must not expose the song.");
            var intent = new ChartIntent(3, 1, 1, 4.25, false, new ChartPracticeOptions(), 0.75, true);
            preview.SetIntent(intent);
            using var command = JsonDocument.Parse(await client.GetStringAsync("transport?g=3&ack=-1"));
            TestAssert.Equal(4.25, command.RootElement.GetProperty("position").GetDouble(), "The document must receive the absolute seek target.");
            using var staleRequest = await client.GetAsync("transport?g=2&ack=1");
            TestAssert.Equal(HttpStatusCode.Gone, staleRequest.StatusCode, "A replaced difficulty must not control the current clock.");
            var clockReceived = new TaskCompletionSource<ChartFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
            preview.FrameReceived += frame => clockReceived.TrySetResult(frame);
            var waiting = client.GetAsync("transport?g=3&ack=1&time=4.25&len=20&play=0");
            var frame = await clockReceived.Task.WaitAsync(TimeSpan.FromSeconds(2));
            TestAssert.Equal(4.25, frame.Position, "The parked renderer must report its exact clock.");
            preview.SetIntent(intent with { Revision = 2, Playing = true });
            using var resumed = await waiting;
            TestAssert.Equal(HttpStatusCode.OK, resumed.StatusCode, "Native play must immediately wake a sleeping chart.");
            using var malformed = await client.PostAsync("notes?g=3&len=20", new StringContent("[[1],[],[],[],[-7]]"));
            TestAssert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode, "Malformed analysis must not enter the UI.");
            ChartNoteTimeline? timeline = null;
            preview.FrameReceived += update => timeline = update.Notes;
            using var analysis = await client.PostAsync("notes?g=3&len=20", new StringContent("[[5001,5000,5000],[],[6250],[],[]]"));
            TestAssert.True(analysis.StatusCode == HttpStatusCode.NoContent && timeline is not null &&
                timeline.Totals.SequenceEqual([3, 0, 1, 0, 0, 0]) && timeline.Density.Count == 768 && timeline.Density.Sum() == 4
                && timeline.CountAt(0, 5) == 2 && timeline.CountAt(0, 4.999) == 0 && timeline.CountAt(0, 5.002) == 3,
                "Simultaneous judgements and nearby notes in one density bin must have independently seekable, exact counts.");
            using var close = await client.PostAsync("closed", null);
            TestAssert.Equal(HttpStatusCode.NoContent, close.StatusCode, "Normal page close must acknowledge session removal.");
            await preview.DisposeAsync();
            await TestAssert.ThrowsAsync<HttpRequestException>(async () => await client.GetAsync("chart"));
            await ValidatePlaybackHandoffAsync();
            await ValidateDefaultPreviewNavigationAsync();
            await ValidatePreviewTimeoutAsync();
            await ValidateFirstChartAsync();
            await ValidatePendingChartClockAsync();
            await ValidateScrubCoalescingAsync();
            await ValidateScrubRetryDisposalAsync();
            await ValidatePracticeTransitionsAsync();
            await ValidatePracticeSettingsEditsAsync();
        }

        private static async Task ValidateDefaultPreviewNavigationAsync()
        {
            var levels = new TaskCompletionSource<IReadOnlyList<ChartPreviewDifficulty>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var workspace = new PreviewWorkspace { DifficultyRead = levels.Task };
            await using var model = new MainViewModel(workspace, new PlaybackService(new LibraryExperienceTests.ExperienceBackend()), static work => work());
            await model.InitializeAsync();
            var track = new MusicTrack { Id = "sparse", Title = "Sparse slots", Audio = new() { LocalPath = "song.mp3" } };
            model.SelectedTrack = track;
            var firstOpen = TestAssert.ExecuteAsync(model.OpenExpandedSongDetailsCommand);
            TestAssert.True(model.IsSongChartPreviewSelected && model.IsSongDetailsExpanded && model.SelectedMajViewDifficulty == 0,
                "Entering details reveals the preview while its real difficulties are being read.");
            await TestAssert.ExecuteAsync(model.ShowSongCommentsCommand);
            levels.SetResult([new(5, "12+"), new(2, "5")]);
            await firstOpen;
            TestAssert.True(!model.IsSongChartPreviewSelected && workspace.Created == 0,
                "A delayed difficulty read must not reopen the preview after choosing comments.");

            model.IsSongDetailsExpanded = false;
            await TestAssert.ExecuteAsync(model.OpenExpandedSongDetailsCommand);
            TestAssert.True(model.SelectedMajViewDifficulty == 5 && workspace.Pending.Intent is { Playing: false },
                "Opening a local chart with sparse, unordered slots selects the highest playable slot without starting it.");
            await model.SelectMajViewDifficultyAsync(2);
            await TestAssert.ExecuteAsync(model.CloseExpandedSongDetailsCommand);
            await TestAssert.ExecuteAsync(model.OpenExpandedSongDetailsCommand);
            TestAssert.Equal(5, model.SelectedMajViewDifficulty, "Reopening the same song resets a previous manual difficulty.");

            model.IsSongDetailsExpanded = false;
            workspace.DifficultyRead = Task.FromException<IReadOnlyList<ChartPreviewDifficulty>>(new IOException());
            model.SelectedTrack = track with { Id = "unavailable" };
            await TestAssert.ExecuteAsync(model.OpenExpandedSongDetailsCommand);
            TestAssert.True(model.CanRetryMajView && model.SelectedMajViewDifficulty == 0, "An unavailable chart can retry its difficulty read.");
            workspace.DifficultyRead = Task.FromResult<IReadOnlyList<ChartPreviewDifficulty>>([]);
            await model.OpenDefaultMajViewAsync();
            TestAssert.True(!model.CanRetryMajView && model.MajViewAddress is null && model.MajViewStatus == "没有可预览的难度",
                "An empty chart leaves an empty preview without selecting a nonexistent slot.");

            model.IsSongDetailsExpanded = false;
            model.SelectedTrack = track;
            var staleRead = new TaskCompletionSource<IReadOnlyList<ChartPreviewDifficulty>>(TaskCreationOptions.RunContinuationsAsynchronously);
            workspace.DifficultyRead = staleRead.Task;
            var stale = model.OpenDefaultMajViewAsync();
            model.IsSongDetailsExpanded = false;
            var freshRead = new TaskCompletionSource<IReadOnlyList<ChartPreviewDifficulty>>(TaskCreationOptions.RunContinuationsAsynchronously);
            workspace.DifficultyRead = freshRead.Task;
            var fresh = model.OpenDefaultMajViewAsync();
            staleRead.SetResult([new(2, "5")]);
            await stale;
            TestAssert.True(!model.CanRetryMajView && model.SelectedMajViewDifficulty == 0 && model.MajViewStatus == "正在读取难度",
                "A superseded lookup must not flash a failure over the reopened chart.");
            freshRead.SetResult([new(3, "8")]);
            await fresh;
            TestAssert.Equal(3, model.SelectedMajViewDifficulty, "The reopened details use only their current difficulty lookup.");
        }

        private static async Task ValidatePreviewTimeoutAsync()
        {
            var workspace = new PreviewWorkspace
            {
                Ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
            };
            workspace.Ready.SetException(new TimeoutException("The test audio stopped sending bytes."));
            await using var model = new MainViewModel(workspace, new PlaybackService(new LibraryExperienceTests.ExperienceBackend()), static work => work());
            await model.InitializeAsync();
            model.SelectedTrack = new MusicTrack { Id = "stalled-preview", Title = "Stalled preview", Audio = new() { LocalPath = "song.mp3" } };

            await model.OpenDefaultMajViewAsync();

            TestAssert.True(model.CanRetryMajView && model.MajViewAddress is null && model.MajViewStatus == "谱面或音轨下载超时，请重试",
                "A media deadline must leave a retryable timeout instead of a permanent loading preview.");
            workspace.Ready = null;
            await model.OpenDefaultMajViewAsync();

            TestAssert.True(!model.CanRetryMajView && model.MajViewAddress is not null && model.MajViewStatus.Length == 0,
                "The same chart must open successfully once its media is available again.");
        }

        private static async Task ValidateScrubCoalescingAsync()
        {
            var workspace = new PreviewWorkspace();
            var track = new MusicTrack { Id = "scrub-test", Title = "Preview scrub", Audio = new() { LocalPath = "music" } };
            var playback = new PlaybackService(new LibraryExperienceTests.ExperienceBackend(), resolveAudioPath: (_, _) => Task.FromResult("music"));
            await using var model = new MainViewModel(workspace, playback, static work => work());
            await model.InitializeAsync();
            model.SelectedTrack = track;
            model.IsSongDetailsExpanded = true;
            await model.EnsureMajViewDifficultiesAsync();
            await model.SelectMajViewDifficultyAsync(2);
            var session = workspace.Pending;
            var initial = session.Intent!;
            session.Report(new(initial.Generation, initial.Revision, 14, 120, true));

            var settled = new TaskCompletionSource<ChartIntent>(TaskCreationOptions.RunContinuationsAsynchronously);
            session.IntentChanged += intent =>
            {
                if (intent.Position == 35.135 && !intent.Playing)
                {
                    settled.TrySetResult(intent);
                }
            };

            TestAssert.True(model.BeginSeek(), "The chart must allow a scrub while playing.");
            var paused = session.Intent!;
            TestAssert.True(!paused.Playing && paused.SeekRevision == initial.SeekRevision,
                "Starting the gesture pauses the renderer without rebuilding its note window.");
            foreach (var seconds in new[] { 19d, 25d, 35.135 })
            {
                model.PositionSeconds = seconds;
                TestAssert.Equal(seconds, model.TimelineCursor.Seconds, "The local timeline must move immediately for each pointer update.");
                TestAssert.Equal(paused, session.Intent, "Moving the pointer must leave the renderer parked until the gesture settles.");
            }
            session.Report(new(paused.Generation, paused.Revision, 14, 120, true));
            TestAssert.True(!model.IsPlaying && model.TimelineCursor.Seconds == 35.135, "A late clock report must leave the local scrub and pause intact.");

            var idlePreview = await settled.Task.WaitAsync(TimeSpan.FromSeconds(3));
            TestAssert.Equal(paused.SeekRevision + 1, idlePreview.SeekRevision, "The renderer must seek only once after movement settles.");
            session.Report(new(idlePreview.Generation, idlePreview.Revision, 35.134998, 120, false));
            await model.CommitSeekAsync();
            TestAssert.True(!model.IsPlaying && session.Intent is { Position: 35.135, Playing: false }
                && session.Intent.SeekRevision == idlePreview.SeekRevision,
                "Releasing at the settled position leaves playback paused without rebuilding the same frame.");
            model.TogglePlayPauseCommand.Execute(null);
            TestAssert.True(session.Intent is { Position: 35.135, Playing: true }
                && session.Intent.SeekRevision == idlePreview.SeekRevision, "Play resumes the settled chart position.");

            TestAssert.True(model.BeginSeek(), "A following quick scrub must begin at the committed position.");
            model.PositionSeconds = 60;
            await model.CommitSeekAsync();
            var quickCommit = session.Intent!;
            TestAssert.True(quickCommit is { Position: 60, Playing: false } && quickCommit.SeekRevision == idlePreview.SeekRevision + 1,
                "Releasing a moving thumb must commit the final position immediately and remain paused.");
            await Task.Delay(250);
            TestAssert.Equal(quickCommit, session.Intent, "An idle preview scheduled by a completed gesture must never write another seek.");

            model.TogglePlayPauseCommand.Execute(null);
            TestAssert.True(model.BeginSeek(), "A canceled scrub can own the timeline again.");
            model.PositionSeconds = 75;
            model.CancelSeek();
            TestAssert.True(session.Intent is { Position: 60, Playing: false } && session.Intent.SeekRevision == quickCommit.SeekRevision,
                "Canceling before the renderer moves restores the original position and keeps the chart paused.");
        }

        private static async Task ValidateScrubRetryDisposalAsync()
        {
            var workspace = new PreviewWorkspace();
            var playback = new PlaybackService(new LibraryExperienceTests.ExperienceBackend(), resolveAudioPath: (_, _) => Task.FromResult("music"));
            var callbacks = Channel.CreateUnbounded<Action>();
            var holdCallbacks = false;
            await using var model = new MainViewModel(workspace, playback, callback =>
            {
                if (Volatile.Read(ref holdCallbacks))
                {
                    callbacks.Writer.TryWrite(callback);
                }
                else
                {
                    callback();
                }
            });
            await model.InitializeAsync();
            model.SelectedTrack = new MusicTrack { Id = "scrub-retry", Title = "Scrub retry", Audio = new() { LocalPath = "music" } };
            model.IsSongDetailsExpanded = true;
            await model.EnsureMajViewDifficultiesAsync();
            await model.SelectMajViewDifficultyAsync(2);
            var session = workspace.Pending;
            var initial = session.Intent!;
            session.Report(new(initial.Generation, initial.Revision, 14, 120, true));

            Volatile.Write(ref holdCallbacks, true);
            TestAssert.True(model.BeginSeek(), "The loaded chart can start a scrub.");
            model.PositionSeconds = 19;
            var idleCheck = await NextCallbackAsync();
            var paused = session.Intent;
            model.PositionSeconds = 30;
            idleCheck();
            TestAssert.Equal(paused, session.Intent, "Movement before a delayed idle check must postpone the preview.");
            var retry = await NextCallbackAsync();

            model.CancelSeek();
            TestAssert.True(model.BeginSeek(), "A new gesture can replace the waiting scrub retry.");
            model.PositionSeconds = 42;
            var current = session.Intent;
            retry();
            TestAssert.Equal(current, session.Intent, "An old retry cannot preview a new gesture.");

            var queuedAtClose = await NextCallbackAsync();
            await model.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
            queuedAtClose();
            TestAssert.Equal(current, session.Intent, "A timer callback held by the dispatcher must not delay or revive a closed preview.");

            Task<Action> NextCallbackAsync() => callbacks.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        }

        private static async Task ValidatePendingChartClockAsync()
        {
            var workspace = new PreviewWorkspace();
            var song = new MusicTrack { Id = "one-minute-in", Title = "Parked at 1:02", Audio = new() { LocalPath = "audio" } };
            var playback = new PlaybackService(new LibraryExperienceTests.ExperienceBackend(), resolveAudioPath: (_, _) => Task.FromResult("audio"));
            await using var model = new MainViewModel(workspace, playback, static work => work());
            await model.InitializeAsync();
            model.SelectedTrack = song;
            model.IsSongDetailsExpanded = true;
            await model.EnsureMajViewDifficultiesAsync();
            await playback.SetQueueAsync([song]);
            await playback.SeekAsync(TimeSpan.FromSeconds(62));
            workspace.Ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var opening = model.SelectMajViewDifficultyAsync(2);
            TestAssert.True(model.DurationSeconds == 120 && model.PositionSeconds == 62 && model.DurationText == "02:00" && model.BeginSeek(),
                "Session preparation must keep the song's real seek range and clock, even before there is a renderer.");
            model.PositionSeconds = 75;
            await model.CommitSeekAsync();
            workspace.Ready.SetResult();
            await opening;
            TestAssert.Equal(75d, workspace.Pending.Intent!.Position, "The mounted document must start at the seek queued during preparation.");
            TestAssert.True(model.BeginSeek(), "Loading WebGL must still accept seeks.");
            model.PositionSeconds = 90;
            await model.CommitSeekAsync();
            var latest = workspace.Pending.Intent!;
            workspace.Pending.Report(new(latest.Generation, latest.Revision - 1, 75, 120, false));
            TestAssert.True(model.PositionSeconds == 90 && model.DurationSeconds == 120, "A late clock cannot undo a loading-time seek.");
            var notes = ChartNoteTimeline.Create([[1000, 10000], [90000], [], [2000], []], 120)!;
            workspace.Pending.Report(new(latest.Generation, -1, 0, 120, false, Notes: notes));
            workspace.Pending.Report(new(latest.Generation, latest.Revision, 90, 120, false));
            TestAssert.True(model.PassedNotes.SequenceEqual([2, 1, 0, 0, 1, 0]) && model.ChartNotes.Contains("HOLD 1/1"), "The legend must include the exact cursor and totals.");
            TestAssert.True(model.BeginSeek(), "A second drag must take ownership of the cursor.");
            model.PositionSeconds = 1;
            TestAssert.True(model.PassedNotes.SequenceEqual([1, 0, 0, 0, 0, 0]), "Dragging backwards must update counts before the renderer round trip.");
            await model.CommitSeekAsync();

            var other = song with { Id = "different" };
            model.SelectedTrack = other;
            await model.EnsureMajViewDifficultiesAsync();
            workspace.Pending = new PreviewSession();
            await model.SelectMajViewDifficultyAsync(2);
            TestAssert.True(model.IsChartDurationPending && !model.CanSeek && model.PositionSeconds == 0 && model.DurationText == "--:--",
                "An unrelated song with unknown duration must get a neutral loading rail, never the parked song's range or progress.");
        }

        /// <summary>Follows one clock through a difficulty reload, a delayed native seek, and navigation during a drag.</summary>
        private static async Task ValidatePracticeTransitionsAsync()
        {
            var workspace = new PreviewWorkspace();
            var track = new MusicTrack { Id = "handoff", Title = "Practice", Audio = new() { LocalPath = "music" } };
            var backend = new TransportResponsivenessTests.ControlledBackend();
            var playback = new PlaybackService(backend, resolveAudioPath: (_, _) => Task.FromResult("music"));
            await using var model = new MainViewModel(workspace, playback, static work => work());
            await model.InitializeAsync();
            await playback.SetQueueAsync([track]);
            model.SelectedTrack = track;
            model.IsSongDetailsExpanded = true;
            await model.EnsureMajViewDifficultiesAsync();
            await model.SelectMajViewDifficultyAsync(2);
            var first = workspace.Pending.Intent!;
            workspace.Pending.Report(new(first.Generation, first.Revision, 41, 120, false));
            await model.SelectMajViewDifficultyAsync(5);
            backend.BlockSeek = true;
            model.CloseMajView();
            try
            {
                await Task.WhenAny(backend.SeekStarted.Task, model.TransportUpdate).WaitAsync(TimeSpan.FromSeconds(3));
                TestAssert.True(backend.Seeks.TryPeek(out var restored) && restored == 41,
                    "Leaving before a new difficulty reports its first frame must return the last chart clock to music.");
                await backend.SeekStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
                workspace.Pending = new PreviewSession();
                var opening = model.SelectMajViewDifficultyAsync(7);
                TestAssert.Equal(41d, model.PositionSeconds, "Reopening during native seek must display the handed-off clock immediately.");
                backend.ReleaseSeek.TrySetResult();
                await opening.WaitAsync(TimeSpan.FromSeconds(3));
                TestAssert.Equal(41d, workspace.Pending.Intent!.Position, "The new chart must open at the handed-off position.");
            }
            finally
            {
                backend.ReleaseSeek.TrySetResult();
            }

            foreach (var fullscreen in new[] { false, true })
            {
                var intent = workspace.Pending.Intent!;
                workspace.Pending.Report(new(intent.Generation, intent.Revision, 44, 120, true));
                TestAssert.True(model.BeginSeek(), "The chart must accept a seek while playing.");
                model.PositionSeconds = 54;
                model.PositionSeconds = 58;
                if (fullscreen)
                {
                    model.IsChartFullscreen = true;
                }
                else
                {
                    await model.SelectMajViewDifficultyAsync(5);
                }
                model.CancelSeek(); // A pointer from the former view loses capture after navigation.
                await model.CommitSeekAsync();
                TestAssert.True(!model.IsSeeking && workspace.Pending.Intent is { Position: 58, Playing: false },
                    "A release or capture loss from the former view must not rewind or resume the new view.");
            }
            var last = workspace.Pending.Intent!;
            workspace.Pending.Report(new(last.Generation, last.Revision, 67, 120, false));
            workspace.Pending.Report(new(last.Generation, last.Revision, 0, 0, false, Failed: true));
            TestAssert.True(model.CanRetryMajView && model.MajViewAddress is null, "A failed renderer must release its view and expose retry.");
            model.CloseMajView();
            await model.TransportUpdate;
            TestAssert.Equal(67d, playback.Snapshot.Position.TotalSeconds, "A renderer failure must preserve the last valid position for the song.");
        }

        private static async Task ValidateFirstChartAsync()
        {
            var workspace = new PreviewWorkspace();
            var track = new MusicTrack { Id = "first", Title = "First practice", Audio = new() { LocalPath = "song" } };
            var backend = new LibraryExperienceTests.ExperienceBackend();
            var playback = new PlaybackService(backend, resolveAudioPath: (song, _) => Task.FromResult(song.Audio.LocalPath!));
            await using var model = new MainViewModel(workspace, playback, static work => work());
            await model.InitializeAsync();
            model.SelectedTrack = track;
            model.IsSongDetailsExpanded = true;
            await model.EnsureMajViewDifficultiesAsync();
            await model.SelectMajViewDifficultyAsync(2);
            var intent = workspace.Pending.Intent!;
            workspace.Pending.Report(new(intent.Generation, intent.Revision, 17.5, 120, false));
            model.CloseMajView();
            TestAssert.True(backend.OpenCount == 0 && !model.IsPlaying && model.TransportTitle == track.Title && model.PositionSeconds == 17.5,
                "Returning from the first chart must present its song and parked clock without starting audio.");
            model.TogglePlayPauseCommand.Execute(null);
            await model.TransportUpdate;
            TestAssert.True(backend.OpenCount == 1 && playback.Queue.Current?.Id == track.Id && playback.Snapshot.Position.TotalSeconds == 17.5,
                "The first native play must pick up the parked chart position.");
        }

        /// <summary>Serializes two rapid speed choices and keeps the applied speed if a later save fails.</summary>
        private static async Task ValidatePracticeSettingsEditsAsync()
        {
            var workspace = new ControlledPracticePreferences();
            var playback = new PlaybackService(new LibraryExperienceTests.ExperienceBackend(), resolveAudioPath: (_, _) => Task.FromResult("music"));
            await using var model = new MainViewModel(workspace, playback, static work => work());
            await model.InitializeAsync();
            var first = model.TrySetChartSpeedAsync(0.5);
            try
            {
                await workspace.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
                var second = model.TrySetChartSpeedAsync(1);
                var display = model.UpdateChartOptionsAsync(current => current with { ShowCombo = false });
                workspace.Release.TrySetResult();
                var saved = await Task.WhenAll(first, second);
                await display;
                TestAssert.True(saved.All(value => value) && model.ChartOptions is { Speed: 1, ShowCombo: false }
                    && workspace.Settings.ChartPractice == model.ChartOptions,
                    "Selecting the original speed during a slow save must win, and display edits must retain it.");
            }
            finally
            {
                workspace.Release.TrySetResult();
            }
            workspace.FailWrite = true;
            TestAssert.True(!await model.TrySetChartSpeedAsync(0.75) && model.ChartOptions.Speed == 1 && model.Status.Contains("模拟写入失败"),
                "A failed preset save must be reported and keep the previously applied speed.");
        }

        private sealed class ControlledPracticePreferences : LibraryExperienceTests.ExperienceWorkspace, IChartPracticePreferencesWorkspace
        {
            internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal bool FailWrite { get; set; }

            public async Task<AppSettings> UpdateChartPracticeAsync(ChartPracticeOptions options, CancellationToken cancellationToken = default)
            {
                Started.TrySetResult();
                await Release.Task.WaitAsync(cancellationToken);
                if (FailWrite)
                {
                    throw new IOException("模拟写入失败");
                }
                return Settings = Settings with { ChartPractice = options };
            }
        }

        private sealed class PackageAssetStream(byte[] bytes) : MemoryStream(bytes, writable: false)
        {
            public override bool CanSeek => false;
            public override long Length => throw new NotSupportedException();
        }

        private static async Task ValidatePlaybackHandoffAsync()
        {
            var workspace = new PreviewWorkspace();
            var song = new MusicTrack { Id = "current", Title = "当前歌曲", Audio = new() { LocalPath = "mock-source" } };
            var other = song with { Id = "other", Title = "另一首歌" };
            var backend = new LibraryExperienceTests.ExperienceBackend();
            var playback = new PlaybackService(backend, resolveAudioPath: (track, _) => Task.FromResult(track.Audio.LocalPath!));
            await using var model = new MainViewModel(workspace, playback, static work => work());
            await model.InitializeAsync();
            model.SelectedTrack = song;
            model.IsSongDetailsExpanded = true;
            await model.EnsureMajViewDifficultiesAsync();
            TestAssert.True(model.MajViewDifficulties.Select(item => item.Number).SequenceEqual([2, 5, 7])
                && workspace.Created == 0 && model.MajViewAddress is null,
                "Opening details must list only playable slots without starting the viewer.");
            await playback.SetQueueAsync([song, other]);
            await playback.SeekAsync(TimeSpan.FromSeconds(5));
            model.ShowPreviewVideo = false;
            await model.SelectMajViewDifficultyAsync(7);
            TestAssert.True(model.MajViewAddress?.Query.StartsWith("?level=7&direction=1&g=") == true && playback.Snapshot.State == PlaybackState.Paused
                && playback.Snapshot.Position == TimeSpan.FromSeconds(5) && playback.Queue.Tracks.SequenceEqual([song, other]),
                "Mounting MajView must park the original playback and retain the queue and position.");
            TestAssert.True(!workspace.IncludeVideo && model.MajViewStatus.Length == 0, "PV selection must apply to that exact preview.");
            var original = workspace.Pending.Intent!;
            TestAssert.Equal(5d, original.Position, "The chart must open at the parked song clock.");
            workspace.Pending.Report(new(original.Generation, original.Revision, 5, 120, false));
            TestAssert.True(model.CanSeek && model.BeginSeek(), "The bottom bar must seek the chart when ready.");
            model.PositionSeconds = 31.5;
            await model.CommitSeekAsync();
            var sought = workspace.Pending.Intent!;
            workspace.Pending.Report(new(original.Generation, original.Revision, 0, 120, true));
            TestAssert.True(model.PositionSeconds == 31.5 && !model.IsPlaying, "A late pre-seek frame cannot rewind the thumb or unpause it.");
            TestAssert.True(sought.SeekRevision > original.SeekRevision && sought.Position == 31.5 && playback.Snapshot.Position.TotalSeconds == 5,
                "Seeking the chart must not play or seek the parked backend.");
            model.TogglePlayPauseCommand.Execute(null);
            await model.TransportUpdate;
            TestAssert.True(workspace.Pending.Intent!.Playing && playback.Snapshot.State == PlaybackState.Paused,
                "The center button must only start the active source.");
            TestAssert.True(!model.TimelineCursor.NeedsFrame, "An unacknowledged chart seek must stay exactly on target.");
            var playing = workspace.Pending.Intent!;
            workspace.Pending.Report(new(playing.Generation, playing.Revision, 31.5, 120, true));
            await Task.Delay(20);
            model.TimelineCursor.AdvanceFrame();
            TestAssert.True(model.TimelineCursor.Seconds > 31.5 && model.PositionSeconds == 31.5,
                "The chart cursor must advance between MajView reports without changing the authoritative seek or music clock.");
            await model.SelectMajViewDifficultyAsync(5);
            TestAssert.True(workspace.Pending.Intent is { Playing:false, Position:31.5 }, "Changing difficulty must retain time and pause.");
            var second = workspace.Pending.Intent!;
            workspace.Pending.Report(new(original.Generation, original.Revision, 99, 120, true));
            TestAssert.True(model.CanSeek && !model.TogglePlayPauseCommand.CanExecute(null) && model.DurationSeconds == 120 && model.PositionSeconds == 31.5, "A new difficulty must retain the seek range while ignoring the old playback clock.");
            await model.SelectMajViewDifficultyAsync(2);
            var third = workspace.Pending.Intent!;
            await model.SelectMajViewDifficultyAsync(7);
            var latest = workspace.Pending.Intent!;
            workspace.Pending.Report(new(second.Generation, second.Revision, 99, 120, true));
            workspace.Pending.Report(new(third.Generation, third.Revision, 98, 120, true));
            workspace.Pending.Report(new(latest.Generation, latest.Revision - 1, 97, 120, true));
            TestAssert.True(model.MajViewAddress?.Query.StartsWith("?level=7&direction=1&g=") == true
                && model.MajViewAddress.GetLeftPart(UriPartial.Path) == workspace.Pending.Address.AbsoluteUri
                && workspace.Created == 1 && playback.Snapshot.State == PlaybackState.Paused
                && model.PositionSeconds == 31.5,
                "Rapid difficulty changes must keep one session, advance generations, and ignore old clocks.");
            workspace.Pending.Report(new(latest.Generation, latest.Revision, 41, 120, false));
            model.CloseMajView();
            await model.TransportUpdate;
            TestAssert.True(model.PositionSeconds == 41 && !model.IsPlaying && playback.Queue.Current == song,
                "Returning to the song must hand back chart time while paused.");
            model.PreviousCommand.Execute(null);
            await model.TransportUpdate;
            TestAssert.True(playback.Queue.Current == song && model.PositionSeconds == 0 && model.IsPlaying,
                "After three seconds the left button must restart the same song.");
            model.NextCommand.Execute(null);
            await model.TransportUpdate;
            TestAssert.Equal(other.Id, playback.Snapshot.Track!.Id, "Next must advance the queue.");
            await playback.SeekAsync(TimeSpan.FromSeconds(2.99));
            model.PreviousCommand.Execute(null);
            await model.TransportUpdate;
            TestAssert.Equal(song.Id, playback.Snapshot.Track!.Id, "Before three seconds the left button must use the previous song.");
            workspace.Pending = new PreviewSession();
            await model.SelectMajViewDifficultyAsync(5);
            await playback.ResumeAsync();
            await workspace.Pending.Closed.Task.WaitAsync(TimeSpan.FromSeconds(3));
            TestAssert.True(playback.Snapshot.State == PlaybackState.Playing && model.MajViewAddress is null,
                "Resuming music must remove the active preview.");

            await playback.SeekAsync(TimeSpan.FromSeconds(12));
            model.SelectedTrack = other;
            await model.EnsureMajViewDifficultiesAsync();
            workspace.Pending = new PreviewSession();
            await model.SelectMajViewDifficultyAsync(2);
            var foreign = workspace.Pending.Intent!;
            workspace.Pending.Report(new(foreign.Generation, foreign.Revision, 45, 120, false));
            model.CloseMajView();
            await model.TransportUpdate;
            TestAssert.True(model.PositionSeconds == 12 && model.TransportTitle == song.Title && !model.IsPlaying,
                "Reviewing another chart must retain the original queue's parked position.");
            var options = new ChartPracticeOptions(8, 9, 0.4, 35, 0.3, 0.75);
            await model.UpdateChartOptionsAsync(_ => options);
            TestAssert.Equal(options, (await workspace.LoadSettingsAsync()).ChartPractice, "Native settings must survive the session.");
            model.SelectedTrack = song;
            await model.EnsureMajViewDifficultiesAsync();
            var created = workspace.Created;
            var skipped = model.SelectMajViewDifficultyAsync(2);
            model.SelectedTrack = other;
            await skipped.WaitAsync(TimeSpan.FromSeconds(3));
            TestAssert.True(workspace.Created == created && model.MajViewAddress is null,
                "Changing selection during the delay must cancel before creating a session.");

            model.SelectedTrack = song;
            await model.EnsureMajViewDifficultiesAsync();
            workspace.Pending = new PreviewSession();
            workspace.Ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            workspace.Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var stale = model.SelectMajViewDifficultyAsync(2);
            await workspace.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await model.SelectMajViewDifficultyAsync(7);
            model.SelectedTrack = other;
            workspace.Ready.SetResult();
            await stale.WaitAsync(TimeSpan.FromSeconds(3));
            TestAssert.True(workspace.Pending.Closed.Task.IsCompleted && model.MajViewAddress is null && model.MajViewStatus.Length == 0,
                "A slow preview completing after selection changes must release its session without mounting.");
        }

        private sealed class PreviewWorkspace : LibraryExperienceTests.ExperienceWorkspace, IMajViewPreviewHost, IChartPreviewWorkspace
        {
            public bool IncludeVideo { get; private set; }
            public int Created { get; private set; }
            public PreviewSession Pending { get; set; } = new();
            public TaskCompletionSource? Ready { get; set; }
            public TaskCompletionSource? Started { get; set; }
            public Task<IReadOnlyList<ChartPreviewDifficulty>>? DifficultyRead { get; set; }

            public Task<IReadOnlyList<ChartPreviewDifficulty>> GetChartPreviewDifficultiesAsync(MusicTrack track,
                CancellationToken cancellationToken = default) =>
                DifficultyRead ?? Task.FromResult<IReadOnlyList<ChartPreviewDifficulty>>([new(7, "?"), new(2, "6"), new(5, "12+")]);

            public Task<ChartPreviewAssets> ResolveChartPreviewAsync(MusicTrack track, bool includeVideo,
                CancellationToken cancellationToken = default) => throw new NotSupportedException();

            public async Task<IMajViewPreviewSession> CreateMajViewPreviewAsync(MusicTrack track, bool includeVideo,
                CancellationToken cancellationToken = default)
            {
                IncludeVideo = includeVideo;
                Created++;
                Started?.TrySetResult();
                if (Ready is { } ready)
                {
                    await ready.Task;
                }
                return Pending;
            }
        }

        private sealed class PreviewSession : IMajViewPreviewSession
        {
            public event Action<ChartFrame>? FrameReceived;
            public event Action<ChartIntent>? IntentChanged;
            public ChartIntent? Intent { get; private set; }
            public void SetIntent(ChartIntent intent)
            {
                Intent = intent;
                IntentChanged?.Invoke(intent);
            }
            public void Report(ChartFrame frame) => FrameReceived?.Invoke(frame);
            public Uri Address { get; } = new("http://127.0.0.1:1234/");
            public TaskCompletionSource Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public ValueTask DisposeAsync()
            {
                Closed.TrySetResult();
                return ValueTask.CompletedTask;
            }
        }
    }
}
