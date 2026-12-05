#nullable enable

using System.Diagnostics;
using MajMusic.Core.Abstractions;
using MajMusic.Core.Models;
using MajMusic.Presentation.Diagnostics;

namespace MajMusic.Presentation.ViewModels
{
    /// <summary>Coalesces local collection edits into observed, account-scoped cloud uploads.</summary>
    public sealed partial class MainViewModel
    {
        /// <summary>Protects the single synchronization worker's pending generation.</summary>
        private readonly object _cloudCollectionGate = new();
        /// <summary>Serializes local playlist reads while account-private snapshots are merged only at publication.</summary>
        private readonly SemaphoreSlim _playlistReloadGate = new(1, 1);
        /// <summary>Records the newest local collection snapshot requested for synchronization.</summary>
        private long _cloudCollectionVersion;
        /// <summary>Identifies the worker permitted to release synchronization ownership.</summary>
        private long _cloudCollectionWorkerId;
        /// <summary>Indicates whether a tracked worker is processing local edits.</summary>
        private bool _cloudCollectionWorkerRunning;
        /// <summary>Exposes completion of the current coalesced synchronization batch.</summary>
        private Task _cloudCollectionsUpdate = Task.CompletedTask;

        /// <summary>Gets completion of the latest observed cloud collection synchronization.</summary>
        public Task CloudCollectionsUpdate => Volatile.Read(ref _cloudCollectionsUpdate);

        /// <summary>Schedules the latest local lists after an explicit collection or account preference change.</summary>
        internal void RequestCloudCollectionSync()
        {
            if (_workspace is not ICloudCollectionWorkspace || !OnlineEnabled || !_accountSettingsLoaded
                || Volatile.Read(ref _isDisposing))
            {
                return;
            }

            long workerId;
            lock (_cloudCollectionGate)
            {
                _cloudCollectionVersion++;
                if (_cloudCollectionWorkerRunning)
                {
                    return;
                }

                _cloudCollectionWorkerRunning = true;
                workerId = ++_cloudCollectionWorkerId;
            }

            Volatile.Write(ref _cloudCollectionsUpdate, RunTrackedAsync(() => RunCloudCollectionSyncAsync(workerId)));
        }

