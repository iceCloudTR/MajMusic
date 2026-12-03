#nullable enable

using System.Globalization;

namespace MajMusic.Core.Models
{
    /// <summary>Computes the longest visible tail in a Simai chord.</summary>
    internal static class SimaiSourceDuration
    {
        internal static bool IsSlide(ReadOnlySpan<char> note)
        {
            var opening = note.IndexOf('[');
            var shape = opening < 0 ? note : note[..opening];
            return shape.IndexOfAny("-^v<>VpqszwK") >= 0;
        }

        internal static double GetGroupLength(ReadOnlySpan<char> group, double bpm)
        {
            var longest = 0d;
            foreach (var simultaneous in group.Split('/'))
            {
                var member = group[simultaneous];
                foreach (var sharedHeadPath in member.Split('*'))
                {
                    longest = Math.Max(longest, GetMemberLength(member[sharedHeadPath], bpm));
                }
            }
            return longest;
        }

        private static double GetMemberLength(ReadOnlySpan<char> member, double bpm)
        {
            var isSlide = IsSlide(member);
            var opening = member.IndexOf('[');
            if (opening < 0 || (!isSlide && !member.Contains('h')))
            {
                return 0;
            }
            var total = 0d;
            var first = true;
            while (opening >= 0)
            {
                member = member[(opening + 1)..];
                var closing = member.IndexOf(']');
                if (closing < 0)
                {
                    return 0;
                }
                var duration = member[..closing];
                double length;
                if (isSlide)
                {
                    if (!TryReadSlideTiming(duration, bpm, out var wait, out length))
                    {
                        return 0;
                    }
                    if (first)
                    {
                        total += wait;
                    }
                }
                else if (!TryReadLength(duration, bpm, out length))
                {
                    return 0;
                }
                first = false;
                total += length;
                member = member[(closing + 1)..];
                opening = member.IndexOf('[');
            }
            return double.IsFinite(total) ? Math.Max(0, total) : 0;
        }

        internal static bool TryReadLength(ReadOnlySpan<char> range, double bpm, out double length)
        {
            length = 0;
            var hash = range.IndexOf('#');
            if (hash >= 0)
            {
                var lengthText = range[(hash + 1)..];
                if (!lengthText.Contains(':'))
                {
                    return TryReadNonnegative(lengthText, out length);
                }
                if (!TryReadNumber(range[..hash], out bpm))
                {
                    return false;
                }
                range = lengthText;
            }
            return TryReadBeatLength(range, bpm, out length);
        }

        private static bool TryReadBeatLength(ReadOnlySpan<char> range, double bpm, out double length)
        {
            length = 0;
            var colon = range.IndexOf(':');
            if (colon < 0 || bpm <= 0
                || !int.TryParse(range[..colon], NumberStyles.Integer, CultureInfo.InvariantCulture, out var division) || division <= 0
                || !int.TryParse(range[(colon + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var beats) || beats < 0)
            {
                return false;
            }
            length = (1d / (bpm / 60d)) * 4d / division * beats;
            return double.IsFinite(length);
        }

        internal static bool TryReadSlideTiming(ReadOnlySpan<char> range, double bpm, out double wait, out double length)
        {
            wait = 0;
            length = 0;
            var absoluteWait = range.IndexOf("##", StringComparison.Ordinal);
            if (absoluteWait >= 0)
            {
                var lengthText = range[(absoluteWait + 2)..];
                return TryReadNumber(range[..absoluteWait], out wait)
                    && (lengthText.Contains(':') ? TryReadLength(lengthText, bpm, out length) : TryReadNonnegative(lengthText, out length));
            }

            var hash = range.IndexOf('#');
            if (hash >= 0)
            {
                if (!TryReadNumber(range[..hash], out bpm))
                {
                    return false;
                }
                range = range[(hash + 1)..];
            }
            if (bpm <= 0)
            {
                return false;
            }
            wait = 1d / (bpm / 60d);
            return double.IsFinite(wait) && (hash >= 0 && !range.Contains(':')
                ? TryReadNonnegative(range, out length) : TryReadBeatLength(range, bpm, out length));
        }

        private static bool TryReadNonnegative(ReadOnlySpan<char> value, out double number) =>
            TryReadNumber(value, out number) && number >= 0;

        private static bool TryReadNumber(ReadOnlySpan<char> value, out double number) =>
            double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && double.IsFinite(number);
    }
}
