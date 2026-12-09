#nullable enable

using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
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
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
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
            var backend = new DrawerSeekBackend();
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
                var playerSlot = (DrawerPlayerSlot)Find(mobile, "MobilePlayerSlot");
                var surface = (SongSheetFace)Find(sheet, "PART_Surface");
                var grabber = Find(mobile, "MobilePlayerGrabber");
                var caption = (TextBlock)Find(glass, "TransportCaptionTitle");
                var credit = (TextBlock)Find(glass, "TransportCaptionArtist");
                var inspected = (TextBlock)Find(glass, "MobileDetailCaption");
                var slider = (TKCode.Arc.Slider)Find(glass, "MobilePlaybackTimeline");
                var timing = (DrawerReveal)Find(mobile, "MobileTimingReveal");
                var line = (ChartSourceStrip)Find(mobile, "MobileChartSourceStrip");
                var restingFooter = BoundsIn(playerSlot, window);
                var browseView = Find(mobile, "MobileSongBrowser");
                var restingBrowser = BoundsIn(browseView, window);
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
                    var reservation = BoundsIn(playerSlot, window);
                    var player = BoundsIn(glass, window);
                    var pixel = 1 / window.RenderScaling;
                    TestAssert.True(surface.Opacity == 1 && Math.Abs(player.Top - reservation.Top + playerSlot.UnreservedReveal) <= pixel
                        && Math.Abs(player.Bottom - reservation.Bottom) <= pixel && player.Width == reservation.Width,
                        "The inspected chart and the audio transport must keep separate card surfaces throughout their handoff.");
                    TestAssert.True(reservation == restingFooter && BoundsIn(browseView, window) == restingBrowser,
                        $"The reserved footer and the underlying song list must stay in place while the player reveals details: " +
                        $"footer {restingFooter}->{reservation}, list {restingBrowser}->{BoundsIn(browseView, window)}.");
                    var edge = new Rect(surface.TranslatePoint(surface.VisibleBounds.Position, window)!.Value, surface.VisibleBounds.Size);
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
                var details = mobile.FindControl<SongDetailsView>("MobileSongDetails")!;
                var previewSlot = details.FindControl<ChartPreviewSlot>("ChartPreviewHost")!;
                var songBrowser = Find(mobile, "MobileSongBrowser");
                TestAssert.True(previewSlot.Child is not ChartPreviewPane, "A compact drawer must provision a lightweight placeholder only.");
                async Task DragAsync(bool towardFull, bool reverse)
                {
                    var start = BoundsIn(handle, window).Center;
                    var direction = towardFull ? -1 : 1;
                    var openCount = workspace.Media.OpenCount;
                    var requestCount = workspace.PreviewRequests;
                    var preparationCount = workspace.PreviewPreparations;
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
                        TestAssert.True(FindPreviewSurface(previewSlot)?.Child is null && owner.DrawerPreviewSession is null
                            && workspace.PreviewRequests == requestCount && workspace.PreviewPreparations == preparationCount
                            && workspace.Media.OpenCount == openCount,
                            "The first upward movement reveals a placeholder without scheduling the chart or opening audio.");
                        Move(travel * .49);
                        var beforeHandoff = BoundsIn(glass, window).Top;
                        TestAssert.True(sheet.ExpansionProgress < .5 && caption.Text == audio.Title,
                            "The source player caption must still appear immediately before the handoff.");
                        Move(travel * .51);
                        var afterHandoff = BoundsIn(glass, window).Top;
                        TestAssert.True(sheet.ExpansionProgress >= .5 && caption.Text == chart.Title
                            && afterHandoff <= beforeHandoff + 1 / window.RenderScaling,
                            $"Changing the readout halfway through an upward drag must not send the player down: {beforeHandoff:F1} to {afterHandoff:F1}.");
                    }
                    Move(travel * (towardFull ? .6 : .13));
                    var firstOpacity = timing.Opacity;
                    var firstHeight = timing.Bounds.Height;
                    var workspaceView = Find(sheet, "ChartWorkspace");
                    var firstChartHeight = workspaceView.Bounds.Height;
                    var firstFooterReservation = playerSlot.Bounds.Height;
                    var firstSheetHeight = sheet.Bounds.Height;
                    var firstBodyHeight = Find(sheet, "PART_Body").Bounds.Height;
                    Move(travel * (towardFull ? .75 : .25));
                    TestAssert.True(sheet.ExpansionProgress is > .5 and < 1 && timing.Opacity is > 0 and < 1
                        && timing.Bounds.Height > 0 && line.IsEffectivelyVisible
                        && (line.Document is null ? towardFull : line.Document.Text == cached.Text)
                        && ((SongPreviewTabs)Find(sheet, "SongPreviewSegments")).SelectedValue is int selectedSlot && selectedSlot > 0
                        && (towardFull ? timing.Opacity > firstOpacity && timing.Bounds.Height > firstHeight
                            : timing.Opacity < firstOpacity && timing.Bounds.Height < firstHeight)
                        && (towardFull ? FindPreviewSurface(previewSlot)?.Child is null
                            : FindPreviewSurface(previewSlot)?.Child is NativeChartSurface)
                        && workspaceView.IsEffectivelyVisible,
                        $"The chart and its one-line timing must follow the held drawer in either direction: progress {sheet.ExpansionProgress:F2}, timing {timing.Opacity:F2}/{timing.Bounds.Height}, visible {line.IsEffectivelyVisible}.");
                    TestAssert.True(Math.Abs(firstChartHeight - workspaceView.Bounds.Height) <= 1 / window.RenderScaling,
                        $"The chart must keep its layout size while its viewport moves: {firstChartHeight:F1} to {workspaceView.Bounds.Height:F1}.");
                    TestAssert.True(playerSlot.UnreservedReveal > 0 && playerSlot.Bounds.Height == firstFooterReservation
                        && sheet.Bounds.Height == firstSheetHeight && Find(sheet, "PART_Body").Bounds.Height == firstBodyHeight,
                        $"Revealing rows must not resize the footer or body during a drag: reveal {playerSlot.UnreservedReveal}, footer {firstFooterReservation}->{playerSlot.Bounds.Height}, sheet {firstSheetHeight}->{sheet.Bounds.Height}, body {firstBodyHeight}->{Find(sheet, "PART_Body").Bounds.Height}.");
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
                    if (towardFull && !reverse)
                    {
                        Move(travel * 1.1);
                        TestAssert.True(sheet.ExpansionProgress == 1 && sheet.IsDragging
                            && playerSlot.Bounds.Height == firstFooterReservation && sheet.Bounds.Height == firstSheetHeight
                            && Math.Abs(firstChartHeight - workspaceView.Bounds.Height) <= 1 / window.RenderScaling,
                            "Holding the drawer at the top must keep the reserved geometry stable until release.");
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
                // A held gesture must remain cheap even after lasting longer than the eventual load delay.
                var beforeLoad = workspace.PreviewRequests;
                var beforePrepare = workspace.PreviewPreparations;
                var beforeCachedRead = workspace.CachedSourceReads;
                var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                workspace.AssetsReady = gate.Task;
                var origin = BoundsIn(handle, window).Center;
                using (var contact = window.TouchBegin(origin, RawInputModifiers.None))
                {
                    window.TouchMove(contact, origin - new Vector(0, 12), RawInputModifiers.None);
                    Layout(window);
                    await WaitForAsync(() => pending || playback.Snapshot.State == PlaybackState.Paused);
                    await Task.Delay(550, token);
                    TestAssert.True(sheet.ExpansionProgress is > 0 and < .1
                        && FindPreviewSurface(previewSlot)?.Child is null
                        && workspace.PreviewRequests == beforeLoad && workspace.PreviewPreparations == beforePrepare
                        && workspace.CachedSourceReads == beforeCachedRead
                        && owner.TransportTrack?.Id == audio.Id && (pending || playback.Snapshot.State == PlaybackState.Paused),
                        "A short held drag must show only the placeholder and leave the original playback paused.");
                    window.TouchMove(contact, origin, RawInputModifiers.None);
                    window.TouchEnd(contact, origin, RawInputModifiers.None);
                }
                await sheet.SheetUpdate.WaitAsync(token);
                if (!pending)
                {
                    await WaitForAsync(() => playback.Snapshot.State == PlaybackState.Playing);
                }
                gate.SetResult();
                await DragAsync(true, true);
                CheckOwner(audio, audio);
                TestAssert.True(!sheet.IsExpanded && owner.DrawerPreviewSession is null
                    && workspace.PreviewRequests == beforeLoad
                    && (pending || playback.Snapshot.State == PlaybackState.Playing),
                    "Returning the finger to compact must discard the pending preview and retain the music transport.");
                beforeLoad = workspace.PreviewRequests;
                await DragAsync(true, false);
                TestAssert.Equal(beforeLoad, workspace.PreviewRequests, "The committed drawer still shows its placeholder during the load delay.");
                await WaitForAsync(() => owner.CanSeek && owner.NativeChartPreview?.Chart is not null && line.Document is not null);
                CheckOwner(chart, chart);
                TestAssert.True(sheet.IsExpanded && owner.SelectedMajViewDifficulty == 5
                    && ((Decorator)Find(sheet, "PreviewSurface")).Child is NativeChartSurface loaded
                    && ReferenceEquals(loaded.Session, owner.NativeChartPreview) && workspace.PreviewRequests == beforeLoad + 1,
                    "The expanded drawer must replace the placeholder with one preview and keep its transport.");
                var readerBounds = BoundsIn(line, window);
                var playerBounds = BoundsIn(glass, window);
                var seekBounds = BoundsIn(Find(mobile, "MobileSeekRow"), window);
                var leftInset = readerBounds.Left - playerBounds.Left;
                var pixel = 1 / window.RenderScaling;
                TestAssert.True(line.IsEffectivelyVisible && Math.Abs(leftInset - 12) <= pixel && Math.Abs(readerBounds.Left - seekBounds.Left) <= pixel
                    && Math.Abs(readerBounds.Right - seekBounds.Right) <= pixel
                    && Math.Abs(playerBounds.Right - readerBounds.Right - leftInset) <= pixel
                    && Math.Abs(playerBounds.Bottom - readerBounds.Bottom - leftInset) <= pixel,
                    "The one-line timing frame aligns with the transport text and has equal insets on the left, right and bottom.");
                var section = Find(mobile, "MobileSectionHost");
                var browserBounds = new Rect(songBrowser.TranslatePoint(default, section)!.Value, songBrowser.Bounds.Size);
                var coversBrowser = sheet.OpaqueBodyBounds(section, opaquePlayer: false).Contains(browserBounds);
                TestAssert.Equal(coversBrowser ? 0d : 1d, songBrowser.Opacity,
                    "The expanded drawer must keep any uncovered browser edges visible.");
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
                TestAssert.Equal(1d, songBrowser.Opacity, "The browser must paint again when the song drawer returns to compact.");
                TestAssert.True(!sheet.IsExpanded && !line.IsEffectivelyVisible && Math.Abs(owner.PositionSeconds - 3) < .25
                    && backend.OpenCount == (pending ? 0 : 1) && playback.Queue.Current?.Id == (pending ? null : audio.Id),
                    $"Closing the other chart must restore the original queue and cursor: pending {pending}, position {owner.PositionSeconds}, opened {backend.OpenCount}.");
                var before = playback.Snapshot.State;
                Tap(window, toggle);
                await owner.TransportUpdate.WaitAsync(token);
                TestAssert.True(playback.Snapshot.Track?.Id == audio.Id && playback.Snapshot.State != before
                    && Math.Abs(playback.Snapshot.Position.TotalSeconds - 3) < .25,
                    "The returned play/pause control must operate the original song at its retained position.");
                // Inspecting A itself uses its existing sound clock when the preview finally opens.
                owner.SelectedTrack = audio;
                Layout(window);
                if (pending)
                {
                    // A fast pull from the closed player animates before it begins its network request.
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
                        await WaitForAsync(() => playback.Snapshot.State == PlaybackState.Paused);
                        TestAssert.True(!owner.IsSongDetailsExpanded && workspace.PreviewRequests == beforeLoad,
                            "The mini-player grip must pause the original song during the pull without loading its chart.");
                        var destination = new Point(origin.X, window.ClientSize.Height * .4);
                        window.TouchMove(contact, destination, RawInputModifiers.None);
                        window.TouchEnd(contact, destination, RawInputModifiers.None);
                    }
                    await sheet.SheetUpdate.WaitAsync(token);
                    TestAssert.Equal(beforeLoad, workspace.PreviewRequests, "A direct pull also waits after settling.");
                    release.SetResult();
                    await WaitForAsync(() => owner.CanSeek && owner.NativeChartPreview?.Chart is not null);
                    TestAssert.True(sheet.IsExpanded && workspace.PreviewRequests == beforeLoad + 1
                        && Math.Abs(owner.PositionSeconds - 3) < .25,
                        "Finishing a direct pull must load once at A's retained cursor.");
                    return;
                }
                beforeLoad = workspace.PreviewRequests;
                origin = BoundsIn(handle, window).Center;
                using (var contact = window.TouchBegin(origin, RawInputModifiers.None))
                {
                    var playCount = workspace.Media.PlayCount;
                    var openCount = workspace.Media.OpenCount;
                    var towardTop = new Vector(0, sheet.PanelOffset * .8);
                    window.TouchMove(contact, origin - new Vector(0, 12), RawInputModifiers.None);
                    Layout(window);
                    await WaitForAsync(() => playback.Snapshot.State == PlaybackState.Paused);
                    TestAssert.True(FindPreviewSurface(previewSlot)?.Child is null && workspace.PreviewRequests == beforeLoad
                        && workspace.Media.OpenCount == openCount
                        && workspace.Media.PlayCount == playCount && playback.Snapshot.State == PlaybackState.Paused,
                        "The same-song pull must pause music and postpone its chart and decoder.");
                    window.TouchMove(contact, origin - towardTop, RawInputModifiers.None);
                    window.TouchEnd(contact, origin - towardTop, RawInputModifiers.None);
                }
                await sheet.SheetUpdate.WaitAsync(token);
                await WaitForAsync(() => owner.CanSeek && owner.IsSongChartPreviewSelected && Math.Abs(workspace.Media.Position - 3) < .25);
                TestAssert.True(((Decorator)Find(sheet, "PreviewSurface")).Child is NativeChartSurface sameSong
                    && ReferenceEquals(owner.NativeChartPreview, sameSong.Session) && workspace.PreviewRequests == beforeLoad + 1,
                    "Expanding the current song loads one preview at the original cursor.");

                TestAssert.True(owner.BeginSeek(), "The chart preview must have a seekable position before returning to music.");
                owner.PositionSeconds = 6;
                await owner.CommitSeekAsync().WaitAsync(token);
                await WaitForAsync(() => Math.Abs(workspace.Media.Position - 6) < .25 && Math.Abs(slider.Value - 6) < .25);

                var returning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var releaseNativeSeek = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                backend.BeforeSeek = async (position, seekToken) =>
                {
                    if (Math.Abs(position.TotalSeconds - 6) < .25)
                    {
                        returning.TrySetResult();
                        await releaseNativeSeek.Task.WaitAsync(seekToken);
                    }
                };
                try
                {
                    owner.IsSongDetailsExpanded = false;
                    await sheet.SheetUpdate.WaitAsync(token);
                    await returning.Task.WaitAsync(token);
                    Layout(window);
                    TestAssert.True(!owner.IsSongChartPreviewSelected && Math.Abs(playback.Snapshot.Position.TotalSeconds - 3) < .25
                        && Math.Abs(slider.Value - 6) < .25 && mobile.DisplayedTransport?.PositionText == "00:06",
                        $"Returning to the same song must hold the preview cursor while music completes its seek. Slider={slider.Value:F2}, display={mobile.DisplayedTransport?.PositionText}.");
                }
                finally
                {
                    releaseNativeSeek.TrySetResult();
                }
                await WaitForAsync(() => Math.Abs(playback.Snapshot.Position.TotalSeconds - 6) < .25);
                TestAssert.True(Math.Abs(slider.Value - 6) < .25 && mobile.DisplayedTransport?.PositionText == "00:06",
                    "The native seek must take over without changing the displayed cursor.");
            }
            finally
            {
                window.Close();
            }
        }

        private sealed class DrawerSeekBackend : LibraryExperienceTests.ExperienceBackend, IPlaybackBackend
        {
            public Func<TimeSpan, CancellationToken, Task>? BeforeSeek { get; set; }

            async Task IPlaybackBackend.SeekAsync(TimeSpan position, CancellationToken cancellationToken)
            {
                if (BeforeSeek is { } beforeSeek)
                {
                    await beforeSeek(position, cancellationToken);
                }
                await SeekAsync(position, cancellationToken);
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
            var main = new MainView(useViewportAspectRatio: true) { DataContext = owner };
            var window = new Window { Width = 390, Height = 844, Content = main };
            ArcMotion.SetLevel(window, ArcMotionLevel.Off);
            try
            {
                window.Show();
                Layout(window);
                var mobile = main.GetVisualDescendants().OfType<MobileMusicView>().Single();
                mobile.OpenTrackDetails();
                Layout(window);
                var sheet = mobile.FindControl<InterruptibleSongSheet>("MobileTrackSheet")!;
                var previewSlot = mobile.FindControl<SongDetailsView>("MobileSongDetails")!.FindControl<ChartPreviewSlot>("ChartPreviewHost")!;
                var handle = Find(sheet, "PART_Handle");
                var compact = BoundsIn(handle, window).Center;
                var travel = sheet.PanelOffset;
                var upper = compact - new Vector(0, travel * .8);
                var clock = new ManualFrameClock();
                using var frames = clock.Install();
                ArcMotion.SetLevel(window, ArcMotionLevel.Full);
                void Advance(int milliseconds)
                {
                    clock.Advance(TimeSpan.FromMilliseconds(milliseconds), TimeSpan.FromMilliseconds(5));
                    Layout(window);
                }
                using (var finger = window.TouchBegin(compact, RawInputModifiers.None))
                {
                    window.TouchMove(finger, upper, RawInputModifiers.None);
                    Advance(16);
                    await Task.Delay(550, token);
                    TestAssert.True(sheet.IsDragging && !sheet.IsFullyExpanded && workspace.EagerVideoRequests == 0
                        && workspace.PreviewRequests == 0 && workspace.PreviewPreparations == 0
                        && previewSlot.Child is { IsEffectivelyVisible: true } and not ChartPreviewPane
                        && !previewSlot.GetVisualDescendants().OfType<ChartLoadIndicator>().Any(indicator => indicator.IsEffectivelyVisible)
                        && workspace.VideoRequests == 0 && workspace.Media.VideoStarts == 0 && workspace.Media.OpenCount == 0,
                        "Holding the drawer just short of fully expanded must leave the score, PV and audio unopened.");
                    window.TouchEnd(finger, upper, RawInputModifiers.None);
                }
                Advance(50);
                await Task.Delay(550, token);
                TestAssert.True(!sheet.IsFullyExpanded && previewSlot.Child is { IsEffectivelyVisible: true } and not ChartPreviewPane
                    && workspace.PreviewRequests == 0 && workspace.PreviewPreparations == 0,
                    "A released drawer still waits while its expansion animation is in progress.");
                Advance(300);
                await sheet.SheetUpdate.WaitAsync(token);
                var settledAt = Stopwatch.GetTimestamp();
                TestAssert.True(workspace.PreviewRequests == 0 && workspace.PreviewPreparations == 0,
                    "The fully expanded drawer must display its placeholder before opening the chart.");
                await WaitAsync(() => previewSlot.GetVisualDescendants().OfType<ChartLoadIndicator>().Any(indicator => indicator.IsEffectivelyVisible));
                await WaitAsync(() => workspace.PreviewRequests > 0 || workspace.PreviewPreparations > 0);
                TestAssert.True(Stopwatch.GetElapsedTime(settledAt) >= TimeSpan.FromMilliseconds(450),
                    "Preview preparation must wait approximately 500 ms after the sheet settles.");
                await WaitAsync(() => FindPreviewSurface(previewSlot)?.Child is NativeChartSurface);
                TestAssert.True(FindPreviewSurface(previewSlot)?.Clip is EllipseGeometry,
                    "The first frame of a prepared mobile preview must open from the centered aperture.");
                Advance(240);
                await WaitAsync(() => workspace.Media.VideoStarts == 1 && workspace.Media.VideoActive && owner.NativeChartPreview is not null);
                TestAssert.True(sheet.IsFullyExpanded && workspace.VideoRequests == 1 && workspace.EagerVideoRequests == 0,
                    "The settled expanded drawer may load one PV without reopening the preview soundtrack.");

                var full = BoundsIn(handle, window).Center;
                using (var finger = window.TouchBegin(full, RawInputModifiers.None))
                {
                    var half = full + new Vector(0, travel / 3);
                    window.TouchMove(finger, half, RawInputModifiers.None);
                    Advance(16);
                    await WaitAsync(() => !workspace.Media.VideoActive);
                    TestAssert.True(sheet.IsDragging && !sheet.IsFullyExpanded && workspace.VideoRequests == 1,
                        "Dragging down must freeze video production without starting another load.");
                    var lower = full + new Vector(0, travel);
                    window.TouchMove(finger, lower, RawInputModifiers.None);
                    window.TouchEnd(finger, lower, RawInputModifiers.None);
                }
                Advance(300);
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

        private static Decorator? FindPreviewSurface(ChartPreviewSlot slot) =>
            (slot.Child as ChartPreviewPane)?.FindControl<Decorator>("PreviewSurface");
    }
}
