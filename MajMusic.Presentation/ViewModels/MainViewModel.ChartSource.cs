#nullable enable

using System.Diagnostics;
using MajMusic.Core.Abstractions;
using MajMusic.Core.Models;
using MajMusic.Core.Playback;
using MajMusic.Presentation.Commands;
using MajMusic.Presentation.Diagnostics;

namespace MajMusic.Presentation.ViewModels
{
    public sealed partial class MainViewModel
    {
        private static readonly TimeSpan ChartSourceEditDelay = TimeSpan.FromMilliseconds(120);
        private ChartPreviewAssets? _originalChartSource;
        private ChartPreviewAssets? _draftChartMedia;
        private MusicTrack? _newChartTransportTrack;
        private SimaiSourceDocument? _chartSourceDocument;
        private SimaiSourceNote? _chartSourceActiveNote;
        private int? _chartSourceActiveLine;
        private string _chartSourceDraftText = string.Empty;
        private string _chartSourceCopyName = string.Empty;
        private string _chartSourceStatus = string.Empty;
        private bool _isChartSourceEditing, _isChartSourceSaving, _isChartSourceCreating, _usingNewChartAudio;
        private int _chartSourceVersion, _nextDraftRevision, _previewDraftRevision;
        private int _originalSourceDifficulty;
        private double _originalSourcePosition;
        private string? _displayedChartSourceText;
        private CancellationTokenSource? _chartSourceEditWork;
        private Task _chartSourcePreviewUpdate = Task.CompletedTask;

        /// <summary>Gets the complete source document, including all difficulties and metadata.</summary>
        public SimaiSourceDocument? ChartSourceDocument
        {
            get => _chartSourceDocument;
            private set
            {
                SetField(ref _chartSourceDocument, value);
                UpdateChartSourceCursor();
            }
        }

        /// <summary>Gets the zero-based source line under the current chart clock.</summary>
        public int? ChartSourceActiveLine => _chartSourceActiveLine;

        /// <summary>Gets the note or chord range under the current chart clock.</summary>
        public SimaiSourceNote? ChartSourceActiveNote => _chartSourceActiveNote;

        /// <summary>Gets the source editor's current status or line diagnostic.</summary>
        public string ChartSourceStatus
        {
            get => _chartSourceStatus;
            private set => SetField(ref _chartSourceStatus, value);
        }

        /// <summary>Gets whether the source editor is showing a working copy.</summary>
        public bool IsChartSourceEditing => _isChartSourceEditing;

        /// <summary>Gets whether copy creation is in progress.</summary>
        public bool IsChartSourceSaving => _isChartSourceSaving;

        /// <summary>Gets whether the displayed source can enter edit mode.</summary>
        public bool CanEditChartSource => CanCreateChartSource && !IsChartSourceEditing && _originalChartSource is not null;

        /// <summary>Gets whether the current preview pane accepts a new chart audio file.</summary>
        public bool CanCreateChartSource => IsSongChartPreviewSelected && ChartDraftWorkspaceAvailable;

        /// <summary>Gets whether the empty desktop inspector can open a new chart.</summary>
        public bool CanStartChartSource => SelectedTrack is null && !IsSongDetailsExpanded && ChartDraftWorkspaceAvailable;

        private bool ChartDraftWorkspaceAvailable => !_isDisposing && !_isChartSourceSaving
            && !_isChartSourceCreating && _workspace is IChartDraftWorkspace;

        /// <summary>Gets or sets the whole uncommitted maidata text.</summary>
        public string ChartSourceDraftText
        {
            get => _chartSourceDraftText;
            set
            {
                if (IsChartSourceEditing && !_isChartSourceSaving && SetField(ref _chartSourceDraftText, value ?? string.Empty))
                {
                    QueueChartSourcePreview();
                }
            }
        }

        /// <summary>Gets or sets the optional folder name of the saved copy.</summary>
        public string ChartSourceCopyName
        {
            get => _chartSourceCopyName;
            set => SetField(ref _chartSourceCopyName, value ?? string.Empty);
        }

        /// <summary>Gets the action starting a working copy of the currently inspected chart.</summary>
        public AsyncCommand BeginChartSourceEditCommand { get; private set; } = null!;

