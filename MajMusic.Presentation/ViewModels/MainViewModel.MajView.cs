#nullable enable

using System.Diagnostics;
using MajMusic.Core.Abstractions;
using MajMusic.Core.Models;
using MajMusic.Core.Playback;
using MajMusic.Presentation.Diagnostics;

namespace MajMusic.Presentation.ViewModels
{
    public sealed partial class MainViewModel
    {
        internal global::MajMusicView.MajMusicPreviewSession? NativeChartPreview =>
            _majViewSession as global::MajMusicView.MajMusicPreviewSession;
        internal IMajViewPreviewSession? ActiveChartSession => _majViewSession;
        private CancellationTokenSource? _majViewOpening;
        private CancellationTokenSource? _majViewLookupCancellation;
        private Task _majViewLookup = Task.CompletedTask;
        private bool _majViewDifficultiesRead;
        private IMajViewPreviewSession? _majViewSession;
        private long? _diagnosticPreviewOpenAt;
        private Uri? _majViewAddress;
        private int _majViewDifficulty;
        private int _majViewDirection = 1;
        private bool _showPreviewVideo = true;
        private bool _canRetryMajView;
        private string _majViewStatus = string.Empty;
        private IReadOnlyList<ChartPreviewDifficulty> _majViewDifficulties = [];

        /// <summary>Gets or sets whether prepared preview sessions include background video.</summary>
        public bool ShowPreviewVideo
        {
            get => _showPreviewVideo;
            set
            {
                if (SetField(ref _showPreviewVideo, value))
                {
                    UpdateDrawerVideo();
                    if (!value)
                    {
                        _ = ReleaseDrawerVideoAsync();
                    }
                }
            }
        }

        /// <summary>Gets the original playable difficulty slots in their display order.</summary>
        public IReadOnlyList<ChartPreviewDifficulty> MajViewDifficulties
        {
            get => _majViewDifficulties;
            private set => SetField(ref _majViewDifficulties, value);
        }

        /// <summary>Gets the selected one-based slot, or zero outside the preview.</summary>
        public int SelectedMajViewDifficulty
        {
            get => _majViewDifficulty;
            private set => SetField(ref _majViewDifficulty, value);
        }

        /// <summary>Gets the current session address with the selected difficulty.</summary>
        public Uri? MajViewAddress => _majViewAddress;

        /// <summary>Gets the current inline preview status.</summary>
        public string MajViewStatus
        {
            get => _majViewStatus;
            private set => SetField(ref _majViewStatus, value);
        }

        /// <summary>Gets whether a failed, explicit preview request can be retried.</summary>
        public bool CanRetryMajView
        {
            get => _canRetryMajView;
            private set => SetField(ref _canRetryMajView, value);
        }

        /// <summary>Lets the playfield and timing reader capture their displayed difficulty before switching slots.</summary>
        internal event Action<bool>? ChartDifficultyChanging;

        /// <summary>Chooses a real chart slot and prepares it without starting its playback.</summary>
        /// <param name="number">The one-based slot from the difficulty tabs.</param>
        /// <returns>A task representing the updated inline preview.</returns>
        public Task SelectMajViewDifficultyAsync(int number)
        {
            if (_isDisposing || !MajViewDifficulties.Any(item => item.Number == number))
            {
                return Task.CompletedTask;
            }
            var previous = SelectedMajViewDifficulty;
            if (previous == number && _majViewSession is not null && IsSongChartPreviewSelected)
            {
                return Task.CompletedTask;
            }
            if (previous > 0 && previous != number)
            {
                if (IsSongChartPreviewSelected && IsSongDetailsExpanded)
                {
                    ChartDifficultyChanging?.Invoke(number > previous);
                }
                ResetChartSourceFocus();
                ParkChartForNavigation();
            }
            _majViewDifficulty = number;
            if (previous != number)
            {
                _majViewDirection = previous > number ? -1 : 1;
            }
            IsSongChartPreviewSelected = true;
            if (previous != number)
            {
                OnPropertyChanged(nameof(SelectedMajViewDifficulty));
                RecordDiagnostic(DiagnosticArea.Chart, DiagnosticAction.ChangeDifficulty, DiagnosticResult.Succeeded, value: number);
            }
            CanRetryMajView = false;
            if (_majViewSession is { } current)
            {
                ResetChartLoadDelay();
                return RunTrackedAsync(async () =>
                {
                    try
                    {
                        await WaitForChartLoadAsync();
                        if (ReferenceEquals(current, _majViewSession) && IsSongChartPreviewSelected &&
                            SelectedMajViewDifficulty == number && !_isDisposing)
                        {
                            PublishMajViewAddress();
                        }
                    }
                    catch (OperationCanceledException) { }
                });
            }
            return OpenMajViewAsync();
        }

