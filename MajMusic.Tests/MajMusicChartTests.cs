#nullable enable

using MajMusic.Core.Models;

namespace MajMusic.Tests
{
    /// <summary>Checks native preview chart timing, route parsing and compatibility counts.</summary>
    internal static class MajMusicChartTests
    {
        /// <summary>Runs the native chart schedule regression fixtures.</summary>
        public static async Task RunAsync()
        {
            CheckNotesAndJudgements();
            CheckIndependentTimingGroups();
            CheckRoutes();
            CheckModifiers();
            CheckFocusedTiming();
            CheckExtendedTiming();
            CheckSpeedDeclarations();
            CheckCustomSlideCode();
            await TestAssert.ThrowsAsync<InvalidDataException>(() => Task.Run(() =>
                MajMusicChart.Parse("&inote_5=(120){4}1P0Q1K6[2:1],E", 5)));
            await TestAssert.ThrowsAsync<OperationCanceledException>(() => Task.Run(() =>
                MajMusicChart.Parse("&inote_5=(120){4}1,E", difficulty: 5, new CancellationToken(canceled: true))));
        }

        private static void CheckNotesAndJudgements()
        {
            const string text = "&first=1.25\n&inote_5=(120){4}<HS*1.75>12,3h[4:2],A1/Cf,1b-5b[4:1]*-7[0.25##2],5x,2`4,Ch[240#4:1],E";
            var chart = MajMusicChart.Parse(text, 5);
            TestAssert.Equal(11, chart.Notes.Count, "Packed notes, chords and shared-head branches expand independently.");
            TestAssert.Equal((1.25, 1.75d, 120d), (chart.Notes[0].Time, chart.Notes[0].Speed, chart.Notes[0].Bpm),
                "First offset, high speed and BPM reach the native schedule.");
            TestAssert.Equal((MajMusicNoteKind.Hold, 1.75, 2.75), (chart.Notes[2].Kind, chart.Notes[2].Time, chart.Notes[2].EndTime),
                "A hold has separate judgement head and tail times.");
            TestAssert.Equal((8, 'C', MajMusicNoteModifier.Firework), (chart.Notes[4].Position, chart.Notes[4].Area, chart.Notes[4].Modifiers),
                "A center touch has the center group and retains its fireworks flag.");
            TestAssert.Equal((3.25, 3.75, MajMusicNoteModifier.Break | MajMusicNoteModifier.SlideBreak | MajMusicNoteModifier.DoubleStar),
                (chart.Notes[5].SlideStart, chart.Notes[5].EndTime, chart.Notes[5].Modifiers),
                "The shared star retains its head and tail modifiers separately and draws as a double star.");
            TestAssert.Equal((3d, 5d, MajMusicNoteModifier.NoHead),
                (chart.Notes[6].SlideStart, chart.Notes[6].EndTime, chart.Notes[6].Modifiers),
                "A second shared-head route retains its own wait and length.");
            TestAssert.Equal(3.765625, chart.Notes[9].Time, "Fake-each uses the original renderer's 128th-note separation.");
            TestAssert.True(chart.CreateTimeline(15)!.Totals.SequenceEqual([4, 2, 1, 1, 2, 2]),
                "The native totals match MajView's TAP, HOLD, SLIDE, EX, TOUCH and BREAK lanes.");
        }

        private static void CheckRoutes()
        {
            const string text = "&inote_5=(120){4}1^3[4:1],1<7[4:1],1>5[4:1],1v3[4:1],1V75[4:1],1p5[4:1],"
                + "1q5[4:1],1pp5[4:1],1qq5[4:1],1s5[4:1],1z5[4:1],1w5[4:1],1-3>5[0.25##3],1-3[4:1]-5[4:2],E";
            var chart = MajMusicChart.Parse(text, 5);
            TestAssert.True(chart.Notes.Take(12).Select(note => note.SlideSegments[0].Shape)
                .SequenceEqual(["^", "<", ">", "v", "V", "p", "q", "pp", "qq", "s", "z", "w"]),
                "All route types retain their source shape for the native renderer.");
            TestAssert.Equal((1, 7, 5), (chart.Notes[4].SlideSegments[0].StartPosition, chart.Notes[4].SlideSegments[0].PivotPosition,
                chart.Notes[4].SlideSegments[0].EndPosition), "A V slide carries both its bend and end sensors.");
            var compact = chart.Notes[12].SlideSegments;
            TestAssert.Equal(6.25 + 14d / 62 * 3, compact[1].StartTime,
                "A whole-chain duration apportions time by the reference route sample counts.");
            var explicitChain = chart.Notes[13].SlideSegments;
            TestAssert.Equal((7d, 7.5, 8.5), (explicitChain[0].StartTime, explicitChain[1].StartTime, explicitChain[1].EndTime),
                "A segment-duration chain keeps each specified traversal time.");
        }

