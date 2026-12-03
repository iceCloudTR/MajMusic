#nullable enable

using System.Collections.Immutable;
using MajMusic.Core.Models;
using MajMusic.Presentation.Commands;

namespace MajMusic.Presentation.ViewModels
{
    public sealed partial class MainViewModel
    {
        private const double FocusPaddingSeconds = 1;
        private ImmutableHashSet<SimaiSourceNote> _selectedChartSourceNotes = ImmutableHashSet<SimaiSourceNote>.Empty;
        private ChartSourceFocus? _focusedChartSource;
        private CancellationTokenSource? _chartFocusWork;

        /// <summary>Gets the note groups selected in the currently displayed source.</summary>
        public IReadOnlySet<SimaiSourceNote> SelectedChartSourceNotes => _selectedChartSourceNotes;

        /// <summary>Gets whether the preview is rendering the selected note groups in isolation.</summary>
        public bool IsChartSourceFocused => _focusedChartSource is not null;

        /// <summary>Gets the action that opens or closes the isolated chart preview.</summary>
        public AsyncCommand ToggleChartSourceFocusCommand { get; private set; } = null!;

        /// <summary>Gets the beginning of the displayed seek range in absolute song seconds.</summary>
        public double SeekMinimumSeconds => _focusedChartSource is { } focus
            ? Math.Max(0, AudioTimeAtChartNote(focus.FirstSeconds) - FocusPaddingSeconds) : 0;

        /// <summary>Gets the end of the displayed seek range in absolute song seconds.</summary>
        public double SeekMaximumSeconds => _focusedChartSource is { } focus
            ? Math.Min(DurationSeconds, AudioTimeAtChartNote(focus.LastSeconds) + FocusPaddingSeconds) : DurationSeconds;

        /// <summary>Gets the label for the end of the seek range.</summary>
        public string SeekMaximumText => IsChartSourceFocused ? FormatTime(TimeSpan.FromSeconds(SeekMaximumSeconds)) : DurationText;

        private bool CanSelectChartSourceNote => !_isDisposing && IsSongChartPreviewSelected && !IsChartSourceEditing
            && CanSeek && _majViewSession?.Assets is not null && _chartSourceDocument is not null;

        private void InitializeChartFocus()
        {
            ToggleChartSourceFocusCommand = new AsyncCommand(() =>
            {
                if (IsChartSourceFocused || _chartFocusWork is not null)
                {
                    ResetChartSourceFocus(reload: true, clearSelection: false);
                    return Task.CompletedTask;
                }
                return RunTrackedAsync(() => ApplyChartSourceFocusAsync());
            }, ReportChartSourceError, () => CanSelectChartSourceNote && _selectedChartSourceNotes.Count > 0);
        }

        /// <summary>Selects a source token and parks the preview at its judgement time.</summary>
        /// <param name="note">The exact note group in the current difficulty.</param>
        /// <param name="additive">Whether to toggle this group in the current selection.</param>
        internal void SelectChartSourceNote(SimaiSourceNote note, bool additive)
        {
            if (!CanSelectChartSourceNote || _chartSourceDocument!.GetNoteAtColumn(SelectedMajViewDifficulty, note.LineIndex, note.Start) != note)
            {
                return;
            }

            var removed = additive && _selectedChartSourceNotes.Contains(note);
            var alreadySelected = !additive && _selectedChartSourceNotes.Count == 1 && _selectedChartSourceNotes.Contains(note);
            var selection = _selectedChartSourceNotes;
            if (additive)
            {
                selection = removed ? selection.Remove(note) : selection.Add(note);
            }
            else if (!alreadySelected)
            {
                selection = ImmutableHashSet.Create(note);
            }
            SetSelectedChartSourceNotes(selection);

            if (IsChartSourceFocused || _chartFocusWork is not null)
            {
                if (_selectedChartSourceNotes.Count == 0)
                {
                    ResetChartSourceFocus(reload: true, clearSelection: false);
                }
                else if (alreadySelected && _chartFocusWork is null)
                {
                    SeekToChartSourceNote(note);
                }
                else
                {
                    _ = RunTrackedAsync(() => ApplyChartSourceFocusAsync(removed ? null : note));
                }
                return;
            }
            if (!removed)
            {
                SeekToChartSourceNote(note);
            }
        }

