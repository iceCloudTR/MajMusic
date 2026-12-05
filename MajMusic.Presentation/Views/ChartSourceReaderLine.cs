#nullable enable

using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.TextFormatting;
using Avalonia.Utilities;
using MajMusic.Core.Models;

namespace MajMusic.Presentation.Views
{
    /// <summary>Retains the shaped syntax and the note geometry for a reader row.</summary>
    internal sealed class ChartSourceReaderLine : IDisposable
    {
        private const int ChunkLength = 256;
        private const int MaximumCachedHighlights = 64;
        private const double FontSize = 14;
        private static readonly Typeface Typeface = new(
            OperatingSystem.IsAndroid() ? FontFamily.Default : new FontFamily("Cascadia Mono,Consolas,Menlo,DejaVu Sans Mono,monospace"),
            FontStyle.Normal, FontWeight.Medium);
        private static readonly Palette Dark = new("#D6D8E2", "#6649A2",
            "#C7B1FF", "#94E5EC",
            ["#ABC8F4", "#D2D5E0", "#9CA797", "#A4DACD", "#E8D6FF", "#AEB6C6", "#FBD69B"]);
        private static readonly Palette Light = new("#30323E", "#E1D7FC",
            "#7051BB", "#246F79",
            ["#24598D", "#3E4657", "#516351", "#086B5A", "#663680", "#585E71", "#8A4912"]);

        private readonly Chunk[] _chunks;
        private readonly IBrush _noteBrush;
        private readonly IPen _noteOutline;
        private readonly IPen _selectedOutline;
        private readonly Dictionary<(int Start, int Length), Rect> _noteBounds = new();

        internal ChartSourceReaderLine(SimaiSourceLine line, bool dark)
        {
            var palette = dark ? Dark : Light;
            _noteBrush = palette.Note;
            _noteOutline = palette.Outline;
            _selectedOutline = palette.Selection;
            if (line.Text.Length == 0)
            {
                _chunks = [];
                return;
            }

            var chunks = new List<Chunk>();
            var spanIndex = 0;
            for (var start = 0; start < line.Text.Length;)
            {
                var end = Math.Min(start + ChunkLength, line.Text.Length);
                if (end < line.Text.Length && char.IsHighSurrogate(line.Text[end - 1]))
                {
                    end--;
                }
                var overrides = new List<ValueSpan<TextRunProperties>>();
                while (spanIndex < line.Spans.Count && line.Spans[spanIndex].Start < end)
                {
                    var span = line.Spans[spanIndex];
                    var spanStart = Math.Max(start, span.Start);
                    var spanEnd = span.Start + span.Length;
                    overrides.Add(new ValueSpan<TextRunProperties>(spanStart - start, Math.Min(end, spanEnd) - spanStart,
                        palette.Syntax[(int)span.Kind]));
                    if (spanEnd > end)
                    {
                        break;
                    }
                    spanIndex++;
                }

                var layout = new TextLayout(line.Text[start..end], Typeface, FontSize, palette.Foreground,
                    textStyleOverrides: overrides, textRunCache: null);
                chunks.Add(new Chunk(start, end, Width, layout));
                Width += layout.WidthIncludingTrailingWhitespace;
                Height = Math.Max(Height, layout.Height);
                start = end;
            }
            _chunks = chunks.ToArray();
        }

        internal double Width { get; }
        internal double Height { get; }

        internal int? HitTestColumn(Point point)
        {
            if (point.X < 0 || point.X >= Width || point.Y < 0 || point.Y >= Height)
            {
                return null;
            }
            var chunk = _chunks[FirstVisibleChunk(point.X)];
            var hit = chunk.Layout.HitTestPoint(new Point(point.X - chunk.X, point.Y - (Height - chunk.Layout.Height)));
            return hit.IsInside ? chunk.Start + hit.CharacterHit.FirstCharacterIndex : null;
        }

        internal double GetFollowOffset(SimaiSourceNote note, double currentOffset, double viewportWidth)
        {
            var limit = Math.Max(0, Width - viewportWidth);
            var offset = Math.Clamp(currentOffset, 0, limit);
            var bounds = NoteBounds(note);
            if (limit == 0 || bounds.Width <= 0 || viewportWidth <= 0)
            {
                return offset;
            }

            var leadingInset = viewportWidth * .08;
            var followEdge = viewportWidth * .75;
            // A wide token follows its leading edge so its opening characters stay readable.
            if (bounds.Width >= followEdge - leadingInset || bounds.Left < offset + leadingInset)
            {
                return Math.Clamp(bounds.Left - leadingInset, 0, limit);
            }
            return Math.Clamp(Math.Max(offset, bounds.Right - followEdge), 0, limit);
        }

