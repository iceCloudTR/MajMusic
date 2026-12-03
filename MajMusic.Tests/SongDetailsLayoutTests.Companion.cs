#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using MajMusic.Core.Models;
using MajMusic.Core.Playback;
using MajMusic.Presentation.ViewModels;
using MajMusic.Presentation.Views;
using TKCode.Arc.Motion;
using SkiaSharp;

namespace MajMusic.Tests
{
    internal static partial class SongDetailsLayoutTests
    {
        private static (Rect Body, double ShoeCenter) MeasureCompanion(byte[] frame, Point origin)
        {
            using var image = SKBitmap.Decode(frame);
            var left = image.Width;
            var right = -1;
            var top = image.Height;
            var bottom = -1;
            for (var y = 0; y < image.Height; y++)
            {
                for (var x = 0; x < image.Width; x++)
                {
                    if (image.GetPixel(x, y).Alpha >= 128)
                    {
                        left = Math.Min(left, x);
                        right = Math.Max(right, x);
                        top = Math.Min(top, y);
                        bottom = y;
                    }
                }
            }
            TestAssert.True(bottom >= top, "The companion must be visible in the captured pane.");
            var body = new Rect(origin.X + left, origin.Y + top, right - left + 1, bottom - top + 1);
            var shoeLeft = image.Width;
            var shoeRight = -1;
            var rows = Math.Max(1, (int)Math.Round(body.Height * .045));
            for (var y = bottom - rows + 1; y <= bottom; y++)
            {
                for (var x = left; x <= right; x++)
                {
                    if (image.GetPixel(x, y).Alpha >= 128)
                    {
                        shoeLeft = Math.Min(shoeLeft, x);
                        shoeRight = Math.Max(shoeRight, x);
                    }
                }
            }
            return (body, origin.X + (shoeLeft + shoeRight + 1) / 2d);
        }

        private sealed class CompanionAudioProbe : LibraryExperienceTests.ExperienceBackend, IPlaybackCueOutput
        {
            public int Calls { get; private set; }
            public CancellationToken Last { get; private set; }

            public Task PlayCueAsync(Stream audio, CancellationToken cancellationToken)
            {
                TestAssert.True(audio.CanSeek, "The native voice input must be seekable.");
                Span<byte> header = stackalloc byte[4];
                audio.ReadExactly(header);
                TestAssert.True(header.SequenceEqual("OggS"u8), "The cue must use an actual bundled voice recording.");
                Calls++;
                Last = cancellationToken;
                return Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
        }

