#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using MajMusic.Core.Models;
using MajMusic.Core.Playback;
using MajMusic.Presentation.Theme;
using MajMusic.Presentation.ViewModels;
using MajMusic.Presentation.Views;
using MajMusicView;
using TKCode.Arc.Motion;

namespace MajMusic.Tests
{
    internal static partial class SongDetailsLayoutTests
    {
        /// <summary>Exercises the preview drawer while a different song owns the music transport.</summary>
        internal static async Task RunMobileChartDrawerAsync()
        {
            await using var ui = HeadlessUnitTestSession.StartNew(typeof(HeadlessFullMotionTestApplication));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await ui.Dispatch<bool>(async () =>
            {
                await CheckOtherSongDrawerAsync(false, timeout.Token);
                await CheckOtherSongDrawerAsync(true, timeout.Token);
                await CheckEmptySongDrawerAsync(timeout.Token);
                return true;
            }, timeout.Token);
        }

        private static async Task CheckOtherSongDrawerAsync(bool pending, CancellationToken token)
        {
            var workspace = new NativeEntryWorkspace { UsesNativeChartPreview = true };
            workspace.Library[0] = workspace.Library[0] with { Artist = "Audio artist", Designer = string.Empty };
            workspace.Library[1] = workspace.Library[1] with { Artist = "Chart artist", Designer = "Chart designer" };
            workspace.Media.AllowOpen.SetResult();
            var backend = new LibraryExperienceTests.ExperienceBackend();
            var playback = new PlaybackService(backend, resolveAudioPath: (track, ct) => workspace.ResolveAudioAsync(track, false, ct));
            await using var owner = new MainViewModel(workspace, playback);
            await owner.InitializeAsync().WaitAsync(token);
            owner.ShowLibraryModeCommand.Execute(null);
            await owner.HomeUpdate.WaitAsync(token);
            var audio = workspace.Library[0];
            var chart = workspace.Library[1];
            var chartAssets = await workspace.ResolveChartPreviewAsync(chart, false, token);
            var cached = SimaiSourceDocument.Parse(chartAssets.ChartText, token);
            workspace.CachedSources.Add(chart.Id, new CachedChartSource(cached, chartAssets.Difficulties));
            owner.SelectedTrack = audio;
            if (pending)
            {
                await owner.OpenDefaultMajViewAsync().WaitAsync(token);
                while (!owner.CanSeek)
                {
                    await Task.Delay(5, token);
                }
            }
            else
            {
                await owner.PlaySelectedAsync().WaitAsync(token);
            }
            TestAssert.True(owner.BeginSeek(keepPlayingOnCommit: true), "The original song must have a seekable cursor.");
            owner.PositionSeconds = 3;
            await owner.CommitSeekAsync().WaitAsync(token);
            if (pending)
            {
                owner.IsSongDetailsExpanded = false;
            }
            await owner.UpdateChartOptionsAsync(options => options with { Skin = ChartSkinPreset.Dx });
            owner.SelectedTrack = chart;
            var mobile = new MobileMusicView { DataContext = owner };
            var window = new Window { Width = 390, Height = 844, Content = mobile };
            ArcMotion.SetLevel(window, ArcMotionLevel.Off);
            try
            {
                window.Show();
                window.SetRenderScaling(1.25);
                mobile.OpenTrackDetails();
                Layout(window);
                var sheet = mobile.FindControl<InterruptibleSongSheet>("MobileTrackSheet")!;
                var glass = mobile.FindControl<PlaybackGlass>("MobileMiniPlayer")!;
                var slot = Find(mobile, "MobilePlayerSlot");
                var surface = Find(sheet, "PART_Surface");
                var grabber = Find(mobile, "MobilePlayerGrabber");
                var caption = (TextBlock)Find(glass, "TransportCaptionTitle");
                var credit = (TextBlock)Find(glass, "TransportCaptionArtist");
                var inspected = (TextBlock)Find(glass, "MobileDetailCaption");
                var slider = (TKCode.Arc.Slider)Find(glass, "MobilePlaybackTimeline");
                var timing = (DrawerReveal)Find(mobile, "MobileTimingReveal");
                var line = (ChartSourceStrip)Find(mobile, "MobileChartSourceStrip");
                void CheckOwner(MusicTrack transport, MusicTrack shown)
                {
                    TestAssert.True(owner.MusicTransportTrack?.Id == audio.Id && owner.TransportTrack?.Id == transport.Id
                        && caption.Text == shown.Title && glass.Track?.Id == shown.Id && owner.SelectedTrack?.Id == chart.Id
                        && credit.Text == (shown == chart ? chart.Designer : audio.Artist),
                        $"The footer must show {shown.Title} while retaining {audio.Title} as its music owner (pending={pending}): {caption.Text}, selected {owner.SelectedTrack?.Title}, music {owner.MusicTransportTrack?.Title}.");
                    TestAssert.Equal(shown == chart ? string.Empty : $"{chart.Title} · {chart.Designer}", inspected.Text,
                        "Only a different inspected track needs a separate title and credit.");
                    if (transport != shown)
                    {
                        TestAssert.True(Math.Abs(slider.Value - (shown == audio ? 3 : 0)) < .25,
                            $"The held drawer must show the destination song's cursor before release: {shown.Title}, {slider.Value:F2}s.");
                    }
                    TestAssert.True(surface.Opacity == 1 && BoundsIn(glass, window) == BoundsIn(slot, window),
                        "The inspected chart and the audio transport must keep separate card surfaces throughout their handoff.");
                    var edge = BoundsIn(surface, window);
                    var mark = BoundsIn(grabber, window);
                    TestAssert.True(grabber.IsEffectivelyVisible && grabber.Opacity == 1
                        && Math.Abs(mark.Center.X - edge.Center.X) <= 1 && Math.Abs(mark.Top - edge.Top - 8) <= 1,
                        $"The grabber must follow the inspected card above the player: card {edge.Top:F1}, grabber {mark.Top:F1}.");
                }
                var handle = Find(sheet, "PART_Handle");
                var compactTop = BoundsIn(handle, window).Top;
                var travel = sheet.PanelOffset;
                async Task WaitForAsync(Func<bool> condition)
                {
                    while (!condition())
                    {
                        await Task.Delay(5, token);
                        Layout(window);
                    }
                }
                NativeChartSurface? visibleOnDrag = null;
                async Task DragAsync(bool towardFull, bool reverse)
                {
                    var start = BoundsIn(handle, window).Center;
                    var direction = towardFull ? -1 : 1;
                    using var finger = window.TouchBegin(start, RawInputModifiers.None);
                    void Move(double amount)
                    {
                        window.TouchMove(finger, start + new Vector(0, amount * direction), RawInputModifiers.None);
                        Layout(window);
                    }
                    Move(12);
                    await WaitForAsync(() => sheet.IsDragging &&
                        (towardFull ? pending || playback.Snapshot.State == PlaybackState.Paused : !workspace.Media.Playing));
                    if (towardFull)
                    {
                        var slot = (Decorator)Find(sheet, "PreviewSurface");
                        await WaitForAsync(() => slot.Child is NativeChartSurface { Session.Chart.Notes.Count: 2 });
                        visibleOnDrag = (NativeChartSurface)slot.Child!;
                        await WaitForAsync(() => workspace.Media.Options?.Skin == ChartSkinPreset.Dx);
                        TestAssert.True(ReferenceEquals(visibleOnDrag.Session, owner.DrawerPreviewSession)
                            && owner.DrawerPreviewPosition == 0 && workspace.Media.PlayCount == 0,
                            "The first upward movement reveals the real highest-difficulty chart at B's own cursor without playing it.");
                    }
                    Move(travel * (towardFull ? .6 : .13));
                    var firstOpacity = timing.Opacity;
                    var firstHeight = timing.Bounds.Height;
                    Move(travel * (towardFull ? .75 : .25));
                    if (towardFull)
                    {
                        while (line.Document is null && line.IsEffectivelyVisible)
                        {
                            await Task.Delay(5, token);
                            Layout(window);
                        }
                    }
                    TestAssert.True(sheet.ExpansionProgress is > .5 and < 1 && timing.Opacity is > 0 and < 1
                        && timing.Bounds.Height > 0 && line.IsEffectivelyVisible && line.Document?.Text == cached.Text
                        && ((SongPreviewTabs)Find(sheet, "SongPreviewSegments")).SelectedValue is 5
                        && (towardFull ? timing.Opacity > firstOpacity && timing.Bounds.Height > firstHeight
                            : timing.Opacity < firstOpacity && timing.Bounds.Height < firstHeight)
                        && ((Decorator)Find(sheet, "PreviewSurface")).Child is NativeChartSurface
                        && Find(sheet, "ChartWorkspace").IsEffectivelyVisible,
                        $"The chart and its one-line timing must follow the held drawer in either direction: progress {sheet.ExpansionProgress:F2}, timing {timing.Opacity:F2}/{timing.Bounds.Height}, visible {line.IsEffectivelyVisible}.");
                    CheckOwner(towardFull ? audio : chart, chart);
                    if (towardFull && !pending)
                    {
                        TestAssert.Equal(PlaybackState.Paused, playback.Snapshot.State,
                            "The original music must stay paused while the finger holds the drawer.");
                    }
                    if (!towardFull && !reverse)
                    {
                        var nearCompact = travel * .96;
                        Move(nearCompact);
                        TestAssert.True(sheet.ExpansionProgress > 0 &&
                            Math.Abs(BoundsIn(handle, window).Center.Y - start.Y - nearCompact) <= 1,
                            "The last part of a full-to-compact pull must continue following the finger as the footer shrinks.");
                    }
                    var distance = reverse ? 0 : (towardFull ? travel * .8 : travel);
                    Move(distance);
                    CheckOwner(towardFull ? audio : chart, towardFull != reverse ? chart : audio);
                    var heldTop = BoundsIn(handle, window).Top;
                    window.TouchEnd(finger, start + new Vector(0, distance * direction), RawInputModifiers.None);
                    await sheet.SheetUpdate.WaitAsync(token);
                    Layout(window);
                    if (!pending && towardFull == reverse)
                    {
                        await WaitForAsync(() => playback.Snapshot.State == PlaybackState.Playing);
                    }
                    if (!towardFull && reverse)
                    {
                        await WaitForAsync(() => workspace.Media.Playing);
                    }
                    if (!towardFull && !reverse)
                    {
                        var settledTop = BoundsIn(handle, window).Top;
                        var tolerance = 1 / window.RenderScaling;
                        TestAssert.True(Math.Abs(heldTop - compactTop) <= tolerance && Math.Abs(settledTop - heldTop) <= tolerance,
                            $"At compact the handle must already occupy its resting edge before release: original {compactTop:F1}, held {heldTop:F1}, released {settledTop:F1}.");
                    }
                }
                CheckOwner(audio, audio);
                // Keep the host blocked past the first input frame to catch transient cover-only playfields.
                var beforeLoad = workspace.PreviewRequests;
                var cancellations = workspace.CancelledRequests;
                var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                workspace.AssetsReady = gate.Task;
                var origin = BoundsIn(handle, window).Center;
                using (var contact = window.TouchBegin(origin, RawInputModifiers.None))
                {
                    window.TouchMove(contact, origin - new Vector(0, 12), RawInputModifiers.None);
                    Layout(window);
                    await WaitForAsync(() => workspace.PreviewRequests > beforeLoad
                        && (pending || playback.Snapshot.State == PlaybackState.Paused));
                    TestAssert.True(sheet.ExpansionProgress is > 0 and < .1
                        && ((Decorator)Find(sheet, "PreviewSurface")).Child is null
                        && owner.TransportTrack?.Id == audio.Id && (pending || playback.Snapshot.State == PlaybackState.Paused),
                        "A short upward drag must start the actual preview and leave the chart area clear until it is ready.");
                    window.TouchMove(contact, origin, RawInputModifiers.None);
                    window.TouchEnd(contact, origin, RawInputModifiers.None);
                }
                await sheet.SheetUpdate.WaitAsync(token);
                await WaitForAsync(() => workspace.CancelledRequests > cancellations);
                if (!pending)
                {
                    await WaitForAsync(() => playback.Snapshot.State == PlaybackState.Playing);
                }
                gate.SetResult();
                await DragAsync(true, true);
                CheckOwner(audio, audio);
                TestAssert.True(!sheet.IsExpanded && owner.DrawerPreviewSession is null
                    && (pending || playback.Snapshot.State == PlaybackState.Playing),
                    "Returning the finger to compact must leave the music transport untouched.");
                beforeLoad = workspace.PreviewRequests;
                await DragAsync(true, false);
                await WaitForAsync(() => owner.CanSeek && owner.NativeChartPreview?.Chart is not null);
                CheckOwner(chart, chart);
                TestAssert.True(sheet.IsExpanded && owner.SelectedMajViewDifficulty == 5
                    && ReferenceEquals(((Decorator)Find(sheet, "PreviewSurface")).Child, visibleOnDrag)
                    && ReferenceEquals(visibleOnDrag?.Session, owner.NativeChartPreview)
                    && workspace.PreviewRequests == beforeLoad + 1 && line.Document is not null,
                    "Committing must retain the visible native chart and its source without a second asset request.");
                var toggle = Find(mobile, "MobilePlayPauseButton");
                Tap(window, toggle);
                while (!workspace.Media.Playing)
                {
                    await Task.Delay(5, token);
                }
                await DragAsync(false, true);
                CheckOwner(chart, chart);
                await DragAsync(false, false);
                CheckOwner(audio, audio);
                TestAssert.True(!sheet.IsExpanded && !line.IsEffectivelyVisible && Math.Abs(owner.PositionSeconds - 3) < .25
                    && backend.OpenCount == (pending ? 0 : 1) && playback.Queue.Current?.Id == (pending ? null : audio.Id),
                    $"Closing the other chart must restore the original queue and cursor: pending {pending}, position {owner.PositionSeconds}, opened {backend.OpenCount}.");
                var before = playback.Snapshot.State;
                Tap(window, toggle);
                await owner.TransportUpdate.WaitAsync(token);
                TestAssert.True(playback.Snapshot.Track?.Id == audio.Id && playback.Snapshot.State != before
                    && Math.Abs(playback.Snapshot.Position.TotalSeconds - 3) < .25,
                    "The returned play/pause control must operate the original song at its retained position.");
                // Inspecting A itself stages the sound clock A is already using, not the other chart's start.
                owner.SelectedTrack = audio;
                Layout(window);
                if (pending)
                {
                    // A fast pull from the closed player can commit before its network request finishes.
                    sheet.IsOpen = false;
                    await sheet.SheetUpdate.WaitAsync(token);
                    Layout(window);
                    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    workspace.AssetsReady = release.Task;
                    beforeLoad = workspace.PreviewRequests;
                    origin = BoundsIn(Find(mobile, "MobilePlayerGrabber"), window).Center;
                    using (var contact = window.TouchBegin(origin, RawInputModifiers.None))
                    {
                        window.TouchMove(contact, origin - new Vector(0, 10), RawInputModifiers.None);
                        Layout(window);
                        await WaitForAsync(() => workspace.PreviewRequests > beforeLoad);
                        TestAssert.True(!owner.IsSongDetailsExpanded && playback.Snapshot.State == PlaybackState.Paused,
                            "The mini-player grip must begin loading and pause the original song during the pull.");
                        var destination = new Point(origin.X, window.ClientSize.Height * .4);
                        window.TouchMove(contact, destination, RawInputModifiers.None);
                        window.TouchEnd(contact, destination, RawInputModifiers.None);
                    }
                    await sheet.SheetUpdate.WaitAsync(token);
                    release.SetResult();
                    await WaitForAsync(() => owner.CanSeek && owner.NativeChartPreview?.Chart is not null);
                    TestAssert.True(sheet.IsExpanded && workspace.PreviewRequests == beforeLoad + 1
                        && Math.Abs(owner.PositionSeconds - 3) < .25,
                        "Finishing a direct pull must adopt the ongoing load at A's live cursor.");
                    return;
                }
                beforeLoad = workspace.PreviewRequests;
                origin = BoundsIn(handle, window).Center;
                NativeChartSurface sameSong;
                using (var contact = window.TouchBegin(origin, RawInputModifiers.None))
                {
                    var playCount = workspace.Media.PlayCount;
                    var towardTop = new Vector(0, sheet.PanelOffset * .8);
                    window.TouchMove(contact, origin - new Vector(0, 12), RawInputModifiers.None);
                    Layout(window);
                    var preview = (Decorator)Find(sheet, "PreviewSurface");
                    await WaitForAsync(() => preview.Child is NativeChartSurface { Session.Chart: not null }
                        && Math.Abs(workspace.Media.Position - 3) < .25);
                    sameSong = (NativeChartSurface)preview.Child!;
                    TestAssert.True(Math.Abs(owner.DrawerPreviewPosition - 3) < .25
                        && workspace.Media.PlayCount == playCount && playback.Snapshot.State == PlaybackState.Paused,
                        "Staging this song must seek its paused chart to the same clock as the paused music.");
                    window.TouchMove(contact, origin - towardTop, RawInputModifiers.None);
                    window.TouchEnd(contact, origin - towardTop, RawInputModifiers.None);
                }
                await sheet.SheetUpdate.WaitAsync(token);
                await WaitForAsync(() => owner.CanSeek && owner.IsSongChartPreviewSelected);
                TestAssert.True(ReferenceEquals(((Decorator)Find(sheet, "PreviewSurface")).Child, sameSong)
                    && ReferenceEquals(owner.NativeChartPreview, sameSong.Session) && workspace.PreviewRequests == beforeLoad + 1,
                    "Expanding the current song keeps the preloaded native surface and session.");
            }
            finally
            {
                window.Close();
            }
        }

