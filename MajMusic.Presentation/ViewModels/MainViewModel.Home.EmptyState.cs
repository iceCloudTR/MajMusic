#nullable enable

using System.ComponentModel;
using MajMusic.Presentation.Commands;

namespace MajMusic.Presentation.ViewModels
{
    /// <summary>Describes the next available action on a settled, empty browsing page.</summary>
    /// <param name="Title">Explains why the current page has no visible songs.</param>
    /// <param name="ActionLabel">The text shown on the action button.</param>
    /// <param name="Action">The existing home or directory command to execute.</param>
    public sealed record BrowseEmptyPrompt(string Title, string ActionLabel, AsyncCommand Action);

    public sealed partial class MainViewModel
    {
        /// <summary>The browse error currently eligible for removal from the shared status line.</summary>
        private string? _browseErrorStatus;

        /// <summary>Returns a prompt only when the active page has neither songs nor pending content.</summary>
        internal BrowseEmptyPrompt? GetBrowseEmptyPrompt()
        {
            if (IsBrowsePlaceholderVisible || HasCurrentBrowseSongs)
            {
                return null;
            }

            if (_failedBrowseVersion == _homeVersion)
            {
                return new("歌曲列表读取失败", "重试", SearchCommand);
            }

            if (IsSearching)
            {
                return new("没有找到匹配的歌曲", "清除搜索", CancelSearchCommand);
            }
            if (IsLibraryMode)
            {
                return new("曲库里还没有歌曲", "添加音乐目录", NewDirectoryCommand);
            }
            if (IsPlaylistsMode)
            {
                return new(_activePlaylistId is null ? "还没有选择歌单" : "这个歌单里还没有可显示的歌曲", "去曲库", ShowLibraryModeCommand);
            }
            if (!OnlineEnabled)
            {
                return new("当前为离线模式", "去曲库", ShowLibraryModeCommand);
            }
            if (_onlineWorkspace is null || !HasSelectedAccount || _attachedRecommendationOwner is null)
            {
                return new("登录接入点后可查看推荐", "去曲库", ShowLibraryModeCommand);
            }
            return _failedRecommendationOwner == _attachedRecommendationOwner
                ? new("推荐加载失败", "重试", RecommendationsCommand)
                : new("暂时没有推荐歌曲", "刷新推荐", RecommendationsCommand);
        }

        /// <summary>Removes the previous query from the live list, preserving the unfiltered library for the return trip.</summary>
        private void RetirePreviousSearchResults()
        {
            if (ActiveBrowsePage.IsReady || _cardIndexes.Count > 0 || VisibleTracks.Count > 0)
            {
                SaveUnfilteredLibraryPage();
                RetireActiveBrowsePage();
            }
        }

        /// <summary>Withdraws the old rows, selection actions and count before another query or account is published.</summary>
        private void RetireActiveBrowsePage()
        {
            _cardIndexes = new();
            InvalidateBrowsePage(ActiveBrowsePage);
            RefreshVisibleTracks(enrich: false);
            OnPropertyChanged(nameof(SelectedBrowseTrack));
            OnPropertyChanged(nameof(SelectedBrowseCard));
            OnPropertyChanged(nameof(BrowseSummary));
        }

        /// <summary>Publishes a local read failure only while the matching browsing intent is active.</summary>
        private void ReportBrowseReadFailure(long version, Exception error)
        {
            if (version == _homeVersion && !_isDisposing)
            {
                _failedBrowseVersion = version;
                ReportError(error);
                _browseErrorStatus = Status;
                OnPropertyChanged(nameof(IsBrowsePlaceholderVisible));
            }
        }

        /// <summary>Clears only the previous browse error, leaving unrelated playback and download feedback intact.</summary>
        private void ClearBrowseErrorStatus()
        {
            if (_browseErrorStatus is { } error && Status == error)
            {
                Status = string.Empty;
            }
            _browseErrorStatus = null;
        }

        /// <summary>Revokes the feed request immediately, including for providers that finish after going offline.</summary>
        private void OnHomeOnlinePermissionChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(OnlineEnabled) || !_homeInitialized)
            {
                return;
            }
            if (IsRecommendationsMode)
            {
                ClearBrowseErrorStatus();
            }
            if (!OnlineEnabled && _recommendationRequestCancellation is { } pending)
            {
                pending.Cancel();
                if (_recommendationRequestOwner is { } owner)
                {
                    _recommendationAttemptVersions.Remove(owner);
                }
            }
            NotifyBrowseLoadState();
        }

        /// <summary>Updates both the pending operation and its visible loading presentation.</summary>
        private void NotifyBrowseLoadState()
        {
            OnPropertyChanged(nameof(IsBrowseLoading));
            OnPropertyChanged(nameof(IsBrowsePlaceholderVisible));
        }
    }
}
