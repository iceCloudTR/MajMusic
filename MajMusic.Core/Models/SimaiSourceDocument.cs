#nullable enable

using System.Globalization;
using System.Text;

namespace MajMusic.Core.Models
{
    /// <summary>Describes the visual role of a range of characters in the source file.</summary>
    public enum SimaiSourceTokenKind
    {
        /// <summary>A maidata field name.</summary>
        Metadata,
        /// <summary>A maidata field value.</summary>
        Value,
        /// <summary>A source comment beginning with two vertical bars.</summary>
        Comment,
        /// <summary>A BPM, division, speed, or note duration expression.</summary>
        Timing,
        /// <summary>A Simai note or group of simultaneous notes.</summary>
        Note,
        /// <summary>A timing separator or an explicit rest.</summary>
        Separator,
        /// <summary>The end marker of a difficulty.</summary>
        End
    }

    /// <summary>Styles a zero-based UTF-16 character range within a single physical line.</summary>
    /// <param name="Start">The initial column.</param>
    /// <param name="Length">The number of characters.</param>
    /// <param name="Kind">The syntax category.</param>
    public readonly record struct SimaiSourceSpan(int Start, int Length, SimaiSourceTokenKind Kind);

    /// <summary>Contains one physical line and its syntax ranges without the trailing line break.</summary>
    /// <param name="Offset">The zero-based UTF-16 offset in the complete source.</param>
    /// <param name="Text">The original characters on the line.</param>
    /// <param name="Spans">The non-overlapping syntax ranges in source order.</param>
    public sealed record SimaiSourceLine(int Offset, string Text, IReadOnlyList<SimaiSourceSpan> Spans);

    /// <summary>Locates a note group at its judgement time within the source.</summary>
    /// <param name="LineIndex">The zero-based physical line index.</param>
    /// <param name="Start">The zero-based UTF-16 column on that line.</param>
    /// <param name="Length">The number of characters in the source range.</param>
    /// <param name="Seconds">The judgement time in audio seconds, including the chart's starting offset.</param>
    public readonly record struct SimaiSourceNote(int LineIndex, int Start, int Length, double Seconds);

    /// <summary>Indexes a maidata document for syntax display and time-synchronized reading.</summary>
    public sealed class SimaiSourceDocument
    {
        private readonly Dictionary<int, SourceLevel> _levels;
        private readonly string? _offsetError;

        private SimaiSourceDocument(string text, List<SimaiSourceLine> lines, Dictionary<int, SourceLevel> levels, string? offsetError)
        {
            Text = text;
            Lines = lines.AsReadOnly();
            _levels = levels;
            _offsetError = offsetError;
        }

        /// <summary>Gets the complete original text, including line breaks and unrecognized fields.</summary>
        public string Text { get; }

        /// <summary>Gets every physical line, including empty ones.</summary>
        public IReadOnlyList<SimaiSourceLine> Lines { get; }

