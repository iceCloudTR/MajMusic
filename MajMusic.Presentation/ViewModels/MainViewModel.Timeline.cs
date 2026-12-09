#nullable enable

using System.Diagnostics;
using MajMusic.Core.Playback;

namespace MajMusic.Presentation.ViewModels
{
    /// <summary>Coordinates the shared music and chart timeline, from gesture capture to the confirmed playback position.</summary>
    public sealed partial class MainViewModel
    {
        /// <summary>Gets the display-frame cursor used by both visible timeline controls.</summary>
        public PlaybackTimelineCursor TimelineCursor { get; }
        private (bool Chart, string? Track, int ChartSeekRevision) _cursorSource;
        private long _positionLabelSecond;

        private const double ChartScrubToleranceSeconds = 0.0005;
        private static readonly TimeSpan ChartScrubSettleInterval = TimeSpan.FromMilliseconds(90);
        private bool _chartDragging;
        private bool _pendingSongDragging;
        private bool _resumeChartAfterScrub;
        private double _chartScrubOrigin;
        private long _lastChartScrubMovement;
        private int _chartScrubGesture;
        private bool _chartScrubPreviewPending;

        /// <summary>Protects a seek gesture from backend notifications on another thread.</summary>
        private readonly object _seekGate = new();
        /// <summary>Cancels a committed seek if its media changes before execution.</summary>
        private CancellationTokenSource? _seekCancellation;
        /// <summary>Identifies the media captured when a seek gesture starts.</summary>
        private string? _seekTrackId;
        /// <summary>Rejects commits superseded by a media transition or canceled gesture.</summary>
        private long _seekVersion;
        /// <summary>Stores the proposed position while the user is interacting with the timeline.</summary>
        private double _seekPreviewSeconds;
        /// <summary>Tracks a user-owned preview independently of the backend media clock.</summary>
        private bool _musicDragging;
        /// <summary>Records a media transition before its notification reaches the UI thread.</summary>
        private bool _seekInvalidated;
        /// <summary>Retains only the latest timeline position waiting behind an active seek.</summary>
        private SeekRequest? _pendingSeek;
        /// <summary>Holds the last committed target until its own native command publishes the confirmed position.</summary>
        private SeekRequest? _committedSeek;
        /// <summary>Indicates whether one tracked timeline worker owns pending commits.</summary>
        private bool _seekWorkerRunning;
        /// <summary>Identifies the worker permitted to release shared seek ownership.</summary>
        private long _seekWorkerId;
        /// <summary>Exposes the single tracked timeline worker to callers joining a newer commit.</summary>
        private Task _seekWorker = Task.CompletedTask;
        private Task _seekPause = Task.CompletedTask;

        /// <summary>Gets whether the current known media timeline supports user seeking.</summary>
        public bool CanSeek => !Volatile.Read(ref _isDisposing) && (IsSongChartPreviewSelected
            ? _chartDuration > 0 && !IsPracticeLocked
            : (PendingMusic is not null && CanPlay) || CanSeekLoadedMusic);
        /// <summary>Gets whether the chart is still resolving an unknown audio duration.</summary>
        public bool IsChartDurationPending => IsSongChartPreviewSelected && _chartDuration <= 0;
        /// <summary>Gets whether the user currently owns a timeline preview.</summary>
        public bool IsSeeking => _chartDragging || _pendingSongDragging || _musicDragging;
        /// <summary>Gets a nonzero slider maximum while unknown durations remain disabled.</summary>
        public double DurationSeconds
        {
            get
            {
                var duration = IsSongChartPreviewSelected ? _chartDuration : PendingMusic?.Duration ?? _playbackSnapshot.Duration?.TotalSeconds;
                return duration is > 0 ? duration.Value : 1;
            }
        }
        /// <summary>Gets the backend position or updates only an active user preview.</summary>
        public double PositionSeconds
        {
            get
            {
                if (IsSeeking)
                {
                    return _seekPreviewSeconds;
                }
                if (IsSongChartPreviewSelected)
                {
                    return _chartPosition;
                }
                return PendingMusic?.Position ?? _committedSeek?.Seconds ?? ClampPosition(ReturningMusicPosition ?? _playbackSnapshot.Position.TotalSeconds);
            }
            set
            {
                if (!IsSeeking || !double.IsFinite(value))
                {
                    return;
                }

                var position = _chartDragging ? ClampChartPosition(value)
                    : _pendingSongDragging ? Math.Clamp(value, 0, DurationSeconds) : ClampPosition(value);
                if (_seekPreviewSeconds == position)
                {
                    return;
                }

                _seekPreviewSeconds = position;
                if (_chartDragging)
                {
                    ScheduleChartScrubPreview();
                }

                NotifyPositionChanged();
            }
        }