        private void SeekToChartSourceNote(SimaiSourceNote note)
        {
            ParkChartForNavigation();
            SeekChart(note.Seconds);
            NotifyChartOwner();
        }

        private async Task ApplyChartSourceFocusAsync(SimaiSourceNote? seek = null)
        {
            if (_majViewSession is not { Assets: { } assets } session || _chartSourceDocument is not { } document)
            {
                return;
            }

            _chartFocusWork?.Cancel();
            using var work = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            _chartFocusWork = work;
            var difficulty = SelectedMajViewDifficulty;
            var selection = _selectedChartSourceNotes;
            try
            {
                var filtered = await Task.Run(() =>
                (
                    Text: document.CreateFocusedText(difficulty, selection, work.Token),
                    First: selection.Min(note => note.Seconds),
                    Last: selection.Max(note => document.GetNoteEndSeconds(difficulty, note))
                ), work.Token);
                work.Token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(session, _majViewSession) || !ReferenceEquals(document, _chartSourceDocument)
                    || SelectedMajViewDifficulty != difficulty || !CanSelectChartSourceNote)
                {
                    return;
                }
                var revision = ++_nextDraftRevision;
                if (!session.TryStageChartDraft(assets with { ChartText = filtered.Text, Difficulties = MajViewDifficulties }, revision))
                {
                    throw new InvalidOperationException("无法在当前预览中聚焦谱面");
                }

                _focusedChartSource = new ChartSourceFocus(revision, selection, filtered.First, filtered.Last);
                if (seek is not null || _chartDragging)
                {
                    ParkChartForNavigation();
                }
                _chartPosition = ClampChartPosition(seek?.Seconds ?? _chartPosition);
                _chartHasResumePosition = true;
                ChartSourceStatus = string.Empty;
                OnPropertyChanged(nameof(IsChartSourceFocused));
                PublishMajViewAddress(refreshDraft: true);
            }
            catch (OperationCanceledException) when (work.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                if (!work.IsCancellationRequested)
                {
                    if (_focusedChartSource is { } previous)
                    {
                        SetSelectedChartSourceNotes(previous.Notes);
                    }
                    if (exception is ArgumentException)
                    {
                        ChartSourceStatus = "无法定位选中的谱面语法块";
                    }
                    else
                    {
                        ReportChartSourceError(exception);
                    }
                }
            }
            finally
            {
                if (ReferenceEquals(_chartFocusWork, work))
                {
                    _chartFocusWork = null;
                }
            }
        }

        private void ResetChartSourceFocus(bool reload = false, bool clearSelection = true)
        {
            _chartFocusWork?.Cancel();
            _chartFocusWork = null;
            if (clearSelection)
            {
                SetSelectedChartSourceNotes(ImmutableHashSet<SimaiSourceNote>.Empty);
            }
            if (_focusedChartSource is null)
            {
                return;
            }

            if (reload && _chartDragging)
            {
                ParkChartForNavigation();
            }
            _focusedChartSource = null;
            // Staging a focus mask uses the same session slot as edits, so re-stage the full working source if needed.
            if (_previewDraftRevision > 0 && _majViewSession is { Assets: { } assets } session && _displayedChartSourceText is { } fullText)
            {
                var revision = ++_nextDraftRevision;
                _previewDraftRevision = session.TryStageChartDraft(assets with { ChartText = fullText, Difficulties = MajViewDifficulties }, revision)
                    ? revision : 0;
            }
            OnPropertyChanged(nameof(IsChartSourceFocused));
            if (reload && _majViewSession is not null)
            {
                PublishMajViewAddress(refreshDraft: true);
            }
        }

        private void SetSelectedChartSourceNotes(ImmutableHashSet<SimaiSourceNote> notes)
        {
            if (SetField(ref _selectedChartSourceNotes, notes, nameof(SelectedChartSourceNotes)))
            {
                ToggleChartSourceFocusCommand.NotifyCanExecuteChanged();
            }
        }

        private double AudioTimeAtChartNote(double chartSeconds) => Math.Clamp(chartSeconds, 0, _chartDuration);

        private double ClampChartPosition(double seconds) => Math.Clamp(seconds, SeekMinimumSeconds, SeekMaximumSeconds);

        private sealed record ChartSourceFocus(int Revision, ImmutableHashSet<SimaiSourceNote> Notes, double FirstSeconds, double LastSeconds);
    }
}