        /// <summary>Builds a syntax and timing index without normalizing the source.</summary>
        /// <param name="text">The original maidata source.</param>
        /// <param name="cancellationToken">Cancels indexing of replaced text.</param>
        /// <returns>The original source and its display indexes.</returns>
        /// <exception cref="OperationCanceledException">Indexing was canceled.</exception>
        public static SimaiSourceDocument Parse(string text, CancellationToken cancellationToken = default)
        {
            var lines = new List<SimaiSourceLine>();
            var levels = new Dictionary<int, SourceLevel>();
            LevelBuilder? current = null;
            var currentSlot = 0;
            var (offset, offsetError) = ReadStartingOffset(text.AsSpan(), cancellationToken);

            var position = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var tail = text.AsSpan(position);
                var lineBreak = tail.IndexOfAny('\r', '\n');
                var lineText = lineBreak < 0 ? tail : tail[..lineBreak];
                var lineIndex = lines.Count;
                var spans = new List<SimaiSourceSpan>();
                var comment = lineText.IndexOf("||", StringComparison.Ordinal);
                var content = comment < 0 ? lineText : lineText[..comment];
                var start = content.Length - content.TrimStart().Length;
                if (position == 0 && start < content.Length && content[start] == '\uFEFF')
                {
                    start++;
                }

                if (start < content.Length && content[start] == '&')
                {
                    if (current is not null)
                    {
                        levels[currentSlot] = current.Build();
                        current = null;
                    }

                    var equals = content.IndexOf('=');
                    AddSpan(spans, start, equals < 0 ? content.TrimEnd().Length : equals + 1, SimaiSourceTokenKind.Metadata);
                    if (equals > start)
                    {
                        var key = content[start..equals].TrimEnd();
                        var value = content[(equals + 1)..];
                        if (key.Length == 8 && key.StartsWith("&inote_", StringComparison.OrdinalIgnoreCase) && key[^1] is >= '1' and <= '7')
                        {
                            currentSlot = key[^1] - '0';
                            current = new LevelBuilder(lineIndex, offset);
                            current.ReadLine(content, equals + 1, lineIndex, spans, cancellationToken);
                        }
                        else
                        {
                            AddSpan(spans, content.Length - value.TrimStart().Length, content.TrimEnd().Length, SimaiSourceTokenKind.Value);
                        }
                    }
                }
                else
                {
                    current?.ReadLine(content, start, lineIndex, spans, cancellationToken);
                }

                if (comment >= 0)
                {
                    AddSpan(spans, comment, lineText.Length, SimaiSourceTokenKind.Comment);
                }
                lines.Add(new SimaiSourceLine(position, lineText.ToString(), spans.Count == 0 ? [] : spans.AsReadOnly()));

                if (lineBreak < 0)
                {
                    break;
                }

                position += lineBreak + (tail[lineBreak] == '\r' && lineBreak + 1 < tail.Length && tail[lineBreak + 1] == '\n' ? 2 : 1);
            }

            if (current is not null)
            {
                levels[currentSlot] = current.Build();
            }
            return new SimaiSourceDocument(text, lines, levels, offsetError);
        }

