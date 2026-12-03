#nullable enable

namespace MajMusic.Core.Models
{
    /// <summary>Indexes exact judgement times for the six MajView note categories and the two native practice layouts.</summary>
    public sealed class ChartNoteTimeline
    {
        /// <summary>Number of judgement categories in the current renderer protocol.</summary>
        public const int TypeCount = 6;
        /// <summary>Number of categories emitted by older embedded renderer builds.</summary>
        private const int LegacyTypeCount = 5;
        /// <summary>Number of intervals in the density lane.</summary>
        public const int BinCount = 128;
        private const int MaximumNotes = 262144;
        private readonly int[][] _times;
        private readonly int[] _strikeTimes;

        private ChartNoteTimeline(int[][] times, int[] totals, int[] density)
        {
            _times = times;
            _strikeTimes = MergeStrikes(times, totals.Sum());
            Totals = Array.AsReadOnly(totals);
            Density = Array.AsReadOnly(density);
        }

        /// <summary>Gets totals in TAP, HOLD, SLIDE, EX, TOUCH, BREAK order.</summary>
        public IReadOnlyList<int> Totals { get; }

        /// <summary>Gets the six interleaved counts in each audio-time bin.</summary>
        public IReadOnlyList<int> Density { get; }

        /// <summary>Validates and snapshots exported millisecond timestamps once per difficulty.</summary>
        public static ChartNoteTimeline? Create(int[][]? milliseconds, double duration)
        {
            if (milliseconds is not { Length: TypeCount or LegacyTypeCount } || !double.IsFinite(duration) || duration is <= 0 or > 604800)
            {
                return null;
            }
            var times = new int[TypeCount][];
            var totals = new int[TypeCount];
            var density = new int[BinCount * TypeCount];
            var remaining = MaximumNotes;
            for (var kind = 0; kind < TypeCount; kind++)
            {
                int[]? source = milliseconds.Length == LegacyTypeCount
                    ? kind switch
                    {
                        0 => milliseconds[0],
                        1 => milliseconds[1],
                        2 => milliseconds[2],
                        3 => [],
                        4 => milliseconds[3],
                        5 => milliseconds[4],
                        _ => null
                    }
                    : milliseconds[kind];
                if (source is null || source.Length > remaining || Array.Exists(source, time => time < 0))
                {
                    return null;
                }
                remaining -= source.Length;
                times[kind] = (int[])source.Clone();
                Array.Sort(times[kind]);
                totals[kind] = source.Length;
                foreach (var time in source)
                {
                    var bin = (int)Math.Min(BinCount - 1, time / (duration * 1000) * BinCount);
                    density[bin * TypeCount + kind]++;
                }
            }
            return new ChartNoteTimeline(times, totals, density);
        }

        /// <summary>Counts all notes of a type judged at or before the cursor, including simultaneous notes.</summary>
        public int CountAt(int kind, double seconds)
        {
            return UpperBound(_times[kind], seconds);
        }

        /// <summary>Returns the number of distinct strikes through the cursor and the chart time elapsed since the last one.</summary>
        public (int Count, double AgeSeconds) StrikeAt(double seconds)
        {
            var count = UpperBound(_strikeTimes, seconds);
            return count == 0 ? default : (count, Math.Max(0, seconds - _strikeTimes[count - 1] / 1000d));
        }

        // A chord and an EX note present in two lanes each produce one character movement, as in a single Game frame.
        private static int[] MergeStrikes(int[][] lanes, int count)
        {
            if (count == 0)
            {
                return [];
            }
            var sorted = new int[count];
            var offset = 0;
            foreach (var lane in lanes)
            {
                lane.CopyTo(sorted, offset);
                offset += lane.Length;
            }
            Array.Sort(sorted);
            var distinct = 1;
            for (var i = 1; i < sorted.Length; i++)
            {
                if (sorted[i] != sorted[distinct - 1])
                {
                    sorted[distinct++] = sorted[i];
                }
            }
            Array.Resize(ref sorted, distinct);
            return sorted;
        }

        private static int UpperBound(int[] times, double seconds)
        {
            // A cursor reported as 1.001 s may multiply to just below the exact 1001 ms judgement.
            var milliseconds = Math.BitIncrement(seconds * 1000);
            var low = 0;
            var high = times.Length;
            while (low < high)
            {
                var mid = low + (high - low) / 2;
                if (times[mid] <= milliseconds)
                {
                    low = mid + 1;
                }
                else
                {
                    high = mid;
                }
            }
            return low;
        }
    }
}
