#nullable enable

using MajMusic.Core.Playback;

namespace MajMusic.Android.Services
{
    /// <summary>Tracks what Android's transport, metadata and notification have already received.</summary>
    internal sealed class MediaSessionPublication
    {
        private PlaybackSnapshot? _previous;
        private TimeSpan _clockPosition;
        private long _clockUpdatedAt;

        /// <summary>Compares a snapshot with the published clock and the fields displayed by each system control.</summary>
        /// <param name="snapshot">The current Core playback snapshot.</param>
        /// <param name="elapsedMilliseconds">Android's monotonic elapsed time in milliseconds.</param>
        /// <returns>The system controls that need a new publication.</returns>
        public (bool Transport, bool Metadata, bool Notification) Update(PlaybackSnapshot snapshot, long elapsedMilliseconds)
        {
            var previous = _previous;
            var trackChanged = previous is null || snapshot.Track?.Id != previous.Track?.Id;
            var captionChanged = trackChanged || snapshot.Track?.Title != previous?.Track?.Title
                || snapshot.Track?.Artist != previous?.Track?.Artist;
            var playing = snapshot.State == PlaybackState.Playing;
            var transportChanged = trackChanged || snapshot.State != previous?.State;
            if (!transportChanged)
            {
                // Android advances a playing clock itself. A paused clock moves only on an explicit seek.
                var advanced = TimeSpan.FromMilliseconds(elapsedMilliseconds - _clockUpdatedAt);
                transportChanged = playing
                    ? Math.Abs((snapshot.Position - _clockPosition - advanced).TotalMilliseconds) > 750
                    : snapshot.Position != _clockPosition;
            }

            if (transportChanged)
            {
                _clockPosition = snapshot.Position;
                _clockUpdatedAt = elapsedMilliseconds;
            }

            _previous = snapshot;
            return (transportChanged, captionChanged || snapshot.Duration != previous?.Duration,
                captionChanged || playing != (previous?.State == PlaybackState.Playing));
        }
    }
}