        internal Task OpenDefaultMajViewAsync()
        {
            var original = SelectedTrack;
            IsSongChartPreviewSelected = true;
            IsSongDetailsExpanded = true;
            var revision = _chartLoadRevision;
            return RunTrackedAsync(async () =>
            {
                if (SelectedMajViewDifficulty > 0)
                {
                    await SelectMajViewDifficultyAsync(SelectedMajViewDifficulty);
                    return;
                }
                CanRetryMajView = false;
                MajViewStatus = "正在读取难度";
                await EnsureMajViewDifficultiesAsync();
                if (revision != _chartLoadRevision || !IsSongDetailsExpanded || !IsSongChartPreviewSelected || !SamePreviewTrack(original, SelectedTrack)
                    || SelectedMajViewDifficulty != 0 || _majViewLookupCancellation is not null || _isDisposing)
                {
                    return;
                }
                if (MajViewDifficulties.LastOrDefault() is { } difficulty)
                {
                    await SelectMajViewDifficultyAsync(difficulty.Number);
                }
                else
                {
                    CanRetryMajView = !_majViewDifficultiesRead && _workspace is IChartPreviewWorkspace;
                    MajViewStatus = CanRetryMajView ? "无法读取谱面难度" : "没有可预览的难度";
                }
            });
        }

