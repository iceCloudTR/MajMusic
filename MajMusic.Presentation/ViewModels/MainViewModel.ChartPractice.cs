#nullable enable

using MajMusic.Core.Abstractions;
using MajMusic.Core.Models;
using MajMusic.Core.Playback;
using MajMusic.Presentation.Diagnostics;

namespace MajMusic.Presentation.ViewModels
{
    public sealed partial class MainViewModel
    {
        private int _chartGeneration, _chartRevision, _chartSeekRevision;
        private bool _chartReady, _chartPlaying, _chartFullscreen, _practiceLocked;
        private double _chartPosition, _chartDuration;
        private int _confirmedChartSeekRevision = -1;
        private double _confirmedChartRate;
        private MusicTrack? _chartTrack;
        private bool? _chartLightTheme;
        private int[]? _waveform;
        private ChartNoteTimeline? _noteTimeline;
        private readonly Dictionary<int, ChartNoteTimeline> _levelNotes = new();
        private readonly int[] _passedNotes = new int[ChartNoteTimeline.TypeCount];
        // The song cursor survives document reloads and renderer failures; readiness belongs to one document.
        private bool _chartHasResumePosition;
        private PendingSong? _returningSong;
        private sealed record PendingSong(MusicTrack Track, double Position, double Duration);
        private PendingSong? _pendingSong;
        private PendingSong? PendingMusic => !IsSongChartPreviewSelected && _playbackSnapshot.Track is null ? _pendingSong : null;
        /// <summary>Identifies the music player independently of a chart temporarily using its controls.</summary>
        public MusicTrack? MusicTransportTrack => _playbackSnapshot.Track ?? _pendingSong?.Track;
        private bool HasSkipContext => CanPlay && (_playback.Queue.Tracks.Count > 0 ||
            (IsSongChartPreviewSelected || PendingMusic is not null) && Tracks.Count > 1);
        /// <summary>Gets the song owning the transport, including a chart being previewed or parked music.</summary>
        public MusicTrack? TransportTrack => IsSongChartPreviewSelected
            ? _newChartTransportTrack ?? SelectedTrack : MusicTransportTrack;
        private Task _returnToMusic = Task.CompletedTask;
        private readonly SemaphoreSlim _chartSettingsGate = new(1, 1);

        /// <summary>Gets the title belonging to the active transport.</summary>
        public string TransportTitle => TransportTrack?.Title ?? PlaybackTitle;
        /// <summary>Gets the saved chart practice settings.</summary>
        public ChartPracticeOptions ChartOptions { get; private set; } = new();
        internal (double Rate, int SeekRevision, bool Scrubbing) ChartEffectTransport =>
            (IsSeeking || _isDisposing ? 0 : ConfirmedChartCursorRate, _chartSeekRevision, _chartDragging);
        private double ConfirmedChartCursorRate =>
            _chartReady && _chartPlaying && _confirmedChartSeekRevision == _chartSeekRevision ? _confirmedChartRate : 0;
        /// <summary>Gets the compact speed label shown by the practice speed control.</summary>
        public string ChartSpeedText => ChartOptions.Speed.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "×";
        /// <summary>Gets interleaved TAP, HOLD, SLIDE, EX, TOUCH and BREAK counts for 128 time intervals.</summary>
        public IReadOnlyList<int>? ChartDensity => _noteTimeline?.Density;
        /// <summary>Gets the judgement index for the currently displayed difficulty.</summary>
        internal ChartNoteTimeline? PracticeNoteTimeline => _noteTimeline;
        /// <summary>Gets peak amplitudes for the same 128 intervals of the song.</summary>
        public IReadOnlyList<int>? ChartWaveform => _waveform;
        /// <summary>Gets per-type totals in the same order as the density lanes.</summary>
        public IReadOnlyList<int> NoteTotals => _noteTimeline?.Totals ?? Array.Empty<int>();
        /// <summary>Gets the judged counts at the visible transport cursor, including an active drag.</summary>
        public IReadOnlyList<int> PassedNotes => _passedNotes;
        /// <summary>Gets the accessible, compact summary of this chart.</summary>
        public string ChartNotes { get; private set; } = "正在读取音符";
        /// <summary>Gets whether the app should consume input outside the practice lock.</summary>
        public bool IsPracticeLocked
        {
            get => _practiceLocked;
            internal set => SetField(ref _practiceLocked, value && _majViewSession is not null);
        }
        /// <summary>Gets whether the current chart owns the practice viewport.</summary>
        public bool IsChartFullscreen
        {
            get => _chartFullscreen;
            internal set
            {
                if (SetField(ref _chartFullscreen, value && _majViewSession is not null))
                {
                    RecordDiagnostic(DiagnosticArea.Chart, DiagnosticAction.ChartFullscreen, DiagnosticResult.Succeeded,
                        value: _chartFullscreen ? 1 : 0);
                    ParkChartForNavigation();
                    PublishChartIntent();
                    NotifyChartOwner();
                }
            }
        }

