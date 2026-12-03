#nullable enable

namespace MajMusic.Core.Models
{
    /// <summary>Reads the individual notes and routes at one indexed Simai timing point.</summary>
    internal static class MajMusicNoteParser
    {
        private static readonly int[] ArcWeights = [64, 8, 16, 24, 32, 40, 48, 56];
        private static readonly int[] LineWeights = [14, 19, 20, 19, 14];
        private static readonly int[] InnerLoopWeights = [34, 31, 28, 25, 22, 43, 40, 37];
        private static readonly int[] OuterLoopWeights = [36, 29, 23, 50, 50, 49, 47, 42];
        private static readonly int[] TurnWeights = [32, 33, 32, 27];

        internal static void AddGroup(List<MajMusicNote> target, ReadOnlySpan<char> group, double time, double bpm,
            double speed, int timingGroup, CancellationToken token)
        {
            if (group.IndexOfAny(' ', '\t') >= 0)
            {
                group = group.ToString().Replace(" ", string.Empty).Replace("\t", string.Empty).AsSpan();
            }
            if (group.Length == 2 && Panel(group[0]) > 0 && Panel(group[1]) > 0)
            {
                target.Add(Tap(Panel(group[0]), time, bpm, speed, timingGroup));
                target.Add(Tap(Panel(group[1]), time, bpm, speed, timingGroup));
                return;
            }

            var groupStart = target.Count;
            foreach (var chord in group.Split('/'))
            {
                token.ThrowIfCancellationRequested();
                var head = 0;
                var headIndex = target.Count;
                var member = group[chord];
                foreach (var shared in member.Split('*'))
                {
                    token.ThrowIfCancellationRequested();
                    var note = ReadNote(member[shared], head, time, bpm, speed, timingGroup);
                    if (note is null)
                    {
                        // A malformed chord has no usable notes in MajView.
                        target.RemoveRange(groupStart, target.Count - groupStart);
                        return;
                    }
                    if (head != 0 && note.Kind == MajMusicNoteKind.Slide
                        && target[headIndex] is { Kind: MajMusicNoteKind.Slide } first
                        && (first.Modifiers & (MajMusicNoteModifier.NoHead | MajMusicNoteModifier.DoubleStar)) == 0)
                    {
                        target[headIndex] = first with { Modifiers = first.Modifiers | MajMusicNoteModifier.DoubleStar };
                    }
                    target.Add(note);
                    head = note.Position;
                }
            }
        }

        private static MajMusicNote Tap(int position, double time, double bpm, double speed, int timingGroup) =>
            new(MajMusicNoteKind.Tap, time, time, time, position, '\0', speed, MajMusicNoteModifier.None, [], bpm, timingGroup);

        private static MajMusicNote? ReadNote(ReadOnlySpan<char> text, int sharedHead, double time, double bpm, double speed, int timingGroup)
        {
            if (text.IsEmpty)
            {
                return null;
            }
            var area = '\0';
            var start = 0;
            var position = sharedHead;
            if (sharedHead == 0)
            {
                area = text[0] is >= 'A' and <= 'E' ? text[0] : '\0';
                start = area is '\0' or 'C' ? 1 : 2;
                position = area == 'C' ? 8 : text.Length >= start ? Panel(text[start - 1]) : 0;
            }
            if (position == 0)
            {
                return null;
            }
            var routeText = SkipModifiers(text[start..]);
            var slide = SimaiSourceDuration.IsSlide(text) || (area == '\0' && !routeText.IsEmpty && SimaiSlideCode.IsCommand(routeText[0]));
            var marks = ReadModifiers(text, slide);
            if (sharedHead != 0)
            {
                marks |= MajMusicNoteModifier.NoHead;
            }
            if (slide)
            {
                var segments = ReadSegments(text[start..], position, time, bpm);
                if (segments is null)
                {
                    return null;
                }
                return new MajMusicNote(MajMusicNoteKind.Slide, time, segments.Value.End, segments.Value.Items[0].StartTime,
                    position, area, speed, marks, segments.Value.Items, bpm, timingGroup);
            }

            var end = time;
            var hold = text.Contains('h');
            if (hold)
            {
                var opening = text.IndexOf('[');
                var closing = text.IndexOf(']');
                if (opening >= 0 || closing >= 0)
                {
                    if (opening < 0 || closing <= opening || !SimaiSourceDuration.TryReadLength(text[(opening + 1)..closing], bpm, out var length))
                    {
                        return null;
                    }
                    end += length;
                }
            }
            var kind = area == '\0'
                ? hold ? MajMusicNoteKind.Hold : MajMusicNoteKind.Tap
                : hold ? MajMusicNoteKind.TouchHold : MajMusicNoteKind.Touch;
            return new MajMusicNote(kind, time, end, time, position, area, speed, marks, [], bpm, timingGroup);
        }

