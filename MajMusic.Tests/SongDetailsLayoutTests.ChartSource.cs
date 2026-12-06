#nullable enable

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using AvaloniaEdit;
using MajMusic.Core.Abstractions;
using MajMusic.Core.Models;
using MajMusic.Core.Playback;
using MajMusic.Presentation.Theme;
using MajMusic.Presentation.ViewModels;
using MajMusic.Presentation.Views;
using TKCode.Arc.Motion;

namespace MajMusic.Tests
{
    internal static partial class SongDetailsLayoutTests
    {
        /// <summary>Runs the desktop source reader and editing integration as a process-isolated UI test.</summary>
        public static Task RunChartSourceAsync() => HeadlessProcessIsolation.RunAsync("chart-source-layout", RunChartSourceHeadlessAsync);

        private static async Task RunChartSourceHeadlessAsync()
        {
            await using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessFullMotionTestApplication));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await session.Dispatch<bool>(async () =>
            {
                ValidateHorizontalFollowThreshold();
                ValidateReaderScrolling();
                ValidateNoteDecay();
                ValidatePartialLinePreparation();
                ValidateCulledSyntaxRuns();
                var clock = new ManualFrameClock();
                using var frames = clock.Install();
                var workspace = new ChartSourceWorkspace();
                var playback = new PlaybackService(new LibraryExperienceTests.ExperienceBackend());
                await using var model = new MainViewModel(workspace, playback);
                ValidateCommentScrollRecycling(model);
                await model.InitializeAsync().WaitAsync(timeout.Token);
                model.ShowLibraryModeCommand.Execute(null);
                await model.HomeUpdate.WaitAsync(timeout.Token);
                model.SelectedTrack = workspace.Library[0];
                var main = new MainView { DataContext = model };
                var window = new Window { Content = main, Width = 1100, Height = 800 };
                ArcMotion.SetLevel(window, ArcMotionLevel.Off);
                var originalFactory = ChartPreviewPane.CreateChartSurface;
                ChartPreviewPane.CreateChartSurface = _ => new Border();
                try
                {
                    window.Show();
                    Layout(window);
                    Tap(window, main.FindControl<Control>("DesktopExpandDetailsButton")!);
                    await main.FindControl<SharedSongCardFlight>("DesktopSongCardFlight")!.MoveUpdate.WaitAsync(timeout.Token);
                    TapTab(window, main.FindControl<DesktopSongDetailsView>("DesktopSongDetails")!, "DesktopSongPreviewTabs", 0);
                    await model.SongSocialUpdate.WaitAsync(timeout.Token);
                    Layout(window);

                    var desktop = main.FindControl<DesktopSongDetailsView>("DesktopSongDetails")!;
                    var pane = desktop.FindControl<ChartSourcePane>("DesktopChartSourcePane")!;
                    var reader = pane.FindControl<ChartSourceReader>("SourceReader")!;
                    var composer = desktop.FindControl<TextBox>("SongCommentInput")!;

                    async Task WaitForAsync(Func<bool> condition)
                    {
                        while (!condition())
                        {
                            await Task.Delay(10, timeout.Token);
                            Layout(window);
                        }
                    }

                    void TapSourceAction(string name) => Tap(window, pane.GetVisualDescendants().OfType<Control>()
                        .Single(control => control.IsEffectivelyVisible && AutomationProperties.GetName(control) == name));

                    TestAssert.True(composer.IsEffectivelyVisible && !pane.IsEffectivelyVisible
                        && !pane.GetVisualDescendants().OfType<TextEditor>().Any(),
                        "Reading comments must not construct the source editor.");
                    if (model.MajViewDifficulties.Count == 0)
                    {
                        var tabs = Find(desktop, "DesktopSongPreviewTabs");
                        var pending = tabs.GetVisualDescendants().OfType<Control>().Single(control =>
                            control.IsEffectivelyVisible && AutomationProperties.GetName(control) == "谱面预览");
                        Tap(window, pending);
                        await WaitForAsync(() => model.MajViewDifficulties.Any(level => level.Number == 5));
                    }
                    TapTab(window, desktop, "DesktopSongPreviewTabs", 5);
                    await WaitForAsync(() => reader.IsEffectivelyVisible && model.ChartSourceDocument?.Text == ChartSourceWorkspace.Original);
                    TestAssert.True(pane.IsEffectivelyVisible && !composer.IsEffectivelyVisible
                        && !pane.GetVisualDescendants().OfType<TextEditor>().Any(),
                        "Chart playback must use the source reader without constructing the editor.");
                    TapSourceAction("暂停跟随");
                    model.SelectedTrack = model.SelectedTrack! with { Artist = "Updated artist" };
                    Layout(window);
                    TapSourceAction("跟随播放");
                    var sourceMotion = pane.FindControl<DetailPaneTransition>("SourceModeMotion")!;
                    var difficultyMotion = pane.FindControl<DetailPaneTransition>("ReaderDifficultyMotion")!;
                    ArcMotion.SetLevel(window, ArcMotionLevel.Full);
                    Layout(window);
                    TapTab(window, desktop, "DesktopSongPreviewTabs", 6);
                    await WaitForAsync(() => model.SelectedMajViewDifficulty == 6);
                    clock.Advance(TimeSpan.FromMilliseconds(95), TimeSpan.FromMilliseconds(5));
                    Layout(window);
                    TestAssert.True(difficultyMotion.HasSnapshot && difficultyMotion.TransitionProgress is > 0 and < 1 && !sourceMotion.HasSnapshot,
                        "Changing displayed difficulty must move the source lines while their toolbar stays put.");
                    TapTab(window, desktop, "DesktopSongPreviewTabs", 5);
                    await WaitForAsync(() => model.SelectedMajViewDifficulty == 5);
                    clock.Advance(TimeSpan.FromMilliseconds(260), TimeSpan.FromMilliseconds(5));
                    Layout(window);
                    TestAssert.True(!difficultyMotion.HasSnapshot && difficultyMotion.TransitionProgress == 1,
                        "Rapidly returning to the first difficulty must settle back on its source lines.");
                    ArcMotion.SetLevel(window, ArcMotionLevel.Off);
                    var originalAddress = model.MajViewAddress!;
                    var preview = workspace.Preview!;
                    preview.Seek(2);
                    await WaitForAsync(() => model.ChartSourceActiveLine == 5 && Math.Abs(reader.CenteredLine - 5) < .01);
                    var activeNote = model.ChartSourceActiveNote!.Value;
                    TestAssert.Equal("2", model.ChartSourceDocument!.Lines[activeNote.LineIndex].Text.Substring(activeNote.Start, activeNote.Length),
                        "Seeking the active preview must center its row and identify the exact note.");
                    await model.UpdateChartOptionsAsync(options => options with { OffsetMs = -250 }).WaitAsync(timeout.Token);
                    TestAssert.True(model.ChartSourceActiveNote == activeNote,
                        "Changing hit-sound offset must leave the visible chart cursor at its judgement time.");

                    var source = model.ChartSourceDocument!;
                    var hold = source.GetActiveNote(5, 4)!.Value;
                    Point NotePoint(SimaiSourceNote note)
                    {
                        var physicalLine = source.Lines[note.LineIndex];
                        using var shaped = new ChartSourceReaderLine(physicalLine, dark: true);
                        var x = 14 + shaped.Width / physicalLine.Text.Length * (note.Start + .5);
                        var y = reader.Bounds.Height / 2 + (note.LineIndex - reader.CenteredLine) * ChartSourceReader.LineHeight;
                        return reader.TranslatePoint(new Point(x, y), window)!.Value;
                    }
                    void ClickNote(SimaiSourceNote note, RawInputModifiers modifiers = RawInputModifiers.None)
                    {
                        var point = NotePoint(note);
                        window.MouseDown(point, MouseButton.Left, modifiers);
                        window.MouseUp(point, MouseButton.Left, modifiers);
                        Layout(window);
                    }
                    ClickNote(hold);
                    TestAssert.True(model.SelectedChartSourceNotes.SetEquals([hold]) && Math.Abs(model.PositionSeconds - 4) < .001,
                        "Clicking the hold jumps to its head judgement, pauses, and selects its source token.");
                    ClickNote(activeNote, RawInputModifiers.Shift);
                    TestAssert.True(model.SelectedChartSourceNotes.SetEquals([activeNote, hold]) && Math.Abs(model.PositionSeconds - 2) < .001,
                        "Shift-click adds another token and seeks to that note's judgement.");
                    async Task HoldNoteAsync(SimaiSourceNote note, int expectedCount)
                    {
                        var point = NotePoint(note);
                        using var touch = window.TouchBegin(point, RawInputModifiers.None);
                        await WaitForAsync(() => model.SelectedChartSourceNotes.Count == expectedCount);
                        window.TouchEnd(touch, point, RawInputModifiers.None);
                        Layout(window);
                        TestAssert.Equal(expectedCount, model.SelectedChartSourceNotes.Count,
                            "Releasing a held touch must preserve the additive selection.");
                    }
                    ClickNote(activeNote, RawInputModifiers.Shift);
                    await HoldNoteAsync(activeNote, 2);
                    TapSourceAction("聚焦所选音符");
                    await WaitForAsync(() => model.IsChartSourceFocused && preview.Staged is not null);
                    var focus = SimaiSourceDocument.Parse(preview.Staged!.ChartText);
                    var slider = main.FindControl<RangeBase>("PlaybackTimeline")!;
                    TestAssert.True(model.SeekMinimumSeconds == 1 && model.SeekMaximumSeconds == 5.5
                        && slider.Minimum == 1 && slider.Maximum == 5.5
                        && focus.GetActiveNote(5, 0) is null && focus.GetActiveNote(5, 2)?.Seconds == 2
                        && focus.GetActiveNote(5, 4)?.Seconds == 4,
                        "Focus keeps only the selected groups at their original times and narrows the visible slider by one second on both sides.");
                    ClickNote(activeNote, RawInputModifiers.Shift);
                    await WaitForAsync(() => model.SelectedChartSourceNotes.SetEquals([hold]) && slider.Minimum == 3);
                    preview.ReportClock(5.6, playing: true);
                    TestAssert.True(preview.Intent is { Position: 5.5, FocusEnd: 5.5, Playing: false }
                        && model.PositionSeconds == 5.5, "Focused playback stops at the upper seek boundary.");
                    await TestAssert.ExecuteAsync(model.TogglePlayPauseCommand).WaitAsync(timeout.Token);
                    TestAssert.True(preview.Intent is { Position: 3, Playing: true },
                        "Playing again at the end restarts from the beginning of the focus range.");
                    TapSourceAction("退出谱面聚焦");
                    await WaitForAsync(() => !model.IsChartSourceFocused && slider.Minimum == 0 && slider.Maximum == 120
                        && model.MajViewAddress?.Query.Contains("draft=", StringComparison.Ordinal) == false);
                    preview.Seek(2);
                    await WaitForAsync(() => model.ChartSourceActiveLine == 5);

                    ArcMotion.SetLevel(window, ArcMotionLevel.Full);
                    Layout(window);
                    TapSourceAction("编辑谱面");
                    var editor = pane.GetVisualDescendants().OfType<TextEditor>().Single();
                    clock.Advance(TimeSpan.FromMilliseconds(90), TimeSpan.FromMilliseconds(5));
                    Layout(window);
                    TestAssert.True(sourceMotion.HasSnapshot && sourceMotion.TransitionProgress is > 0 and < 1,
                        "Opening source editing must move the entire reader, including its toolbar, into the editor.");
                    var entering = sourceMotion.TransitionUpdate;
                    editor.AppendText(" ");
                    TestAssert.True(ReferenceEquals(entering, sourceMotion.TransitionUpdate), "Typing must not replay the editor transition.");
                    var cancel = pane.GetVisualDescendants().OfType<Control>()
                        .Single(control => control.IsEffectivelyVisible && AutomationProperties.GetName(control) == "取消编辑");
                    var exposed = BoundsIn(cancel, window).Intersect(BoundsIn(sourceMotion, window));
                    var cancelPoint = exposed.Center;
                    TestAssert.True(exposed.Width > 0 && window.InputHitTest(cancelPoint) is Visual hit &&
                        (hit == cancel || hit.GetVisualAncestors().Contains(cancel)),
                        "The exposed portion of the moving cancel button must accept input.");
                    window.MouseDown(cancelPoint, MouseButton.Left);
                    window.MouseUp(cancelPoint, MouseButton.Left);
                    Layout(window);
                    await WaitForAsync(() => !model.IsChartSourceEditing);
                    TestAssert.True(sourceMotion.HasSnapshot && !ReferenceEquals(entering, sourceMotion.TransitionUpdate)
                        && reader.IsEffectivelyVisible && !editor.IsEffectivelyVisible,
                        "Canceling mid-animation must retarget to the reader and immediately retire the live editor.");
                    clock.Advance(TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(5));
                    Layout(window);
                    TestAssert.True(!sourceMotion.HasSnapshot && sourceMotion.TransitionProgress == 1,
                        "The outgoing editor must be released after the reverse transition.");
                    ArcMotion.SetLevel(window, ArcMotionLevel.Off);
                    TapSourceAction("编辑谱面");
                    TestAssert.True(!sourceMotion.HasSnapshot && sourceMotion.TransitionProgress == 1,
                        "The disabled-motion policy must enter editing directly.");
                    TestAssert.True(editor.IsEffectivelyVisible && !reader.IsEffectivelyVisible && !editor.IsReadOnly
                        && editor.ShowLineNumbers && editor.Text == ChartSourceWorkspace.Original,
                        "Editing must switch to the complete editable source with line numbers.");
                    TestAssert.Equal(6, editor.Document.GetLineByOffset(editor.CaretOffset).LineNumber,
                        "Editing starts at the active source row.");
                    var originalCaret = editor.Text.IndexOf("Fixture", StringComparison.Ordinal);
                    editor.Document.Replace(originalCaret, "Fixture".Length, "Edited fixture");
                    editor.CaretOffset = originalCaret + "Edited fixture".Length;
                    var draftCaret = editor.CaretOffset;
                    var draftText = editor.Text;
                    await WaitForAsync(() => preview.Staged?.ChartText == draftText
                        && model.MajViewAddress?.Query.Contains("draft=", StringComparison.Ordinal) == true);
                    TestAssert.True(ReferenceEquals(preview, workspace.Preview) && preview.Staged?.ChartText == draftText
                        && editor.CaretOffset == draftCaret && model.PositionSeconds == 2,
                        "Editing must stage the complete new text on the same session and retain both the caret and preview clock.");

                    var otherNote = editor.Text.IndexOf("A4h[4:2]", StringComparison.Ordinal);
                    editor.CaretOffset = otherNote + 2;
                    TapSourceAction("定位到光标");
                    await WaitForAsync(() => model.SelectedMajViewDifficulty == 6 && model.PositionSeconds == 1);
                    TestAssert.True(!model.IsPlaying && editor.CaretOffset == otherNote + 2 && editor.Text == draftText,
                        "Locating an editor token must park the other difficulty at its judgement without replacing the draft or moving the caret.");
                    await model.SelectMajViewDifficultyAsync(5);

                    TapSourceAction("取消编辑");
                    await WaitForAsync(() => reader.IsEffectivelyVisible && !editor.IsEffectivelyVisible
                        && model.ChartSourceDocument?.Text == ChartSourceWorkspace.Original
                        && model.MajViewAddress != originalAddress && model.MajViewAddress?.Query.Contains("draft=", StringComparison.Ordinal) == false);
                    TestAssert.True(workspace.Saved is null, "Cancel must restore the original preview without saving a copy.");

                    TapSourceAction("编辑谱面");
                    TestAssert.True(ReferenceEquals(editor, pane.GetVisualDescendants().OfType<TextEditor>().Single()),
                        "Editing again must reuse the initialized editor.");
                    editor.Document.Text = draftText;
                    pane.GetVisualDescendants().OfType<TextBox>().Single(control => AutomationProperties.GetName(control) == "另存名称").Text = "Practice copy";
                    editor.CaretOffset = otherNote + 2;
                    var editedTrack = model.SelectedTrack!;
                    model.SelectedTrack = editedTrack with { Id = "other-track" };
                    model.SelectedTrack = editedTrack;
                    await model.EnsureMajViewDifficultiesAsync();
                    await model.SelectMajViewDifficultyAsync(5);
                    await WaitForAsync(() => model.IsChartSourceEditing && editor.Text == draftText
                        && workspace.Preview?.Staged?.ChartText == draftText);
                    TestAssert.True(model.ChartSourceCopyName == "Practice copy" && editor.CaretOffset == otherNote + 2,
                        "Returning to a song must restore its working text, chosen filename and editing caret.");
                    TapSourceAction("另存谱面");
                    await WaitForAsync(() => !model.IsChartSourceSaving && model.SelectedTrack?.Id == "local:copy" && reader.IsEffectivelyVisible
                        && !editor.IsEffectivelyVisible && model.ChartSourceDocument?.Text == draftText);
                    TestAssert.Equal((draftText, "Practice copy"), workspace.Saved!.Value,
                        "Save must pass the complete edited source and user-supplied copy name to the local workspace.");

                    model.IsSongDetailsExpanded = false;
                    model.SelectedTrack = null;
                    Layout(window);
                    TestAssert.True(model.CanStartChartSource && main.GetVisualDescendants().OfType<ContentControl>()
                        .Any(control => control.IsEffectivelyVisible && Equals(control.Content, "＋ 新建谱面")),
                        "An empty desktop selection must expose the independent starter action in the library.");
                    await model.CreateBlankChartAsync("blank-track.ogg").WaitAsync(timeout.Token);
                    await WaitForAsync(() => pane.IsEffectivelyVisible && editor.IsEffectivelyVisible && !reader.IsEffectivelyVisible
                        && !editor.IsReadOnly && editor.Text == ChartSourceWorkspace.Starter);
                    TestAssert.True(model.IsSongDetailsExpanded && model.IsSongChartPreviewSelected && model.TransportTitle == "Starter fixture",
                        "New score creation must open an editable source and transport for the chosen audio from an empty library view.");
                    var newText = editor.Text.Replace("(120)", "(150)", StringComparison.Ordinal);
                    editor.Document.Text = newText;
                    model.IsSongDetailsExpanded = false;
                    Layout(window);
                    var resume = main.GetVisualDescendants().OfType<ContentControl>()
                        .Single(control => control.IsEffectivelyVisible && Equals(control.Content, "继续编辑新谱面"));
                    Tap(window, resume);
                    await WaitForAsync(() => model.IsChartSourceEditing && editor.IsEffectivelyVisible && editor.Text == newText);
                    TapSourceAction("取消编辑");
                    await WaitForAsync(() => !model.IsSongDetailsExpanded && !pane.IsEffectivelyVisible);
                    TestAssert.True(model.SelectedTrack is null && model.CanStartChartSource && workspace.Saved.Value.Text == draftText,
                        "Canceling a new score must restore the initial empty selection and leave the saved copy untouched.");

                    window.Width = 390;
                    window.Height = 844;
                    Layout(window);
                    var mobile = main.GetVisualDescendants().OfType<MobileMusicView>().Single();
                    var starter = mobile.GetVisualDescendants().OfType<ContentControl>()
                        .Single(control => control.Name == "MobileNewChart" && control.IsEffectivelyVisible);
                    await model.CreateBlankChartAsync("phone-track.ogg").WaitAsync(timeout.Token);
                    var sheet = mobile.FindControl<InterruptibleSongSheet>("MobileTrackSheet")!;
                    await WaitForAsync(() => sheet.IsExpanded && mobile.GetVisualDescendants().OfType<TextEditor>()
                        .Any(edit => edit.IsEffectivelyVisible && edit.Text == ChartSourceWorkspace.Starter));
                    model.IsSongDetailsExpanded = false;
                    await WaitForAsync(() => Equals(starter.Content, "继续编辑新谱面") && !sheet.ShowsExpandedContent);
                    TestAssert.True(!sheet.IsOpen, "Leaving a standalone chart returns directly to the library.");
                    await sheet.SheetUpdate.WaitAsync(timeout.Token);
                    await WaitForAsync(() => window.InputHitTest(BoundsIn(starter, window).Center) is Visual target
                        && (target == starter || target.GetVisualAncestors().Contains(starter)));
                    Tap(window, starter);
                    await WaitForAsync(() => sheet.IsExpanded && mobile.GetVisualDescendants().OfType<TextEditor>()
                        .Any(edit => edit.IsEffectivelyVisible && edit.Text == ChartSourceWorkspace.Starter));
                }
                finally
                {
                    window.Close();
                    ChartPreviewPane.CreateChartSurface = originalFactory;
                }
                return true;
            }, timeout.Token);
        }

        private static void ValidateReaderScrolling()
        {
            var clock = new ManualFrameClock();
            using var installed = clock.Install();
            var reader = new ChartSourceReader();
            var window = new Window { Content = reader, Width = 320, Height = 360 };
            ArcMotion.SetLevel(window, ArcMotionLevel.Off);
            try
            {
                window.Show();
                var source = SimaiSourceDocument.Parse("&inote_5=(120){4}" + string.Concat(Enumerable.Repeat("1,", 100))
                    + "\n" + string.Concat(Enumerable.Repeat("2,", 100)) + "\n3,\nE");
                reader.SetDocument(source);
                reader.SetDifficulty(5);
                reader.SetFollowing(true);
                reader.SetCursor(0, null);
                Layout(window);
                TestAssert.True(ReferenceEquals(reader.Document, source) && Math.Abs(reader.CenteredLine) < .01,
                    "The original first file row can occupy the viewport midpoint.");

                var firstRow = reader.TranslatePoint(new Point(120, reader.Bounds.Height / 2), window)!.Value;
                var secondRow = firstRow + new Vector(0, ChartSourceReader.LineHeight);
                window.MouseWheel(secondRow, new Vector(0, -3), RawInputModifiers.Shift);
                Layout(window);
                var viaWheel = reader.GetLineHorizontalOffset(1);
                TestAssert.True(viaWheel > 0 && reader.GetLineHorizontalOffset(0) == 0 && Math.Abs(reader.CenteredLine) < .01,
                    "Shift-wheel must move only the long row under the pointer and leave vertical follow active.");
                var dragEnd = secondRow - new Vector(65, 0);
                window.MouseDown(secondRow, MouseButton.Left);
                window.MouseMove(dragEnd, RawInputModifiers.LeftMouseButton);
                window.MouseUp(dragEnd, MouseButton.Left);
                Layout(window);
                var secondOffset = reader.GetLineHorizontalOffset(1);
                TestAssert.True(secondOffset > viaWheel && reader.GetLineHorizontalOffset(0) == 0 && Math.Abs(reader.CenteredLine) < .01,
                    "Dragging a long row sideways moves the text under the pointer independently.");
                window.MouseWheel(firstRow, new Vector(0, -1), RawInputModifiers.Shift);
                Layout(window);
                TestAssert.True(reader.GetLineHorizontalOffset(0) > 0 && reader.GetLineHorizontalOffset(1) == secondOffset,
                    "Each long row must retain its own offset when another row is scrolled.");

                reader.SetCursor(source.Lines.Count - 1, null);
                Layout(window);
                TestAssert.True(Math.Abs(reader.CenteredLine - (source.Lines.Count - 1)) < .01,
                    "The final row must move to the same midpoint as the first row even without rows below it.");
                reader.SetCursor(1, null);
                Layout(window);
                TestAssert.True(Math.Abs(reader.CenteredLine - 1) < .01 && reader.GetLineHorizontalOffset(1) == secondOffset,
                    "Moving vertically away and back must retain a row's own horizontal position.");

                ArcMotion.SetLevel(window, ArcMotionLevel.Full);
                reader.SetCursor(2, null);
                clock.Advance(TimeSpan.FromMilliseconds(90), TimeSpan.FromMilliseconds(5));
                Layout(window);
                TestAssert.True(reader.CenteredLine > 1 && reader.CenteredLine < 2,
                    "The list must animate between the previous row and the current row.");
                clock.Advance(TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(5));
                Layout(window);
                TestAssert.True(Math.Abs(reader.CenteredLine - 2) < .01,
                    "The animated rows must settle with the current row at the midpoint.");

                ArcMotion.SetLevel(window, ArcMotionLevel.Off);
                window.MouseWheel(firstRow, new Vector(0, -1), RawInputModifiers.None);
                Layout(window);
                reader.SetCursor(0, null);
                Layout(window);
                TestAssert.True(Math.Abs(reader.CenteredLine - 3) < .01,
                    "Vertical browsing must leave the view where the reader scrolled when playback updates.");
                reader.SetFollowing(true);
                Layout(window);
                TestAssert.True(Math.Abs(reader.CenteredLine) < .01,
                    "Re-enabling playback follow must return to the current row.");
                var firstOffset = reader.GetLineHorizontalOffset(0);
                ArcMotion.SetLevel(window, ArcMotionLevel.Full);
                reader.SetCursor(0, new SimaiSourceNote(0, source.Lines[0].Text.Length - 4, 1, 49));
                clock.Advance(TimeSpan.FromMilliseconds(65), TimeSpan.FromMilliseconds(5));
                Layout(window);
                var intermediateOffset = reader.GetLineHorizontalOffset(0);
                clock.Advance(TimeSpan.FromMilliseconds(170), TimeSpan.FromMilliseconds(5));
                Layout(window);
                TestAssert.True(intermediateOffset > firstOffset && reader.GetLineHorizontalOffset(0) > intermediateOffset
                    && reader.GetLineHorizontalOffset(1) == secondOffset,
                    "Following a note near the end of a long row must animate that row without shifting its neighbor.");

                ArcMotion.SetLevel(window, ArcMotionLevel.Off);
                reader.SetCursor(2, null);
                Layout(window);
                var tappedPoint = reader.TranslatePoint(new Point(18, reader.Bounds.Height / 2), window)!.Value;
                SimaiSourceNote? tappedNote = null;
                reader.NoteInvoked += (note, _) => tappedNote = note;
                using (var touch = window.TouchBegin(tappedPoint, RawInputModifiers.None))
                {
                    reader.SetCursor(3, null);
                    Layout(window);
                    window.TouchEnd(touch, tappedPoint, RawInputModifiers.None);
                }
                TestAssert.True(tappedNote?.LineIndex == 2,
                    "Tapping a note must still target the row under the finger at press when playback scrolls before release.");
            }
            finally
            {
                window.Close();
            }
        }

        private static void ValidateHorizontalFollowThreshold()
        {
            using var line = new ChartSourceReaderLine(new SimaiSourceLine(0, new string('1', 100), []), dark: true);
            var viewport = line.Width / 2;
            var beforeEdge = new SimaiSourceNote(0, 35, 1, 1);
            var afterEdge = new SimaiSourceNote(0, 38, 1, 2);
            var next = new SimaiSourceNote(0, 39, 1, 3);
            var firstOffset = line.GetFollowOffset(afterEdge, 0, viewport);
            var nextOffset = line.GetFollowOffset(next, firstOffset, viewport);
            TestAssert.True(line.GetFollowOffset(beforeEdge, 0, viewport) == 0
                && firstOffset > 0 && firstOffset < viewport * .1
                && nextOffset > firstOffset && nextOffset - firstOffset < viewport * .05,
                "A long row starts to move near the three-quarter point and advances only as far as the next token needs.");
            TestAssert.Equal(0d, line.GetFollowOffset(next, 0, line.Width),
                "A row that fits inside the viewport must stay still.");
        }

        private static void ValidatePartialLinePreparation()
        {
            using var line = new ChartSourceReaderLine(new SimaiSourceLine(0, new string('1', 16_000), []),
                dark: true, deferLayout: true);
            TestAssert.Equal(0, line.PreparedChunkCount, "A cold row must keep text shaping out of the render discovering it.");
            line.PrepareToWidth(320);
            var first = line.HitTestColumn(new Point(12, line.Height / 2));
            TestAssert.True(line.PreparedChunkCount == 1 && !line.IsComplete && first is not null,
                "A large line must prepare only the visible chunks while preserving token hit testing.");
            var follow = line.GetFollowOffset(new SimaiSourceNote(0, 1_000, 1, 1), 0, 320);
            TestAssert.True(follow > 320 && line.PreparedChunkCount < 10 && !line.IsComplete,
                "Following a note needs its prefix and one viewport of lookahead, not the full physical line.");
        }

        private static void ValidateCulledSyntaxRuns()
        {
            var source = "&inote_5=(145){16}" + string.Concat(Enumerable.Repeat("1x,3h[8:1],5>2[16:3],", 16)) + "\nE";
            var pattern = SimaiSourceDocument.Parse(source).Lines[0];
            using var line = new ChartSourceReaderLine(pattern, dark: true);
            var viewport = new Rect(0, 0, 240, 32);
            var note = new SimaiSourceNote(0, pattern.Text.IndexOf("5>2", StringComparison.Ordinal), 9, 0);
            foreach (var offset in new[] { 0, line.Width * .3, line.Width - viewport.Width })
            {
                var origin = new Point(-offset, 7.4);
                var wholeLine = new Rect(origin.X - 3, 0, line.Width + 6, viewport.Height);

                byte[] Paint(Rect textBounds)
                {
                    var visual = new SyntaxDrawing(context =>
                    {
                        using var clip = context.PushClip(viewport);
                        line.DrawHighlight(context, origin, viewport, note, .6);
                        line.DrawSelection(context, origin, viewport, note);
                        line.DrawText(context, origin, textBounds);
                    });
                    visual.Measure(viewport.Size);
                    visual.Arrange(viewport);
                    using var bitmap = new RenderTargetBitmap(new PixelSize(660, 88), new Vector(264, 264));
                    bitmap.Render(visual);
                    using var output = new MemoryStream();
                    bitmap.Save(output, PngBitmapEncoderOptions.Default);
                    return output.ToArray();
                }

                var expected = Paint(wholeLine);
                TestAssert.True(!expected.AsSpan().SequenceEqual(Paint(new Rect(origin.X - 2, 0, 1, 1))),
                    "The comparison must include visible syntax glyphs.");
                TestAssert.True(expected.AsSpan().SequenceEqual(Paint(viewport)),
                    "Skipping hidden syntax runs must preserve clipped glyphs, the active note and the selection outline.");
            }
        }

        private sealed class SyntaxDrawing(Action<DrawingContext> draw) : Control
        {
            public override void Render(DrawingContext context) => draw(context);
        }

        private static void ValidateCommentScrollRecycling(MainViewModel model)
        {
            var entries = Enumerable.Range(0, 96).Select(index => new SongCommentItemViewModel(model, new TrackComment
            {
                Id = index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Author = $"Author {index}",
                Body = new string('字', 25 + index % 5 * 45)
            }, depth: index % 4)).ToArray();
            var list = new SongCommentListBox
            {
                ItemsSource = entries,
                ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel())
            };
            list.Classes.Add("mobileActions");
            var window = new Window { Content = list, Width = 340, Height = 260 };
            var mounts = new Dictionary<Control, (SongCommentRow Row, int Index)>();
            var reused = 0;
            list.ContainerPrepared += (_, args) =>
            {
                var row = (SongCommentRow)((ListBoxItem)args.Container).Content!;
                if (mounts.TryGetValue(args.Container, out var previous) && previous.Index != args.Index)
                {
                    TestAssert.True(ReferenceEquals(row, previous.Row) && row.Classes.Contains("mobileActions"),
                        "Recycling a comment must preserve its view and touch actions.");
                    reused++;
                }
                mounts[args.Container] = (row, args.Index);
            };
            try
            {
                window.Show();
                Layout(window);
                foreach (var index in new[] { 18, 55, 89, 5 })
                {
                    list.ScrollIntoView(index);
                    Layout(window);
                    var container = (ListBoxItem)list.ContainerFromIndex(index)!;
                    var row = (SongCommentRow)container.Content!;
                    TestAssert.True(ReferenceEquals(row.DataContext, entries[index]),
                        "The reused view must inherit the indicated comment with the original action owner.");
                }
                TestAssert.True(reused > 0 && mounts.Count < entries.Length / 2,
                    "Disjoint viewport jumps should reuse rows while holding only a bounded number of comment views.");
            }
            finally
            {
                window.Close();
            }
        }

        private sealed class ChartSourceWorkspace : SocialPresentationTests.SocialWorkspace, IChartPreviewWorkspace, IMajViewPreviewHost, IChartDraftWorkspace
        {
            public const string Original = "&title=Fixture\n&artist=Generated\n&first=0\n&lv_5=13\n&inote_5=(120){1}1,\n2,\n3h[4:1],\nE\n"
                + "&lv_6=14\n&inote_6=(120){4},,A4h[4:2],E\n";
            public const string Starter = "&title=Starter fixture\n&first=0\n&lv_5=1\n&inote_5=(120){4}1,\nE\n";
            private static readonly ChartPreviewAssets OriginalAssets = new(Original, "track.mp3", null, null, [new(5, "13"), new(6, "14")]);

            public ChartSourceTestSession? Preview { get; private set; }
            public (string Text, string? Name)? Saved { get; private set; }

            public Task<IReadOnlyList<ChartPreviewDifficulty>> GetChartPreviewDifficultiesAsync(MusicTrack track,
                CancellationToken cancellationToken = default) => Task.FromResult(OriginalAssets.Difficulties);

            public Task<ChartPreviewAssets> ResolveChartPreviewAsync(MusicTrack track, bool includeVideo, CancellationToken cancellationToken = default) =>
                Task.FromResult(track.Id == "local:copy" && Saved is { } saved ? OriginalAssets with { ChartText = saved.Text } : OriginalAssets);

            public async Task<IMajViewPreviewSession> CreateMajViewPreviewAsync(MusicTrack track, bool includeVideo, CancellationToken cancellationToken = default)
            {
                Preview = new ChartSourceTestSession(await ResolveChartPreviewAsync(track, includeVideo, cancellationToken));
                return Preview;
            }

            public ChartPreviewAssets PrepareChartDraft(ChartPreviewAssets assets, string chartText, CancellationToken cancellationToken = default) =>
                assets with { ChartText = chartText };

            public Task<IMajViewPreviewSession> CreateDraftMajViewPreviewAsync(ChartPreviewAssets assets, string chartText,
                CancellationToken cancellationToken = default) => Task.FromResult<IMajViewPreviewSession>(new ChartSourceTestSession(assets with { ChartText = chartText }));

            public Task<ChartPreviewAssets> CreateBlankChartAsync(string audioPath, string? title = null, CancellationToken cancellationToken = default) =>
                Task.FromResult(new ChartPreviewAssets(Starter, audioPath, null, null, [new(5, "1")]));

            public Task<MusicTrack> SaveChartCopyAsync(ChartPreviewAssets assets, string chartText, string? folderName, CancellationToken cancellationToken = default)
            {
                Saved = (chartText, folderName);
                var track = new MusicTrack { Id = "local:copy", Title = "Edited fixture", Audio = new MediaResource { LocalPath = assets.AudioPath } };
                Library.Add(track);
                return Task.FromResult(track);
            }
        }

        private sealed class ChartSourceTestSession(ChartPreviewAssets assets) : IMajViewPreviewSession
        {
            private ChartIntent? _intent;
            public event Action<ChartFrame>? FrameReceived;
            public Uri Address { get; } = new("http://127.0.0.1:1234/chart-source/");
            public ChartPreviewAssets Assets { get; } = assets;
            public ChartPreviewAssets? Staged { get; private set; }
            public ChartIntent? Intent => _intent;

            public bool TryStageChartDraft(ChartPreviewAssets revisionAssets, int revision)
            {
                Staged = revisionAssets;
                return true;
            }

            public void SetIntent(ChartIntent intent) => _intent = intent;

            public void Seek(double seconds) => ReportClock(seconds, playing: false);
            public void ReportClock(double seconds, bool playing) =>
                FrameReceived?.Invoke(new ChartFrame(_intent!.Generation, _intent.Revision, seconds, 120, playing));

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
