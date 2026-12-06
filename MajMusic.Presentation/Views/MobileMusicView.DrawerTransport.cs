#nullable enable

using MajMusic.Core.Models;
using MajMusic.Presentation.ViewModels;
using global::MajMusicView;

namespace MajMusic.Presentation.Views
{
    public partial class MobileMusicView
    {
        private int _drawerDragVersion;
        private DrawerAudioPause? _drawerAudioPause;
        private MajMusicPreviewSession? _drawerPausedChart;
        private bool _resumeChartLoadAfterDrag;

        private void ResetDrawerAudio()
        {
            _drawerDragVersion++;
            _drawerAudioPause = null;
            _drawerPausedChart = null;
            _resumeChartLoadAfterDrag = false;
        }

        private void OnDrawerDragStarted()
        {
            _drawerDragVersion++;
            if (_owner is { } owner)
            {
                _resumeChartLoadAfterDrag |= owner.InterruptUnopenedChart();
                PauseDrawerAudio(owner);
            }
        }

        private void PauseDrawerAudio(MainViewModel owner)
        {
            if (owner.IsSongChartPreviewSelected && owner.IsPlaying)
            {
                _drawerPausedChart = owner.NativeChartPreview;
            }
            owner.PauseChart();
            if (owner.PlayingMusicForDrawerDrag is { } music)
            {
                _drawerAudioPause = new DrawerAudioPause(owner, music, owner.PauseMusicForDrawerDragAsync(music));
            }
        }

        private async void OnDrawerSettling()
        {
            if (_resumeChartLoadAfterDrag)
            {
                _resumeChartLoadAfterDrag = false;
                if (MobileTrackSheet.IsOpen && MobileTrackSheet.IsExpanded && _owner is { } owner)
                {
                    _ = owner.OpenDefaultMajViewAsync();
                }
            }
            if (_drawerAudioPause is null && _drawerPausedChart is null)
            {
                return;
            }
            var version = _drawerDragVersion;
            var settled = await MobileTrackSheet.SheetUpdate;
            if (!settled || !_attached || MobileTrackSheet.IsDragging || version != _drawerDragVersion)
            {
                return;
            }

            var chart = _drawerPausedChart;
            _drawerPausedChart = null;
            if (MobileTrackSheet.IsExpanded)
            {
                if (chart is not null)
                {
                    _owner?.ResumeChartAfterDrawerDrag(chart);
                }
                return;
            }
            if (_drawerAudioPause is not { } pause || !CanRestoreMusic())
            {
                return;
            }

            await pause.Completion;
            if (CanRestoreMusic())
            {
                await pause.Owner.ResumeMusicAfterDrawerDragAsync(pause.Track, CanRestoreMusic);
                if (CanRestoreMusic())
                {
                    _drawerAudioPause = null;
                }
            }

            bool CanRestoreMusic() => _attached && version == _drawerDragVersion && !MobileTrackSheet.IsDragging
                && !MobileTrackSheet.IsExpanded && ReferenceEquals(_owner, pause.Owner)
                && ReferenceEquals(pause, _drawerAudioPause);
        }

        private sealed record DrawerAudioPause(MainViewModel Owner, MusicTrack Track, Task Completion);
    }
}
