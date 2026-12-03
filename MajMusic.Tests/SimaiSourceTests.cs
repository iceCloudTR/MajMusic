#nullable enable

using MajMusic.Core.Models;

namespace MajMusic.Tests
{
    /// <summary>Exercises the complete preserved source and its seekable timing index.</summary>
    internal static class SimaiSourceTests
    {
        /// <summary>Checks offsets, syntax spans, timing changes, rests, and difficulty isolation.</summary>
        /// <returns>The completed synchronous regression task.</returns>
        public static async Task RunAsync()
        {
            const string source = "\uFEFF&title=原谱\r\n&inote_2=(120){4}1/5,2h[4:1],|| (999){2} 8,\r\n0,,\r\n"
                + "(240){8}<HS*1.5>3-7[8:1],4`6,\r\nE\r\n&first=0.125\r\n&inote_5=(60){4}A1,,B2,\nE\n";
            var document = SimaiSourceDocument.Parse(source);
            TestAssert.Equal(source, document.Text, "Preserve the exact source with mixed line endings and a BOM");
            TestAssert.Equal(9, document.Lines.Count, "The source retains its final empty line");
            for (var i = 0; i < document.Lines.Count; i++)
            {
                var line = document.Lines[i];
                TestAssert.Equal(line.Text, source.Substring(line.Offset, line.Text.Length), "Each line must point back to the original source");
                var lastEnd = 0;
                foreach (var span in line.Spans)
                {
                    TestAssert.True(span.Start >= lastEnd && span.Length > 0 && span.Start + span.Length <= line.Text.Length,
                        "Syntax spans must be in source order and wholly within the physical line.");
                    lastEnd = span.Start + span.Length;
                }
            }
            TestAssert.Equal<int?>(1, document.GetDifficultyLine(2), "The inline difficulty starts at its real header");
            TestAssert.Equal<int?>(6, document.GetDifficultyLine(5), "Each difficulty has its own header");
            TestAssert.Equal<int?>(null, document.GetDifficultyLine(7), "Missing difficulty returns no line");
            TestAssert.True(document.HasTimedNotes(2) && document.HasTimedNotes(5) && !document.HasTimedNotes(7), "Track playable sections independently.");
            TestAssert.True(document.GetTimingError(2) is null && document.GetTimingError(5) is null, "This valid source must be ready for preview.");

            AssertNote(document, 2, 0.125, 1, "1/5", 0.125);
            AssertNote(document, 2, 0.625, 1, "2h[4:1]", 0.625);
            TestAssert.Equal<int?>(2, document.GetActiveLine(2, 1.8), "The current source follows the clock through rests");
            TestAssert.Equal<SimaiSourceNote?>(null, document.GetActiveNote(2, 1.8), "A rest does not keep the previous note highlighted");
            AssertNote(document, 2, 2.125, 3, "3-7[8:1]", 2.125);
            AssertNote(document, 2, 2.25, 3, "4", 2.25);
            AssertNote(document, 2, 2.2578125, 3, "6", 2.2578125);
            TestAssert.Equal<int?>(4, document.GetActiveLine(2, 2.4), "The parsed end marker remains visible after the last beat");
            AssertNote(document, 5, 0.125, 6, "A1", 0.125);
            AssertNote(document, 5, 2.125, 6, "B2", 2.125);
            AssertNote(document, 2, 0.126, 1, "1/5", 0.125);
            TestAssert.Equal<int?>(1, document.GetActiveLine(2, 0.1), "Before a note, show the selected difficulty header");
            TestAssert.Equal<SimaiSourceNote?>(null, document.GetActiveNote(7, double.PositiveInfinity), "Unknown difficulty or cursor has no note");

            var chartLine = document.Lines[1];
            TestAssert.True(chartLine.Spans.Any(span => span.Kind == SimaiSourceTokenKind.Timing
                && chartLine.Text.Substring(span.Start, span.Length).Contains("[4:1]", StringComparison.Ordinal)), "Color duration expressions separately.");
            TestAssert.True(chartLine.Spans.Any(span => span.Kind == SimaiSourceTokenKind.Comment), "Color comment delimiters and text as a comment.");

            var malformed = SimaiSourceDocument.Parse("&inote_4=(150){0}1,\n&inote_5=(110){4}2,\nE\n");
            TestAssert.True(malformed.GetTimingError(4)?.Contains("第 1 行", StringComparison.Ordinal) == true && malformed.GetTimingError(5) is null,
                "Incomplete draft timing remains visible and reports the affected line and slot.");
            var negativeOffset = SimaiSourceDocument.Parse("&first=-0.25\r&inote_1=(120){4}1,2,\rE");
            AssertNote(negativeOffset, 1, -0.125, 1, "1", -0.25);
            AssertNote(negativeOffset, 1, 0.25, 1, "2", 0.25);
            var multiline = SimaiSourceDocument.Parse("&inote_1=(120\r\n){\n4}1/\r\n2,HS*2>3,\nE");
            TestAssert.True(multiline.GetTimingError(1) is null, "Timing markers can span physical source lines.");
            AssertNote(multiline, 1, 0, 2, "1/", 0);
            AssertNote(multiline, 1, 0.5, 3, "3", 0.5);
            var unfinished = SimaiSourceDocument.Parse("&inote_7=(120\n\n&inote_5=(90){4}1,E");
            TestAssert.True(unfinished.GetTimingError(7)?.Contains("第 1 行", StringComparison.Ordinal) == true && unfinished.GetTimingError(5) is null,
                "An unfinished timing marker belongs only to its current difficulty.");
            await ValidateFocusAsync(document, multiline);
            ValidateFocusTail();
            ValidatePausedRendererSeek();
        }

