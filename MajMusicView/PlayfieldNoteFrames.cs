#nullable enable

namespace MajMusicView
{
    /// <summary>Tracks the animation phase and guide activation of visible notes between rendered frames.</summary>
    internal sealed class PlayfieldNoteFrames(TimeProvider timeProvider)
    {
        // TimeManager.asset in the reference project limits Time.deltaTime to 100 ms.
        private const double MaximumFrameSeconds = .1;
        private Dictionary<int, double> _previous = new();
        private Dictionary<int, double> _current = new();
        private Dictionary<(int Note, int Segment), double> _previousGuideAngles = new();
        private Dictionary<(int Note, int Segment), double> _guideAngles = new();
        private HashSet<int> _previousRingGuides = new();
        private HashSet<int> _ringGuides = new();
        private long? _lastTimestamp;
        private double _elapsed;
        private double _frameStart;
        private int? _seekRevision;
        private bool _pausedSeek;
        private bool _firstFramePending = true;
        private bool _firstFrame;

        internal bool HasAnimatedNotes => _current.Count > 0;

        internal void Reset()
        {
            ClearNotes();
            _elapsed = 0;
            _seekRevision = null;
            _pausedSeek = false;
            _lastTimestamp = timeProvider.GetTimestamp();
        }

        internal bool SetPlayback(int revision, bool playing)
        {
            // WebSeek rebuilds the notes. Playing from a paused seek rebuilds the full chart once more.
            if (_seekRevision != revision || (_pausedSeek && playing))
            {
                ClearNotes();
                _seekRevision = revision;
                _pausedSeek = !playing;
                _lastTimestamp ??= timeProvider.GetTimestamp();
                return true;
            }
            return false;
        }

        private void ClearNotes()
        {
            _firstFramePending = true;
            _previous.Clear();
            _current.Clear();
            _previousGuideAngles.Clear();
            _guideAngles.Clear();
            _previousRingGuides.Clear();
            _ringGuides.Clear();
        }

        internal void BeginFrame()
        {
            var timestamp = timeProvider.GetTimestamp();
            _firstFrame = _firstFramePending;
            _firstFramePending = false;
            _frameStart = _elapsed;
            if (_lastTimestamp is { } last)
            {
                _elapsed += Math.Clamp(timeProvider.GetElapsedTime(last, timestamp).TotalSeconds, 0, MaximumFrameSeconds);
            }
            _lastTimestamp = timestamp;
            (_previousRingGuides, _ringGuides) = (_ringGuides, _previousRingGuides);
            _ringGuides.Clear();
            (_previousGuideAngles, _guideAngles) = (_guideAngles, _previousGuideAngles);
            _guideAngles.Clear();
            (_previous, _current) = (_current, _previous);
            _current.Clear();
        }

        /// <summary>SlideDrop keeps moving in the last interval, where it has no next marker rotation.</summary>
        internal double GuideRotation(int note, int segment, double poseAngle, bool hasNextRotation)
        {
            var key = (note, segment);
            // Seeking straight into this interval leaves Star_Slide at its prefab rotation (+90° in Unity).
            var angle = hasNextRotation ? poseAngle : _previousGuideAngles.GetValueOrDefault(key, -Math.PI / 2);
            _guideAngles[key] = angle;
            return angle;
        }

        /// <summary>TAP, HOLD and STAR guides turn on only if Update observes the inner-ring growth window.</summary>
        internal bool ShowsRingGuide(int noteIndex, bool inActivationWindow)
        {
            if (!inActivationWindow && !_previousRingGuides.Contains(noteIndex))
            {
                return false;
            }
            _ringGuides.Add(noteIndex);
            return true;
        }

        // A newly visible note consumes the activation frame's delta. Seeking into a sustained
        // HOLD seeds its first pose from the chart, then its looping animation runs on frame time.
        internal double VisibleSeconds(int noteIndex, double? seekAge = null)
        {
            var firstStart = _firstFrame && seekAge.HasValue ? _elapsed - seekAge.Value : _frameStart;
            var start = _previous.GetValueOrDefault(noteIndex, firstStart);
            _current[noteIndex] = start;
            return _elapsed - start;
        }
    }
}