        /// <summary>Samples the real companion control against simultaneous judgements, seeks, difficulty changes and offline ownership.</summary>
        public static async Task RunCompanionAsync()
        {
            await using var ui = HeadlessUnitTestSession.StartNew(typeof(HeadlessFullMotionTestApplication));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await ui.Dispatch<bool>(async () =>
            {
                var token = timeout.Token;
                var workspace = new DetailsWorkspace { Preview = new DrawerPreviewSession() };
                var backend = new CompanionAudioProbe();
                await using var owner = new MainViewModel(workspace, new PlaybackService(backend));
                await owner.InitializeAsync().WaitAsync(token);
                var remote = workspace.Library[0];
                owner.SelectedTrack = remote;
                owner.IsSongDetailsExpanded = true;
                await owner.EnsureMajViewDifficultiesAsync().WaitAsync(token);
                var details = new DesktopSongDetailsView { DataContext = owner };
                var window = new Window { Content = details, Width = 1050, Height = 570 };
                var factory = ChartPreviewPane.CreateChartSurface;
                ChartPreviewPane.CreateChartSurface = _ => new MeasuringDisc();
                try
                {
                    window.Show();
                    Layout(window);
                    var mascot = (XxlbCompanion)Find(details, "DesktopChartCompanion");
                    var form = Find(details, "DesktopComposerForm");
                    var originalForm = BoundsIn(form, window);
                    TestAssert.True(mascot.IsEffectivelyVisible && mascot.IsHitTestVisible && BoundsIn(mascot, window).Top >= originalForm.Bottom - 1,
                        "XXLB belongs exclusively in the space below the MajNet composer.");
                    static byte[] Draw(Control target)
                    {
                        using var bitmap = new RenderTargetBitmap(new PixelSize((int)target.Bounds.Width, (int)target.Bounds.Height));
                        bitmap.Render(target);
                        using var data = new MemoryStream();
                        bitmap.Save(data, PngBitmapEncoderOptions.Default);
                        return data.ToArray();
                    }
                    var regularHeight = window.Height;
                    const double shortHeight = 410;
                    ArcMotion.SetLevel(window, ArcMotionLevel.Off);
                    window.Height = shortHeight;
                    Layout(window);
                    var shortReference = MeasureCompanion(Draw(mascot), BoundsIn(mascot, window).Position);
                    window.Height = regularHeight;
                    Layout(window);
                    var poster = Draw(mascot);
                    var reference = MeasureCompanion(poster, BoundsIn(mascot, window).Position);
                    TestAssert.True(shortReference.Body.Height < reference.Body.Height - 8, "The comment companion scales down in a shorter pane.");
                    ArcMotion.SetLevel(window, ArcMotionLevel.Full);
                    Layout(window);
                    byte[] idle;
                    do
                    {
                        await Task.Delay(120, token);
                        Layout(window);
                        idle = Draw(mascot);
                    }
                    while (poster.SequenceEqual(idle));
                    do
                    {
                        await Task.Delay(120, token);
                        Layout(window);
                    }
                    while (idle.SequenceEqual(Draw(mascot)));

                    var output = Environment.GetEnvironmentVariable("MAJMUSIC_XXLB_REVIEW");
                    if (output is not null)
                    {
                        Directory.CreateDirectory(output);
                        File.WriteAllBytes(Path.Combine(output, "comment-model.png"), Draw(mascot));
                    }
                    void CaptureInteraction(string name)
                    {
                        if (output is not null)
                        {
                            Directory.CreateDirectory(output);
                            File.WriteAllBytes(Path.Combine(output, name + ".png"), Draw(Find(details, "DesktopComposerPane")));
                        }
                    }
                    var bubble = (Border)mascot.Child!;
                    var line = (TextBlock)bubble.Child!;
                    Point Face()
                    {
                        var area = BoundsIn(mascot, window);
                        var side = Math.Min(148, Math.Min(area.Width, area.Height) - 16);
                        return new Point(area.Center.X, area.Bottom - Math.Clamp((area.Height - side) * .22, 6, 22) - side / 2);
                    }
                    void Click(Point point, MouseButton button = MouseButton.Left)
                    {
                        window.MouseDown(point, button);
                        window.MouseUp(point, button);
                        Layout(window);
                    }
                    var face = Face();
                    var blank = BoundsIn(mascot, window).TopLeft + new Point(2, 2);
                    TestAssert.True(window.InputHitTest(face) == mascot && window.InputHitTest(blank) != mascot,
                        "The character silhouette must receive hits and the surrounding blank space must remain transparent to input.");
                    Click(blank);
                    Click(face, MouseButton.Right);
                    window.MouseDown(face, MouseButton.Left);
                    window.MouseMove(face + new Point(20, 0), RawInputModifiers.LeftMouseButton);
                    window.MouseMove(face, RawInputModifiers.LeftMouseButton);
                    window.MouseUp(face, MouseButton.Left);
                    TestAssert.True(!bubble.IsVisible && backend.Calls == 0, "Background clicks, right clicks and drags must not poke her.");
                    var textBox = (TextBox)Find(details, "SongCommentInput");
                    Tap(window, textBox);
                    window.KeyTextInput("评论");
                    TestAssert.True(textBox.IsFocused && owner.SongCommentDraft == "评论", "Comment input must still accept typing.");
                    async Task MoveGaze(Point point, Func<Vector, bool> reached)
                    {
                        window.MouseMove(point);
                        do
                        {
                            await Task.Delay(16, token);
                            Layout(window);
                        }
                        while (!reached(mascot.Gaze));
                    }
                    await MoveGaze(new Point(12, 12), gaze => gaze.X < -.4 && gaze.Y < -.12);
                    CaptureInteraction("look-left");
                    await MoveGaze(new Point(window.ClientSize.Width - 2, window.ClientSize.Height - 2), gaze => gaze.X > .2 && gaze.Y > .1);
                    CaptureInteraction("look-right");
                    Click(face);
                    var firstLine = line.Text;
                    TestAssert.True(bubble.IsVisible && !string.IsNullOrEmpty(firstLine) && backend.Calls == 1 && !backend.Last.IsCancellationRequested,
                        "A real click must display a reaction and play one embedded original voice.");
                    if (output is not null)
                    {
                        await Task.Delay(640, token);
                        Layout(window);
                        CaptureInteraction("poke");
                    }
                    Click(face);
                    TestAssert.True(backend.Calls == 1 && line.Text == firstLine && BoundsIn(form, window) == originalForm,
                        "Repeated pokes cannot overlap voices, replace the active line or resize the comment form.");
                    await owner.SelectMajViewDifficultyAsync(2).WaitAsync(token);
                    Layout(window);
                    TestAssert.True(!bubble.IsVisible && backend.Last.IsCancellationRequested && mascot.Gaze == default,
                        "Switching to the chart must release the idle reaction and the window gaze subscription.");
                    TestAssert.True(Find(details, "DesktopChartSourcePane").IsEffectivelyVisible && !form.IsEffectivelyVisible
                        && !mascot.IsEffectivelyVisible, "The chart opens with its source visible and both comments and the companion hidden.");
                    Tap(window, Find(details, "DesktopChartPaneToggle"));
                    owner.SelectedTrack = remote with { Artist = "Updated artist" };
                    Layout(window);
                    TestAssert.True(mascot.IsEffectivelyVisible && !Find(details, "DesktopChartSourcePane").IsEffectivelyVisible,
                        "Updating the same song's metadata must preserve the companion chosen for the preview sidebar.");
                    var session = workspace.Preview!;
                    var intent = session.Intent!;
                    var notes = ChartNoteTimeline.Create([[1001, 1001, 2000], [1500], [], [1001], [2500], [2000]], 10)!;
                    session.Report(new(intent.Generation, intent.Revision, 0, 10, false, Notes: notes));
                    byte[] At(double seconds)
                    {
                        var current = session.Intent!;
                        session.Report(new(current.Generation, current.Revision, seconds, 10, false));
                        Layout(window);
                        return Draw(mascot);
                    }
                    var rest = At(.5);
                    var standing = MeasureCompanion(rest, BoundsIn(mascot, window).Position);
                    var left = At(1.12);
                    var center = At(1.65);
                    var right = At(2.15);
                    var beat = At(1.034);
                    var origin = BoundsIn(mascot, window).Position;
                    var leftBody = MeasureCompanion(left, origin).Body;
                    var rightBody = MeasureCompanion(right, origin).Body;
                    var beatBody = MeasureCompanion(beat, origin).Body;
                    TestAssert.True(Math.Abs(leftBody.Bottom - standing.Body.Bottom) <= 1 && Math.Abs(rightBody.Bottom - standing.Body.Bottom) <= 1
                        && Math.Abs(beatBody.Bottom - standing.Body.Bottom) <= 1 && beatBody.Height >= leftBody.Height * .94 && beatBody.Height < leftBody.Height,
                        "Both planted steps and the moment of maximum compression must share the standing floor with a light visible pulse.");
                    if (output is not null)
                    {
                        File.WriteAllBytes(Path.Combine(output, "chart-standing.png"), rest);
                        File.WriteAllBytes(Path.Combine(output, "chart-left.png"), left);
                        File.WriteAllBytes(Path.Combine(output, "chart-right.png"), right);
                    }
                    TestAssert.True(notes.StrikeAt(1.001).Count == 1 && notes.StrikeAt(2).Count == 3,
                        "A same-millisecond chord or EX marker must count as one strike (including the exact boundary).");
                    TestAssert.True(!left.SequenceEqual(right) && !left.SequenceEqual(rest) && !right.SequenceEqual(rest)
                        && rest.SequenceEqual(center) && rest.SequenceEqual(At(2.65)), "Game must draw left, center, right, center on successive distinct strikes.");
                    TestAssert.True(!left.SequenceEqual(At(1.034)) && left.SequenceEqual(At(1.12)), "A hit must compress and recover at its chart time.");
                    TestAssert.True(owner.BeginSeek(), "The loaded chart should be seekable.");
                    owner.PositionSeconds = 2.15;
                    TestAssert.True(right.SequenceEqual(Draw(mascot)), "Dragging backwards or forwards must immediately display the destination pose.");
                    await owner.CommitSeekAsync().WaitAsync(token);
                    TestAssert.True(await owner.TrySetChartSpeedAsync(.75) && right.SequenceEqual(At(2.15)), "Speed changes must not shift a pose relative to its note.");
                    At(.985);
                    var play = session.Intent!;
                    session.Report(new(play.Generation, play.Revision, .985, 10, true));
                    do
                    {
                        await Task.Delay(16, token);
                        owner.TimelineCursor.AdvanceFrame();
                    }
                    while (owner.TimelineCursor.Seconds < 1.12);
                    TestAssert.True(left.SequenceEqual(Draw(mascot)), "The playing chart clock must trigger a strike between renderer reports at 0.75x.");
                    var paused = At(1.034);
                    await Task.Delay(120, token);
                    owner.TimelineCursor.AdvanceFrame();
                    TestAssert.True(paused.SequenceEqual(Draw(mascot)), "Pausing in the middle of a hit must freeze the displayed pose.");
                    if (output is not null)
                    {
                        Directory.CreateDirectory(output);
                        var sidebar = Find(details, "DesktopComposerPane");
                        for (var i = 0; i < 51; i++)
                        {
                            At(.8 + i * .04);
                            File.WriteAllBytes(Path.Combine(output, $"hit-{i:D2}.png"), Draw(sidebar));
                        }
                    }
                    await owner.SelectMajViewDifficultyAsync(3).WaitAsync(token);
                    TestAssert.True(rest.SequenceEqual(At(2.15)), "An unanalysed difficulty must start in the neutral Game pose.");
                    session.Report(new(intent.Generation, intent.Revision, 0, 10, false, Notes: notes));
                    TestAssert.True(rest.SequenceEqual(At(2.15)), "Late notes from an old difficulty cannot drive the new one.");
                    owner.IsChartFullscreen = true;
                    Layout(window);
                    TestAssert.True(!mascot.IsEffectivelyVisible, "Fullscreen practice must own the entire chart area.");
                    owner.IsChartFullscreen = false;
                    owner.IsSongChartPreviewSelected = false;
                    owner.OnlineEnabled = false;
                    ArcMotion.SetLevel(window, ArcMotionLevel.Off);
                    Layout(window);
                    var still = Draw(mascot);
                    await Task.Delay(230, token);
                    Layout(window);
                    TestAssert.True(mascot.IsEffectivelyVisible && still.SequenceEqual(Draw(mascot)) && !form.IsEffectivelyVisible,
                        "Cached MajNet identities retain the local mascot offline, and reduced motion leaves it still.");
                    owner.IsMuted = true;
                    using (var finger = window.TouchBegin(Face()))
                    {
                        window.TouchEnd(finger, Face());
                    }
                    Layout(window);
                    TestAssert.True(bubble.IsVisible && line.Text != firstLine && backend.Calls == 1,
                        "Muted, reduced-motion users still receive a different written reaction without starting a sound.");
                    mascot.Focus();
                    window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                    window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                    TestAssert.True(!bubble.IsVisible, "Escape dismisses a focused companion's reaction.");
                    window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    TestAssert.True(bubble.IsVisible && backend.Calls == 1, "Keyboard users can poke her while the volume is muted.");
                    owner.SelectedTrack = remote with { Id = "local:fixture", SourceId = "local", RemoteId = null, EndpointId = null };
                    Layout(window);
                    TestAssert.True(!mascot.IsEffectivelyVisible && !bubble.IsVisible, "Local-only charts must unmount XXLB and dismiss the dialogue.");
                }
                finally
                {
                    window.Close();
                    ChartPreviewPane.CreateChartSurface = factory;
                }
                return true;
            }, timeout.Token);
        }
    }
}