        /// <summary>Gets the action saving the whole working copy as a local song.</summary>
        public AsyncCommand SaveChartSourceCopyCommand { get; private set; } = null!;

        /// <summary>Gets the action discarding the draft and restoring its original preview.</summary>
        public AsyncCommand CancelChartSourceEditCommand { get; private set; } = null!;

        private void InitializeChartSource()
        {
            InitializeChartFocus();
            BeginChartSourceEditCommand = new AsyncCommand(() =>
            {
                BeginChartSourceEdit(_originalChartSource!);
                return Task.CompletedTask;
            }, ReportChartSourceError, () => CanEditChartSource);
            SaveChartSourceCopyCommand = new AsyncCommand(() => RunTrackedAsync(SaveChartSourceCopyAsync), ReportChartSourceError,
                () => IsChartSourceEditing && CanCreateChartSource);
            CancelChartSourceEditCommand = new AsyncCommand(() => RunTrackedAsync(CancelChartSourceEditAsync), ReportChartSourceError,
                () => IsChartSourceEditing && CanCreateChartSource);
            TimelineCursor.PropertyChanged += (_, _) => UpdateChartSourceCursor();
        }

        private void NotifyChartSourceCommands()
        {
            OnPropertyChanged(nameof(CanEditChartSource));
            OnPropertyChanged(nameof(CanCreateChartSource));
            OnPropertyChanged(nameof(CanStartChartSource));
            BeginChartSourceEditCommand.NotifyCanExecuteChanged();
            SaveChartSourceCopyCommand.NotifyCanExecuteChanged();
            CancelChartSourceEditCommand.NotifyCanExecuteChanged();
            ToggleChartSourceFocusCommand.NotifyCanExecuteChanged();
        }

        private void BeginChartSourceEdit(ChartPreviewAssets assets)
        {
            ResetChartSourceFocus(reload: true);
            _chartSourceVersion++;
            ChartSourceCaretOffset = null;
            _draftChartMedia = assets;
            SetField(ref _chartSourceDraftText, assets.ChartText, nameof(ChartSourceDraftText));
            SetField(ref _isChartSourceEditing, true, nameof(IsChartSourceEditing));
            ChartSourceCopyName = string.Empty;
            ChartSourceStatus = string.Empty;
            NotifyChartSourceCommands();
            RecordDiagnostic(DiagnosticArea.Chart, DiagnosticAction.EditChart, DiagnosticResult.Started, value: SelectedMajViewDifficulty);
        }

        /// <summary>Opens a starter source using audio selected through the platform file picker.</summary>
        /// <param name="audioPath">An audio file or an authorized document reference.</param>
        /// <returns>A task representing the prepared editor preview.</returns>
        public Task CreateBlankChartAsync(string audioPath) => OpenNewChartSourceAsync(audioPath, null);