        private static MajMusicNoteModifier ReadModifiers(ReadOnlySpan<char> text, bool slide)
        {
            var result = MajMusicNoteModifier.None;
            var stars = 0;
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == '[')
                {
                    var close = text[i..].IndexOf(']');
                    if (close < 0)
                    {
                        break;
                    }
                    i += close;
                    continue;
                }
                result |= text[i] switch
                {
                    'b' => slide && IsPathTail(text[(i + 1)..], skipBreak: false)
                        ? MajMusicNoteModifier.SlideBreak : MajMusicNoteModifier.Break,
                    'm' => slide && IsPathTail(text[(i + 1)..], skipBreak: true)
                        ? MajMusicNoteModifier.SlideMine : MajMusicNoteModifier.Mine,
                    'x' => MajMusicNoteModifier.Ex,
                    'f' => MajMusicNoteModifier.Firework,
                    '$' => MajMusicNoteModifier.Star,
                    '@' when slide => MajMusicNoteModifier.TapHead,
                    '!' when slide => MajMusicNoteModifier.NoHead | MajMusicNoteModifier.SuppressStarFadeIn,
                    '?' when slide => MajMusicNoteModifier.NoHead,
                    _ => MajMusicNoteModifier.None
                };
                if (text[i] == '$')
                {
                    stars++;
                }
            }
            return stars == 2 ? result | MajMusicNoteModifier.RotatingStar : result;
        }

        private static bool IsPathTail(ReadOnlySpan<char> suffix, bool skipBreak)
        {
            // The reference parser removes the head-omission marks first and break marks before mines.
            foreach (var character in suffix)
            {
                if (character is '!' or '?' or '@' or 'c' || (skipBreak && character == 'b'))
                {
                    continue;
                }
                return character == '[';
            }
            return true;
        }

        private static (IReadOnlyList<MajMusicSlideSegment> Items, double End)? ReadSegments(
            ReadOnlySpan<char> text, int start, double head, double bpm)
        {
            var route = new List<RoutePart>();
            var total = 0d;
            var durationCount = 0;
            var wait = 0d;
            while (true)
            {
                text = SkipModifiers(text);
                if (text.IsEmpty)
                {
                    break;
                }
                string shape;
                var pivot = 0;
                int end;
                MajMusicSlidePath? customPath = null;
                var symbol = text[0];
                if (SimaiSlideCode.IsCommand(symbol))
                {
                    var final = text.IndexOf('K');
                    if (final < 0 || final + 1 >= text.Length || (end = Panel(text[final + 1])) == 0)
                    {
                        throw new InvalidDataException($"Slide Code 需要以 K 和终点键结束：{text.ToString()}");
                    }
                    var code = text[..(final + 2)];
                    shape = code.ToString();
                    customPath = SimaiSlideCode.Compile(start, code)
                        ?? throw new InvalidDataException($"Slide Code 路线无效：{start}{shape}");
                    text = SkipModifiers(text[(final + 2)..]);
                }
                else
                {
                    var doubled = text.Length > 1 && text[1] == symbol && symbol is 'p' or 'q';
                    var standard = ReadShape(symbol, doubled);
                    if (standard is null)
                    {
                        return null;
                    }
                    shape = standard;
                    text = SkipModifiers(text[shape.Length..]);
                    if ((symbol == 'V' && !ReadPanel(ref text, out pivot)) || !ReadPanel(ref text, out end))
                    {
                        return null;
                    }
                }
                var length = 0d;
                var hasDuration = !text.IsEmpty && text[0] == '[';
                if (hasDuration)
                {
                    var closing = text.IndexOf(']');
                    if (closing < 0 || !SimaiSourceDuration.TryReadSlideTiming(text[1..closing], bpm, out var segmentWait, out length))
                    {
                        return null;
                    }
                    if (durationCount == 0)
                    {
                        wait = segmentWait;
                    }
                    total += length;
                    durationCount++;
                    text = text[(closing + 1)..];
                }
                route.Add(new RoutePart(shape, start, pivot, end, length, customPath?.Length ?? SegmentWeight(shape, start, pivot, end),
                    hasDuration, customPath));
                start = end;
            }

            // Chains may either specify every segment or one combined duration on the final segment.
            var whole = durationCount == 1 && route.Count > 1 && route[^1].HasDuration;
            if (route.Count == 0 || durationCount == 0 || (durationCount != route.Count && !whole)
                || !double.IsFinite(total) || !double.IsFinite(wait))
            {
                return null;
            }

            var segments = new MajMusicSlideSegment[route.Count];
            var slideStart = head + wait;
            var time = 0d;
            var passedWeight = 0d;
            if (whole && route.Exists(static item => item.CustomPath is not null))
            {
                // Mixed chains use the distance of each route, while legacy-only chains keep the original sample counts.
                for (var i = 0; i < route.Count; i++)
                {
                    var item = route[i];
                    if (item.CustomPath is null)
                    {
                        var distance = SimaiSlideCode.StandardLength(item.Shape, item.Start, item.Pivot, item.End);
                        route[i] = item with { Weight = distance ?? item.Weight * SimaiSlideCode.ArrowSpacing };
                    }
                }
            }
            var totalWeight = whole ? route.Sum(static item => item.Weight) : 1;
            for (var i = 0; i < segments.Length; i++)
            {
                var item = route[i];
                var begin = slideStart + (whole ? passedWeight / totalWeight * total : time);
                var span = whole ? item.Weight / totalWeight * total : item.Duration;
                segments[i] = new MajMusicSlideSegment(item.Shape, item.Start, item.Pivot, item.End, begin, begin + span,
                    item.CustomPath, i < segments.Length - 1);
                time += span;
                passedWeight += item.Weight;
            }
            return (Array.AsReadOnly(segments), slideStart + total);
        }

        private static bool ReadPanel(ref ReadOnlySpan<char> text, out int position)
        {
            position = text.IsEmpty ? 0 : Panel(text[0]);
            if (position > 0)
            {
                text = SkipModifiers(text[1..]);
                return true;
            }
            return false;
        }

        private static ReadOnlySpan<char> SkipModifiers(ReadOnlySpan<char> text)
        {
            while (!text.IsEmpty && text[0] is 'b' or 'm' or 'x' or 'f' or '$' or '!' or '?' or '@' or 'c')
            {
                text = text[1..];
            }
            return text;
        }

        private static int Panel(char value) => value is >= '1' and <= '8' ? value - '0' : 0;

        private static string? ReadShape(char symbol, bool repeated) => symbol switch
        {
            '-' => "-",
            '^' => "^",
            '<' => "<",
            '>' => ">",
            'v' => "v",
            'V' => "V",
            'p' => repeated ? "pp" : "p",
            'q' => repeated ? "qq" : "q",
            's' => "s",
            'z' => "z",
            'w' => "w",
            _ => null
        };

        private static int SegmentWeight(string shape, int start, int pivot, int end)
        {
            // Ordered path-sample counts from the reference MajView scene. Its whole-chain timing
            // apportions the total by these counts, including mirrored paths with different counts.
            var relative = (end - start + 8) % 8;
            var mirror = (8 - relative) % 8;
            var upper = start is 7 or 8 or 1 or 2;
            return shape switch
            {
                "-" when relative is >= 2 and <= 6 => LineWeights[relative - 2],
                ">" => ArcWeights[upper ? relative : mirror],
                "<" => ArcWeights[upper ? mirror : relative],
                "^" => ArcWeights[Math.Min(relative, mirror)],
                "v" => 20,
                "p" => InnerLoopWeights[relative],
                "q" => InnerLoopWeights[mirror],
                "pp" => OuterLoopWeights[relative],
                "qq" => OuterLoopWeights[mirror],
                "s" or "z" => 31,
                "V" => TurnWeights[Math.Clamp(((pivot - start + 8) % 8 == 6 ? relative : mirror) - 1, 0, 3)],
                _ => 14
            };
        }

        private readonly record struct RoutePart(string Shape, int Start, int Pivot, int End, double Duration, double Weight,
            bool HasDuration, MajMusicSlidePath? CustomPath);
    }
}