        /// <summary>Uploads current local lists and refreshes only the still-selected successful account snapshots.</summary>
        /// <param name="workerId">The worker permitted to release the current batch.</param>
        /// <returns>A task representing all coalesced local edits and their visible cloud refresh.</returns>
        private async Task RunCloudCollectionSyncAsync(long workerId)
        {
            var attemptedVersion = 0L;
            long? started = null;
            try
            {
                await Task.Yield();
                while (OnlineEnabled && !Volatile.Read(ref _isDisposing))
                {
                    long version;
                    lock (_cloudCollectionGate)
                    {
                        version = _cloudCollectionVersion;
                    }

                    attemptedVersion = version;
                    started = Stopwatch.GetTimestamp();
                    RecordDiagnostic(DiagnosticArea.Playlist, DiagnosticAction.SynchronizeCollections, DiagnosticResult.Started);
                    var results = await ((ICloudCollectionWorkspace)_workspace).SynchronizeCloudCollectionsAsync(_lifetime.Token);
                    RecordDiagnostic(DiagnosticArea.Playlist, DiagnosticAction.SynchronizeCollections,
                        results.Any(result => !result.Succeeded) ? DiagnosticResult.Failed : DiagnosticResult.Succeeded,
                        elapsedMilliseconds: (long)Stopwatch.GetElapsedTime(started.Value).TotalMilliseconds, value: results.Count);
                    started = null;
                    _lifetime.Token.ThrowIfCancellationRequested();
                    if (!OnlineEnabled)
                    {
                        return;
                    }

                    var settings = await _workspace.LoadSettingsAsync(_lifetime.Token);
                    var refreshed = false;
                    var refreshFailed = false;
                    var syncFailed = false;
                    var syncedCollections = false;
                    foreach (var result in results)
                    {
                        if (FindAuthorizedOwner(settings, result) is not { } owner)
                        {
                            continue;
                        }

                        if (!result.Succeeded)
                        {
                            syncFailed = true;
                            continue;
                        }

                        if (!OnlineEnabled || _onlineWorkspace is null || !HasCloudSession(owner.Endpoint.Id, owner.Username))
                        {
                            continue;
                        }

                        try
                        {
                            var lists = await TraceOperationAsync(DiagnosticArea.Playlist, DiagnosticAction.RefreshPlaylists,
                                () => _onlineWorkspace.GetCloudPlaylistsAsync(owner.Endpoint, _lifetime.Token), playlists => playlists.Count);
                            var current = await _workspace.LoadSettingsAsync(_lifetime.Token);
                            if (OnlineEnabled && FindAuthorizedOwner(current, result) is { } latest
                                && latest.Endpoint.BaseUri == owner.Endpoint.BaseUri && latest.Username == owner.Username
                                && HasCloudSession(owner.Endpoint.Id, owner.Username))
                            {
                                _cloudPlaylists[owner.Endpoint.Id] = lists;
                                refreshed = true;
                                syncedCollections |= result.CollectionCount > 0;
                            }
                        }
                        catch (OperationCanceledException) when (!_lifetime.IsCancellationRequested)
                        {
                            // A replaced session cannot publish its earlier private list snapshot.
                        }
                        catch (Exception exception) when (exception is not OperationCanceledException)
                        {
                            refreshFailed = true;
                        }
                    }

                    if (!OnlineEnabled)
                    {
                        return;
                    }

                    if (refreshFailed || syncFailed)
                    {
                        await ReconcileExpiredSessionsAsync();
                    }

                    if (refreshed)
                    {
                        var previousMembers = BrowsedPlaylist?.TrackIds.ToArray();
                        await ReloadPlaylistsAsync(false);
                        if (IsPlaylistsMode && BrowsedPlaylist is { } opened
                            && !(previousMembers ?? []).SequenceEqual(opened.TrackIds))
                        {
                            await ReloadLibraryCoreAsync(_lifetime.Token, preservePage: true);
                        }
                    }

                    if (syncFailed)
                    {
                        Status = "收藏夹同步未完成";
                    }
                    else if (refreshFailed)
                    {
                        Status = "收藏夹刷新未完成";
                    }
                    else if (syncedCollections)
                    {
                        ShowSyncConfirmation("收藏夹已同步");
                    }

                    lock (_cloudCollectionGate)
                    {
                        if (version == _cloudCollectionVersion)
                        {
                            _cloudCollectionWorkerRunning = false;
                            return;
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Offline mode, an account change or view shutdown ended the current batch.
                if (started is { } tick)
                {
                    RecordDiagnostic(DiagnosticArea.Playlist, DiagnosticAction.SynchronizeCollections, DiagnosticResult.Canceled,
                        elapsedMilliseconds: (long)Stopwatch.GetElapsedTime(tick).TotalMilliseconds);
                }
            }
            catch (Exception exception)
            {
                if (started is { } tick)
                {
                    RecordDiagnostic(DiagnosticArea.Playlist, DiagnosticAction.SynchronizeCollections, DiagnosticResult.Failed,
                        elapsedMilliseconds: (long)Stopwatch.GetElapsedTime(tick).TotalMilliseconds);
                }
                ReportError(exception);
            }
            finally
            {
                var retryPending = false;
                lock (_cloudCollectionGate)
                {
                    if (_cloudCollectionWorkerId == workerId)
                    {
                        _cloudCollectionWorkerRunning = false;
                        retryPending = attemptedVersion != _cloudCollectionVersion && OnlineEnabled && !Volatile.Read(ref _isDisposing);
                    }
                }

                if (retryPending)
                {
                    RequestCloudCollectionSync();
                }
            }
        }

        /// <summary>Resolves the selected account that still authorizes this synchronization result.</summary>
        /// <param name="settings">The preferences before or after an asynchronous refresh.</param>
        /// <param name="result">The endpoint and account that produced the result.</param>
        /// <returns>The authorized source and username, or null when the result is stale.</returns>
        private static (EndpointConfiguration Endpoint, string Username)? FindAuthorizedOwner(AppSettings settings, CloudCollectionSyncResult result)
        {
            var endpoint = settings.Endpoints.FirstOrDefault(item => item.Id == result.EndpointId && item.SelectedAccountId == result.AccountId);
            if (endpoint is null || endpoint.Accounts.FirstOrDefault(item => item.Id == result.AccountId) is not { UseCloudCollections: true } account)
            {
                return null;
            }

            return (endpoint, account.Username);
        }

        /// <summary>Checks that the private list request still belongs to the authenticated account.</summary>
        /// <param name="endpointId">The saved endpoint identity.</param>
        /// <param name="username">The saved account that owns the synchronization result.</param>
        /// <returns>Whether the live session matches the result's owner.</returns>
        private bool HasCloudSession(string endpointId, string username)
        {
            return _onlineWorkspace?.GetEndpointSessions().Any(session => session.EndpointId == endpointId && session.IsLoggedIn && session.Username == username) == true;
        }
    }
}