        /// <summary>Preserves the chart's last position until the matching music transport confirms its seek.</summary>
        private double? ReturningMusicPosition
        {
            get
            {
                var cursor = Volatile.Read(ref _returningSong);
                return cursor is not null && SamePreviewTrack(cursor.Track, _playbackSnapshot.Track) ? cursor.Position : null;
            }
        }
        /// <summary>Gets the formatted backend position or current user preview.</summary>
        public string PositionText => FormatTime(TimeSpan.FromSeconds(PositionSeconds));
        /// <summary>Gets the formatted media duration or the unknown-duration marker.</summary>
        public string DurationText => (IsSongChartPreviewSelected ? _chartDuration > 0 : PendingMusic is not null || _playbackSnapshot.Duration is not null)
            ? FormatTime(TimeSpan.FromSeconds(DurationSeconds)) : "--:--";
        /// <summary>Gets whether a prepared resource provides an authoritative seekable duration.</summary>
        private bool CanSeekLoadedMusic => CanPlay && _playback.Capabilities.HasFlag(PlaybackCapabilities.Seeking)
            && _playbackSnapshot.Track is not null && _playbackSnapshot.Duration > TimeSpan.Zero
            && _playbackSnapshot.State is PlaybackState.Playing or PlaybackState.Paused;

        /// <summary>Captures the current media and starts a user-owned timeline preview.</summary>
        /// <param name="keepPlayingOnCommit">Restores playback after a keyboard seek that started while playing.</param>
        /// <returns>Whether the current media can accept the gesture.</returns>
        public bool BeginSeek(bool keepPlayingOnCommit = false)
        {
            if (IsSongChartPreviewSelected)
            {
                if (!CanSeek)
                {
                    return false;
                }
                if (_chartDragging)
                {
                    return true;
                }
                _resumeChartAfterScrub = keepPlayingOnCommit && _chartPlaying;
                _chartScrubOrigin = _seekPreviewSeconds = TimelineCursor.Seconds;
                _chartDragging = true;
                _chartScrubGesture++;
                _chartScrubPreviewPending = false;
                if (_chartPlaying)
                {
                    PauseChart();
                }
                else
                {
                    NotifySeekOwnershipChanged();
                }
                return true;
            }
            if (PendingMusic is { } pending && CanPlay)
            {
                if (!_pendingSongDragging)
                {
                    _seekPreviewSeconds = pending.Position;
                    _pendingSongDragging = true;
                    NotifySeekOwnershipChanged();
                }
                return true;
            }
            if (!CanSeek)
            {
                return false;
            }

            string trackId;
            lock (_seekGate)
            {
                if (_musicDragging)
                {
                    return true;
                }

                var displayedPosition = TimelineCursor.Seconds;
                _seekVersion++;
                _pendingSeek = null;
                _committedSeek = null;
                _seekCancellation?.Cancel();
                _seekTrackId = trackId = _playbackSnapshot.Track!.Id;
                _seekPreviewSeconds = ClampPosition(displayedPosition);
                _seekInvalidated = false;
                _musicDragging = true;
            }

            if (!keepPlayingOnCommit && _playback.Snapshot is { State: PlaybackState.Playing } snapshot && snapshot.Track?.Id == trackId)
            {
                _seekPause = RunTransportAsync(() => _playback.PauseForSeekAsync(trackId, _lifetime.Token));
            }

            NotifyTimeline();
            return true;
        }

        private void ScheduleChartScrubPreview()
        {
            _lastChartScrubMovement = Stopwatch.GetTimestamp();
            if (_chartScrubPreviewPending || !_chartReady || _majViewSession is null)
            {
                return;
            }

            _chartScrubPreviewPending = true;
            var gesture = _chartScrubGesture;
            _ = RunTrackedAsync(() => WaitForChartScrubPreviewAsync(gesture));
        }