        /// <summary>Updates only the settings edited by this action against the last successful save.</summary>
        internal Task UpdateChartOptionsAsync(Func<ChartPracticeOptions, ChartPracticeOptions> edit) => RunTrackedAsync(async () =>
        {
            var token = _lifetime.Token;
            await _chartSettingsGate.WaitAsync(token);
            try
            {
                var options = edit(ChartOptions).Normalize();
                if (options == ChartOptions)
                {
                    return;
                }
                if (_workspace is IChartPracticePreferencesWorkspace preferences)
                {
                    await preferences.UpdateChartPracticeAsync(options, token);
                }
                else
                {
                    var current = await _workspace.LoadSettingsAsync(token);
                    await _workspace.SaveSettingsAsync(current with { ChartPractice = options }, token);
                }
                var speedChanged = options.Speed != ChartOptions.Speed;
                _settings = _settings with { ChartPractice = options };
                ChartOptions = options;
                OnPropertyChanged(nameof(ChartOptions));
                if (speedChanged)
                {
                    OnPropertyChanged(nameof(ChartSpeedText));
                }
                PublishChartIntent();
            }
            finally
            {
                _chartSettingsGate.Release();
            }
        });

        /// <summary>Reports a failed speed change to the UI and lets a popup stay open for a retry.</summary>
        internal async Task<bool> TrySetChartSpeedAsync(double speed)
        {
            try
            {
                await UpdateChartOptionsAsync(current => current with { Speed = speed });
                return !_isDisposing;
            }
            catch (OperationCanceledException) when (_isDisposing)
            {
                return false;
            }
            catch (Exception exception)
            {
                ReportError(exception);
                return false;
            }
        }

        internal void SetChartTheme(bool light)
        {
            if (_chartLightTheme != light)
            {
                _chartLightTheme = light;
                PublishChartIntent();
            }
        }

        /// <summary>Captures the chosen song clock before any binding switches to the chart transport.</summary>
        private void PrimeChartClock(MusicTrack track)
        {
            _chartTrack = track;
            _chartHasResumePosition = false;
            _chartPosition = 0;
            _chartDuration = track.Duration?.TotalSeconds ?? 0;
            var returning = Volatile.Read(ref _returningSong);
            var playback = _playback.Snapshot;
            if (SamePreviewTrack(track, playback.Track))
            {
                _chartPosition = returning is not null && SamePreviewTrack(track, returning.Track)
                    ? returning.Position : playback.Position.TotalSeconds;
                if (playback.Duration is { TotalSeconds: > 0 } duration)
                {
                    _chartDuration = duration.TotalSeconds;
                }
            }
            else if (_pendingSong is { } parked && SamePreviewTrack(track, parked.Track))
            {
                _chartPosition = parked.Position;
                _chartDuration = parked.Duration;
            }
        }

        private void PublishChartIntent()
        {
            _majViewSession?.SetIntent(new(_chartGeneration, ++_chartRevision, _chartSeekRevision, _chartPosition,
                _chartPlaying, ChartOptions, IsMuted ? 0 : Volume / 100,
                IsChartFullscreen && _waveform is null, _chartLightTheme,
                IsChartSourceFocused ? SeekMaximumSeconds : null, SelectedMajViewDifficulty,
                _focusedChartSource?.Revision ?? _previewDraftRevision));
        }