        private static async Task CheckEmptySongDrawerAsync(CancellationToken token)
        {
            var workspace = new NativeEntryWorkspace { UsesNativeChartPreview = true, DeferredVideoPath = "background.mp4" };
            workspace.Media.AllowOpen.SetResult();
            var backend = new LibraryExperienceTests.ExperienceBackend();
            var playback = new PlaybackService(backend, resolveAudioPath: (track, ct) => workspace.ResolveAudioAsync(track, false, ct));
            await using var owner = new MainViewModel(workspace, playback);
            await owner.InitializeAsync().WaitAsync(token);
            owner.SelectedTrack = workspace.Library[0];
            var mobile = new MobileMusicView { DataContext = owner };
            var window = new Window { Width = 390, Height = 844, Content = mobile };
            ArcMotion.SetLevel(window, ArcMotionLevel.Off);
            try
            {
                window.Show();
                mobile.OpenTrackDetails();
                Layout(window);
                var sheet = mobile.FindControl<InterruptibleSongSheet>("MobileTrackSheet")!;
                var handle = Find(sheet, "PART_Handle");
                var compact = BoundsIn(handle, window).Center;
                var travel = sheet.PanelOffset;
                var upper = compact - new Vector(0, travel);
                using (var finger = window.TouchBegin(compact, RawInputModifiers.None))
                {
                    window.TouchMove(finger, upper, RawInputModifiers.None);
                    Layout(window);
                    await WaitAsync(() => owner.DrawerPreviewSession?.Chart is not null);
                    TestAssert.True(sheet.IsDragging && !sheet.IsFullyExpanded && workspace.EagerVideoRequests == 0
                        && workspace.VideoRequests == 0 && workspace.Media.VideoStarts == 0,
                        "Pulling all the way up without releasing must stage only the score and soundtrack.");
                    window.TouchEnd(finger, upper, RawInputModifiers.None);
                }
                await sheet.SheetUpdate.WaitAsync(token);
                await WaitAsync(() => workspace.Media.VideoStarts == 1 && workspace.Media.VideoActive && owner.NativeChartPreview is not null);
                TestAssert.True(sheet.IsFullyExpanded && workspace.VideoRequests == 1 && workspace.EagerVideoRequests == 0,
                    "The settled expanded drawer may load one PV without reopening the preview soundtrack.");

                var full = BoundsIn(handle, window).Center;
                using (var finger = window.TouchBegin(full, RawInputModifiers.None))
                {
                    var half = full + new Vector(0, travel / 3);
                    window.TouchMove(finger, half, RawInputModifiers.None);
                    Layout(window);
                    await WaitAsync(() => !workspace.Media.VideoActive);
                    TestAssert.True(sheet.IsDragging && !sheet.IsFullyExpanded && workspace.VideoRequests == 1,
                        "Dragging down must freeze video production without starting another load.");
                    var lower = full + new Vector(0, travel);
                    window.TouchMove(finger, lower, RawInputModifiers.None);
                    window.TouchEnd(finger, lower, RawInputModifiers.None);
                }
                await sheet.SheetUpdate.WaitAsync(token);
                Layout(window);
                var caption = (TextBlock)Find(mobile, "TransportCaptionTitle");
                TestAssert.True(sheet.IsOpen && !sheet.IsExpanded && owner.TransportTrack is null
                    && owner.MusicTransportTrack is null && mobile.DisplayedTransport?.TransportTrack is null
                    && caption.Text == "尚未播放" && playback.Queue.Current is null && backend.OpenCount == 0,
                    "Returning to compact details must restore an empty player after previewing a song from a cold start.");
            }
            finally
            {
                window.Close();
            }

            async Task WaitAsync(Func<bool> ready)
            {
                while (!ready())
                {
                    await Task.Delay(5, token);
                    Layout(window);
                }
            }
        }
    }
}
