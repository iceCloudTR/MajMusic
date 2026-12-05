#nullable enable

using MajMusic.Core.Abstractions;
using MajMusic.Core.Models;
using MajMusic.Presentation.Diagnostics;

namespace MajMusic.Presentation.ViewModels
{
    /// <summary>Exposes and persists keyword-search source ordering for both desktop and mobile settings.</summary>
    public sealed partial class MainViewModel
    {
        /// <summary>Protects the coalesced search-preference write.</summary>
        private readonly object _searchPreferencesGate = new();
        /// <summary>Stores the source group selected for keyword searches.</summary>
        private SearchSourcePriority _selectedSearchSourcePriority = SearchSourcePriority.LocalFirst;
        /// <summary>Distinguishes restored preferences from construction defaults.</summary>
        private bool _searchPreferencesInitialized;
        /// <summary>Retains a source-priority edit until the saved preferences are restored.</summary>
        private bool _searchPriorityPendingBeforeLoad;
        /// <summary>Retains an endpoint move made while reloading previously displayed settings.</summary>
        private IReadOnlyList<string>? _searchOrderPendingBeforeLoad;
        /// <summary>Stores the latest accepted edit until its writer finishes.</summary>
        private SearchPreferenceEdit? _queuedSearchPreferences;
        /// <summary>Exposes completion of the current merged search-preference write.</summary>
        private Task _searchPreferencesUpdate = Task.CompletedTask;

        /// <summary>Gets the source-priority choices shared by desktop and mobile settings.</summary>
        public IReadOnlyList<SearchSourcePriorityOption> SearchSourcePriorityChoices { get; } =
        [
            new(SearchSourcePriority.LocalFirst, "本地歌曲优先"),
            new(SearchSourcePriority.OnlineFirst, "Net 歌曲优先")
        ];

        /// <summary>Gets or sets the source group shown first in keyword searches.</summary>
        public SearchSourcePriority SelectedSearchSourcePriority
        {
            get => _selectedSearchSourcePriority;
            set
            {
                if (!Enum.IsDefined(value) || !SetField(ref _selectedSearchSourcePriority, value))
                {
                    return;
                }

                _settings = _settings with { SearchSourcePriority = value };
                RecordDiagnostic(DiagnosticArea.Settings, DiagnosticAction.ChangeSearchPriority, DiagnosticResult.Changed, value: (int)value);
                OnPropertyChanged(nameof(SelectedSearchSourcePriorityOption));
                if (_searchPreferencesInitialized)
                {
                    QueueSearchPreferencesUpdate();
                }
                else
                {
                    _searchPriorityPendingBeforeLoad = true;
                }
            }
        }

        /// <summary>Gets or selects the localized source-priority option.</summary>
        public SearchSourcePriorityOption? SelectedSearchSourcePriorityOption
        {
            get => SearchSourcePriorityChoices.First(option => option.Value == SelectedSearchSourcePriority);
            set
            {
                if (value is not null)
                {
                    SelectedSearchSourcePriority = value.Value;
                }
            }
        }

        /// <summary>Gets completion of the latest merged search-preference write.</summary>
        public Task SearchPreferencesUpdate => Volatile.Read(ref _searchPreferencesUpdate);

        /// <summary>Drains a previous write before restoring a new settings snapshot.</summary>
        /// <returns>A task representing the previous write.</returns>
        private async Task PrepareSearchPreferencesAsync()
        {
            _searchPreferencesInitialized = false;
            await SearchPreferencesUpdate;
        }

        /// <summary>Restores source priority while retaining an explicit startup edit.</summary>
        /// <param name="sourcePriority">The value loaded from local preferences.</param>
        private void RestoreSearchPreferences(SearchSourcePriority sourcePriority)
        {
            var pending = _searchPriorityPendingBeforeLoad || _searchOrderPendingBeforeLoad is not null;
            if (!_searchPriorityPendingBeforeLoad)
            {
                _selectedSearchSourcePriority = sourcePriority;
            }
            if (_searchOrderPendingBeforeLoad is { } order)
            {
                _settings = SearchPreferences.Normalize(_settings with { SearchEndpointOrder = order });
            }

            _settings = _settings with { SearchSourcePriority = SelectedSearchSourcePriority };
            _searchPriorityPendingBeforeLoad = false;
            _searchOrderPendingBeforeLoad = null;
            _searchPreferencesInitialized = true;
            OnPropertyChanged(nameof(SelectedSearchSourcePriority));
            OnPropertyChanged(nameof(SelectedSearchSourcePriorityOption));
            if (pending)
            {
                QueueSearchPreferencesUpdate();
            }
        }

