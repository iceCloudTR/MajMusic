#nullable enable

namespace MajMusicView
{
    /// <summary>Converts chart positions to elapsed animation time across live tempo changes.</summary>
    internal sealed class PlayfieldEffectClock
    {
        private const int MaximumRateBoundaries = 64;
        private const double MaximumTransientSpan = 2 * PlayfieldEffects.FireworkDuration;
        private readonly List<RateBoundary> _boundaries = new(4);
        private int? _seekRevision;
        private double _position;

        internal bool Reset()
        {
            var changed = _boundaries.Count > 0;
            _boundaries.Clear();
            _seekRevision = null;
            return changed;
        }

        internal bool Sample(double position, double confirmedRate, int seekRevision)
        {
            // Large backwards jumps can also occur when a new visual cursor is attached.
            var changed = (_seekRevision != seekRevision || position < _position - .1) && Reset();
            _seekRevision = seekRevision;
            _position = position;
            if (confirmedRate <= 0)
            {
                return changed;
            }

            if (_boundaries.Count == 0)
            {
                _boundaries.Add(new RateBoundary(position, 0, confirmedRate));
                return true;
            }

            var last = _boundaries[^1];
            if (last.Rate == confirmedRate)
            {
                return changed;
            }
            position = Math.Max(position, last.Position);
            if (position == last.Position && _boundaries.Count > 1)
            {
                _boundaries[^1] = last with { Rate = confirmedRate };
            }
            else
            {
                if (_boundaries.Count == MaximumRateBoundaries)
                {
                    _boundaries.RemoveAt(0);
                }
                _boundaries.Add(new RateBoundary(position, last.ElapsedAt(position), confirmedRate));
            }
            return true;
        }

        internal double AgeAt(double position, double eventTime, double staticRate)
        {
            if (_boundaries.Count == 0)
            {
                return (position - eventTime) / staticRate;
            }
            return ElapsedAt(position) - ElapsedAt(eventTime);
        }

        internal double CullRate(double position, double staticRate)
        {
            if (_boundaries.Count == 0)
            {
                return staticRate;
            }
            var oldestRelevant = position - MaximumTransientSpan;
            var rate = _boundaries[^1].Rate;
            for (var index = _boundaries.Count - 1; index > 0 && _boundaries[index].Position > oldestRelevant; index--)
            {
                rate = Math.Max(rate, _boundaries[index - 1].Rate);
            }
            return rate;
        }

        private double ElapsedAt(double position)
        {
            for (var index = _boundaries.Count - 1; index > 0; index--)
            {
                var boundary = _boundaries[index];
                if (position >= boundary.Position)
                {
                    return boundary.ElapsedAt(position);
                }
            }
            return _boundaries[0].ElapsedAt(position);
        }

        private readonly record struct RateBoundary(double Position, double Elapsed, double Rate)
        {
            internal double ElapsedAt(double position) => Elapsed + (position - Position) / Rate;
        }
    }
}