        internal void DrawHighlight(DrawingContext context, Point origin, Rect viewport, SimaiSourceNote note, double opacity)
        {
            if (opacity > 0 && NoteBounds(note) is { Width: > 0 } mark
                && origin.X + mark.Right >= viewport.Left && origin.X + mark.Left <= viewport.Right)
            {
                using var fade = context.PushOpacity(opacity);
                context.DrawRectangle(_noteBrush, _noteOutline,
                    new Rect(origin.X + mark.Left - 2, origin.Y + mark.Top - 1, mark.Width + 4, mark.Height + 2), 5);
            }
        }

        internal void DrawSelection(DrawingContext context, Point origin, Rect viewport, SimaiSourceNote note)
        {
            if (NoteBounds(note) is { Width: > 0 } mark && origin.X + mark.Right >= viewport.Left
                && origin.X + mark.Left <= viewport.Right)
            {
                context.DrawRectangle(null, _selectedOutline,
                    new Rect(origin.X + mark.Left - 2, origin.Y + mark.Top - 2, mark.Width + 4, mark.Height + 4), 5);
            }
        }

        internal void DrawText(DrawingContext context, Point origin, Rect viewport)
        {
            var left = viewport.Left - origin.X;
            var right = viewport.Right - origin.X;
            // Clip on the caller's row and omit entire chunks outside that clip.
            for (var i = FirstVisibleChunk(left); i < _chunks.Length && _chunks[i].X < right; i++)
            {
                var chunk = _chunks[i];
                chunk.Layout.Draw(context, new Point(origin.X + chunk.X, origin.Y + Height - chunk.Layout.Height));
            }
        }

        private Rect NoteBounds(SimaiSourceNote note)
        {
            var range = (note.Start, note.Length);
            if (_noteBounds.TryGetValue(range, out var bounds))
            {
                return bounds;
            }

            var end = note.Start + note.Length;
            for (var i = FirstChunkContaining(note.Start); i < _chunks.Length && _chunks[i].Start < end; i++)
            {
                var chunk = _chunks[i];
                var start = Math.Max(chunk.Start, note.Start);
                var length = Math.Min(chunk.End, end) - start;
                if (length <= 0)
                {
                    continue;
                }
                foreach (var run in chunk.Layout.TextLines[0].GetTextBounds(start - chunk.Start, length))
                {
                    var rect = run.Rectangle.Translate(new Vector(chunk.X, Height - chunk.Layout.Height));
                    bounds = bounds.Width == 0 ? rect : bounds.Union(rect);
                }
            }
            if (_noteBounds.Count == MaximumCachedHighlights)
            {
                _noteBounds.Clear();
            }
            _noteBounds[range] = bounds;
            return bounds;
        }

        private int FirstVisibleChunk(double left)
        {
            var low = 0;
            var high = _chunks.Length;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (_chunks[middle].X + _chunks[middle].Layout.WidthIncludingTrailingWhitespace <= left)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }
            return low;
        }

        private int FirstChunkContaining(int column)
        {
            var low = 0;
            var high = _chunks.Length;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (_chunks[middle].End <= column)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }
            return low;
        }

        public void Dispose()
        {
            foreach (var chunk in _chunks)
            {
                chunk.Layout.Dispose();
            }
        }

        private sealed record Chunk(int Start, int End, double X, TextLayout Layout);

        private sealed class Palette(string foreground, string note, string outline, string selection, string[] syntax)
        {
            internal readonly IBrush Foreground = Brush(foreground);
            internal readonly IBrush Note = Brush(note);
            internal readonly IPen Outline = new Pen(Brush(outline), 1).ToImmutable();
            internal readonly IPen Selection = new Pen(Brush(selection), 1.3).ToImmutable();
            internal readonly TextRunProperties[] Syntax = syntax
                .Select(color => (TextRunProperties)new GenericTextRunProperties(Typeface, FontSize, foregroundBrush: Brush(color))).ToArray();

            private static IBrush Brush(string color) => new ImmutableSolidColorBrush(Color.Parse(color));
        }
    }
}
