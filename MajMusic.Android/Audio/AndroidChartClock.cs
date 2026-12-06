#nullable enable

namespace MajMusic.Android.Audio;

/// <summary>Projects the most recent Android soundtrack clock anchor for chart consumers.</summary>
internal sealed class AndroidChartClock(TimeProvider time)
{
    /// <summary>Samples frequently enough to observe decoder starts and stops without polling from the UI thread.</summary>
    internal static readonly TimeSpan SampleInterval = TimeSpan.FromMilliseconds(40);

    private readonly Lock _gate = new();
    private Sample _sample;

    /// <summary>Gets the interpolated position and the rate supported by the latest advancing native samples.</summary>
    internal (double Position, double Rate) Read()
    {
        lock (_gate)
        {
            var elapsed = _sample.Age + time.GetElapsedTime(_sample.Timestamp).TotalSeconds;
            var limit = SampleInterval.TotalSeconds * 2;
            var position = _sample.Position + Math.Clamp(elapsed, 0, limit) * _sample.Rate;
            return (position, elapsed < limit ? _sample.Rate : 0);
        }
    }

    /// <summary>Parks the clock at a transport boundary until the decoder reports that it has advanced.</summary>
    /// <param name="position">The native soundtrack position after the transport command.</param>
    internal void Reset(double position)
    {
        lock (_gate)
        {
            _sample = new(position, 0, 0, time.GetTimestamp());
        }
    }

    /// <summary>Updates the sample with the decoder's current playback time.</summary>
    /// <param name="position">The source time at the native anchor, in seconds.</param>
    /// <param name="rate">The native media clock rate.</param>
    /// <param name="anchorAge">Elapsed seconds from the Android anchor to the local sample.</param>
    internal void Observe(double position, double rate, double anchorAge)
    {
        lock (_gate)
        {
            var reportsPlaying = double.IsFinite(rate) && rate > 0;
            if (reportsPlaying && _sample.Rate > 0 && position == _sample.Position)
            {
                // A repeated native observation cannot renew the old prediction window or rewind it.
                return;
            }
            // MediaPlayer can report playing before the renderer has advanced after start or seek.
            var advancingRate = reportsPlaying && position > _sample.Position ? rate : 0;
            _sample = new(position, advancingRate, anchorAge, time.GetTimestamp());
        }
    }

    /// <summary>Pairs the native soundtrack time with the local clock used to interpolate it.</summary>
    private readonly record struct Sample(double Position, double Rate, double Age, long Timestamp);
}