        private Task OpenNewChartSourceAsync(string audioPath, NewChartBuffer? parked) => RunTrackedAsync(async () =>
        {
            const string preparing = "正在准备新谱面";
            var fromLibrary = CanStartChartSource;
            if ((!CanCreateChartSource && !fromLibrary) || IsChartSourceEditing || _workspace is not IChartDraftWorkspace drafts)
            {
                return;
            }

            var owner = _chartSourceVersion;
            var token = _lifetime.Token;
            var startedAt = Stopwatch.GetTimestamp();
            var outcome = DiagnosticResult.Canceled;
            RecordDiagnostic(DiagnosticArea.Chart, DiagnosticAction.CreateChart, DiagnosticResult.Started);
            _isChartSourceCreating = true;
            NotifyChartSourceCommands();
            _majViewOpening?.Cancel();
            if (fromLibrary)
            {
                Status = preparing;
            }
            else
            {
                ChartSourceStatus = preparing;
            }
            IMajViewPreviewSession? session = null;
            try
            {
                if (_playback.Snapshot.State is PlaybackState.Playing or PlaybackState.Loading)
                {
                    await _playback.PauseAsync(token);
                }
                var assets = parked?.Assets ?? await drafts.CreateBlankChartAsync(audioPath, cancellationToken: token);
                var document = await ParseChartSourceAsync(assets.ChartText, token);
                session = await drafts.CreateDraftMajViewPreviewAsync(assets, assets.ChartText, token);
                (session as global::MajMusicView.MajMusicPreviewSession)?.UseSource(document);
                if (owner != _chartSourceVersion || (!fromLibrary && !IsSongChartPreviewSelected) || _isDisposing)
                {
                    return;
                }

                _originalSourceDifficulty = SelectedMajViewDifficulty;
                _originalSourcePosition = PositionSeconds;
                _usingNewChartAudio = true;
                var title = document.Lines.Select(line => line.Text.Trim()).FirstOrDefault(line => line.StartsWith("&title=", StringComparison.OrdinalIgnoreCase));
                _newChartTransportTrack = new MusicTrack
                {
                    Id = "draft:chart-source",
                    Title = title is null ? "新建谱面" : title[7..],
                    Audio = new MediaResource { LocalPath = assets.AudioPath }
                };
                _chartTrack = null;
                _chartPosition = _chartDuration = 0;
                _chartHasResumePosition = false;
                BeginChartSourceEdit(assets);
                if (parked is not null)
                {
                    RestoreEditBuffer(parked.Edit);
                    _parkedNewChart = null;
                    OnPropertyChanged(nameof(NewChartActionText));
                }
                ChartSourceDocument = document;
                _displayedChartSourceText = assets.ChartText;
                _previewDraftRevision = 0;
                if (fromLibrary)
                {
                    Status = string.Empty;
                    IsSongChartPreviewSelected = true;
                    IsSongDetailsExpanded = true;
                }
                var difficulty = parked is { Difficulty: > 0 } ? parked.Difficulty : assets.Difficulties[0].Number;
                var replace = ReplaceChartSourceSessionAsync(session, difficulty, assets.Difficulties);
                session = null;
                await replace;
                if (parked is not null)
                {
                    QueueChartSourcePreview();
                }
                outcome = DiagnosticResult.Succeeded;
            }
            catch (OperationCanceledException) when (_isDisposing || owner != _chartSourceVersion || !IsSongChartPreviewSelected)
            {
            }
            catch (Exception exception)
            {
                outcome = DiagnosticResult.Failed;
                if (fromLibrary && !IsSongDetailsExpanded && owner == _chartSourceVersion)
                {
                    ReportError(exception);
                }
                else if (owner == _chartSourceVersion)
                {
                    ReportChartSourceError(exception);
                }
            }
            finally
            {
                RecordDiagnostic(DiagnosticArea.Chart, DiagnosticAction.CreateChart, outcome,
                    elapsedMilliseconds: (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
                if (session is not null)
                {
                    await session.DisposeAsync();
                }
                if (fromLibrary && Status == preparing)
                {
                    Status = string.Empty;
                }
                if (ChartSourceStatus == preparing)
                {
                    ChartSourceStatus = string.Empty;
                }
                _isChartSourceCreating = false;
                NotifyChartSourceCommands();
            }
        });

        private void QueueChartSourcePreview()
        {
            _chartSourceEditWork?.Cancel();
            var text = ChartSourceDraftText;
            ChartSourceStatus = string.Empty;
            UpdateChartSourceCursor();
            if (!IsSongChartPreviewSelected || !IsChartSourceEditing || _draftChartMedia is not { } assets
                || _majViewSession is not { } session || _workspace is not IChartDraftWorkspace workspace)
            {
                return;
            }

            var work = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            _chartSourceEditWork = work;
            _chartSourcePreviewUpdate = RunTrackedAsync(async () =>
            {
                using (work)
                {
                    long? startedAt = null;
                    var outcome = DiagnosticResult.Canceled;
                    try
                    {
                        await Task.Delay(ChartSourceEditDelay, work.Token);
                        startedAt = Stopwatch.GetTimestamp();
                        RecordDiagnostic(DiagnosticArea.Chart, DiagnosticAction.ApplyChartDraft, DiagnosticResult.Started);
                        var document = await ParseChartSourceAsync(text, work.Token);
                        work.Token.ThrowIfCancellationRequested();
                        if (!ReferenceEquals(_majViewSession, session))
                        {
                            return;
                        }

                        ChartSourceDocument = document;
                        var edited = await Task.Run(() => workspace.PrepareChartDraft(assets, text, work.Token), work.Token);
                        work.Token.ThrowIfCancellationRequested();
                        if (!ReferenceEquals(_majViewSession, session))
                        {
                            return;
                        }

                        var difficulty = ValidateChartSource(document, edited.Difficulties, SelectedMajViewDifficulty);
                        if (!string.Equals(_displayedChartSourceText, text, StringComparison.Ordinal))
                        {
                            var revision = ++_nextDraftRevision;
                            if (!session.TryStageChartDraft(edited, revision))
                            {
                                throw new InvalidOperationException("此预览不支持应用草稿");
                            }
                            _previewDraftRevision = revision;
                            _displayedChartSourceText = text;
                            NativeChartPreview?.UseSource(document);
                            ChangeSourceDifficulties(edited.Difficulties, difficulty);
                            ChartSourceStatus = "正在应用草稿";
                            PublishMajViewAddress(refreshDraft: true);
                        }
                        else
                        {
                            UpdateChartSourceCursor();
                        }
                        outcome = DiagnosticResult.Succeeded;
                    }
                    catch (OperationCanceledException) when (work.IsCancellationRequested)
                    {
                    }
                    catch (Exception exception)
                    {
                        if (!work.IsCancellationRequested)
                        {
                            outcome = DiagnosticResult.Failed;
                            ReportChartSourceError(exception);
                        }
                    }
                    finally
                    {
                        if (startedAt is { } started)
                        {
                            RecordDiagnostic(DiagnosticArea.Chart, DiagnosticAction.ApplyChartDraft, outcome,
                                elapsedMilliseconds: (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                        }
                        if (ReferenceEquals(_chartSourceEditWork, work))
                        {
                            _chartSourceEditWork = null;
                        }
                    }
                }
            });
        }

        /// <summary>Pauses at the editor caret's note, including notes belonging to another difficulty.</summary>
        internal async Task LocateChartSourceCaretAsync(int lineIndex, int column)
        {
            var version = _chartSourceVersion;
            var text = ChartSourceDraftText;
            var update = _chartSourcePreviewUpdate;
            await update;
            if (version != _chartSourceVersion || update != _chartSourcePreviewUpdate || !IsChartSourceEditing
                || !IsSongChartPreviewSelected || !CanSeek || _isChartSourceSaving || _majViewSession is null
                || _chartSourceDocument is not { } document || document.Text != text || _displayedChartSourceText != text)
            {
                return;
            }
            foreach (var level in MajViewDifficulties)
            {
                var target = document.GetNoteAtColumn(level.Number, lineIndex, column)
                    ?? document.GetNoteAtColumn(level.Number, lineIndex, column - 1);
                if (target is not { } note)
                {
                    continue;
                }
                await SelectMajViewDifficultyAsync(level.Number);
                if (version != _chartSourceVersion || SelectedMajViewDifficulty != level.Number || !IsSongChartPreviewSelected
                    || !ReferenceEquals(document, _chartSourceDocument))
                {
                    return;
                }
                ChartSourceStatus = string.Empty;
                SeekToChartSourceNote(note);
                return;
            }
            ChartSourceStatus = "请将光标放在音符上";
        }

        private async Task SaveChartSourceCopyAsync()
        {
            if (_workspace is not IChartDraftWorkspace drafts || _draftChartMedia is not { } assets)
            {
                return;
            }

            var token = _lifetime.Token;
            var owner = _chartSourceVersion;
            var copyAssets = assets.VideoPath is null && NativeChartPreview?.ResolvedVideoPath is { } video
                ? assets with { VideoPath = video }
                : assets;
            var text = ChartSourceDraftText;
            var name = ChartSourceCopyName;
            var track = SelectedTrack;
            var wasNew = _usingNewChartAudio;
            var difficulty = SelectedMajViewDifficulty;
            var startedAt = Stopwatch.GetTimestamp();
            var outcome = DiagnosticResult.Canceled;
            RecordDiagnostic(DiagnosticArea.Chart, DiagnosticAction.SaveChart, DiagnosticResult.Started, value: difficulty);
            _chartSourceEditWork?.Cancel();
            SetField(ref _isChartSourceSaving, true, nameof(IsChartSourceSaving));
            NotifyChartSourceCommands();
            ChartSourceStatus = "正在另存谱面";
            try
            {
                var document = await ParseChartSourceAsync(text, token);
                var edited = await Task.Run(() => drafts.PrepareChartDraft(assets, text, token), token);
                foreach (var slot in edited.Difficulties)
                {
                    ValidateChartSource(document, edited.Difficulties, slot.Number);
                }
                var saved = await drafts.SaveChartCopyAsync(copyAssets, text, name, token);
                outcome = DiagnosticResult.Succeeded;
                ForgetSavedBuffer(track, assets, text, name, wasNew);
                Status = "已另存到 MaiCharts";
                if (owner == _chartSourceVersion && IsSongChartPreviewSelected)
                {
                    EndChartSourceEdit();
                    SelectedTrack = saved;
                    await EnsureMajViewDifficultiesAsync();
                    if (SamePreviewTrack(saved, SelectedTrack) && IsSongDetailsExpanded)
                    {
                        if (MajViewDifficulties.Any(item => item.Number == difficulty))
                        {
                            await SelectMajViewDifficultyAsync(difficulty);
                        }
                        else
                        {
                            await OpenDefaultMajViewAsync();
                        }
                        ChartSourceStatus = "已另存到 MaiCharts";
                    }
                }
                await ReloadLibraryCoreAsync(token, preservePage: true, manageLoading: false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                if (outcome != DiagnosticResult.Succeeded)
                {
                    outcome = DiagnosticResult.Failed;
                }
                throw;
            }
            finally
            {
                RecordDiagnostic(DiagnosticArea.Chart, DiagnosticAction.SaveChart, outcome,
                    elapsedMilliseconds: (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
                SetField(ref _isChartSourceSaving, false, nameof(IsChartSourceSaving));
                NotifyChartSourceCommands();
            }
        }

        private async Task CancelChartSourceEditAsync()
        {
            RecordDiagnostic(DiagnosticArea.Chart, DiagnosticAction.EditChart, DiagnosticResult.Canceled);
            var asset = _originalChartSource;
            var wasNew = _usingNewChartAudio;
            var reload = _previewDraftRevision != 0 || wasNew;
            var difficulty = wasNew ? _originalSourceDifficulty : SelectedMajViewDifficulty;
            EndChartSourceEdit();
            ChartSourceStatus = string.Empty;
            if (asset is null)
            {
                IsSongDetailsExpanded = false;
                return;
            }

            var owner = _chartSourceVersion;
            var document = await ParseChartSourceAsync(asset.ChartText, _lifetime.Token);
            if (owner != _chartSourceVersion || !IsSongChartPreviewSelected)
            {
                return;
            }
            ChartSourceDocument = document;
            _displayedChartSourceText = asset.ChartText;
            difficulty = asset.Difficulties.Any(item => item.Number == difficulty) ? difficulty : asset.Difficulties[^1].Number;
            if (wasNew && _workspace is IChartDraftWorkspace drafts)
            {
                var replacement = await drafts.CreateDraftMajViewPreviewAsync(asset, asset.ChartText, _lifetime.Token);
                if (owner != _chartSourceVersion || !IsSongChartPreviewSelected)
                {
                    await replacement.DisposeAsync();
                    return;
                }
                _chartTrack = SelectedTrack;
                _chartPosition = _originalSourcePosition;
                _chartDuration = SelectedTrack?.Duration?.TotalSeconds ?? 0;
                await ReplaceChartSourceSessionAsync(replacement, difficulty, asset.Difficulties);
            }
            else if (reload && _majViewSession is not null)
            {
                ChangeSourceDifficulties(asset.Difficulties, difficulty);
                PublishMajViewAddress();
            }
        }

        private async Task ReplaceChartSourceSessionAsync(IMajViewPreviewSession session, int level, IReadOnlyList<ChartPreviewDifficulty> difficulties)
        {
            var previous = _majViewSession;
            if (previous is not null)
            {
                previous.FrameReceived -= OnChartFrame;
            }
            session.FrameReceived += OnChartFrame;
            _majViewSession = session;
            _waveform = null;
            MajViewStatus = string.Empty;
            CanRetryMajView = false;
            ChangeSourceDifficulties(difficulties, level);
            PublishMajViewAddress();
            if (previous is not null)
            {
                await previous.DisposeAsync();
            }
        }

        private void ChangeSourceDifficulties(IReadOnlyList<ChartPreviewDifficulty> difficulties, int level)
        {
            _levelNotes.Clear();
            // Set the slot before notifying the tabs about the new list.
            _majViewDifficulty = level;
            MajViewDifficulties = difficulties;
            OnPropertyChanged(nameof(SelectedMajViewDifficulty));
        }

        private async Task PrepareOpenedChartSourceAsync(IMajViewPreviewSession session, CancellationToken token)
        {
            if (session.Assets is not { } assets)
            {
                return;
            }
            var native = session as global::MajMusicView.MajMusicPreviewSession;
            var cached = DrawerChartSource?.Document;
            var document = native?.SourceDocument ?? (cached?.Text == assets.ChartText ? cached : await ParseChartSourceAsync(assets.ChartText, token));
            token.ThrowIfCancellationRequested();
            native?.UseSource(document);
            if (!_usingNewChartAudio)
            {
                _originalChartSource = assets;
                if (IsChartSourceEditing)
                {
                    _draftChartMedia = assets;
                }
                else
                {
                    RestoreChartSourceEdit(assets);
                }
            }
            ChartSourceDocument = document;
            _displayedChartSourceText = assets.ChartText;
            NotifyChartSourceCommands();
        }

        private static Task<SimaiSourceDocument> ParseChartSourceAsync(string text, CancellationToken token) =>
            Task.Run(() => SimaiSourceDocument.Parse(text, token), token);

        private static int ValidateChartSource(SimaiSourceDocument document, IReadOnlyList<ChartPreviewDifficulty> difficulties, int preferred)
        {
            var difficulty = difficulties.Any(item => item.Number == preferred) ? preferred : difficulties[^1].Number;
            if (document.GetTimingError(difficulty) is { } error)
            {
                throw new InvalidDataException(error);
            }
            if (!document.HasTimedNotes(difficulty))
            {
                throw new InvalidDataException($"第 {difficulty} 个难度没有可预览的音符");
            }
            return difficulty;
        }

        private void UpdateChartSourceCursor()
        {
            int? line = null;
            SimaiSourceNote? note = null;
            if (IsSongChartPreviewSelected && _chartSourceDocument is { } document
                && string.Equals(document.Text, _displayedChartSourceText, StringComparison.Ordinal)
                && (!IsChartSourceEditing || string.Equals(document.Text, ChartSourceDraftText, StringComparison.Ordinal)))
            {
                (line, note) = document.GetActiveSourcePosition(SelectedMajViewDifficulty, TimelineCursor.Seconds);
                if (_focusedChartSource is { } focus && note is { } active && !focus.Notes.Contains(active))
                {
                    note = null;
                }
            }
            SetField(ref _chartSourceActiveLine, line, nameof(ChartSourceActiveLine));
            SetField(ref _chartSourceActiveNote, note, nameof(ChartSourceActiveNote));
        }

        private void ReportChartSourceError(Exception exception)
        {
            if (!_isDisposing)
            {
                Diagnostics?.RecordFailure(exception);
                ChartSourceStatus = exception is InvalidDataException or InvalidOperationException
                    ? exception.Message : "无法完成谱面操作";
            }
        }

        private bool RecoverChartSourcePreview()
        {
            if (_previewDraftRevision == 0 || !IsChartSourceEditing || _draftChartMedia is not { } original)
            {
                return false;
            }

            _previewDraftRevision = 0;
            _displayedChartSourceText = original.ChartText;
            var difficulty = original.Difficulties.Any(item => item.Number == SelectedMajViewDifficulty)
                ? SelectedMajViewDifficulty : original.Difficulties[^1].Number;
            ChangeSourceDifficulties(original.Difficulties, difficulty);
            ChartSourceStatus = "草稿暂时无法预览，已显示初始版本";
            PublishMajViewAddress();
            return true;
        }

        private void EndChartSourceEdit()
        {
            _chartSourceVersion++;
            _chartSourceEditWork?.Cancel();
            _draftChartMedia = null;
            _newChartTransportTrack = null;
            _previewDraftRevision = 0;
            _usingNewChartAudio = false;
            SetField(ref _isChartSourceEditing, false, nameof(IsChartSourceEditing));
            SetField(ref _chartSourceDraftText, string.Empty, nameof(ChartSourceDraftText));
            ChartSourceCopyName = string.Empty;
            NotifyChartSourceCommands();
        }
    }
}
