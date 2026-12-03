#nullable enable

using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using MajMusic.Core.Models;

namespace MajMusic.Presentation.Views
{
    /// <summary>Colors the source ranges of visual lines as AvaloniaEdit realizes them.</summary>
    internal sealed class ChartSourceColorizer : DocumentColorizingTransformer
    {
        private static readonly IBrush[] Light =
            [Brush("#215A97"), Brush("#5D6572"), Brush("#657163"), Brush("#086B5A"), Brush("#673585"), Brush("#545F70"), Brush("#8A4912")];
        private static readonly IBrush[] Dark =
            [Brush("#9DC7FF"), Brush("#BAC1CD"), Brush("#9BAA96"), Brush("#8EDCC9"), Brush("#DFC2FF"), Brush("#A0ABBC"), Brush("#FFD594")];
        private SimaiSourceDocument? _document;
        private IBrush[] _colors = Dark;
        private bool _exact;

        /// <summary>Sets the parsed revision and reports whether visible lines need to be recolored.</summary>
        /// <param name="document">The latest available syntax index.</param>
        /// <param name="exact">Whether it describes the complete current editor text.</param>
        /// <returns>Whether the source of the formatting changed.</returns>
        internal bool Update(SimaiSourceDocument? document, bool exact)
        {
            var changed = !ReferenceEquals(_document, document) || _exact != exact;
            _document = document;
            _exact = exact;
            return changed;
        }

        /// <summary>Selects a syntax palette with suitable text contrast.</summary>
        /// <param name="dark">Whether the application uses its dark appearance.</param>
        internal void SetTheme(bool dark) => _colors = dark ? Dark : Light;

        /// <inheritdoc />
        protected override void ColorizeLine(DocumentLine line)
        {
            if (_document is null || line.LineNumber > _document.Lines.Count)
            {
                return;
            }
            var source = _document.Lines[line.LineNumber - 1];
            if (!_exact && !string.Equals(source.Text, CurrentContext.Document.GetText(line), StringComparison.Ordinal))
            {
                return;
            }
            foreach (var span in source.Spans)
            {
                var brush = _colors[(int)span.Kind];
                ChangeLinePart(line.Offset + span.Start, line.Offset + span.Start + span.Length,
                    element => element.TextRunProperties.SetForegroundBrush(brush));
            }
        }

        private static IBrush Brush(string color) => new ImmutableSolidColorBrush(Color.Parse(color));
    }

    /// <summary>Paints a playback line and an exact note range without moving the editor's caret.</summary>
    internal sealed class ChartSourceCursor : IBackgroundRenderer
    {
        private static readonly IBrush LightLine = new ImmutableSolidColorBrush(Color.Parse("#247D91DE"));
        private static readonly IBrush DarkLine = new ImmutableSolidColorBrush(Color.Parse("#367B94EE"));
        private static readonly IBrush LightNote = new ImmutableSolidColorBrush(Color.Parse("#8096B0FF"));
        private static readonly IBrush DarkNote = new ImmutableSolidColorBrush(Color.Parse("#806082E2"));
        private IBrush _lineBrush = DarkLine;
        private IBrush _noteBrush = DarkNote;

        /// <inheritdoc />
        public KnownLayer Layer => KnownLayer.Background;

        /// <summary>Gets the zero-based physical line currently being played.</summary>
        internal int? LineIndex { get; private set; }

        /// <summary>Gets the exact note range on the source line.</summary>
        internal SimaiSourceNote? Note { get; private set; }

        /// <summary>Updates the playback cursor independently of the text editor selection.</summary>
        /// <param name="lineIndex">The current physical line, when the visible text matches the player.</param>
        /// <param name="note">The note or chord on the current instant.</param>
        /// <returns>Whether the visible cursor has changed.</returns>
        internal bool Update(int? lineIndex, SimaiSourceNote? note)
        {
            var nextLine = lineIndex ?? note?.LineIndex;
            var changed = LineIndex != nextLine || Note != note;
            LineIndex = nextLine;
            Note = note;
            return changed;
        }

        /// <summary>Selects the playback emphasis for the application's appearance.</summary>
        /// <param name="dark">Whether the application uses its dark appearance.</param>
        internal void SetTheme(bool dark)
        {
            _lineBrush = dark ? DarkLine : LightLine;
            _noteBrush = dark ? DarkNote : LightNote;
        }

        /// <inheritdoc />
        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            if (!textView.VisualLinesValid || LineIndex is not { } index)
            {
                return;
            }
            if (textView.GetVisualLine(index + 1) is { } line)
            {
                drawingContext.DrawRectangle(_lineBrush, null,
                    new Rect(0, line.VisualTop - textView.ScrollOffset.Y, textView.Bounds.Width, line.Height));
            }
            if (Note is { } note && textView.GetVisualLine(note.LineIndex + 1) is { } noteLine)
            {
                var range = new SimpleSegment(noteLine.FirstDocumentLine.Offset + note.Start, note.Length);
                foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, range))
                {
                    drawingContext.DrawRectangle(_noteBrush, null, rect, 2, 2);
                }
            }
        }
    }
}