        private static void CheckIndependentTimingGroups()
        {
            var notes = MajMusicChart.Parse("&inote_5=(120){128}1`2,3/Ch[4:1]/4-8[4:1],E", 5).Notes;
            TestAssert.Equal(5, notes.Count, "Fake-each and the mixed chord retain every note.");
            TestAssert.True(notes.Skip(1).All(note => note.Time == notes[1].Time),
                "A 128th-note subdivision can coincide with a fake-each note in the preceding subdivision.");
            TestAssert.True(notes[1].TimingGroup != notes[2].TimingGroup
                && notes.Skip(2).All(note => note.TimingGroup == notes[2].TimingGroup),
                "Equal judgement times do not merge independent timing points with the mixed chord.");
        }

        private static void CheckFocusedTiming()
        {
            const string text = "&first=.137\n&inote_5=(137.9){7}1`2`3,4h[4:2],E\n&inote_6=(180){4}7,E";
            var source = SimaiSourceDocument.Parse(text);
            var at = text.Split('\n')[1].IndexOf("`3", StringComparison.Ordinal) + 1;
            var selected = source.GetNoteAtColumn(5, 1, at)!.Value;
            var focused = MajMusicChart.Parse(source.CreateFocusedText(5, new HashSet<SimaiSourceNote> { selected }), 5);
            TestAssert.Equal(1, focused.Notes.Count, "Focused chart preparation keeps only the selected group.");
            TestAssert.Equal((3, selected.Seconds), (focused.Notes[0].Position, focused.Notes[0].Time),
                "A focused fake-each note stays at its original absolute time.");
            TestAssert.Equal(7, MajMusicChart.Create(source, 6).Notes.Single().Position,
                "An already indexed source can be reused for another difficulty.");
        }

        private static void CheckModifiers()
        {
            const string text = "&inote_5=(120){4}1-5b![4:1],2-6mb[4:1],3$$,4?-7[4:1],7b@V58[4:5]/8,E";
            var notes = MajMusicChart.Parse(text, 5).Notes;
            TestAssert.Equal(MajMusicNoteModifier.NoHead | MajMusicNoteModifier.SlideBreak | MajMusicNoteModifier.SuppressStarFadeIn, notes[0].Modifiers,
                "A bang suppresses the star fade-in without moving a BREAK mark to the head.");
            TestAssert.Equal(MajMusicNoteModifier.SlideMine | MajMusicNoteModifier.SlideBreak, notes[1].Modifiers,
                "Adjacent mine and break marks both attach to the slide tail.");
            TestAssert.Equal(MajMusicNoteModifier.Star | MajMusicNoteModifier.RotatingStar, notes[2].Modifiers,
                "A double-dollar tap rotates as an independent star.");
            TestAssert.Equal(MajMusicNoteModifier.NoHead, notes[3].Modifiers,
                "A question mark hides the head and keeps the moving star fade-in.");
            TestAssert.Equal((MajMusicNoteKind.Slide, MajMusicNoteModifier.Break | MajMusicNoteModifier.TapHead, 8),
                (notes[4].Kind, notes[4].Modifiers, notes[4].SlideSegments.Single().EndPosition),
                "A tap-head slide keeps its head modifier and full route.");
            TestAssert.Equal(8, notes[5].Position, "A tap-head slide does not discard the other chord members.");
        }

