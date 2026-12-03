#nullable enable

using System.ComponentModel;
using MajMusic.Core.Models;
using MajMusic.Core.Playback;
using MajMusic.Presentation.Commands;

namespace MajMusic.Presentation.ViewModels
{
    public sealed partial class MainViewModel
    {
        /// <summary>Gets the loaded song whose identity is still confirmed by both the visible bar and the audio backend.</summary>
        internal MusicTrack? LocatablePlaybackTrack
        {
            get
            {
                if (!_homeInitialized || _isDisposing || IsSongDetailsExpanded || IsSongChartPreviewSelected || IsChartFullscreen || IsPracticeLocked
                    || _playbackSnapshot is not { Track: { } track, State: not PlaybackState.Loading })
                {
                    return null;
                }

                var latest = _playback.Snapshot;
                return latest.State != PlaybackState.Loading && SamePreviewTrack(latest.Track, track) ? track : null;
            }
        }

        /// <summary>Checks the full playback identity again after an asynchronous read or navigation.</summary>
        internal bool StillLocating(MusicTrack target) => SamePreviewTrack(target, LocatablePlaybackTrack);

        /// <summary>Looks up a published, source-scoped card without materializing the rest of the list.</summary>
        internal int GetLocateTrackIndex(MusicTrack target)
        {
            return _presentedBrowseVersion == _homeVersion && ActiveBrowsePage.IsReady
                && _cardIndexes.TryGetValue((target.Id, target.SourceId, target.EndpointId), out var index)
                && index < Tracks.Count && SamePreviewTrack(Tracks[index], target) ? index : -1;
        }

        /// <summary>Waits for the foreground query only as long as it might still publish the requested card.</summary>
        internal async Task WaitForLocatePageAsync(MusicTrack target, CancellationToken token)
        {
            if (!IsBrowseLoading || GetLocateTrackIndex(target) >= 0)
            {
                return;
            }

            var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnPublished(object? sender, PropertyChangedEventArgs e)
            {
                if (e.PropertyName is nameof(IsBrowseLoading) or nameof(IsBrowsePlaceholderVisible) or nameof(CardTracks)
                    && (!IsBrowseLoading || GetLocateTrackIndex(target) >= 0))
                {
                    published.TrySetResult();
                }
            }

            PropertyChanged += OnPublished;
            try
            {
                await published.Task.WaitAsync(token);
            }
            finally
            {
                PropertyChanged -= OnPublished;
            }
        }

        /// <summary>Finds a cached recommendation page or confirms the full library has the song before abandoning the current filter.</summary>
        internal async Task<AsyncCommand?> FindAlternatePlaybackPageAsync(MusicTrack target, CancellationToken token)
        {
            if (IsRecommendationsMode && _attachedRecommendationOwner is not null && _attachedRecommendationOwner == CurrentRecommendationOwner()
                && _recommendationTracks is { } tracks)
            {
                var index = tracks.FindIndex(track => SamePreviewTrack(track, target));
                if (index >= 0 && index / RecommendationPageSize != _recommendationPageIndex)
                {
                    return RecommendationPages[index / RecommendationPageSize].SelectCommand;
                }
            }

            if (IsLibraryMode && _presentedBrowseVersion == _homeVersion && ActiveBrowsePage.IsReady)
            {
                return null;
            }

            var found = false;
            await RunTrackedAsync(async () =>
            {
                using var read = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
                var library = await _workspace.SearchAsync(null, read.Token).ConfigureAwait(false);
                read.Token.ThrowIfCancellationRequested();
                found = library.Any(track => SamePreviewTrack(track, target));
            });
            return found ? ShowLibraryModeCommand : null;
        }

        /// <summary>Reconciles a previously warmed library page when a fresh membership read confirmed a newer song.</summary>
        internal Task RefreshLocateLibraryAsync(CancellationToken token) => RunTrackedAsync(async () =>
        {
            using var read = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
            await ReloadLibraryCoreAsync(read.Token);
        });

        /// <summary>Reports a missing playable version without changing the inspected song or the queue.</summary>
        internal void ReportMissingPlaybackTrack(MusicTrack track)
        {
            if (!IsLibraryMode || _failedBrowseVersion != _homeVersion)
            {
                Status = $"当前曲库中找不到《{track.Title}》的播放版本";
            }
        }
    }
}
