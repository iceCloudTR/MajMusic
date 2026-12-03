#nullable enable

using Avalonia.Controls;
using MajMusic.Core.Models;
using MajMusic.Presentation.Views;
using TKCode.Arc.Motion;

namespace MajMusic.Tests
{
    internal static partial class SongDetailsLayoutTests
    {
        private static void ValidateNoteDecay()
        {
            var clock = new ManualFrameClock();
            using var installed = clock.Install();
            var reader = new ChartSourceReader();
            var window = new Window { Content = reader, Width = 320, Height = 360 };
            ArcMotion.SetLevel(window, ArcMotionLevel.Full);
            try
            {
                window.Show();
                Layout(window);
                var source = SimaiSourceDocument.Parse("&inote_5=(120){4}\n1/5,\n2,\n,\nE");
                var chord = source.GetActiveNote(5, 0)!.Value;
                var next = source.GetActiveNote(5, .5)!.Value;
                reader.SetDocument(source);
                reader.SetCursor(chord.LineIndex, chord);
                TestAssert.Equal(1d, reader.GetNoteHighlightOpacity(chord), "A chord lights fully at the instant it becomes current.");

                clock.Advance(TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(5));
                var faded = reader.GetNoteHighlightOpacity(chord);
                TestAssert.True(faded is > 0 and < 1, "The chord must fade gradually while it is still the current note.");
                reader.SetCursor(chord.LineIndex, chord);
                TestAssert.Equal(faded, reader.GetNoteHighlightOpacity(chord), "Receiving the same cursor cannot restart its decay.");

                reader.SetCursor(next.LineIndex, next);
                reader.SetCursor(next.LineIndex + 1, null);
                TestAssert.Equal(faded, reader.GetNoteHighlightOpacity(chord), "Moving to another line retains the previous chord's remaining glow.");
                TestAssert.Equal(1d, reader.GetNoteHighlightOpacity(next), "The new note starts its own decay and stays visible across a rest.");
                clock.Advance(TimeSpan.FromMilliseconds(325), TimeSpan.FromMilliseconds(5));
                TestAssert.Equal(0d, reader.GetNoteHighlightOpacity(chord), "The previous chord must finish around the half-second mark.");
                TestAssert.True(reader.GetNoteHighlightOpacity(next) is > 0 and < 1, "A later note keeps its own remaining fade time.");
                reader.SetCursor(next.LineIndex, next);
                TestAssert.Equal(1d, reader.GetNoteHighlightOpacity(next), "Seeking from a rest to the same note starts a new highlight.");

                reader.SetCursor(chord.LineIndex, chord);
                TestAssert.Equal(0d, reader.GetNoteHighlightOpacity(next), "Seeking backward clears the old note trail.");
                TestAssert.Equal(1d, reader.GetNoteHighlightOpacity(chord), "Seeking starts a fresh highlight.");
                reader.SetDocument(SimaiSourceDocument.Parse(source.Text));
                TestAssert.Equal(0d, reader.GetNoteHighlightOpacity(chord), "Replacing the source clears all of its highlights.");

                ArcMotion.SetLevel(window, ArcMotionLevel.Off);
                reader.SetCursor(chord.LineIndex, chord);
                clock.Advance(TimeSpan.FromMilliseconds(700), TimeSpan.FromMilliseconds(5));
                TestAssert.Equal(1d, reader.GetNoteHighlightOpacity(chord), "Motion off keeps a static current note.");
                reader.SetCursor(next.LineIndex, next);
                TestAssert.Equal(0d, reader.GetNoteHighlightOpacity(chord), "Motion off leaves no trail behind.");
            }
            finally
            {
                window.Close();
            }
        }
    }
}