        /// <summary>Captures the accepted search choices before any asynchronous save or settings reload.</summary>
        /// <param name="movedOrder">The new endpoint order, or null for a source-priority edit.</param>
        private void QueueSearchPreferencesUpdate(IReadOnlyList<string>? movedOrder = null)
        {
            lock (_searchPreferencesGate)
            {
                var previous = _queuedSearchPreferences;
                var order = movedOrder ?? previous?.EndpointOrder ?? _settings.SearchEndpointOrder;
                _queuedSearchPreferences = new SearchPreferenceEdit(SelectedSearchSourcePriority, order);
                if (previous is null)
                {
                    Volatile.Write(ref _searchPreferencesUpdate, RunTrackedAsync(SaveSearchPreferencesAsync));
                }
            }
        }

        /// <summary>Saves successive edits without publishing a completed write over newer view state.</summary>
        /// <returns>A task representing the coalesced write.</returns>
        private async Task SaveSearchPreferencesAsync()
        {
            await Task.Yield();
            while (true)
            {
                SearchPreferenceEdit edit;
                lock (_searchPreferencesGate)
                {
                    edit = _queuedSearchPreferences!;
                }

                Exception? failure = null;
                try
                {
                    if (_workspace is ISearchPreferencesWorkspace preferences)
                    {
                        await preferences.UpdateSearchPreferencesAsync(edit.Priority, edit.EndpointOrder, CancellationToken.None);
                    }
                    else
                    {
                        var current = await _workspace.LoadSettingsAsync(CancellationToken.None);
                        var updated = SearchPreferences.Normalize(current with
                        {
                            SearchSourcePriority = edit.Priority,
                            SearchEndpointOrder = edit.EndpointOrder
                        });
                        await _workspace.SaveSettingsAsync(updated, CancellationToken.None);
                    }
                }
                catch (Exception exception)
                {
                    failure = exception;
                }

                lock (_searchPreferencesGate)
                {
                    if (!ReferenceEquals(edit, _queuedSearchPreferences))
                    {
                        continue;
                    }
                    _queuedSearchPreferences = null;
                }

                if (failure is not null)
                {
                    ReportError(failure);
                }
                else if (_searchPreferencesInitialized && IsSearching)
                {
                    QueueHomeUpdate(false);
                }
                return;
            }
        }

        /// <summary>Contains only the local search choices owned by a queued write.</summary>
        /// <param name="Priority">The source group shown first.</param>
        /// <param name="EndpointOrder">The endpoint order captured when the edit was accepted.</param>
        private sealed record SearchPreferenceEdit(SearchSourcePriority Priority, IReadOnlyList<string> EndpointOrder);

        /// <summary>Checks whether a saved endpoint can move in the search precedence list.</summary>
        /// <param name="endpointId">The stable endpoint identity.</param>
        /// <param name="offset">The signed movement, normally minus one or plus one.</param>
        /// <returns>Whether the movement is available.</returns>
        internal bool CanMoveSearchEndpoint(string endpointId, int offset)
        {
            var index = FindSearchEndpointIndex(endpointId);
            return index >= 0 && index + offset >= 0 && index + offset < EndpointProfiles.Count;
        }

        /// <summary>Moves one saved endpoint and persists its stable search precedence.</summary>
        /// <param name="endpointId">The stable endpoint identity.</param>
        /// <param name="offset">The signed movement, normally minus one or plus one.</param>
        /// <returns>A completed task after the local order is updated.</returns>
        internal Task MoveSearchEndpointAsync(string endpointId, int offset)
        {
            var index = FindSearchEndpointIndex(endpointId);
            var target = index + offset;
            if (index < 0 || target < 0 || target >= EndpointProfiles.Count)
            {
                return Task.CompletedTask;
            }

            EndpointProfiles.Move(index, target);
            var order = EndpointProfiles.Select(profile => profile.Configuration.Id).ToArray();
            _settings = _settings with { SearchEndpointOrder = order };
            RefreshEndpointCards();
            if (_searchPreferencesInitialized)
            {
                QueueSearchPreferencesUpdate(order);
            }
            else
            {
                _searchOrderPendingBeforeLoad = order;
            }

            return Task.CompletedTask;
        }

        /// <summary>Finds an endpoint's current position in the normalized search order.</summary>
        /// <param name="endpointId">The stable endpoint identity.</param>
        /// <returns>The zero-based position, or negative one when absent.</returns>
        private int FindSearchEndpointIndex(string endpointId)
        {
            for (var index = 0; index < EndpointProfiles.Count; index++)
            {
                if (string.Equals(EndpointProfiles[index].Configuration.Id, endpointId, StringComparison.Ordinal))
                {
                    return index;
                }
            }

            return -1;
        }
    }

    /// <summary>Labels a source-priority choice for the settings picker.</summary>
    /// <param name="Value">The persisted source-priority value.</param>
    /// <param name="Name">The visible choice label.</param>
    public sealed record SearchSourcePriorityOption(SearchSourcePriority Value, string Name);
}