        internal Task EnsureMajViewDifficultiesAsync()
        {
            if (_majViewDifficultiesRead || !IsSongDetailsExpanded || _isDisposing
                || SelectedTrack is not { } track || _workspace is not IChartPreviewWorkspace source)
            {
                return Task.CompletedTask;
            }
            if (_majViewLookupCancellation is { IsCancellationRequested: false })
            {
                return _majViewLookup;
            }
            var lookup = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            _majViewLookupCancellation = lookup;
            var startedAt = Stopwatch.GetTimestamp();
            RecordDiagnostic(DiagnosticArea.Chart, DiagnosticAction.LoadDifficulties, DiagnosticResult.Started);
            _majViewLookup = RunTrackedAsync(async () =>
            {
                using (lookup)
                {
                    var outcome = DiagnosticResult.Canceled;
                    int? count = null;
                    try
                    {
                        await WaitForChartLoadAsync(lookup.Token);
                        lookup.Token.ThrowIfCancellationRequested();
                        if (IsSongChartPreviewSelected)
                        {
                            if (_drawerVideoAllowed is not null)
                            {
                                BeginDrawerPreview();
                            }
                            else
                            {
                                StartPreparedNativePreview(track);
                            }
                        }
                        var drawer = _nativePreparation is { ForDrawer: true } preparation
                            ? await preparation.Loading.WaitAsync(lookup.Token) : null;
                        var levels = drawer?.Assets?.Difficulties ?? await source.GetChartPreviewDifficultiesAsync(track, lookup.Token);
                        lookup.Token.ThrowIfCancellationRequested();
                        _majViewDifficultiesRead = true;
                        MajViewDifficulties = levels.Where(item => item.Number is >= 1 and <= 7)
                            .DistinctBy(item => item.Number).OrderBy(item => item.Number).ToArray();
                        count = MajViewDifficulties.Count;
                        outcome = DiagnosticResult.Succeeded;
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    catch (Exception exception)
                    {
                        if (!lookup.IsCancellationRequested)
                        {
                            _majViewDifficultiesRead = false;
                            outcome = DiagnosticResult.Failed;
                            Diagnostics?.RecordFailure(exception);
                        }
                    }
                    finally
                    {
                        RecordDiagnostic(DiagnosticArea.Chart, DiagnosticAction.LoadDifficulties, outcome,
                            elapsedMilliseconds: (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds, value: count);
                        if (ReferenceEquals(_majViewLookupCancellation, lookup))
                        {
                            _majViewLookupCancellation = null;
                        }
                    }
                }
            });
            return _majViewLookup;
        }

        private Task OpenMajViewAsync()
        {
            return RunTrackedAsync(async () =>
            {
                var track = SelectedTrack;
                var starter = _usingNewChartAudio ? _draftChartMedia : null;
                if (_majViewOpening is { IsCancellationRequested: false } || (track is null && starter is null)
                    || _workspace is not IMajViewPreviewHost host)
                {
                    return;
                }
                using var opening = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                _majViewOpening = opening;
                var startedAt = Stopwatch.GetTimestamp();
                RecordDiagnostic(DiagnosticArea.Chart, DiagnosticAction.OpenPreview, DiagnosticResult.Started, value: SelectedMajViewDifficulty);
                var drawer = DrawerPreviewSession;
                IMajViewPreviewSession? session = null;
                try
                {
                    MajViewStatus = "正在准备谱面";
                    await WaitForChartLoadAsync(opening.Token);
                    opening.Token.ThrowIfCancellationRequested();
                    MajViewStatus = "正在加载谱面";
                    if (_playback.Snapshot.State is PlaybackState.Playing or PlaybackState.Loading)
                    {
                        await _playback.PauseAsync(opening.Token);
                    }
                    opening.Token.ThrowIfCancellationRequested();
                    await _returnToMusic;
                    opening.Token.ThrowIfCancellationRequested();
                    var deferVideo = DeferDrawerVideo;
                    session = starter is not null && _workspace is IChartDraftWorkspace drafts
                        ? await drafts.CreateDraftMajViewPreviewAsync(starter, starter.ChartText, opening.Token)
                        : await TakePreparedNativePreviewAsync(opening.Token)
                            ?? await host.CreateMajViewPreviewAsync(track!, IncludeVideoInInitialPreview, opening.Token);
                    if (starter is null && session is global::MajMusicView.MajMusicPreviewSession native && (deferVideo || DeferDrawerVideo))
                    {
                        EnableDeferredVideo(native, track);
                    }
                    await PrepareOpenedChartSourceAsync(session, opening.Token);
                    opening.Token.ThrowIfCancellationRequested();
                    if (_usingNewChartAudio && session.Assets is { } newChart)
                    {
                        _chartTrack = null;
                        _chartPosition = _chartDuration = 0;
                        ChangeSourceDifficulties(newChart.Difficulties, newChart.Difficulties[0].Number);
                    }
                    session.FrameReceived += OnChartFrame;
                    _majViewSession = session;
                    _diagnosticPreviewOpenAt = startedAt;
                    UpdateDrawerVideo();
                    session = null;
                    MajViewStatus = string.Empty;
                    PublishMajViewAddress();
                    if (IsChartSourceEditing)
                    {
                        QueueChartSourcePreview();
                    }
                }
                catch (OperationCanceledException)
                {
                    RecordDiagnostic(DiagnosticArea.Chart, DiagnosticAction.OpenPreview, DiagnosticResult.Canceled,
                        elapsedMilliseconds: (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
                }
                catch (Exception exception)
                {
                    RecordDiagnostic(DiagnosticArea.Chart, DiagnosticAction.OpenPreview,
                        opening.IsCancellationRequested ? DiagnosticResult.Canceled : DiagnosticResult.Failed,
                        elapsedMilliseconds: (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
                    if (!opening.IsCancellationRequested)
                    {
                        Diagnostics?.RecordFailure(exception);
                        MajViewStatus = exception switch
                        {
                            TimeoutException => "谱面或音轨下载超时，请重试",
                            IOException or InvalidOperationException or NotSupportedException => exception.Message,
                            _ => "谱面预览加载失败"
                        };
                        CanRetryMajView = true;
                    }
                }
                finally
                {
                    if (ReferenceEquals(_majViewOpening, opening))
                    {
                        _majViewOpening = null;
                        if (ReferenceEquals(drawer, DrawerPreviewSession) || ReferenceEquals(_majViewSession, DrawerPreviewSession))
                        {
                            DrawerPreviewSession = null;
                        }
                    }
                    if (session is not null)
                    {
                        await session.DisposeAsync();
                    }
                }
            });
        }

        private void PublishMajViewAddress(bool refreshDraft = false)
        {
            _chartGeneration++;
            _chartPlaying = refreshDraft && _chartPlaying;
            _resumeChartAfterScrub = false;
            _chartReady = false;
            _chartSeekRevision++;
            _noteTimeline = IsChartSourceFocused ? null : _levelNotes.GetValueOrDefault(SelectedMajViewDifficulty);
            PublishChartIntent();
            NotifyChartOwner();
            NotifyChartAnalysis();
            var builder = new UriBuilder(_majViewSession!.Address)
            {
                Query = FormattableString.Invariant($"level={SelectedMajViewDifficulty}&direction={_majViewDirection}&g={_chartGeneration}")
            };
            var draftRevision = _focusedChartSource?.Revision ?? _previewDraftRevision;
            if (draftRevision > 0)
            {
                builder.Query += FormattableString.Invariant($"&draft={draftRevision}");
            }
            if (refreshDraft)
            {
                builder.Query += "&motion=off";
            }
            SetField(ref _majViewAddress, builder.Uri, nameof(MajViewAddress));
            if (NativeChartPreview is { MediaFailed: true })
            {
                ReportMajViewFailure(builder.Uri, "无法读取谱面或音轨，请重试");
                return;
            }
            UpdateChartSourceCursor();
        }

        /// <summary>Closes the inline preview without changing the main music queue.</summary>
        public void CloseMajView()
        {
            if (IsSongChartPreviewSelected)
            {
                IsSongChartPreviewSelected = false;
            }
            else
            {
                CancelMajView();
            }
        }

        internal void ReportMajViewFailure(Uri address, string message)
        {
            if (_majViewAddress == address)
            {
                if (!CompleteDiagnosticPreviewOpen(DiagnosticResult.Failed))
                {
                    RecordDiagnostic(DiagnosticArea.Chart, DiagnosticAction.OpenPreview, DiagnosticResult.Failed, value: SelectedMajViewDifficulty);
                }
                if (IsChartSourceFocused)
                {
                    ResetChartSourceFocus(reload: true, clearSelection: false);
                    ChartSourceStatus = "聚焦预览加载失败";
                    return;
                }
                if (RecoverChartSourcePreview())
                {
                    return;
                }
                _ = RunTrackedAsync(ReleaseMajViewSessionAsync);
                MajViewStatus = message;
                CanRetryMajView = true;
            }
        }

        private void ResetMajViewTrack(MusicTrack? previous)
        {
            _drawerInitialVisual = null;
            _drawerSourceRead?.Cancel();
            _drawerSourceRead = null;
            _drawerSourceTrack = null;
            if (DrawerChartSource is not null)
            {
                DrawerChartSource = null;
                OnPropertyChanged(nameof(DrawerChartSource));
            }
            _ = ReleaseDrawerVideoAsync();
            ParkChartSourceEdit(previous);
            EndChartSourceEdit();
            _originalChartSource = null;
            _displayedChartSourceText = null;
            ChartSourceDocument = null;
            ChartSourceStatus = string.Empty;
            CancelDifficultyLookup();
            _majViewDifficultiesRead = false;
            MajViewDifficulties = [];
            CloseMajView();
            if (IsSongDetailsExpanded)
            {
                _ = EnsureMajViewDifficultiesAsync();
            }
        }

        private void CancelMajView()
        {
            ResetChartLoadDelay();
            CancelDifficultyLookup();
            _drawerSourceRead?.Cancel();
            CancelPreparedNativePreview();
            _ = ReleaseDrawerVideoAsync();
            _chartSourceVersion++;
            _chartSourceEditWork?.Cancel();
            _previewDraftRevision = 0;
            ResetChartSourceFocus();
            _displayedChartSourceText = null;
            _majViewOpening?.Cancel();
            SelectedMajViewDifficulty = 0;
            CanRetryMajView = false;
            MajViewStatus = string.Empty;
            if (_majViewSession is not null || _chartTrack is not null)
            {
                _ = RunTrackedAsync(ReleaseMajViewSessionAsync);
            }
        }

        private Task ReleaseMajViewSessionAsync()
        {
            var previous = Interlocked.Exchange(ref _majViewSession, null);
            ResetChartSourceFocus();
            if (previous is not null)
            {
                previous.FrameReceived -= OnChartFrame;
                CompleteDiagnosticPreviewOpen(DiagnosticResult.Canceled);
                RecordDiagnostic(DiagnosticArea.Chart, DiagnosticAction.ClosePreview, DiagnosticResult.Succeeded);
            }
            var leavingChart = !IsSongChartPreviewSelected || _isDisposing;
            if (leavingChart && !_isDisposing && _chartHasResumePosition && _chartTrack is { } inspected)
            {
                var snapshot = _playback.Snapshot;
                var cursor = new PendingSong(inspected, _chartPosition, _chartDuration);
                if (snapshot.Track is null && _playback.Queue.Current is null &&
                    (_pendingSong is null ? !PreserveEmptyDrawerTransport : SamePreviewTrack(_pendingSong.Track, inspected)))
                {
                    _pendingSong = cursor;
                    OnPropertyChanged(nameof(MusicTransportTrack));
                }
                else if (snapshot.State == PlaybackState.Paused && SamePreviewTrack(inspected, snapshot.Track))
                {
                    Volatile.Write(ref _returningSong, cursor);
                    _returnToMusic = RunTransportAsync(() => RestoreSongPositionAsync(cursor));
                }
            }
            _chartGeneration++;
            _chartReady = _chartPlaying = _chartDragging = false;
            if (leavingChart)
            {
                _chartTrack = null;
                _chartDuration = _chartPosition = 0;
                _chartHasResumePosition = false;
            }
            _noteTimeline = null;
            _waveform = null;
            _levelNotes.Clear();
            IsChartFullscreen = false;
            IsPracticeLocked = false;
            SetField(ref _majViewAddress, null, nameof(MajViewAddress));
            NotifyChartOwner();
            NotifyChartAnalysis();
            return previous?.DisposeAsync().AsTask() ?? Task.CompletedTask;
        }

        /// <summary>Keeps the returning clock available to a new preview until the parked player confirms its seek.</summary>
        private async Task RestoreSongPositionAsync(PendingSong cursor)
        {
            try
            {
                await _playback.SeekAsync(TimeSpan.FromSeconds(cursor.Position), cursor.Track.Id, _lifetime.Token);
            }
            finally
            {
                _dispatch(() => CompleteReturningSong(cursor));
            }
        }

        /// <summary>Hands the returning seek directly to the confirmed cursor for the same music track.</summary>
        private void CompleteReturningSong(PendingSong cursor)
        {
            if (!ReferenceEquals(Interlocked.CompareExchange(ref _returningSong, null, cursor), cursor) || _isDisposing)
            {
                return;
            }
            var native = _playback.Snapshot;
            if (SamePreviewTrack(native.Track, cursor.Track) && SamePreviewTrack(_playbackSnapshot.Track, cursor.Track))
            {
                _playbackSnapshot = _playbackSnapshot with { Position = native.Position };
            }
            if (!IsSongChartPreviewSelected)
            {
                NotifyPositionChanged();
            }
        }

        internal static bool SamePreviewTrack(MusicTrack? first, MusicTrack? second) =>
            (first?.Id, first?.SourceId, first?.EndpointId, first?.Revision)
                == (second?.Id, second?.SourceId, second?.EndpointId, second?.Revision);

        private bool CompleteDiagnosticPreviewOpen(DiagnosticResult result)
        {
            if (_diagnosticPreviewOpenAt is not { } startedAt)
            {
                return false;
            }
            _diagnosticPreviewOpenAt = null;
            RecordDiagnostic(DiagnosticArea.Chart, DiagnosticAction.OpenPreview, result,
                elapsedMilliseconds: (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds, value: SelectedMajViewDifficulty);
            return true;
        }
    }
}