        private async Task WaitForChartScrubPreviewAsync(int gesture)
        {
            var cancellationToken = _lifetime.Token;
            var delay = ChartScrubSettleInterval;
            try
            {
                while (delay > TimeSpan.Zero)
                {
                    // Task.Delay rounds a fractional millisecond down, so a retry must round it up.
                    await Task.Delay((int)Math.Ceiling(delay.TotalMilliseconds), cancellationToken).ConfigureAwait(false);
                    var next = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _dispatch(() =>
                    {
                        try
                        {
                            next.TrySetResult(ApplyChartScrubPreview(gesture));
                        }
                        catch (Exception exception)
                        {
                            next.TrySetException(exception);
                        }
                    });
                    delay = await next.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
        }

        private TimeSpan ApplyChartScrubPreview(int gesture)
        {
            if (!_chartDragging || _chartScrubGesture != gesture || _isDisposing)
            {
                return TimeSpan.Zero;
            }

            // MajView rebuilds its note window and repositions the PV on each seek.
            var remaining = ChartScrubSettleInterval - Stopwatch.GetElapsedTime(_lastChartScrubMovement);
            if (remaining > TimeSpan.Zero)
            {
                return remaining;
            }

            _chartScrubPreviewPending = false;
            if (Math.Abs(_chartPosition - _seekPreviewSeconds) > ChartScrubToleranceSeconds)
            {
                SeekChart(_seekPreviewSeconds);
            }
            return TimeSpan.Zero;
        }

        private void CompleteChartScrub(double seconds)
        {
            var resume = _resumeChartAfterScrub && !_chartPlaying;
            _chartDragging = false;
            _chartPlaying = _resumeChartAfterScrub;
            var position = ClampChartPosition(seconds);
            if (Math.Abs(_chartPosition - position) > ChartScrubToleranceSeconds)
            {
                SeekChart(position);
            }
            else
            {
                _chartPosition = position;
                _chartHasResumePosition = true;
                if (resume)
                {
                    PublishChartIntent();
                }
            }
        }

        /// <summary>Discards a preview and cancels any pending seek for that interaction.</summary>
        public void CancelSeek()
        {
            _pendingSongDragging = false;
            var wasScrubbingChart = _chartDragging;
            if (wasScrubbingChart)
            {
                CompleteChartScrub(_chartScrubOrigin);
            }
            lock (_seekGate)
            {
                _seekVersion++;
                _musicDragging = false;
                _seekInvalidated = false;
                _seekTrackId = null;
                _pendingSeek = null;
                _committedSeek = null;
                _seekCancellation?.Cancel();
            }

            if (wasScrubbingChart)
            {
                NotifyChartOwner();
            }
            else
            {
                NotifyTimeline();
            }
        }

        /// <summary>Submits one position when a pointer or keyboard gesture completes.</summary>
        /// <returns>A task representing the observed seek, or no action for a canceled gesture.</returns>
        public Task CommitSeekAsync()
        {
            if (_pendingSongDragging && PendingMusic is { } pending)
            {
                _pendingSongDragging = false;
                _pendingSong = pending with { Position = _seekPreviewSeconds };
                NotifyTimeline();
                return Task.CompletedTask;
            }
            if (_chartDragging)
            {
                CompleteChartScrub(_seekPreviewSeconds);
                NotifyChartOwner();
                return Task.CompletedTask;
            }
            Task operation;
            lock (_seekGate)
            {
                if (!_musicDragging)
                {
                    return Task.CompletedTask;
                }

                _musicDragging = false;
                _pendingSeek = _committedSeek = new SeekRequest(_seekTrackId, _seekPreviewSeconds, _seekVersion);
                _seekCancellation?.Cancel();
                if (!_seekWorkerRunning)
                {
                    _seekWorkerRunning = true;
                    var workerId = ++_seekWorkerId;
                    _seekWorker = RunTransportAsync(() => RunSeekWorkerAsync(workerId));
                }

                operation = _seekWorker;
            }

            NotifyTimeline();
            return operation;
        }

        /// <summary>Invalidates a gesture before a native media change is dispatched to the UI.</summary>
        private void InvalidateSeekForMediaChange(PlaybackSnapshot snapshot)
        {
            lock (_seekGate)
            {
                if ((_musicDragging || _committedSeek is not null || _seekCancellation is not null)
                    && (snapshot.State is PlaybackState.Loading or PlaybackState.Empty or PlaybackState.Stopped or PlaybackState.Failed or PlaybackState.Completed
                        || snapshot.Track?.Id != _seekTrackId))
                {
                    _seekVersion++;
                    _seekInvalidated = true;
                    _seekCancellation?.Cancel();
                }
            }
        }

        /// <summary>Serializes native seeks while replacing every queued position with the newest committed gesture.</summary>
        /// <param name="workerId">The worker permitted to release timeline ownership.</param>
        /// <returns>A task representing all currently retained timeline commits.</returns>
        private async Task RunSeekWorkerAsync(long workerId)
        {
            try
            {
                while (true)
                {
                    SeekRequest? request;
                    bool canExecute;
                    using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                    lock (_seekGate)
                    {
                        request = _pendingSeek;
                        _pendingSeek = null;
                        if (request is null)
                        {
                            _seekWorkerRunning = false;
                            return;
                        }

                        canExecute = !_seekInvalidated && request.Version == _seekVersion && request.TrackId is not null
                            && _playback.Snapshot.Track?.Id == request.TrackId && CanSeekLoadedMusic;
                        if (canExecute)
                        {
                            _seekCancellation = cancellation;
                        }
                    }

                    if (!canExecute)
                    {
                        CompleteSeekPresentation(request);
                        continue;
                    }

                    try
                    {
                        await _seekPause.WaitAsync(cancellation.Token);
                        await _playback.SeekAsync(TimeSpan.FromSeconds(request.Seconds), request.TrackId!, cancellation.Token);
                    }
                    catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                    {
                        // A newer gesture retains its latest position for the next worker iteration.
                    }
                    catch (Exception exception)
                    {
                        ReportError(exception);
                    }
                    finally
                    {
                        lock (_seekGate)
                        {
                            if (ReferenceEquals(_seekCancellation, cancellation))
                            {
                                _seekCancellation = null;
                            }
                        }

                        CompleteSeekPresentation(request);
                    }
                }
            }
            finally
            {
                lock (_seekGate)
                {
                    if (_seekWorkerId == workerId)
                    {
                        _seekWorkerRunning = false;
                    }
                }
            }
        }

        /// <summary>Hands the matching committed preview directly to the latest confirmed native clock before notifying bindings.</summary>
        /// <param name="request">The completed, canceled or rejected gesture whose target may still be displayed.</param>
        private void CompleteSeekPresentation(SeekRequest request)
        {
            lock (_seekGate)
            {
                if (!ReferenceEquals(_committedSeek, request))
                {
                    return;
                }

                var current = _playback.Snapshot;
                if (current.Track is { } actual && _playbackSnapshot.Track is { } displayed && SameMetadataOwner(displayed, actual))
                {
                    _playbackSnapshot = _playbackSnapshot with { Position = current.Position };
                }
                _committedSeek = null;
            }

            NotifyTimeline();
        }

        /// <summary>Retains one complete timeline gesture without creating a queue of native operations.</summary>
        /// <param name="TrackId">The media identity captured at gesture start.</param>
        /// <param name="Seconds">The latest committed position.</param>
        /// <param name="Version">The gesture generation checked before native seeking.</param>
        private sealed record SeekRequest(string? TrackId, double Seconds, long Version);

        /// <summary>Notifies timeline bindings without submitting a playback operation.</summary>
        private void NotifyTimeline()
        {
            OnPropertyChanged(nameof(DurationSeconds));
            OnPropertyChanged(nameof(SeekMinimumSeconds));
            OnPropertyChanged(nameof(SeekMaximumSeconds));
            OnPropertyChanged(nameof(SeekMaximumText));
            NotifyPositionChanged();
            OnPropertyChanged(nameof(IsChartDurationPending));
            OnPropertyChanged(nameof(DurationText));
            OnPropertyChanged(nameof(CanSeek));
            NotifySeekOwnershipChanged();
            ToggleChartSourceFocusCommand?.NotifyCanExecuteChanged();
        }

        private void NotifySeekOwnershipChanged()
        {
            OnPropertyChanged(nameof(IsSeeking));
            TogglePlayPauseCommand?.NotifyCanExecuteChanged();
        }

        /// <summary>Refreshes only the values that move during a normal playback frame or scrub.</summary>
        private void NotifyPositionChanged()
        {
            RefreshTimelineCursor();
            OnPropertyChanged(nameof(PositionSeconds));
            var second = (long)PositionSeconds;
            if (_positionLabelSecond != second)
            {
                _positionLabelSecond = second;
                OnPropertyChanged(nameof(PositionText));
            }
            if (IsSongChartPreviewSelected)
            {
                UpdatePassedNotes();
            }
        }

        private void RefreshTimelineCursor()
        {
            var chart = IsSongChartPreviewSelected;
            var source = (chart, chart ? _chartTrack?.Id : TransportTrack?.Id, chart ? _chartSeekRevision : 0);
            var rate = 0d;
            if (!IsSeeking && !_isDisposing)
            {
                if (chart)
                {
                    rate = ConfirmedChartCursorRate;
                }
                else if (_committedSeek is null && _playbackSnapshot is { State: PlaybackState.Playing, Track: not null, Duration.TotalSeconds: > 0 })
                {
                    rate = 1;
                }
            }
            var discontinuity = source != _cursorSource;
            _cursorSource = source;
            TimelineCursor.Sample(PositionSeconds, SeekMaximumSeconds, rate, discontinuity);
        }

        /// <summary>Clamps a proposed position to the known native media timeline.</summary>
        /// <param name="seconds">The proposed position in seconds.</param>
        /// <returns>A finite nonnegative position within the known duration.</returns>
        private double ClampPosition(double seconds)
        {
            var duration = _playbackSnapshot.Duration?.TotalSeconds;
            return Math.Clamp(seconds, 0, duration is > 0 ? duration.Value : double.MaxValue);
        }

        /// <summary>Formats media time without treating a long track as a wall-clock time.</summary>
        /// <param name="time">The nonnegative media time.</param>
        /// <returns>A minutes/seconds or hours/minutes/seconds label.</returns>
        private static string FormatTime(TimeSpan time)
        {
            return time.TotalHours >= 1
                ? $"{(long)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}"
                : $"{(long)time.TotalMinutes:00}:{time.Seconds:00}";
        }
    }
}
