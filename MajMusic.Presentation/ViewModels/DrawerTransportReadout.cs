#nullable enable

using MajMusic.Core.Models;
using MajMusic.Core.Playback;
using global::MajMusicView;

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
        /// <summary>Keeps an untouched music player empty when the mobile drawer closes its first preview.</summary>
        internal bool PreserveEmptyDrawerTransport { get; set; }

        internal MusicTrack? PlayingMusicForDrawerDrag =>
            _playback.Snapshot is { State: PlaybackState.Playing } snapshot ? snapshot.Track : null;

        internal Task PauseMusicForDrawerDragAsync(MusicTrack track) =>
            RunTransportAsync(() => _playback.PauseForSeekAsync(track.Id, _lifetime.Token));

        internal Task ResumeMusicAfterDrawerDragAsync(MusicTrack track, Func<bool> canResume) =>
            RunTransportAsync(async () =>
            {
                await _returnToMusic;
                if (canResume() && !IsSongChartPreviewSelected && SamePreviewTrack(track, _playback.Snapshot.Track))
                {
                    await _playback.ResumeAfterInspectionAsync(track.Id, _lifetime.Token);
                }
            });

        internal void ResumeChartAfterDrawerDrag(MajMusicPreviewSession session)
        {
            if (!_chartPlaying && IsSongChartPreviewSelected && ReferenceEquals(NativeChartPreview, session))
            {
                ToggleChartPlayback();
            }
        }

        /// <summary>Shows the destination clock during a drag without opening media or seeking the active player.</summary>
        internal ITransportReadout ReadDrawerTransport(bool chart, ITransportReadout? previous)
        {
            if (chart == IsSongChartPreviewSelected)
            {
                return this;
            }

            var music = MusicTransportTrack;
            // Both ends of a same-song handoff can use the existing clock.
            if ((music is not null && SamePreviewTrack(SelectedTrack, music)) ||
                (!PreserveEmptyDrawerTransport && !chart && music is null && _chartHasResumePosition && _playback.Queue.Current is null))
            {
                return this;
            }
            var track = chart ? SelectedTrack : music;
            var parked = _playbackSnapshot.Track is null ? _pendingSong : null;
            var position = chart || track is null ? 0 : parked?.Position ?? _playbackSnapshot.Position.TotalSeconds;
            double? duration = chart || track is null ? null : parked?.Duration ?? _playbackSnapshot.Duration?.TotalSeconds;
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
