#nullable enable

using System.ComponentModel;

namespace MajMusic.Presentation.ViewModels
{
    /// <summary>The visible playhead shared by the music slider and the chart overview.</summary>
    public sealed class PlaybackTimelineCursor : INotifyPropertyChanged
    {
        // Allow several missed reports; a stalled audio source must eventually hold its cursor.
        private const double PredictionLimitSeconds = 0.75;
        private static readonly PropertyChangedEventArgs SecondsChanged = new(nameof(Seconds));
        private readonly TimeProvider _clock;
        private readonly Action<double> _previewSeek;
        private long _sampleTime;
        private double _sample, _anchor, _rate, _duration, _seconds;

        internal PlaybackTimelineCursor(Action<double> previewSeek, TimeProvider? clock = null)
        {
            _previewSeek = previewSeek;
            _clock = clock ?? TimeProvider.System;
            _sampleTime = _clock.GetTimestamp();
        }

        /// <inheritdoc />
        public event PropertyChangedEventHandler? PropertyChanged;
        internal event Action? FrameRequested;
        internal bool NeedsFrame { get; private set; }

        /// <summary>Gets the most recently presented position. Writes are forwarded to the existing seek gesture.</summary>
        public double Seconds
        {
            get => _seconds;
            set => _previewSeek(value);
        }

        /// <summary>Calibrates the visual clock against an authoritative sample, or places it directly on a transport change.</summary>
        internal void Sample(double position, double duration, double rate, bool discontinuity)
        {
            if (!discontinuity && _sample == position && _rate == rate && _duration == duration)
            {
                return;
            }

            var now = _clock.GetTimestamp();
            var visible = Project(_clock.GetElapsedTime(_sampleTime, now).TotalSeconds);
            var reset = discontinuity || rate == 0 || _rate == 0 || position < _sample - 0.1
                || Math.Abs(position - visible) > PredictionLimitSeconds * Math.Max(1, rate);
            _sampleTime = now;
            _sample = Math.Clamp(position, 0, duration);
            _anchor = reset ? _sample : Math.Clamp(visible, 0, duration);
            _rate = rate;
            _duration = duration;
            Present(_anchor);
            NeedsFrame = rate > 0 && _anchor < duration;
            if (NeedsFrame)
            {
                FrameRequested?.Invoke();
            }
        }

        /// <summary>Advances the displayed value for a screen frame without writing a seek to the player.</summary>
        internal void AdvanceFrame()
        {
            if (!NeedsFrame)
            {
                return;
            }
            var elapsed = _clock.GetElapsedTime(_sampleTime).TotalSeconds;
            Present(Project(elapsed));
            NeedsFrame = elapsed < PredictionLimitSeconds && _seconds < _duration;
        }

        private double Project(double elapsed)
        {
            var interval = Math.Clamp(elapsed, 0, PredictionLimitSeconds);
            var travel = interval * _rate;
            // Spread small phase errors across several reports; a late report cannot reverse forward playback.
            var correction = (_sample - _anchor) * Math.Min(1, interval / 0.4);
            correction = Math.Clamp(correction, -travel * 0.5, travel * 0.5);
            return Math.Clamp(_anchor + travel + correction, 0, _duration);
        }

        private void Present(double seconds)
        {
            if (_seconds != seconds)
            {
                _seconds = seconds;
                PropertyChanged?.Invoke(this, SecondsChanged);
            }
        }
    }
}
