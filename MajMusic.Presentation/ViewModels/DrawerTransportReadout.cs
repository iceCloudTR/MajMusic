#nullable enable

using MajMusic.Core.Models;

namespace MajMusic.Presentation.ViewModels
{
    /// <summary>The song and clock presented by a transport, independently of its command target.</summary>
    public interface ITransportReadout
    {
        /// <inheritdoc cref="MainViewModel.TransportTrack"/>
        MusicTrack? TransportTrack { get; }
        /// <inheritdoc cref="MainViewModel.TransportTitle"/>
        string TransportTitle { get; }
        /// <inheritdoc cref="MainViewModel.IsPlaying"/>
        bool IsPlaying { get; }
        /// <inheritdoc cref="MainViewModel.CanSeek"/>
        bool CanSeek { get; }
        /// <inheritdoc cref="MainViewModel.IsChartDurationPending"/>
        bool IsChartDurationPending { get; }
        /// <inheritdoc cref="MainViewModel.DurationSeconds"/>
        double DurationSeconds { get; }
        /// <inheritdoc cref="MainViewModel.DurationText"/>
        string DurationText { get; }
        /// <inheritdoc cref="MainViewModel.PositionText"/>
        string PositionText { get; }
        /// <inheritdoc cref="MainViewModel.TimelineCursor"/>
        PlaybackTimelineCursor TimelineCursor { get; }
    }

    public sealed partial class MainViewModel : ITransportReadout
    {
        /// <summary>Shows the destination clock during a drag without opening media or seeking the active player.</summary>
        internal ITransportReadout ReadDrawerTransport(bool chart, ITransportReadout? previous)
        {
            if (chart == IsSongChartPreviewSelected)
            {
                return this;
            }

            var music = MusicTransportTrack;
            // Keep one moving clock when both ends show the same song, including the first
            // preview that becomes parked music on returning to an empty queue.
            if ((music is not null && SamePreviewTrack(SelectedTrack, music)) ||
                (!chart && music is null && _chartHasResumePosition && _playback.Queue.Current is null))
            {
                return this;
            }
            var track = chart ? SelectedTrack : music;
            var parked = _playbackSnapshot.Track is null ? _pendingSong : null;
            var position = chart ? 0 : parked?.Position ?? _playbackSnapshot.Position.TotalSeconds;
            double? duration = chart ? null : parked?.Duration ?? _playbackSnapshot.Duration?.TotalSeconds;
            var seconds = duration ?? track?.Duration?.TotalSeconds ?? 0;
            if (previous is DrawerReadout snapshot && snapshot.Chart == chart && snapshot.TransportTrack == track
                && snapshot.Duration == seconds)
            {
                return snapshot;
            }
            return new DrawerReadout(chart, track, position, seconds);
        }

        private sealed class DrawerReadout(bool chart, MusicTrack? track, double position, double duration) : ITransportReadout
        {
            public bool Chart => chart;
            public double Duration => duration;
            public MusicTrack? TransportTrack => track;
            public string TransportTitle => track?.Title ?? "尚未播放";
            public bool IsPlaying => false;
            public bool CanSeek => duration > 0;
            public bool IsChartDurationPending => chart && duration <= 0;
            public double DurationSeconds => duration > 0 ? duration : 1;
            public string DurationText => duration > 0 ? FormatTime(TimeSpan.FromSeconds(duration)) : "--:--";
            public string PositionText => FormatTime(TimeSpan.FromSeconds(position));
            public PlaybackTimelineCursor TimelineCursor { get; } = CreateCursor(position, duration);

            private static PlaybackTimelineCursor CreateCursor(double position, double duration)
            {
                var cursor = new PlaybackTimelineCursor(static _ => { });
                cursor.Sample(position, Math.Max(duration, position), 0, true);
                return cursor;
            }
        }
    }
}
