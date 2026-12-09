#nullable enable

using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.VisualTree;
using MajMusic.Core.Abstractions;
using MajMusic.Core.Models;
using MajMusic.Core.Playback;
using MajMusic.Presentation.Theme;
using MajMusic.Presentation.ViewModels;
using MajMusic.Presentation.Views;
using MajMusicView;
using SkiaSharp;
using TKCode.Arc.Motion;

namespace MajMusic.Tests
{
    internal static partial class SongDetailsLayoutTests
    {
        /// <summary>Checks the native preview through the same desktop difficulty and transport UI.</summary>
        internal static async Task RunNativeEntryAsync()
        {
            await using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessFullMotionTestApplication));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(22));
            await session.Dispatch<bool>(async () =>
            {
                await CheckPreviewBackgroundAsync(timeout.Token);
                await CheckRenderedVideoRevealAsync(timeout.Token);
                await CheckDrawerVideoTransferAsync(timeout.Token);
                await CheckResponsivePreviewTransferAsync(timeout.Token);
                var workspace = new NativeEntryWorkspace();
                workspace.Library[0] = workspace.Library[0] with
                {
                    SourceName = "MajNet",
                    AudioInfo = new AudioStreamInfo { BitrateBitsPerSecond = 128000, SampleRateHz = 44100 }
                };
                await using var owner = new MainViewModel(workspace, new PlaybackService(new LibraryExperienceTests.ExperienceBackend()));
                await owner.InitializeAsync().WaitAsync(timeout.Token);
                owner.ShowLibraryModeCommand.Execute(null);
                await owner.HomeUpdate.WaitAsync(timeout.Token);
                owner.SelectedTrack = workspace.Library[0];
                var main = new MainView { DataContext = owner };
                var window = new Window { Content = main, Width = 1100, Height = 800 };
                ArcMotion.SetLevel(window, ArcMotionLevel.Off);
                try
                {
                    window.Show();
                    Layout(window);
                    Tap(window, main.FindControl<Control>("DesktopExpandDetailsButton")!);
                    while (owner.SelectedMajViewDifficulty == 0)
                    {
                        await Task.Delay(5, timeout.Token);
                        Layout(window);
                    }
                    Layout(window);
                    var details = main.FindControl<DesktopSongDetailsView>("DesktopSongDetails")!;
                    TestAssert.True(owner.IsSongChartPreviewSelected && owner.SelectedMajViewDifficulty == 5,
                        "The desktop details entry must open the highest playable difficulty directly.");
                    TapTab(window, details, "DesktopSongPreviewTabs", 0);
                    var clock = new ManualFrameClock();
                    using var manual = clock.Install();
                    ArcMotion.SetLevel(window, ArcMotionLevel.Full);
                    await CheckDelayedSurfaceAsync(window, details, workspace, clock, timeout.Token);
                    var pane = details.GetVisualDescendants().OfType<ChartPreviewPane>().Single();
                    var slot = pane.FindControl<Decorator>("PreviewSurface")!;
                    var original = slot.Child;
                    ArcMotion.SetLevel(window, ArcMotionLevel.Off);
                    TestAssert.True(owner.MajViewAddress?.Scheme == "majmusic-view"
                        && !workspace.Media.Prepared, "The normal difficulty entry draws the native schedule before waiting for audio or a WebView.");
                    workspace.Media.AllowOpen.TrySetResult();
                    while (!owner.CanSeek)
                    {
                        await Task.Delay(5, timeout.Token);
                    }
                    var openCount = workspace.Media.OpenCount;
                    await owner.SelectMajViewDifficultyAsync(4).WaitAsync(timeout.Token);
                    while (workspace.Preview?.Chart?.Notes.Count != 3 || !owner.CanSeek)
                    {
                        await Task.Delay(5, timeout.Token);
                    }
                    Layout(window);
                    TestAssert.True(ReferenceEquals(original, slot.Child) && workspace.Media.OpenCount == openCount,
                        "Changing difficulty updates the same composed playfield and media session.");

                    var stage = pane.FindControl<PracticeStage>("Stage")!;
                    var menu = pane.FindControl<Button>("PracticeSettings")!;
                    var full = pane.FindControl<Button>("PracticeFullscreen")!;
                    var play = main.FindControl<Control>("TransportButton")!;
                    var slider = main.FindControl<TKCode.Arc.Slider>("PlaybackTimeline")!;
                    var overview = pane.FindControl<PracticeTimeline>("PracticeOverview")!;
                    var speed = pane.FindControl<Button>("PracticeSpeedButton")!;
                    AssertCornerLayout(stage, BoundsIn(Find(stage, "PracticeDisc"), stage));
                    var chartBackdrop = new SolidColorBrush();
                    details.Resources.Add("MusicPanelBrush", chartBackdrop);
                    CheckChartSurround(window, pane, chartBackdrop);
                    details.Resources.Remove("MusicPanelBrush");
                    TestAssert.True(menu.IsEffectivelyVisible && speed.IsEffectivelyVisible
                        && play.IsEffectivelyVisible && slider.IsEffectivelyVisible && !overview.IsEffectivelyVisible,
                        "Inline practice uses the MajMusic transport below the chart and the existing corner controls.");
                    TestAssert.True(owner.ChartWaveform is null, "Inline practice defers requesting the audio waveform.");

                    Tap(window, play);
                    TestAssert.True(owner.IsPlaying, "The main MajMusic play button starts the preview.");
                    while (!workspace.Media.Playing)
                    {
                        await Task.Delay(5, timeout.Token);
                        Layout(window);
                    }
                    var start = BoundsIn(ArcTestVisuals.SliderThumb(slider), window).Center;
                    var target = BoundsIn(slider, window).Center;
                    window.MouseDown(start, MouseButton.Left);
                    window.MouseMove(target, RawInputModifiers.LeftMouseButton);
                    TestAssert.True(owner.IsSeeking, "Dragging the real thumb starts a chart seek.");
                    window.MouseUp(target, MouseButton.Left);
                    await owner.TransportUpdate.WaitAsync(timeout.Token);
                    Layout(window);
                    TestAssert.True(owner.TimelineCursor.Seconds > 0 && !owner.IsPlaying,
                        $"The main MajMusic seek bar scrubs the preview and leaves it paused: {owner.TimelineCursor.Seconds} s, playing={owner.IsPlaying}.");
                    Tap(window, play);
                    TestAssert.True(owner.IsPlaying && owner.TimelineCursor.Seconds > 0,
                        "The play button resumes the chart from the chosen position.");
                    Tap(window, play);
                    TestAssert.True(!owner.IsPlaying && owner.TimelineCursor.Seconds > 0,
                        "Pausing keeps the current chart position.");

                    Tap(window, full);
                    TestAssert.True(owner.IsChartFullscreen && ReferenceEquals(original, slot.Child)
                        && overview.IsEffectivelyVisible && !play.IsEffectivelyVisible,
                        "Fullscreen practice restores the MajMusic timeline rail and keeps the same playfield.");
                    while (owner.ChartWaveform is null)
                    {
                        await Task.Delay(5, timeout.Token);
                    }
                    TestAssert.True(ReferenceEquals(workspace.Media.Waveform, owner.ChartWaveform),
                        "Entering native fullscreen practice supplies the audio waveform to the timeline.");
                    AssertFullscreenPractice(stage);
                    Tap(window, pane.FindControl<Button>("PracticeBack")!);
                    TestAssert.True(!owner.IsChartFullscreen && play.IsEffectivelyVisible,
                        "The practice back control restores the inline preview and main transport.");

                    Tap(window, speed);
                    var speedPicker = window.GetVisualDescendants().OfType<ChartSpeedPicker>().Single();
                    var halfSpeed = speedPicker.GetVisualDescendants().OfType<Button>()
                        .Single(button => Equals(button.Content, "0.5×"));
                    Tap(window, halfSpeed);
                    while (owner.ChartOptions.Speed != 0.5)
                    {
                        await Task.Delay(5, timeout.Token);
                    }
                    Tap(window, menu);
                    var dialog = window.GetVisualDescendants().OfType<ChartPracticeDialog>().Single();
                    var picker = dialog.GetLogicalDescendants().OfType<ComboBox>().Single();
                    TestAssert.True(picker.Items.Select(item => item?.ToString()).SequenceEqual(new[] { "标准", "DX" }),
                        "The native preview must offer exactly the two bundled skins.");
                    picker.SelectedIndex = 1;
                    var save = dialog.GetLogicalDescendants().OfType<Button>().Single(button => Equals(button.Content, "保存"));
                    Tap(window, save);
                    while (owner.ChartOptions.Skin != ChartSkinPreset.Dx)
                    {
                        await Task.Delay(5, timeout.Token);
                        Layout(window);
                    }
                    TestAssert.Equal(ChartSkinPreset.Dx, owner.ChartOptions.Skin, "Selecting DX must save and apply it immediately.");
                    TestAssert.True(ReferenceEquals(original, slot.Child) && workspace.Media.OpenCount == openCount,
                        "Switching skin must keep the same preview and media.");

                    owner.IsSongDetailsExpanded = false;
                    window.Width = 390;
                    window.Height = 844;
                    Layout(window);
                    var mobile = main.GetVisualDescendants().OfType<MobileMusicView>().Single();
                    mobile.OpenTrackDetails();
                    var sheet = mobile.FindControl<InterruptibleSongSheet>("MobileTrackSheet")!;
                    TestAssert.True(owner.PlaybackTrack is null && owner.MusicTransportTrack?.Id == owner.SelectedTrack?.Id,
                        "Leaving practice before loading an audio queue retains the inspected song as the pending transport.");
                    sheet.IsExpanded = true;
                    await sheet.SheetUpdate.WaitAsync(timeout.Token);
                    while (owner.SelectedMajViewDifficulty == 0)
                    {
                        await Task.Delay(5, timeout.Token);
                        Layout(window);
                    }
                    await owner.SongSocialUpdate.WaitAsync(timeout.Token);
                    Layout(window);
                    var mobileDetails = mobile.FindControl<SongDetailsView>("MobileSongDetails")!;
                    TestAssert.True(owner.IsSongChartPreviewSelected && owner.SelectedMajViewDifficulty == 5,
                        "Opening phone details starts on the highest difficulty, independently of the previous desktop selection.");
                    TapTab(window, mobileDetails, "SongPreviewSegments", 0);
                    ArcMotion.SetLevel(window, ArcMotionLevel.Full);
                    TapTab(window, mobileDetails, "SongPreviewSegments", 5);
                    var mobileSlot = mobileDetails.FindControl<ChartPreviewSlot>("ChartPreviewHost")!;
                    var mobileMotion = mobileDetails.FindControl<DetailPaneTransition>("MobileDetailsPaneMotion")!;
                    TestAssert.True(mobileMotion.HasSnapshot && FindPreviewSurface(mobileSlot)?.Child is null,
                        "The mobile tab animates with a placeholder before loading its chart.");
                    clock.Advance(TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(10));
                    Layout(window);
                    while (FindPreviewSurface(mobileSlot)?.Child is not NativeChartSurface || !owner.CanSeek)
                    {
                        await Task.Delay(5, timeout.Token);
                        Layout(window);
                    }
                    var mobilePane = (ChartPreviewPane)mobileSlot.Child!;
                    var mobileHost = FindPreviewSurface(mobileSlot)!;
                    TestAssert.True(!mobileMotion.HasSnapshot, "The mobile chart only attaches after its tab settles.");
                    clock.Advance(TimeSpan.FromMilliseconds(240), TimeSpan.FromMilliseconds(5));
                    TestAssert.Equal(1d, mobileHost.Opacity, "The mobile preview fades in over the settled placeholder.");
                    ArcMotion.SetLevel(window, ArcMotionLevel.Off);
                    var mobileStage = mobilePane.FindControl<PracticeStage>("Stage")!;
                    var phoneSurface = mobileHost.Child;
                    var mobileTimeline = mobilePane.FindControl<PracticeTimeline>("PracticeOverview")!;
                    var mobileFull = mobilePane.FindControl<Button>("PracticeFullscreen")!;
                    TestAssert.True(owner.ChartWaveform is null, "The phone preview starts without a waveform from the earlier desktop session.");
                    var screenshots = Path.Combine(Environment.CurrentDirectory, "artifacts", "social-details");
                    Directory.CreateDirectory(screenshots);
                    var strip = mobile.FindControl<ChartSourceStrip>("MobileChartSourceStrip")!;
                    TestAssert.True(string.IsNullOrEmpty(mobile.FindControl<TextBlock>("MobileDetailDuration")!.Text)
                        && !string.IsNullOrEmpty(owner.DurationText) && owner.DurationText != "--:--"
                        && mobile.FindControl<TextBlock>("MobileDetailEncoding")!.Text == "MajNet · 128 kbps · 44.1 kHz",
                        "The bottom card places the encoding next to its source and the chart duration by the seek bar.");
                    var chartBounds = Find(mobileDetails, "ChartPreviewHost");
                    var chartWorkspace = Find(mobileDetails, "ChartWorkspace");
                    foreach (var size in new[] { new Size(420, 760), new Size(360, 640), new Size(390, 844) })
                    {
                        window.Width = size.Width;
                        window.Height = size.Height;
                        Layout(window);
                        var playButton = Find(mobile, "MobilePlayPauseButton");
                        // The headless input snapshot can still describe the previous viewport after a resize.
                        while (window.InputHitTest(BoundsIn(playButton, window).Center) is not Visual hit
                            || !hit.GetSelfAndVisualAncestors().Contains(playButton))
                        {
                            await Task.Delay(5, timeout.Token);
                            Layout(window);
                        }
                        var chart = BoundsIn(chartBounds, window);
                        var line = BoundsIn(strip, window);
                        var seekRow = BoundsIn(Find(mobile, "MobileSeekRow"), window);
                        var player = BoundsIn(Find(mobile, "MobileMiniPlayer"), window);
                        var playerSlot = BoundsIn(Find(mobile, "MobilePlayerSlot"), window);
                        var handle = BoundsIn(Find(sheet, "PART_Handle"), window);
                        TestAssert.True(Math.Abs(player.Top - handle.Top) <= 2 && Math.Abs(player.Bottom - playerSlot.Bottom) <= 1,
                            $"The pending song's player must extend from the chart drawer handle to the transport slot at {size}.");
                        TestAssert.Equal(0d, Find(sheet, "PART_Surface").Opacity,
                            $"The preview drawer must expose the joined player face down to its footer at {size}.");
                        var workspaceBounds = BoundsIn(chartWorkspace, window);
                        TestAssert.True(chart.Width > 180 && chart.Height > 180 && chart == workspaceBounds
                            && ReferenceEquals(mobileHost.Child, phoneSurface),
                            $"Resizing must keep the same native chart stretched across its viewport at {size}: {chart} in {workspaceBounds}.");
                        AssertCornerLayout(mobileStage, BoundsIn(Find(mobileStage, "PracticeDisc"), mobileStage));
                        TestAssert.True(strip.IsEffectivelyVisible && line.Height is >= 24 and <= 44
                            && line.Top >= seekRow.Bottom - 1 && line.Bottom <= player.Bottom,
                            $"The phone shows one source row below the seek bar inside the player at {size}.");
                    }
                    TestAssert.True(ReferenceEquals(strip.Document, owner.ChartSourceDocument)
                        && strip.Document is not null && owner.BeginSeek(),
                        "Inline source must share the playable chart's document and clock.");
                    owner.PositionSeconds = .1;
                    var previousLine = strip.CenteredLine;
                    ArcMotion.SetLevel(window, ArcMotionLevel.Full);
                    owner.PositionSeconds = .6;
                    clock.Advance(TimeSpan.FromMilliseconds(110), TimeSpan.FromMilliseconds(10));
                    var currentLine = strip.Document!.Lines.Count - 1;
                    TestAssert.True(strip.CenteredLine > previousLine && strip.CenteredLine < currentLine,
                        "An adjacent source row rolls through the phone's one-line viewport.");
                    clock.Advance(TimeSpan.FromMilliseconds(175), TimeSpan.FromMilliseconds(10));
                    ArcMotion.SetLevel(window, ArcMotionLevel.Off);
                    await owner.CommitSeekAsync();
                    TestAssert.True(owner.ChartSourceActiveLine == currentLine && Math.Abs(strip.CenteredLine - currentLine) < .01,
                        "On settling, the inline row and chart judgement must agree after a seek.");
                    SaveFrame(window, Path.Combine(screenshots, "ui-native-phone-chart-inline.png"));
                    using (mobileDetails.SetValue(SongDetailsView.BackgroundProperty, chartBackdrop, BindingPriority.Animation))
                    {
                        CheckChartSurround(window, mobilePane, chartBackdrop);
                    }
                    var sourceToggle = mobileDetails.FindControl<Button>("MobileSourceToggle")!;
                    TestAssert.True(Equals(sourceToggle.Content, "时序") && !sourceToggle.Classes.Contains("active")
                        && Avalonia.Automation.AutomationProperties.GetName(sourceToggle) == "显示谱面时序",
                        "The phone gives the chart reader a labeled toggle.");
                    Tap(window, sourceToggle);
                    var sourceHost = mobileDetails.FindControl<Border>("MobileSourceHost")!;
                    TestAssert.True(sourceHost.Child is ChartSourcePane && sourceHost.IsEffectivelyVisible
                        && !strip.IsEffectivelyVisible && sourceHost.Bounds.Height > 100
                        && sourceToggle.Classes.Contains("active") && Avalonia.Automation.AutomationProperties.GetName(sourceToggle) == "收起谱面时序"
                        && ReferenceEquals(phoneSurface, mobileHost.Child),
                        "Opening the full reader replaces the single line and keeps the mounted native playfield.");
                    var fullReader = ((ChartSourcePane)sourceHost.Child!).FindControl<ChartSourceReader>("SourceReader")!;
                    var sourceStart = BoundsIn(fullReader, window).Center;
                    var beforeSourceDrag = fullReader.CenteredLine;
                    SwipeSource(sourceStart, 70);
                    TestAssert.True(fullReader.CenteredLine < beforeSourceDrag && sheet.IsExpanded,
                        "A vertical note-list swipe must scroll independently of the expanded drawer.");
                    SwipeSource(sourceStart, -70);
                    TestAssert.True(fullReader.CenteredLine > beforeSourceDrag - .01 && sheet.IsExpanded,
                        "The reader must also scroll in the opposite direction without moving the drawer.");
                    var sourceBounds = BoundsIn(sourceHost, window);
                    SwipeSource(new Point(sourceBounds.Left + 2, sourceStart.Y), 70);
                    TestAssert.True(sheet.IsExpanded && sheet.PanelOffset < .01,
                        "A pull from the painted reader frame must also leave the outer drawer in place.");

                    void SwipeSource(Point start, double distance)
                    {
                        var end = start + new Vector(0, distance);
                        using var touch = window.TouchBegin(start, RawInputModifiers.None);
                        window.TouchMove(touch, end, RawInputModifiers.None);
                        window.TouchEnd(touch, end, RawInputModifiers.None);
                        Layout(window);
                    }

                    SaveFrame(window, Path.Combine(screenshots, "ui-native-phone-chart-source.png"));
                    var divider = mobileDetails.FindControl<GridSplitter>("MobileSourceDivider")!;
                    var chartHeight = chartBounds.Bounds.Height;
                    var readerHeight = sourceHost.Bounds.Height;
                    DragSourceDivider(window, divider, new Vector(0, 40));
                    var resizedHeight = chartBounds.Bounds.Height;
                    TestAssert.True(resizedHeight > chartHeight + 25 && sourceHost.Bounds.Height < readerHeight - 25
                        && sheet.IsExpanded, $"A vertical touch must resize both panels without moving the sheet: {chartHeight} to {resizedHeight}.");
                    window.Width = 360;
                    window.Height = 640;
                    Layout(window);
                    var shortBounds = BoundsIn(chartBounds, window);
                    TestAssert.True(shortBounds.Height > 100 && BoundsIn(sourceHost, window).Top >= shortBounds.Bottom
                        && divider.IsEffectivelyVisible && !strip.IsEffectivelyVisible,
                        "Both panes remain available and resizable on a small phone.");
                    window.Height = 844;
                    window.Width = 640;
                    Layout(window);
                    var chartWidth = chartBounds.Bounds.Width;
                    DragSourceDivider(window, divider, new Vector(-45, 0));
                    TestAssert.True(chartBounds.Bounds.Width < chartWidth - 25 && sourceHost.Bounds.X > chartBounds.Bounds.Right
                        && !strip.IsEffectivelyVisible, "The wide phone workspace exposes the same divider between columns.");
                    window.Width = 390;
                    Layout(window);
                    TestAssert.True(Math.Abs(resizedHeight - chartBounds.Bounds.Height) < 2, "Returning to portrait preserves its split.");
                    TestAssert.True(RequestSystemBack(window) && !sourceHost.IsVisible && strip.IsEffectivelyVisible && sheet.IsExpanded,
                        "Android back closes the reader, restores the single line and leaves the sheet open.");
                    Tap(window, sourceToggle);
                    TestAssert.True(Math.Abs(resizedHeight - chartBounds.Bounds.Height) < 2 && !strip.IsEffectivelyVisible,
                        "Reopening the reader restores the preferred panel sizes and hides the compact line.");
                    Tap(window, mobileFull);
                    TestAssert.True(sheet.Margin == default && sheet.PanelGutter == default,
                        "Fullscreen practice must reclaim the song drawer's top, side and transport gutters.");
                    TestAssert.True(!strip.IsEffectivelyVisible, "The regular player strip must yield its height to fullscreen practice.");
                    TestAssert.True(!sourceHost.IsEffectivelyVisible, "Fullscreen gives the entire viewport to practice.");
                    TestAssert.True(owner.IsChartFullscreen && mobileTimeline.IsEffectivelyVisible
                        && mobileTimeline.Bounds.Width > 100 && ReferenceEquals(mobileHost.Child, phoneSurface),
                        "Phone fullscreen exposes the practice timeline without replacing the playfield.");
                    while (owner.ChartWaveform is null)
                    {
                        await Task.Delay(5, timeout.Token);
                    }
                    TestAssert.True(ReferenceEquals(workspace.Media.Waveform, owner.ChartWaveform) && owner.ChartWaveform.Any(peak => peak > 0),
                        "Phone fullscreen supplies the audio waveform to the visible practice timeline.");
                    AssertFullscreenPractice(mobileStage);
                    var startingPosition = owner.TimelineCursor.Seconds;
                    var seekDirection = startingPosition < owner.DurationSeconds / 2 ? 1 : -1;
                    var seekStart = mobileTimeline.TranslatePoint(new Point(mobileTimeline.Bounds.Width / 2, mobileTimeline.Bounds.Height / 2), window)!.Value;
                    var seekEnd = seekStart + new Vector(seekDirection * mobileTimeline.Bounds.Width / 4, 0);
                    using (var touch = window.TouchBegin(seekStart, RawInputModifiers.None))
                    {
                        window.TouchMove(touch, seekEnd, RawInputModifiers.None);
                        window.TouchEnd(touch, seekEnd, RawInputModifiers.None);
                    }
                    Layout(window);
                    var targetPosition = owner.TimelineCursor.Seconds;
                    while (workspace.Media.Position != targetPosition)
                    {
                        await Task.Delay(5, timeout.Token);
                    }
                    TestAssert.True((targetPosition - startingPosition) * seekDirection > 1 && sheet.IsExpanded,
                        "Touch dragging moves the audio position in the requested direction without moving the details drawer.");
                    Tap(window, mobilePane.FindControl<Button>("PracticeBack")!);
                    TestAssert.True(sourceHost.IsEffectivelyVisible, "Exiting fullscreen restores the mobile source layout.");
                    TestAssert.True(!owner.IsChartFullscreen && sheet.IsExpanded && ReferenceEquals(mobileHost.Child, phoneSurface),
                        "Phone practice back returns to the same expanded details and preview.");
                }
                finally
                {
                    window.Close();
                }
                await CheckFullscreenRotationAsync(timeout.Token);
                return true;
            }, timeout.Token);
        }

        /// <summary>Moves one playing preview between the tablet shells without replaying its media or seek.</summary>
        /// <param name="token">Cancels a missing preview or transport acknowledgement.</param>
        private static async Task CheckResponsivePreviewTransferAsync(CancellationToken token)
        {
            var workspace = new NativeEntryWorkspace { UsesNativeChartPreview = true, DeferredVideoPath = "pv.mp4" };
            workspace.Media.AllowOpen.SetResult();
            await using var owner = new MainViewModel(workspace, new PlaybackService(new LibraryExperienceTests.ExperienceBackend()));
            await owner.InitializeAsync().WaitAsync(token);
            owner.ShowLibraryModeCommand.Execute(null);
            await owner.HomeUpdate.WaitAsync(token);
            owner.SelectedTrack = workspace.Library[0];
            var main = new MainView(useViewportAspectRatio: true) { DataContext = owner };
            var window = new Window { Content = main, Width = 920, Height = 1160 };
            ArcMotion.SetLevel(window, ArcMotionLevel.Off);
            try
            {
                window.Show();
                Layout(window);
                await owner.OpenDefaultMajViewAsync().WaitAsync(token);
                while (!owner.CanSeek || !owner.TogglePlayPauseCommand.CanExecute(null) || workspace.Media.VideoStarts == 0)
                {
                    await Task.Delay(5, token);
                    Layout(window);
                }
                var preview = owner.NativeChartPreview!;
                TestAssert.True(owner.BeginSeek(), "The rotation preview must have a working seek bar.");
                owner.PositionSeconds = 3;
                await owner.CommitSeekAsync().WaitAsync(token);
                owner.TogglePlayPauseCommand.Execute(null);
                while (!owner.IsPlaying || !workspace.Media.Playing)
                {
                    await Task.Delay(5, token);
                }
                var opens = workspace.Media.OpenCount;
                var position = owner.PositionSeconds;
                var renderer = main.GetVisualDescendants().OfType<NativeChartSurface>()
                    .Single(surface => surface.IsEffectivelyVisible && ReferenceEquals(surface.Session, preview));
                foreach (var (width, height) in new[] { (1160, 920), (920, 1160), (1160, 920), (920, 1160) })
                {
                    window.Width = width;
                    window.Height = height;
                    Layout(window);
                    TestAssert.True(main.IsMobileLayout == (width <= height) && owner.IsSongDetailsExpanded
                        && owner.IsPlaying && ReferenceEquals(owner.NativeChartPreview, preview)
                        && workspace.Media.OpenCount == opens && owner.PositionSeconds >= position - .01
                        && workspace.Media.VideoActive && workspace.Media.VideoStarts == 1,
                        "Rotation must preserve the live chart, PV, playback and cursor while adapting the shell.");
                    TestAssert.True(main.GetVisualDescendants().OfType<NativeChartSurface>()
                        .Any(surface => surface.IsEffectivelyVisible && ReferenceEquals(surface, renderer)),
                        "The new shell must immediately attach the retained playfield renderer.");
                }
                owner.IsSongDetailsExpanded = false;
                TestAssert.True(owner.NativeChartPreview is null, "Explicitly closing rotated details must release the preview.");
            }
            finally
            {
                window.Close();
            }
        }

        /// <summary>Retains the native playfield across rotation in fullscreen and applies the new shell on exit.</summary>
        private static async Task CheckFullscreenRotationAsync(CancellationToken token)
        {
            var workspace = new NativeEntryWorkspace();
            workspace.Media.AllowOpen.TrySetResult();
            await using var owner = new MainViewModel(workspace, new PlaybackService(new LibraryExperienceTests.ExperienceBackend()));
            await owner.InitializeAsync().WaitAsync(token);
            owner.ShowLibraryModeCommand.Execute(null);
            await owner.HomeUpdate.WaitAsync(token);
            var track = workspace.Library[0];
            owner.SelectedTrack = track;
            var main = new MainView(useViewportAspectRatio: true) { DataContext = owner };
            var window = new Window { Content = main, Width = 1100, Height = 800 };
            ArcMotion.SetLevel(window, ArcMotionLevel.Off);
            try
            {
                window.Show();
                Layout(window);
                await owner.OpenDefaultMajViewAsync().WaitAsync(token);
                Layout(window);
                var preview = owner.NativeChartPreview;
                var surface = main.GetVisualDescendants().OfType<NativeChartSurface>().Single();
                owner.IsChartFullscreen = true;
                Layout(window);
                window.Width = 840;
                window.Height = 1020;
                Layout(window);
                TestAssert.True(owner.IsChartFullscreen && preview is not null && !main.IsMobileLayout
                    && ReferenceEquals(preview, owner.NativeChartPreview) && surface.IsAttachedToVisualTree(),
                    "Rotation must retain the active chart's fullscreen host and its native surface.");

                owner.IsChartFullscreen = false;
                Layout(window);
                TestAssert.True(!owner.IsChartFullscreen && main.IsMobileLayout && owner.SelectedTrack?.Id == track.Id
                    && main.GetVisualDescendants().OfType<MobileMusicView>().Single().IsEffectivelyVisible,
                    "Exiting fullscreen must apply the current portrait viewport without changing the selected song.");
            }
            finally
            {
                window.Close();
            }
        }

        /// <summary>Checks the pixels of the mounted native chart against two contrasting detail card surfaces.</summary>
        private static void CheckChartSurround(Window window, ChartPreviewPane pane, SolidColorBrush backdrop)
        {
            var disc = BoundsIn(Find(pane, "PracticeDisc"), window);
            foreach (var color in new[] { Colors.Gold, Colors.DodgerBlue })
            {
                backdrop.Color = color;
                Layout(window);
                using var frame = HeadlessFrames.Capture(window);
                SKColor Sample(double x, double y) => frame.GetPixel(
                    (int)((disc.X + disc.Width * x) * window.RenderScaling),
                    (int)((disc.Y + disc.Height * y) * window.RenderScaling));

                var expected = new SKColor(color.R, color.G, color.B);
                TestAssert.True(Sample(.2, .035) == expected && Sample(.8, .035) == expected,
                    $"The native chart must reveal its host at both top shoulders: expected {expected}, got {Sample(.2, .035)} and {Sample(.8, .035)}.");
                TestAssert.True(Sample(.5, .35) == SKColors.Black
                    && Enumerable.Range(1, 149).Select(index => Sample(.5, index / 1000d)).Any(pixel => pixel.Red > 200 && pixel.Green > 200 && pixel.Blue > 200),
                    "The native chart must still paint its dark disc and bright judgment ring over both backdrops.");
            }
        }

        private static void DragSourceDivider(Window window, GridSplitter divider, Vector distance)
        {
            var start = divider.TranslatePoint(new Rect(divider.Bounds.Size).Center, window)!.Value;
            using var touch = window.TouchBegin(start, RawInputModifiers.None);
            window.TouchMove(touch, start + distance / 3, RawInputModifiers.None);
            window.TouchMove(touch, start + distance, RawInputModifiers.None);
            window.TouchEnd(touch, start + distance, RawInputModifiers.None);
            Layout(window);
        }

        private static async Task CheckDelayedSurfaceAsync(Window window, DesktopSongDetailsView details,
            NativeEntryWorkspace workspace, ManualFrameClock clock, CancellationToken token)
        {
            var releaseAssets = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            workspace.AssetsReady = releaseAssets.Task;
            var requests = workspace.PreviewRequests;
            var preparations = workspace.PreviewPreparations;
            TapTab(window, details, "DesktopSongPreviewTabs", 5);
            var previewSlot = details.FindControl<ChartPreviewSlot>("ChartPreviewHost")!;
            var tabs = details.FindControl<DetailPaneTransition>("DesktopDiscussionTransition")!;
            clock.Advance(TimeSpan.FromMilliseconds(110), TimeSpan.FromMilliseconds(5));
            Layout(window);
            await Task.Delay(550, token);
            TestAssert.True(tabs.HasSnapshot && tabs.TransitionProgress is > 0 and < 1
                && previewSlot.IsEffectivelyVisible && FindPreviewSurface(previewSlot)?.Child is null
                && !previewSlot.GetVisualDescendants().OfType<ChartLoadIndicator>().Any(indicator => indicator.IsEffectivelyVisible)
                && workspace.PreviewRequests == requests && workspace.PreviewPreparations == preparations,
                "A tab held mid-transition still presents only its placeholder after 500 ms.");
            clock.Advance(TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(5));
            Layout(window);
            TestAssert.True(!tabs.HasSnapshot && workspace.PreviewRequests == requests && workspace.PreviewPreparations == preparations,
                "Settling starts the delay before any preview preparation.");

            TapTab(window, details, "DesktopSongPreviewTabs", 0);
            clock.Advance(TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(5));
            Layout(window);
            await Task.Delay(550, token);
            TestAssert.True(workspace.PreviewRequests == requests && workspace.PreviewPreparations == preparations
                && FindPreviewSurface(previewSlot)?.Child is null,
                "Returning to comments cancels a pending chart before it reaches the workspace.");

            TapTab(window, details, "DesktopSongPreviewTabs", 5);
            clock.Advance(TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(5));
            Layout(window);
            var settledAt = Stopwatch.GetTimestamp();
            TestAssert.True(workspace.PreviewRequests == requests && workspace.PreviewPreparations == preparations
                && FindPreviewSurface(previewSlot)?.Child is null,
                "Reopening starts a fresh delay with the same placeholder.");
            var progress = previewSlot.GetVisualDescendants().OfType<ChartLoadIndicator>().Single();
            while (!progress.IsEffectivelyVisible)
            {
                await Task.Delay(5, token);
                Layout(window);
            }
            clock.Advance(TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(5));
            Layout(window);
            TestAssert.True(progress.Progress is > 0 and < 1 && workspace.PreviewRequests == requests,
                "The centered ring must advance during the actual wait before starting preview work.");
            while (workspace.PreviewRequests == requests && workspace.PreviewPreparations == preparations)
            {
                await Task.Delay(5, token);
                Layout(window);
            }
            TestAssert.True(Stopwatch.GetElapsedTime(settledAt) >= TimeSpan.FromMilliseconds(450),
                "Desktop chart work must wait approximately 500 ms after its tab settles.");
            releaseAssets.SetResult();
            while (FindPreviewSurface(previewSlot)?.Child is not NativeChartSurface { Session.Chart: { Notes.Count: 2 } })
            {
                await Task.Delay(5, token);
                Layout(window);
            }
            var pane = (ChartPreviewPane)previewSlot.Child!;
            var slot = FindPreviewSurface(previewSlot)!;
            TestAssert.True(slot.Opacity == 0 && slot.Clip is EllipseGeometry && pane.FindControl<PracticeStage>("Stage")!.Opacity == 1,
                "A late surface starts behind a small circular aperture while practice controls stay painted.");
            clock.Advance(TimeSpan.FromMilliseconds(110), TimeSpan.FromMilliseconds(5));
            Layout(window);
            var aperture = ((EllipseGeometry)slot.Clip!).Rect;
            TestAssert.True(slot.Opacity is > 0 and < 1 && aperture.Width > 24 && aperture.Width < slot.Bounds.Width
                && Math.Abs(aperture.Center.X - slot.Bounds.Width / 2) < .1
                && Math.Abs(aperture.Center.Y - slot.Bounds.Height / 2) < .1,
                "The playfield aperture must expand from its center without moving the controls.");
            clock.Advance(TimeSpan.FromMilliseconds(130), TimeSpan.FromMilliseconds(5));
            TestAssert.True(slot.Opacity == 1 && slot.Clip is null, "The revealed playfield must settle at full size and opacity.");
        }

        private static async Task CheckPreviewBackgroundAsync(CancellationToken token)
        {
            var cover = new Uri("avares://MajMusic.Presentation/Assets/MajMusic.png");
            var assets = new ChartPreviewAssets("&inote_5=(120){4}1,E", "track.mp3", cover.ToString(),
                "pv.mp4", [new(5, "12")]);
            foreach (var scenario in new[] { "video", "failed", "cover" })
            {
                var media = new NativeChartSessionTests.TestMedia();
                var reads = 0;
                await using var preview = new MajMusicPreviewSession(
                    scenario == "cover" ? assets with { VideoPath = null } : assets, () => media, (_, _) =>
                    {
                        Interlocked.Increment(ref reads);
                        return Task.FromResult(Avalonia.Platform.AssetLoader.Open(cover));
                    });
                preview.PrepareInitialVisual(token);
                preview.SetIntent(new ChartIntent(1, 1, 1, 0, false, new ChartPracticeOptions(), 1, false, Difficulty: 5));
                while (media.OpenCount == 0)
                {
                    await Task.Delay(5, token);
                }
                media.AllowOpen.SetResult();
                if (scenario != "cover")
                {
                    TestAssert.True(preview.Cover is null && Volatile.Read(ref reads) == 0,
                        "A chart with a pending PV must never paint or decode a temporary cover.");
                    if (scenario == "video")
                    {
                        var frame = new Avalonia.Media.DrawingImage();
                        media.PresentVideoFrame(frame);
                        TestAssert.True(ReferenceEquals(preview.VideoFrame, frame) && preview.Cover is null,
                            "The first PV frame replaces the empty background directly.");
                        continue;
                    }
                    media.ReportVideoUnavailable();
                    media.ReportVideoUnavailable();
                }
                while (preview.Cover is null)
                {
                    await Task.Delay(5, token);
                }
                TestAssert.Equal(1, Volatile.Read(ref reads), "An absent or undecodable PV displays the cover once.");
            }
        }

        private static async Task CheckDrawerVideoTransferAsync(CancellationToken token)
        {
            var video = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var workspace = new NativeEntryWorkspace
            {
                ResolveDeferredVideo = async cancellation =>
                {
                    try
                    {
                        return await video.Task.WaitAsync(cancellation);
                    }
                    catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                    {
                        cancelled.TrySetResult();
                        throw;
                    }
                }
            };
            workspace.Media.AllowOpen.SetResult();
            await using var owner = new MainViewModel(workspace, new PlaybackService(new LibraryExperienceTests.ExperienceBackend()));
            await owner.InitializeAsync().WaitAsync(token);
            owner.SelectedTrack = workspace.Library[0];
            owner.SetDrawerVideoAllowed(false);
            owner.ShowPreviewVideo = false;
            await owner.OpenDefaultMajViewAsync().WaitAsync(token);
            while (workspace.Media.OpenCount == 0)
            {
                await Task.Delay(5, token);
            }
            owner.SetDrawerVideoAllowed(true);
            TestAssert.Equal(0, workspace.VideoRequests, "Disabling PV still allows the soundtrack and chart to open.");
            owner.ShowPreviewVideo = true;
            while (workspace.VideoRequests == 0)
            {
                await Task.Delay(5, token);
            }

            owner.SetDrawerVideoAllowed(false);
            await TestAssert.ExecuteAsync(owner.ShowSongCommentsCommand).WaitAsync(token);
            await cancelled.Task.WaitAsync(token);
            await owner.OpenDefaultMajViewAsync().WaitAsync(token);
            owner.SetDrawerVideoAllowed(true);
            video.SetResult("pv.mp4");
            while (workspace.Preview?.ResolvedVideoPath != "pv.mp4")
            {
                await Task.Delay(5, token);
            }
            TestAssert.True(workspace.VideoRequests == 2 && workspace.Media.VideoStarts == 1,
                "Comments cancel the pending PV, and reopening starts one fresh transfer and opens the video once.");
        }

        private sealed class NativeEntryWorkspace : SocialPresentationTests.SocialWorkspace, IChartPreviewWorkspace, IMajViewPreviewHost
        {
            private static readonly ChartPreviewAssets Assets = new(
                "&title=Native entry\n&first=0\n&lv_4=8\n&lv_5=13\n&inote_4=(120){4}1,2,3,E\n&inote_5=(120){4}8,\n6h[4:4],E",
                "track.mp3", null, null, [new(4, "8"), new(5, "13")]);
            internal NativeChartSessionTests.TestMedia Media { get; } = new();
            internal Task AssetsReady { get; set; } = Task.CompletedTask;
            private int _previewRequests, _previewPreparations, _cachedSourceReads, _eagerVideoRequests, _videoRequests;
            internal int PreviewRequests => Volatile.Read(ref _previewRequests);
            internal int PreviewPreparations => Volatile.Read(ref _previewPreparations);
            internal int CachedSourceReads => Volatile.Read(ref _cachedSourceReads);
            internal int EagerVideoRequests => Volatile.Read(ref _eagerVideoRequests);
            internal int VideoRequests => Volatile.Read(ref _videoRequests);
            internal string? DeferredVideoPath { get; init; }
            internal Func<CancellationToken, Task<string?>>? ResolveDeferredVideo { get; init; }
            internal MajMusicPreviewSession? Preview { get; private set; }
            internal Dictionary<string, CachedChartSource> CachedSources { get; } = new();
            public bool UsesNativeChartPreview { get; init; }

            public Task<CachedChartSource?> TryReadCachedChartSourceAsync(MusicTrack track, CancellationToken cancellationToken = default)
            {
                Interlocked.Increment(ref _cachedSourceReads);
                return Task.FromResult(CachedSources.GetValueOrDefault(track.Id));
            }

            public Task<CachedNativeChartPreview?> TryPrepareCachedNativePreviewAsync(MusicTrack track, bool includeVideo,
                CancellationToken cancellationToken = default)
            {
                Interlocked.Increment(ref _previewPreparations);
                return Task.FromResult<CachedNativeChartPreview?>(null);
            }

            public Task<IReadOnlyList<ChartPreviewDifficulty>> GetChartPreviewDifficultiesAsync(MusicTrack track,
                CancellationToken cancellationToken = default) => Task.FromResult(Assets.Difficulties);

            public Task<ChartPreviewAssets> ResolveChartPreviewAsync(MusicTrack track, bool includeVideo,
                CancellationToken cancellationToken = default) => Task.FromResult(Assets);

            public Task<string?> ResolveChartVideoAsync(MusicTrack track, CancellationToken cancellationToken = default)
            {
                Interlocked.Increment(ref _videoRequests);
                return ResolveDeferredVideo?.Invoke(cancellationToken) ?? Task.FromResult(DeferredVideoPath);
            }

            public async Task<IMajViewPreviewSession> CreateMajViewPreviewAsync(MusicTrack track, bool includeVideo,
                CancellationToken cancellationToken = default)
            {
                Interlocked.Increment(ref _previewRequests);
                if (includeVideo)
                {
                    Interlocked.Increment(ref _eagerVideoRequests);
                }
                await AssetsReady.WaitAsync(cancellationToken);
                Preview = new MajMusicPreviewSession(Assets, () => Media,
                    (_, _) => throw new InvalidOperationException("The fixture has no cover."));
                return Preview;
            }
        }
    }
}