        private void OnChartFrame(ChartFrame frame) => _dispatch(() =>
        {
            if (_isDisposing || _majViewSession is null || _chartGeneration != frame.Generation)
            {
                return;
            }
            if (frame.Failed && _majViewAddress is { } address)
            {
                ReportMajViewFailure(address, "无法读取谱面或音轨，请重试");
                return;
            }
            if (frame.Notes is { } notes)
            {
                _noteTimeline = notes;
                if (!IsChartSourceFocused)
                {
                    _levelNotes[SelectedMajViewDifficulty] = notes;
                }
                _chartDuration = frame.Duration;
                _chartPosition = ClampChartPosition(_chartPosition);
                NotifyChartAnalysis();
                NotifyTimeline();
                return;
            }
            if (frame.Waveform is { } peaks)
            {
                _waveform = peaks;
                OnPropertyChanged(nameof(ChartWaveform));
                return;
            }
            if (frame.Revision != _chartRevision || frame.Duration <= 0)
            {
                return;
            }
            CompleteDiagnosticPreviewOpen(DiagnosticResult.Succeeded);
            var durationChanged = _chartDuration != frame.Duration;
            _chartDuration = frame.Duration;
            var reachedFocusEnd = !_chartDragging && IsChartSourceFocused && frame.Playing && frame.Position >= SeekMaximumSeconds;
            var playing = frame.Playing && !reachedFocusEnd && !_chartDragging;
            var position = ClampChartPosition(frame.Position);
            var confirmedRate = playing ? ChartOptions.Speed : 0;
            var cursorRateChanged = _confirmedChartRate != confirmedRate || _confirmedChartSeekRevision != _chartSeekRevision;
            _confirmedChartRate = confirmedRate;
            _confirmedChartSeekRevision = _chartSeekRevision;
            var transportChanged = !_chartReady || _chartPlaying != playing;
            var positionChanged = _chartPosition != position;
            _chartReady = true;
            _chartHasResumePosition = true;
            _chartPlaying = playing;
            _chartPosition = position;
            if (reachedFocusEnd)
            {
                _chartSeekRevision++;
                PublishChartIntent();
            }
            if (_previewDraftRevision != 0 && ChartSourceStatus == "正在应用草稿")
            {
                ChartSourceStatus = string.Empty;
            }
            if (transportChanged)
            {
                NotifyChartOwner();
            }
            else if (durationChanged)
            {
                NotifyTimeline();
            }
            else if ((positionChanged || cursorRateChanged) && !_chartDragging)
            {
                NotifyPositionChanged();
            }
        });

        private void NotifyChartAnalysis()
        {
            UpdatePassedNotes(true);
            OnPropertyChanged(nameof(PracticeNoteTimeline));
            OnPropertyChanged(nameof(ChartDensity));
            OnPropertyChanged(nameof(ChartWaveform));
        }

        private void UpdatePassedNotes(bool force = false)
        {
            if (_noteTimeline is null)
            {
                if (!force) return;
                Array.Clear(_passedNotes);
                ChartNotes = "正在读取音符";
            }
            else
            {
                var changed = force;
                var position = PositionSeconds;
                for (var i = 0; i < _passedNotes.Length; i++)
                {
                    var passed = _noteTimeline.CountAt(i, position);
                    changed |= _passedNotes[i] != passed;
                    _passedNotes[i] = passed;
                }
                if (!changed) return;
                var totals = _noteTimeline.Totals;
                ChartNotes = $"TAP {_passedNotes[0]}/{totals[0]}   HOLD {_passedNotes[1]}/{totals[1]}   SLIDE {_passedNotes[2]}/{totals[2]}   EX {_passedNotes[3]}/{totals[3]}   TOUCH {_passedNotes[4]}/{totals[4]}   BREAK {_passedNotes[5]}/{totals[5]}";
            }
            OnPropertyChanged(nameof(ChartNotes));
        }

        private void SeekChart(double seconds)
        {
            if (_chartDuration <= 0)
            {
                return;
            }
            _chartPosition = ClampChartPosition(seconds);
            _chartHasResumePosition = true;
            _chartSeekRevision++;
            if (!_chartDragging)
            {
                RecordDiagnostic(DiagnosticArea.Chart, DiagnosticAction.Seek, DiagnosticResult.Succeeded);
            }
            PublishChartIntent();
        }

