#nullable enable

namespace MajMusicView
{
    /// <summary>Tracks lane impacts and judgment clips from the rendered frame that observes their activation.</summary>
    internal sealed class PlayfieldJudgmentClock(TimeProvider timeProvider)
    {
        private readonly Activation?[] _lanes = new Activation?[8];
        private Dictionary<double, long> _previousClips = new();
        private Dictionary<double, long> _clips = new();
        private long _clipTicks;
        private long _clipFrameStart;
        private int? _seekRevision;
        private bool _playing;
        private long _lastTimestamp;
        private long _playingTicks;
        private double? _previousPosition;
        private double _position;

        internal void Reset()
        {
            Array.Clear(_lanes);
            _clips.Clear();
            _previousClips.Clear();
            _seekRevision = null;
            _previousPosition = null;
            _playing = false;
            _playingTicks = 0;
            _clipTicks = 0;
        }

        internal void SetPlayback(double position, bool playing, int seekRevision)
        {
            if (_seekRevision != seekRevision || position < _previousPosition - .1)
            {
                Reset();
                _seekRevision = seekRevision;
            }
            if (_playing != playing)
            {
                _playing = playing;
                _lastTimestamp = timeProvider.GetTimestamp();
            }
        }

        internal void BeginFrame(double position)
        {
            _position = position;
            (_previousClips, _clips) = (_clips, _previousClips);
            _clips.Clear();
            _clipFrameStart = _clipTicks;
            if (_playing)
            {
                var timestamp = timeProvider.GetTimestamp();
                var delta = timestamp - _lastTimestamp;
                _playingTicks += delta;
                // The reference player limits Time.deltaTime to 100 ms after a stalled frame.
                _clipTicks += Math.Min(delta, timeProvider.TimestampFrequency / 10);
                _lastTimestamp = timestamp;
            }
        }

        internal RingImpact? Resolve(int lane, RingImpact? chartImpact)
        {
            ref var state = ref _lanes[lane - 1];
            if (chartImpact is { } candidate && _playing && _previousPosition is { } previous
                && candidate.HitTime >= previous && candidate.HitTime < _position)
            {
                state = new Activation(candidate.HitTime, _playingTicks, candidate.IsBreak);
            }
            if (state is { } active && (chartImpact is null || active.HitTime >= chartImpact.Value.HitTime))
            {
                var age = timeProvider.GetElapsedTime(active.StartTicks, _playingTicks).TotalSeconds;
                return age < PlayfieldEffects.RingImpactDuration ? new RingImpact(active.HitTime, age, active.IsBreak) : null;
            }
            return chartImpact;
        }

        /// <summary>Update enables the clip before the Animator advances by this frame's delta.</summary>
        internal double ClipAge(double eventTime, double chartAge)
        {
            if (!_previousClips.TryGetValue(eventTime, out var start))
            {
                if (!_playing || _previousPosition is not { } previous || eventTime < previous || eventTime >= _position)
                {
                    return chartAge;
                }
                start = _clipFrameStart;
            }
            _clips[eventTime] = start;
            return timeProvider.GetElapsedTime(start, _clipTicks).TotalSeconds;
        }

        internal void EndFrame()
        {
            _previousPosition = _position;
        }

        private readonly record struct Activation(double HitTime, long StartTicks, bool IsBreak);
    }

    internal readonly record struct RingImpact(double HitTime, double Age, bool IsBreak);
}
