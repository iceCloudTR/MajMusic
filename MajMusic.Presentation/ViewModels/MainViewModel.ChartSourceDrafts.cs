#nullable enable

using MajMusic.Core.Models;

namespace MajMusic.Presentation.ViewModels
{
    public sealed partial class MainViewModel
    {
        private sealed record EditBuffer(string Text, string Name, double Position, int? CaretOffset);
        private sealed record NewChartBuffer(ChartPreviewAssets Assets, EditBuffer Edit, int Difficulty);
        private readonly record struct EditKey(string Id, string Source, string? Endpoint, string? Revision)
        {
            internal static EditKey From(MusicTrack track) => new(track.Id, track.SourceId, track.EndpointId, track.Revision);
        }

        private readonly Dictionary<EditKey, EditBuffer> _parkedChartEdits = new();
        private NewChartBuffer? _parkedNewChart;
        internal int? ChartSourceCaretOffset { get; set; }

        /// <summary>Gets the library action for starting a chart or returning to the unfinished chart.</summary>
        public string NewChartActionText => _parkedNewChart is null ? "＋ 新建谱面" : "继续编辑新谱面";

        private void ParkChartSourceEdit(MusicTrack? track)
        {
            if (!IsChartSourceEditing || _draftChartMedia is not { } media)
            {
                return;
            }
            var edit = new EditBuffer(ChartSourceDraftText, ChartSourceCopyName, _chartPosition, ChartSourceCaretOffset);
            if (_usingNewChartAudio)
            {
                _parkedNewChart = new(media, edit, SelectedMajViewDifficulty);
                OnPropertyChanged(nameof(NewChartActionText));
            }
            else if (track is not null && (edit.Text != media.ChartText || edit.Name.Length > 0))
            {
                _parkedChartEdits[EditKey.From(track)] = edit;
            }
        }

        private void RestoreChartSourceEdit(ChartPreviewAssets media)
        {
            if (SelectedTrack is { } track && !IsChartSourceEditing && _parkedChartEdits.Remove(EditKey.From(track), out var edit))
            {
                BeginChartSourceEdit(media);
                RestoreEditBuffer(edit);
            }
        }

        private void RestoreEditBuffer(EditBuffer edit)
        {
            SetField(ref _chartSourceDraftText, edit.Text, nameof(ChartSourceDraftText));
            ChartSourceCopyName = edit.Name;
            _chartPosition = edit.Position;
            _chartHasResumePosition = true;
            ChartSourceCaretOffset = edit.CaretOffset;
            OnPropertyChanged(nameof(ChartSourceCaretOffset));
        }

        internal async Task<bool> ResumeNewChartSourceAsync()
        {
            if (_parkedNewChart is not { } draft)
            {
                return false;
            }
            await OpenNewChartSourceAsync(draft.Assets.AudioPath, draft);
            return true;
        }

        private void ForgetSavedBuffer(MusicTrack? track, ChartPreviewAssets media, string text, string name, bool wasNew)
        {
            if (wasNew && _parkedNewChart is { } draft && draft.Assets == media && draft.Edit.Text == text && draft.Edit.Name == name)
            {
                _parkedNewChart = null;
                OnPropertyChanged(nameof(NewChartActionText));
            }
            else if (!wasNew && track is not null && _parkedChartEdits.TryGetValue(EditKey.From(track), out var edit)
                && edit.Text == text && edit.Name == name)
            {
                _parkedChartEdits.Remove(EditKey.From(track));
            }
        }
    }
}