        /// <summary>Commits the visible scrub position and parks playback before ownership moves to another practice view.</summary>
        private void ParkChartForNavigation()
        {
            if (_chartDragging)
            {
                _chartPosition = ClampChartPosition(_seekPreviewSeconds);
                _chartSeekRevision++;
                _chartHasResumePosition = true;
                _chartDragging = false;
            }
            _chartPlaying = false;
            _resumeChartAfterScrub = false;
        }

        /// <summary>Pauses the preview at its current position and preserves the open chart and editor.</summary>
        public void PauseChart()
        {
            if (!_chartPlaying)
            {
                return;
            }

            _chartPlaying = false;
            RecordDiagnostic(DiagnosticArea.Chart, DiagnosticAction.Pause, DiagnosticResult.Succeeded);
            PublishChartIntent();
            NotifyChartOwner();
        }

        private void ToggleChartPlayback()
        {
            if (!_chartReady || IsPracticeLocked)
            {
                return;
            }

            if (!_chartPlaying && _chartPosition >= SeekMaximumSeconds - 0.05)
            {
                _chartPosition = SeekMinimumSeconds;
                _chartSeekRevision++;
            }
            _chartPlaying = !_chartPlaying;
            RecordDiagnostic(DiagnosticArea.Chart, _chartPlaying ? DiagnosticAction.Play : DiagnosticAction.Pause, DiagnosticResult.Succeeded);
            PublishChartIntent();
            NotifyChartOwner();
        }

        private MusicTrack[] PracticeQueue(MusicTrack track, out int index)
        {
            var entries = IsRecommendationsMode && _recommendationTracks is { } recommendations
                ? recommendations.ToArray() : Tracks.ToArray();
            index = Array.FindIndex(entries, item => SamePreviewTrack(track, item));
            if (index >= 0)
            {
                return entries;
            }

            index = 0;
            return [track];
        }

        private async Task PlayPendingMusicAsync(PendingSong pending)
        {
            var entries = PracticeQueue(pending.Track, out var index);
            await _playback.SetQueueAsync(entries, index, _lifetime.Token);
            if (pending.Position > 0 && pending.Position < pending.Duration)
            {
                await _playback.SeekAsync(TimeSpan.FromSeconds(pending.Position), pending.Track.Id, _lifetime.Token);
            }
        }

        private async Task SkipFromTransportAsync(bool previous)
        {
            if (previous && (IsChartSourceFocused || PositionSeconds >= 3))
            {
                if (IsSongChartPreviewSelected)
                {
                    _chartPlaying = true;
                    SeekChart(0);
                    NotifyChartOwner();
                }
                else if (PendingMusic is { } pending)
                {
                    await PlayPendingMusicAsync(pending with { Position = 0 });
                }
                else
                {
                    await _playback.SeekAsync(TimeSpan.Zero, _lifetime.Token);
                    if (_playback.Snapshot.State == PlaybackState.Paused)
                    {
                        await _playback.ResumeAsync(_lifetime.Token);
                    }
                }
                return;
            }
            var anchor = IsSongChartPreviewSelected ? SelectedTrack : PendingMusic?.Track;
            if (anchor is not null && !SamePreviewTrack(anchor, _playback.Queue.Current))
            {
                var entries = PracticeQueue(anchor, out var index);
                var target = index + (previous ? -1 : 1);
                if (target < 0 || target >= entries.Length)
                {
                    return;
                }

                CloseMajView();
                await _returnToMusic;
                await _playback.SetQueueAsync(entries, target, _lifetime.Token);
                return;
            }
            if (_playback.Queue.Tracks.Count == 0)
            {
                return;
            }

            CloseMajView();
            await _returnToMusic;
            if (previous)
            {
                await _playback.PreviousAsync(_lifetime.Token);
            }
            else
            {
                await _playback.NextAsync(_lifetime.Token);
            }
        }

        private void NotifyChartOwner()
        {
            OnPropertyChanged(nameof(TransportTrack));
            OnPropertyChanged(nameof(TransportTitle));
            OnPropertyChanged(nameof(TransportButtonText));
            OnPropertyChanged(nameof(IsPlaying));
            NotifyTimeline();
            TogglePlayPauseCommand?.NotifyCanExecuteChanged();
            PreviousCommand?.NotifyCanExecuteChanged();
            NextCommand?.NotifyCanExecuteChanged();
        }
    }
}