        private static void CheckExtendedTiming()
        {
            const string text = "&inote_5=(120){#0.25}1-5[0.25##4:2],"
                + "1-3[.25##240#2:1]-5[240#1.25]*-7[.125##.5],(240)Chf,2hb,{2.5}5h[#1e-3],6,E";
            var source = SimaiSourceDocument.Parse(text);
            var notes = MajMusicChart.Create(source, 5).Notes;
            TestAssert.Equal((0d, 0.25, 1.25), (notes[0].Time, notes[0].SlideStart, notes[0].EndTime),
                "With an explicit wait, the slide duration may still be expressed in beats.");
            TestAssert.Equal((0.25, 0.5, 1d, 2.25), (notes[1].Time, notes[1].SlideStart, notes[1].SlideSegments[1].StartTime, notes[1].EndTime),
                "A custom duration BPM leaves the explicit wait and each connected segment start intact.");
            TestAssert.Equal((0.375, 0.875), (notes[2].SlideStart, notes[2].EndTime),
                "A second shared-head route uses its own explicit wait and length.");
            var cue = source.GetActiveNote(5, 0.25)!.Value;
            TestAssert.Equal(notes[1].EndTime, source.GetNoteEndSeconds(5, cue),
                "Focused playback bounds use the same extended duration as the renderer.");
            TestAssert.Equal((MajMusicNoteKind.TouchHold, MajMusicNoteModifier.Firework, .5, .5),
                (notes[3].Kind, notes[3].Modifiers, notes[3].Time, notes[3].EndTime),
                "A short touch hold retains its fireworks and judges at the head.");
            TestAssert.Equal((MajMusicNoteKind.Hold, MajMusicNoteModifier.Break, .625, .625),
                (notes[4].Kind, notes[4].Modifiers, notes[4].Time, notes[4].EndTime),
                "An absolute division is relative to the BPM active at its declaration, and a short HOLD accepts modifiers.");
            TestAssert.Equal((MajMusicNoteKind.Hold, .75, .751), (notes[5].Kind, notes[5].Time, notes[5].EndTime),
                "The sign of a duration exponent is never interpreted as a route.");
            TestAssert.Equal(1.15, notes[6].Time, "Fractional subdivisions use the declared division.");
        }

        private static void CheckSpeedDeclarations()
        {
            const string text = "&inote_5=(120){4}<HS*2><SV*3>1/2c,3-6[4:1]/4c-7b[4:1],E";
            var notes = MajMusicChart.Parse(text, 5).Notes;
            TestAssert.Equal(4, notes.Count, "SV syntax and its c opt-out preserve all notes in the chord.");
            TestAssert.True(notes.All(note => note.Speed == 2), "SV does not replace HS, matching MajdataPlay.");
            TestAssert.Equal((.5, 1d, 1.5, MajMusicNoteModifier.SlideBreak),
                (notes[3].Time, notes[3].SlideStart, notes[3].EndTime, notes[3].Modifiers),
                "The c modifier does not change head judgement or the trajectory's timing.");
        }

        private static void CheckCustomSlideCode()
        {
            const string text = "&inote_5=(120){4}1A357K1[2:1],1K5[4:1],1CK5[4:1],1-3P9K5[4:4],"
                + "1B3CB4A7K1[4:1],E";
            var source = SimaiSourceDocument.Parse(text);
            var notes = MajMusicChart.Create(source, 5).Notes;
            TestAssert.Equal(5, notes.Count, "Explicit routes produce slides, including paths that mix standard and custom segments.");
            var polygon = notes[0].SlideSegments.Single().CustomPath!;
            TestAssert.True(Math.Abs(polygon.Length - 4 * Math.Sqrt(2) * 4.8) < 1e-10,
                "A357K1 traverses the exact four chords of the ring.");
            TestAssert.Equal((.5, 1.5), (notes[0].SlideStart, notes[0].EndTime),
                "Explicit geometry preserves the standard slide wait and duration.");
            TestAssert.Equal(notes[0].EndTime, source.GetNoteEndSeconds(5, source.GetActiveNote(5, 0)!.Value),
                "Focused preview includes the complete custom slide.");
            var straight = notes[1].SlideSegments.Single().CustomPath!;
            TestAssert.True(Math.Abs(straight.Length - 9.6) < 1e-10,
                "K connects straight to an ending key.");
            var center = notes[2].SlideSegments.Single().CustomPath!.Pose(.5);
            TestAssert.True(Math.Abs(center.X) < 1e-10 && Math.Abs(center.Y) < 1e-10,
                "The C node crosses the exact centre of the playfield.");
            var mixed = notes[3].SlideSegments;
            var expectedJoint = 2 + 2 * (Math.Sqrt(2) * 4.8) / (Math.Sqrt(2) * 4.8 + mixed[1].CustomPath!.Length);
            TestAssert.True(Math.Abs(expectedJoint - mixed[1].StartTime) < 1e-10,
                "Mixed chains distribute their complete duration by physical route length.");
        }
    }
}