        private static async Task ValidateFocusAsync(SimaiSourceDocument document, SimaiSourceDocument multiline)
        {
            var hold = document.GetActiveNote(2, .625)!.Value;
            var fake = document.GetActiveNote(2, 2.2578125)!.Value;
            TestAssert.Equal<SimaiSourceNote?>(hold, document.GetNoteAtColumn(2, hold.LineIndex, hold.Start + 4),
                "A duration expression is part of the selectable HOLD group.");
            TestAssert.Equal<SimaiSourceNote?>(null, document.GetNoteAtColumn(2, hold.LineIndex, hold.Start + hold.Length),
                "A separator is outside the note group.");
            TestAssert.Equal<SimaiSourceNote?>(null, document.GetNoteAtColumn(2, 0, 4),
                "Metadata does not have a judgment time.");
            TestAssert.Equal<SimaiSourceNote?>(null, document.GetNoteAtColumn(5, hold.LineIndex, hold.Start),
                "A source token from a different difficulty cannot seek the current preview.");

            var focusedText = document.CreateFocusedText(2, new HashSet<SimaiSourceNote> { hold, fake });
            TestAssert.True(focusedText.Contains("0/`6,", StringComparison.Ordinal) && focusedText.Contains("|| (999){2} 8,", StringComparison.Ordinal)
                && focusedText.Contains("&first=0.125\r\n&inote_5=(60){4}A1,,B2,", StringComparison.Ordinal),
                "Keep comments, metadata, unrelated levels, and preceding fake-each slots.");
            var focused = SimaiSourceDocument.Parse(focusedText);
            TestAssert.Equal<SimaiSourceNote?>(null, focused.GetActiveNote(2, .125), "An omitted group becomes silent.");
            AssertNote(focused, 2, .625, 1, "2h[4:1]", .625);
            TestAssert.Equal<SimaiSourceNote?>(null, focused.GetActiveNote(2, 2.25), "The leading fake-each slot stays silent.");
            AssertNote(focused, 2, 2.2578125, 3, "6", 2.2578125);
            AssertNote(focused, 5, .125, 6, "A1", .125);

            var chord = multiline.GetActiveNote(1, 0)!.Value;
            TestAssert.Equal<SimaiSourceNote?>(chord, multiline.GetNoteAtColumn(1, 3, 0),
                "Clicking a continuation finds the same chord as clicking its first line.");
            var other = multiline.GetActiveNote(1, .5)!.Value;
            var withoutChord = multiline.CreateFocusedText(1, new HashSet<SimaiSourceNote> { other });
            TestAssert.Equal("&inote_1=(120\r\n){\n4}\r\n,HS*2>3,\nE", withoutChord,
                "Mask a multiline chord as one group while preserving all physical line breaks.");

            var multipleFake = SimaiSourceDocument.Parse("&inote_5=(120){4}1`2`3`4,\nE");
            var first = multipleFake.GetActiveNote(5, 0)!.Value;
            var fourth = multipleFake.GetActiveNote(5, .046875)!.Value;
            var withGaps = multipleFake.CreateFocusedText(5, new HashSet<SimaiSourceNote> { first, fourth });
            TestAssert.Equal("&inote_5=(120){4}1```4,\nE", withGaps, "Keep the fake-each timing gaps between selected notes.");
            AssertNote(SimaiSourceDocument.Parse(withGaps), 5, .046875, 0, "4", .046875);

            await TestAssert.ThrowsAsync<ArgumentException>(() => Task.FromResult(document.CreateFocusedText(5, new HashSet<SimaiSourceNote> { hold })));
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            await TestAssert.ThrowsAsync<OperationCanceledException>(() =>
                Task.FromResult(document.CreateFocusedText(2, new HashSet<SimaiSourceNote> { hold }, canceled.Token)));
        }