        private static (float Seconds, string? Error) ReadStartingOffset(ReadOnlySpan<char> source, CancellationToken token)
        {
            var seconds = 0f;
            string? error = null;
            var lineNumber = 0;
            foreach (var line in source.EnumerateLines())
            {
                token.ThrowIfCancellationRequested();
                lineNumber++;
                var field = line.TrimStart();
                if (lineNumber == 1 && !field.IsEmpty && field[0] == '\uFEFF')
                {
                    field = field[1..];
                }
                if (!field.StartsWith("&first", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                var separator = field.IndexOf('=');
                if (separator < 0 || !field[..separator].TrimEnd().Equals("&first", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                var value = field[(separator + 1)..];
                var comment = value.IndexOf("||", StringComparison.Ordinal);
                if (comment >= 0)
                {
                    value = value[..comment];
                }
                error = TryReadNumber(value, out seconds) ? null : $"第 {lineNumber} 行的起始偏移无效";
            }
            return (seconds, error);
        }

        /// <summary>Finds the header line for a difficulty slot.</summary>
        /// <param name="difficulty">The one-based maidata difficulty slot.</param>
        /// <returns>The zero-based line index, or null if the difficulty is absent.</returns>
        public int? GetDifficultyLine(int difficulty)
        {
            return _levels.TryGetValue(difficulty, out var level) ? level.HeaderLine : null;
        }

        /// <summary>Checks whether a slot has any notes with resolved judgement times.</summary>
        /// <param name="difficulty">The one-based maidata difficulty slot.</param>
        /// <returns>Whether the document indexes timed notes for the slot.</returns>
        public bool HasTimedNotes(int difficulty)
        {
            return _levels.TryGetValue(difficulty, out var level) && level.HasNotes;
        }

        /// <summary>Describes the first invalid timing expression in the given slot or the common starting offset.</summary>
        /// <param name="difficulty">The one-based maidata difficulty slot.</param>
        /// <returns>The display message, or null when timing expressions could be read.</returns>
        public string? GetTimingError(int difficulty)
        {
            return _offsetError ?? (_levels.TryGetValue(difficulty, out var level) ? level.Error : null);
        }

        /// <summary>Finds the source line occupied by the clock, including rests.</summary>
        /// <param name="difficulty">The one-based maidata difficulty slot.</param>
        /// <param name="seconds">The renderer's chart time in seconds.</param>
        /// <returns>The active source line or the difficulty header before the first beat.</returns>
        public int? GetActiveLine(int difficulty, double seconds)
        {
            return GetActiveSourcePosition(difficulty, seconds).LineIndex;
        }

        /// <summary>Finds the group of notes at the active beat, including fake-each intervals.</summary>
        /// <param name="difficulty">The one-based maidata difficulty slot.</param>
        /// <param name="seconds">The renderer's chart time in seconds.</param>
        /// <returns>The highlighted note range, or null during rests and before the first beat.</returns>
        public SimaiSourceNote? GetActiveNote(int difficulty, double seconds)
        {
            return GetActiveSourcePosition(difficulty, seconds).Note;
        }

        /// <summary>Finds the active source line and note group together using the same timing cue.</summary>
        /// <param name="difficulty">The one-based maidata difficulty slot.</param>
        /// <param name="seconds">The renderer's chart time in seconds.</param>
        /// <returns>The active line or difficulty header, and the active note group if the cue contains notes.</returns>
        public (int? LineIndex, SimaiSourceNote? Note) GetActiveSourcePosition(int difficulty, double seconds)
        {
            if (!_levels.TryGetValue(difficulty, out var level))
            {
                return default;
            }

            var cue = FindCue(level, seconds);
            return (cue?.LineIndex ?? level.HeaderLine, cue is { Length: > 0 } note ? ToNote(note) : null);
        }

        /// <summary>Finds the judged note group containing the given source character.</summary>
        /// <param name="difficulty">The one-based maidata difficulty slot.</param>
        /// <param name="lineIndex">The zero-based physical line.</param>
        /// <param name="column">The zero-based UTF-16 column.</param>
        /// <returns>The whole note group, or null for metadata, timing markers, and rests.</returns>
        public SimaiSourceNote? GetNoteAtColumn(int difficulty, int lineIndex, int column)
        {
            if (lineIndex < 0 || column < 0 || !_levels.TryGetValue(difficulty, out var level)
                || _offsetError is not null || level.Error is not null)
            {
                return null;
            }
            return FindSourceCue(level, lineIndex, column) is { } cue ? ToNote(cue) : null;
        }

        /// <summary>Returns the note text and renderer timing from the shared source index.</summary>
        internal IEnumerable<(ReadOnlyMemory<char> Text, double Seconds, float Bpm, float Speed)> GetRenderGroups(
            int difficulty, CancellationToken token)
        {
            if (_offsetError is { } offsetError)
            {
                throw new InvalidDataException(offsetError);
            }
            if (!_levels.TryGetValue(difficulty, out var level))
            {
                throw new InvalidDataException($"谱面缺少难度 {difficulty}。");
            }
            if (level.Error is { } timingError)
            {
                throw new InvalidDataException(timingError);
            }

            foreach (var cue in level.Cues)
            {
                token.ThrowIfCancellationRequested();
                if (cue.Length == 0)
                {
                    continue;
                }
                var head = Lines[cue.LineIndex].Text.AsMemory(cue.Start, cue.Length);
                if (cue.Continuations is { } additional)
                {
                    var group = new StringBuilder().Append(head.Span);
                    foreach (var range in additional)
                    {
                        group.Append(Lines[range.LineIndex].Text.AsSpan(range.Start, range.Length));
                    }
                    head = group.ToString().AsMemory();
                }
                yield return (head, cue.Seconds, cue.Bpm, cue.Speed);
            }
        }

        /// <summary>Finds the latest end of a judged note group, including holds and slide paths.</summary>
        /// <param name="difficulty">The one-based maidata difficulty slot.</param>
        /// <param name="note">The canonical note group from this document.</param>
        /// <returns>The last supported tail or the group's judgement time.</returns>
        public double GetNoteEndSeconds(int difficulty, SimaiSourceNote note)
        {
            if (!_levels.TryGetValue(difficulty, out var level) || FindSourceCue(level, note.LineIndex, note.Start) is not { } cue
                || ToNote(cue) != note)
            {
                return note.Seconds;
            }
            var head = Lines[cue.LineIndex].Text.AsSpan(cue.Start, cue.Length);
            if (cue.Continuations is not { } additional)
            {
                return note.Seconds + SimaiSourceDuration.GetGroupLength(head, cue.Bpm);
            }

            var content = new StringBuilder().Append(head);
            foreach (var range in additional)
            {
                content.Append(Lines[range.LineIndex].Text.AsSpan(range.Start, range.Length));
            }
            return note.Seconds + SimaiSourceDuration.GetGroupLength(content.ToString(), cue.Bpm);
        }

        private static SourceCue? FindSourceCue(SourceLevel level, int lineIndex, int column)
        {
            var low = 0;
            var high = level.SourceRanges.Length;
            while (low < high)
            {
                var middle = low + (high - low) / 2;
                var range = level.SourceRanges[middle].Range;
                if (range.LineIndex < lineIndex || (range.LineIndex == lineIndex && range.Start <= column))
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }
            if (low == 0)
            {
                return null;
            }
            var match = level.SourceRanges[low - 1];
            return match.Range.LineIndex == lineIndex && column - match.Range.Start < match.Range.Length
                ? level.Cues[match.CueIndex] : null;
        }

        /// <summary>Builds a temporary preview containing only the selected groups in the active difficulty.</summary>
        /// <param name="difficulty">The one-based maidata difficulty slot.</param>
        /// <param name="selected">Note groups from this document and difficulty.</param>
        /// <param name="cancellationToken">Cancels masking a superseded selection.</param>
        /// <returns>The masked source, preserving all beat positions and metadata.</returns>
        /// <exception cref="ArgumentException">The selection is empty or contains a note outside the active difficulty.</exception>
        /// <exception cref="InvalidOperationException">The active difficulty does not have resolvable timing.</exception>
        public string CreateFocusedText(int difficulty, IReadOnlySet<SimaiSourceNote> selected, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(selected);
            cancellationToken.ThrowIfCancellationRequested();
            if (selected.Count == 0 || !_levels.TryGetValue(difficulty, out var level))
            {
                throw new ArgumentException("请选择当前难度的谱面音符", nameof(selected));
            }
            if (_offsetError is not null || level.Error is not null)
            {
                throw new InvalidOperationException(_offsetError ?? level.Error);
            }

            var kept = new HashSet<int>();
            var cellsWithSelection = new HashSet<int>();
            for (var i = 0; i < level.Cues.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var cue = level.Cues[i];
                if (cue.Length > 0 && selected.Contains(ToNote(cue)))
                {
                    kept.Add(i);
                    cellsWithSelection.Add(cue.Cell);
                }
            }
            if (kept.Count != selected.Count)
            {
                throw new ArgumentException("所选音符已不属于当前谱面", nameof(selected));
            }

            var result = new StringBuilder();
            var previousEnd = 0;
            foreach (var item in level.SourceRanges)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (kept.Contains(item.CueIndex))
                {
                    continue;
                }
                var cue = level.Cues[item.CueIndex];
                var range = item.Range;
                var position = Lines[range.LineIndex].Offset + range.Start;
                result.Append(Text, previousEnd, position - previousEnd);
                if (cue.FakeIndex == 0 && range == cue.Range && cellsWithSelection.Contains(cue.Cell))
                {
                    // MajView discards leading backticks until it encounters a note character.
                    // Its note parser discards the full 0/ group on the empty second chord member,
                    // so it gives the remaining fake-each notes their original slots without a TAP at position zero.
                    result.Append("0/");
                }
                previousEnd = position + range.Length;
            }
            return result.Append(Text, previousEnd, Text.Length - previousEnd).ToString();
        }

        private static SimaiSourceNote ToNote(SourceCue cue) => new(cue.LineIndex, cue.Start, cue.Length, cue.Seconds);

        private static SourceCue? FindCue(SourceLevel level, double seconds)
        {
            if (!double.IsFinite(seconds))
            {
                return null;
            }

            var low = 0;
            var high = level.Cues.Length;
            while (low < high)
            {
                var middle = low + (high - low) / 2;
                if (level.Cues[middle].Seconds <= seconds)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }
            return low == 0 ? null : level.Cues[low - 1];
        }

        private static bool TryReadNumber(ReadOnlySpan<char> value, out float number)
        {
            if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && float.IsFinite(number))
            {
                return true;
            }
            number = 0;
            return false;
        }

        private static void AddSpan(List<SimaiSourceSpan> spans, int start, int end, SimaiSourceTokenKind kind)
        {
            if (end <= start)
            {
                return;
            }

            var previous = spans.Count == 0 ? default : spans[^1];
            if (previous.Length > 0 && previous.Kind == kind && previous.Start + previous.Length == start)
            {
                spans[^1] = previous with { Length = end - previous.Start };
            }
            else
            {
                spans.Add(new SimaiSourceSpan(start, end - start, kind));
            }
        }

        private readonly record struct SourceRange(int LineIndex, int Start, int Length);

        private readonly record struct IndexedRange(SourceRange Range, int CueIndex);

        private readonly record struct SourceCue(int LineIndex, int Start, int Length, double Seconds, int Cell = 0, int FakeIndex = 0,
            SourceRange[]? Continuations = null, float Bpm = 0, float Speed = 1)
        {
            public SourceRange Range => new(LineIndex, Start, Length);
        }

        private sealed record SourceLevel(int HeaderLine, SourceCue[] Cues, IndexedRange[] SourceRanges, bool HasNotes, string? Error);

        private sealed record PendingTiming(char Marker, char Close, int LineIndex, StringBuilder Value);

        private sealed class LevelBuilder(int headerLine, float offset)
        {
            private readonly List<SourceCue> _cues = [];
            private readonly List<SourceCue> _cellGroups = [];
            private SourceCue? _pendingGroup;
            private List<SourceRange>? _pendingContinuations;
            private PendingTiming? _pendingTiming;
            private float _bpm;
            private float _speed = 1;
            private double _division = 4;
            private int _cell;
            private int _fakeIndex;
            private bool _cellStarted;
            private double _time = offset;
            private bool _ended;
            private bool _hasNotes;
            private string? _error;

            public void ReadLine(ReadOnlySpan<char> line, int index, int lineIndex, List<SimaiSourceSpan> spans, CancellationToken token)
            {
                if (_pendingTiming is { } pending)
                {
                    var closingColumn = line.IndexOf(pending.Close);
                    if (closingColumn < 0)
                    {
                        pending.Value.Append(line).Append('\n');
                        AddSpan(spans, 0, line.Length, SimaiSourceTokenKind.Timing);
                        return;
                    }
                    pending.Value.Append(line[..closingColumn]);
                    ReadTimingValue(pending.Marker, pending.Value.ToString(), pending.LineIndex);
                    _pendingTiming = null;
                    index = closingColumn + 1;
                    AddSpan(spans, 0, index, SimaiSourceTokenKind.Timing);
                }

                while (index < line.Length)
                {
                    token.ThrowIfCancellationRequested();
                    var character = line[index];
                    if (char.IsWhiteSpace(character))
                    {
                        index++;
                        continue;
                    }

                    if (character is '(' or '{' || IsSpeedMarker(line[index..]))
                    {
                        index = ReadTiming(line, index, lineIndex, spans);
                    }
                    else if (character is ',' or '`')
                    {
                        AddSpan(spans, index, index + 1, SimaiSourceTokenKind.Separator);
                        CompleteGroup();
                        if (character == ',' && !_ended)
                        {
                            CompleteBeat(lineIndex, index);
                        }
                        else if (character == '`' && _cellStarted)
                        {
                            _fakeIndex++;
                        }
                        index++;
                    }
                    else
                    {
                        var end = index + 1;
                        while (end < line.Length && line[end] is not (',' or '`' or '(' or '{') && !IsSpeedMarker(line[end..]))
                        {
                            end++;
                        }
                        var content = line[index..end].TrimEnd();
                        ReadNote(content, index, lineIndex, spans);
                        index = end;
                    }
                }
            }

            public SourceLevel Build()
            {
                if (_pendingTiming is { } pending)
                {
                    _error ??= $"第 {pending.LineIndex + 1} 行的{TimingName(pending.Marker)}标记未闭合";
                }
                if (!_ended && _cues.Count > 0)
                {
                    var last = _cues[^1];
                    AddRest(last.LineIndex, last.Start);
                }
                // Fake-each notes can extend past the next subdivision on very fine grids.
                _cues.Sort(static (left, right) =>
                {
                    var time = left.Seconds.CompareTo(right.Seconds);
                    if (time != 0)
                    {
                        return time;
                    }
                    var line = left.LineIndex.CompareTo(right.LineIndex);
                    return line != 0 ? line : left.Start.CompareTo(right.Start);
                });
                return new SourceLevel(headerLine, _cues.ToArray(), IndexSourceRanges(), _hasNotes, _error);
            }

            private IndexedRange[] IndexSourceRanges()
            {
                var ranges = new List<IndexedRange>();
                for (var i = 0; i < _cues.Count; i++)
                {
                    var cue = _cues[i];
                    if (cue.Length == 0)
                    {
                        continue;
                    }
                    ranges.Add(new IndexedRange(cue.Range, i));
                    if (cue.Continuations is { } additional)
                    {
                        foreach (var range in additional)
                        {
                            ranges.Add(new IndexedRange(range, i));
                        }
                    }
                }
                ranges.Sort(static (left, right) =>
                {
                    var line = left.Range.LineIndex.CompareTo(right.Range.LineIndex);
                    return line != 0 ? line : left.Range.Start.CompareTo(right.Range.Start);
                });
                return ranges.ToArray();
            }

            private int ReadTiming(ReadOnlySpan<char> line, int index, int lineIndex, List<SimaiSourceSpan> spans)
            {
                var opening = line[index];
                var marker = opening == '<' ? line[index + 1] : opening;
                var close = marker == '(' ? ')' : marker == '{' ? '}' : '>';
                var valueStart = index + (opening == '<' ? 4 : marker is 'H' or 'S' ? 3 : 1);
                var tail = line[valueStart..];
                var length = tail.IndexOf(close);
                var end = length < 0 ? line.Length : valueStart + length + 1;
                AddSpan(spans, index, end, SimaiSourceTokenKind.Timing);
                if (_ended)
                {
                    return end;
                }
                if (length < 0)
                {
                    _pendingTiming = new PendingTiming(marker, close, lineIndex, new StringBuilder().Append(tail).Append('\n'));
                }
                else
                {
                    ReadTimingValue(marker, tail[..length], lineIndex);
                }
                _pendingGroup = null;
                _pendingContinuations = null;
                ClearCell();
                return end;
            }

            private void ReadTimingValue(char marker, ReadOnlySpan<char> text, int lineIndex)
            {
                if (marker == '{' && TryReadDivision(text, out var division))
                {
                    _division = division;
                }
                else if (marker != '{' && TryReadNumber(text, out var value) && (marker != '(' || value > 0))
                {
                    if (marker == '(')
                    {
                        _bpm = value;
                    }
                    else if (marker == 'H')
                    {
                        _speed = value;
                    }
                    // MajView and MajdataPlay do not apply SV to note motion. Consume
                    // its declaration without replacing the independently specified HS.
                }
                else
                {
                    _error ??= $"第 {lineIndex + 1} 行的{TimingName(marker)}无效";
                }
            }

            private bool TryReadDivision(ReadOnlySpan<char> text, out double division)
            {
                text = text.Trim();
                if (text.StartsWith("#", StringComparison.Ordinal))
                {
                    division = _bpm > 0 && TryReadNumber(text[1..], out var interval) && interval > 0
                        ? 240f / (_bpm * interval) : 0;
                    return double.IsFinite(division) && division > 0;
                }
                if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer))
                {
                    division = integer;
                    return integer > 0;
                }
                var valid = TryReadNumber(text, out var fractional);
                division = fractional;
                return valid && division > 0;
            }

            private static string TimingName(char marker) =>
                marker == '(' ? "BPM" : marker == '{' ? "节拍细分" : marker == 'S' ? "SV" : "流速";

            private static bool IsSpeedMarker(ReadOnlySpan<char> text)
            {
                var body = text.StartsWith("<", StringComparison.Ordinal) ? text[1..] : text;
                return body.StartsWith("HS*", StringComparison.Ordinal) || body.StartsWith("SV*", StringComparison.Ordinal);
            }

            private void ReadNote(ReadOnlySpan<char> note, int start, int lineIndex, List<SimaiSourceSpan> spans)
            {
                if (note.SequenceEqual("E"))
                {
                    AddSpan(spans, start, start + 1, SimaiSourceTokenKind.End);
                    if (!_ended)
                    {
                        AddRest(lineIndex, start);
                        _ended = true;
                    }
                    return;
                }
                if (_pendingGroup is null && (note.SequenceEqual("0") || note.SequenceEqual("0/")))
                {
                    AddSpan(spans, start, start + note.Length, SimaiSourceTokenKind.Separator);
                    _cellStarted |= !_ended;
                    return;
                }

                var column = 0;
                while (column < note.Length)
                {
                    var opening = note[column..].IndexOf('[');
                    if (opening < 0)
                    {
                        AddSpan(spans, start + column, start + note.Length, SimaiSourceTokenKind.Note);
                        break;
                    }
                    opening += column;
                    AddSpan(spans, start + column, start + opening, SimaiSourceTokenKind.Note);
                    var closing = note[(opening + 1)..].IndexOf(']');
                    column = closing < 0 ? note.Length : opening + closing + 2;
                    AddSpan(spans, start + opening, start + column, SimaiSourceTokenKind.Timing);
                }

                if (_ended || note.IsEmpty)
                {
                    return;
                }

                if (_pendingGroup is { } previous)
                {
                    if (previous.LineIndex == lineIndex)
                    {
                        _pendingGroup = previous with { Length = start + note.Length - previous.Start };
                    }
                    else
                    {
                        (_pendingContinuations ??= []).Add(new SourceRange(lineIndex, start, note.Length));
                    }
                }
                else if (note[0] is >= '1' and <= '9' or >= 'A' and <= 'E')
                {
                    _cellStarted = true;
                    _pendingGroup = new SourceCue(lineIndex, start, note.Length, 0, _cell, _fakeIndex);
                }
            }

            private void CompleteGroup()
            {
                if (_pendingGroup is { } group)
                {
                    _cellGroups.Add(group with { Continuations = _pendingContinuations?.ToArray() });
                    _pendingGroup = null;
                    _pendingContinuations = null;
                }
            }

            private void CompleteBeat(int lineIndex, int column)
            {
                if (_bpm <= 0)
                {
                    _error ??= $"第 {lineIndex + 1} 行的拍点前需要 BPM";
                }
                else
                {
                    if (_cellGroups.Count == 0)
                    {
                        AddRest(lineIndex, column);
                    }
                    else
                    {
                        _hasNotes = true;
                        var interval = 1.875d / _bpm;
                        var fakeTime = _time;
                        var fakeIndex = 0;
                        foreach (var group in _cellGroups)
                        {
                            while (fakeIndex < group.FakeIndex)
                            {
                                fakeTime += interval;
                                fakeIndex++;
                            }
                            _cues.Add(group with { Seconds = fakeTime, Bpm = _bpm, Speed = _speed });
                        }
                    }
                    _time += (1d / (_bpm / 60d)) * 4d / _division;
                }
                _cell++;
                ClearCell();
            }

            private void ClearCell()
            {
                _cellGroups.Clear();
                _fakeIndex = 0;
                _cellStarted = false;
            }

            private void AddRest(int lineIndex, int column)
            {
                if (_cues.Count == 0 || _cues[^1].Length != 0 || _cues[^1].LineIndex != lineIndex)
                {
                    _cues.Add(new SourceCue(lineIndex, column, 0, _time));
                }
            }
        }
    }
}
