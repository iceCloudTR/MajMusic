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
        private const double GlyphEdgeMargin = 2;
        private static readonly Typeface Typeface = new(
            OperatingSystem.IsAndroid() ? FontFamily.Default : new FontFamily("Cascadia Mono,Consolas,Menlo,DejaVu Sans Mono,monospace"),
            FontStyle.Normal, FontWeight.Medium);
        private static readonly Palette Dark = new("#D6D8E2", "#6649A2",
            "#C7B1FF", "#94E5EC",
            ["#ABC8F4", "#D2D5E0", "#9CA797", "#A4DACD", "#E8D6FF", "#AEB6C6", "#FBD69B"]);
        private static readonly Palette Light = new("#30323E", "#E1D7FC",
            "#7051BB", "#246F79",
            ["#24598D", "#3E4657", "#516351", "#086B5A", "#663680", "#585E71", "#8A4912"]);

        private readonly List<Chunk> _chunks = new();
        private readonly SimaiSourceLine _line;
        private readonly Palette _palette;
        private readonly Dictionary<(int Start, int Length), Rect> _noteBounds = new();
        private int _sourceOffset;
        private int _spanIndex;

        internal ChartSourceReaderLine(SimaiSourceLine line, bool dark, bool deferLayout = false)
        {
            _line = line;
            _palette = dark ? Dark : Light;
            if (!deferLayout)
            {
                PrepareToWidth(double.PositiveInfinity);
            }
        }

        internal double Width { get; private set; }
        internal double Height { get; private set; }
        internal bool IsComplete => _sourceOffset == _line.Text.Length;
        internal int PreparedChunkCount => _chunks.Count;
        internal double EstimatedWidth => _sourceOffset == 0 ? 0 : Width * (_line.Text.Length / (double)_sourceOffset);

        internal bool NeedsPreparation(double right) => !IsComplete && Width < right;

        internal void PrepareToWidth(double right)
        {
            while (NeedsPreparation(right))
            {
                PrepareNextChunk();
            }
        }

        internal void PrepareNextChunk()
        {
            var text = _line.Text;
            var start = _sourceOffset;
            var end = Math.Min(start + ChunkLength, text.Length);
            if (end < text.Length && char.IsHighSurrogate(text[end - 1]))
            {
                end--;
            }
            var overrides = new List<ValueSpan<TextRunProperties>>();
            while (_spanIndex < _line.Spans.Count && _line.Spans[_spanIndex].Start < end)
            {
                var span = _line.Spans[_spanIndex];
                var spanStart = Math.Max(start, span.Start);
                var spanEnd = span.Start + span.Length;
                overrides.Add(new ValueSpan<TextRunProperties>(spanStart - start, Math.Min(end, spanEnd) - spanStart,
                    _palette.Syntax[(int)span.Kind]));
                if (spanEnd > end)
                {
                    break;
                }
                _spanIndex++;
            }

            var layout = new TextLayout(text[start..end], Typeface, FontSize, _palette.Foreground,
                textStyleOverrides: overrides, textRunCache: null);
            _chunks.Add(new Chunk(start, end, Width, layout, PrepareShapedRuns(layout)));
            Width += layout.WidthIncludingTrailingWhitespace;
            if (layout.Height > Height)
            {
                Height = layout.Height;
                _noteBounds.Clear();
            }
            _sourceOffset = end;
        }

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
            while (_sourceOffset < note.Start + note.Length && !IsComplete)
            {
                PrepareNextChunk();
            }
            var bounds = NoteBounds(note);
            var offset = IsComplete ? Math.Clamp(currentOffset, 0, Math.Max(0, Width - viewportWidth)) : Math.Max(0, currentOffset);
            if (bounds.Width <= 0 || viewportWidth <= 0)
            {
                return offset;
            }

            var leadingInset = viewportWidth * .08;
            var followEdge = viewportWidth * .75;
            // A wide token follows its leading edge so its opening characters stay readable.
            var target = bounds.Width >= followEdge - leadingInset || bounds.Left < offset + leadingInset
                ? Math.Max(0, bounds.Left - leadingInset) : Math.Max(offset, bounds.Right - followEdge);
            PrepareToWidth(target + viewportWidth);
            return Math.Min(target, Math.Max(0, Width - viewportWidth));
        }

        internal void DrawHighlight(DrawingContext context, Point origin, Rect viewport, SimaiSourceNote note, double opacity)
        {
            if (opacity > 0 && NoteBounds(note) is { Width: > 0 } mark
                && origin.X + mark.Right >= viewport.Left && origin.X + mark.Left <= viewport.Right)
            {
                using var fade = context.PushOpacity(opacity);
                context.DrawRectangle(_palette.Note, _palette.Outline,
                    new Rect(origin.X + mark.Left - 2, origin.Y + mark.Top - 1, mark.Width + 4, mark.Height + 2), 5);
            }
        }

        internal void DrawSelection(DrawingContext context, Point origin, Rect viewport, SimaiSourceNote note)
        {
            if (NoteBounds(note) is { Width: > 0 } mark && origin.X + mark.Right >= viewport.Left
                && origin.X + mark.Left <= viewport.Right)
            {
                context.DrawRectangle(null, _palette.Selection,
                    new Rect(origin.X + mark.Left - 2, origin.Y + mark.Top - 2, mark.Width + 4, mark.Height + 4), 5);
            }
        }

        internal void DrawText(DrawingContext context, Point origin, Rect viewport)
        {
            var left = viewport.Left - origin.X;
            var right = viewport.Right - origin.X;
            // The caller clips the final pixels; skip chunks and syntax runs wholly outside that clip.
            for (var i = FirstVisibleChunk(left); i < _chunks.Count && _chunks[i].X < right; i++)
            {
                var chunk = _chunks[i];
                var chunkOrigin = new Point(origin.X + chunk.X, origin.Y + Height - chunk.Layout.Height);
                if (chunk.Runs is not { } runs)
                {
                    chunk.Layout.Draw(context, chunkOrigin);
                    continue;
                }
                var visibleLeft = viewport.Left - chunkOrigin.X - GlyphEdgeMargin;
                var visibleRight = viewport.Right - chunkOrigin.X + GlyphEdgeMargin;
                using var chunkTransform = context.PushTransform(Matrix.CreateTranslation(chunkOrigin));
                foreach (var run in runs)
                {
                    if (run.Right >= visibleLeft && run.Left <= visibleRight)
                    {
                        context.DrawGlyphRun(run.Brush, run.Glyphs);
                    }
                }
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
            if (end > _sourceOffset)
            {
                return default;
            }
            for (var i = FirstChunkContaining(note.Start); i < _chunks.Count && _chunks[i].Start < end; i++)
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
            var high = _chunks.Count;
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
            var high = _chunks.Count;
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
                if (chunk.Runs is { } runs)
                {
                    DisposeRuns(runs);
                }
                chunk.Layout.Dispose();
            }
        }

        private static ShapedRun[]? PrepareShapedRuns(TextLayout layout)
        {
            if (layout.TextLines.Count != 1 || layout.TextLines[0] is not { TextRuns.Count: > 1 } line)
            {
                return null;
            }
            var runs = new List<ShapedRun>(line.TextRuns.Count);
            // Keep Avalonia's shaped runs and baseline alignment, including font fallback and bidi ordering.
            // Position the runs once so every visible token can share its chunk's translation.
            var x = line.Start;
            foreach (var textRun in line.TextRuns)
            {
                if (textRun is ShapedTextRun { Properties.BaselineAlignment: BaselineAlignment.Baseline,
                        Properties.BackgroundBrush: null, Properties.TextDecorations: null,
                        Properties.ForegroundBrush: ISolidColorBrush foreground } run)
                {
                    var glyphs = run.GlyphRun;
                    if (glyphs.GlyphInfos.Count != 0 && run.Properties.Typeface != default)
                    {
                        var baseline = glyphs.BaselineOrigin + new Vector(x, line.Baseline - run.Baseline);
                        var positioned = new GlyphRun(glyphs.GlyphTypeface, glyphs.FontRenderingEmSize, glyphs.Characters,
                            glyphs.GlyphInfos, baseline, run.BidiLevel);
                        var ink = positioned.InkBounds;
                        runs.Add(new ShapedRun(positioned, foreground, ink.Left, ink.Right));
                    }
                    x += run.Size.Width;
                }
                else if (textRun is DrawableTextRun)
                {
                    DisposeRuns(runs);
                    return null;
                }
            }
            return runs.ToArray();
        }

        private static void DisposeRuns(IEnumerable<ShapedRun> runs)
        {
            foreach (var run in runs)
            {
                run.Glyphs.Dispose();
            }
        }

        private readonly record struct ShapedRun(GlyphRun Glyphs, ISolidColorBrush Brush, double Left, double Right);
        private sealed record Chunk(int Start, int End, double X, TextLayout Layout, ShapedRun[]? Runs);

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