        private static void ValidateFocusTail()
        {
            const string text = "&first=0.5\n&inote_5=(120){4}2h[4:8],Ch[#2.5],3-5[240#4:4],"
                + "1-4[0.25##2]-8[4:2]/2h[4:1],2-5[4:1]*-7[0.75##3],4$,C,3-5[],\nE";
            var document = SimaiSourceDocument.Parse(text);
            var expectedEnds = new[] { 4.5, 3.5, 2.75, 5.25, 6.25, 3, 3.5, 4 };
            for (var i = 0; i < expectedEnds.Length; i++)
            {
                var head = .5 * (i + 1);
                var note = document.GetActiveNote(5, head)!.Value;
                TestAssert.Equal(expectedEnds[i], document.GetNoteEndSeconds(5, note),
                    "A focus range keeps the longest visible tail for each selected chord.");
            }
            var multiline = SimaiSourceDocument.Parse("&inote_5=(120){4}1h[4:\n3],\nE");
            var hold = multiline.GetActiveNote(5, 0)!.Value;
            TestAssert.Equal(1.5, multiline.GetNoteEndSeconds(5, hold),
                "Focus includes a hold tail even when the duration spans source lines.");
        }

        private static void ValidatePausedRendererSeek()
        {
            const float bpm = 173.37f;
            const int beats = 7;
            const int restCount = 127;
            const string prefix = "&inote_5=(173.37){7}";
            const string fakeEach = "1`2`3`4";
            var text = "&first=0.1737\n" + prefix + new string(',', restCount) + fakeEach + ",\nE";
            var document = SimaiSourceDocument.Parse(text);
            var selected = document.GetNoteAtColumn(5, 1, prefix.Length + restCount + fakeEach.Length - 1)!.Value;
            double rendererJudgement = 0.1737f;
            for (var i = 0; i < restCount; i++)
            {
                rendererJudgement += (1d / (bpm / 60d)) * 4d / beats;
            }
            for (var i = 0; i < 3; i++)
            {
                rendererJudgement += 1.875d / bpm;
            }

            TestAssert.Equal(rendererJudgement, selected.Seconds,
                "Tempo, fractional offset, and sequential fake-each additions must match the renderer's double accumulation.");
            TestAssert.Equal<SimaiSourceNote?>(selected, document.GetActiveNote(5, rendererJudgement),
                "The reader and native chart must switch at the same double-precision judgement time.");
            TestAssert.True(document.GetActiveNote(5, Math.BitDecrement(rendererJudgement)) != selected
                && document.GetActiveNote(5, MathF.BitDecrement((float)rendererJudgement)) != selected,
                "Seeking immediately before the judgement must keep the earlier source token highlighted.");
        }

        private static void AssertNote(SimaiSourceDocument document, int difficulty, double position, int expectedLine, string expectedNote, double expectedTime)
        {
            var note = document.GetActiveNote(difficulty, position) ?? throw new InvalidOperationException("Expected a highlighted Simai note.");
            TestAssert.Equal(expectedLine, note.LineIndex, "The highlight must be on its source line");
            TestAssert.Equal(expectedNote, document.Lines[note.LineIndex].Text.Substring(note.Start, note.Length), "Only the active cell's text is highlighted");
            TestAssert.True(Math.Abs(expectedTime - note.Seconds) < 1e-8, "The visible note must start on the expected beat.");
        }
    }
}
