#nullable enable

using MajMusic.Core.Abstractions;
using MajMusic.Core.Models;
using MajMusic.Infrastructure.Storage;

namespace MajMusic.Infrastructure.Application
{
    /// <summary>Serializes independent source edits with other application preferences.</summary>
    public sealed partial class MusicWorkspace : IEndpointPreferencesWorkspace
    {
        /// <inheritdoc />
        public async Task<EndpointConfiguration> SaveEndpointAsync(EndpointConfiguration endpoint, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(endpoint);
            var settings = await SaveEndpointEditAsync(endpoint, null, select: false, cancellationToken).ConfigureAwait(false);
            return settings.Endpoints.Single(item => item.Id == endpoint.Id);
        }

        /// <inheritdoc />
        public Task<AppSettings> SaveEndpointSelectionAsync(string? activeId, EndpointConfiguration? edit, CancellationToken cancellationToken = default) =>
            SaveEndpointEditAsync(edit, activeId, select: true, cancellationToken);

        private async Task<AppSettings> SaveEndpointEditAsync(EndpointConfiguration? edit, string? activeId, bool select, CancellationToken cancellationToken)
        {
            await _settingsGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                AppSettings candidate;
                lock (_stateGate)
                {
                    EnsureEndpointPreferencesLoaded();
                    var endpoints = _settings.Endpoints;
                    if (edit is not null)
                    {
                        var previous = endpoints.FirstOrDefault(item => item.Id == edit.Id);
                        var updated = previous is null ? edit with
                        {
                            Accounts = Array.Empty<SavedEndpointAccount>(), SelectedAccountId = null, ServerId = null
                        } : previous with
                        {
                            Name = edit.Name, BaseUri = edit.BaseUri,
                            ServerId = previous.BaseUri == edit.BaseUri ? previous.ServerId : null
                        };
                        endpoints = previous is null ? endpoints.Append(updated).ToArray()
                            : endpoints.Select(item => item.Id == updated.Id ? updated : item).ToArray();
                    }
                    candidate = _settings with
                    {
                        Endpoints = endpoints,
                        ActiveEndpointId = select ? activeId : _settings.ActiveEndpointId ?? edit?.Id
                    };
                }
                candidate = NormalizeAccountAddressChanges(candidate);
                JsonSettingsStore.Validate(candidate);
                if (edit is null)
                {
                    await PersistSettingsAsync(candidate, null, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await PersistCredentialSettingsAsync(candidate, edit.Id, cancellationToken).ConfigureAwait(false);
                }
                lock (_stateGate)
                {
                    return _settings;
                }
            }
            finally
            {
                _settingsGate.Release();
            }
        }

        /// <inheritdoc />
        public async Task RemoveEndpointAsync(string endpointId, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(endpointId);
            await _settingsGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                AppSettings candidate;
                lock (_stateGate)
                {
                    EnsureEndpointPreferencesLoaded();
                    if (!_settings.Endpoints.Any(endpoint => endpoint.Id == endpointId))
                    {
                        return;
                    }

                    var remaining = _settings.Endpoints.Where(item => item.Id != endpointId).ToArray();
                    candidate = _settings with
                    {
                        Endpoints = remaining,
                        ActiveEndpointId = _settings.ActiveEndpointId == endpointId ? remaining.FirstOrDefault()?.Id : _settings.ActiveEndpointId
                    };
                }

                await PersistCredentialSettingsAsync(candidate, endpointId, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _settingsGate.Release();
            }
        }

        /// <summary>Requires a loaded settings snapshot before an endpoint edit can replace the file.</summary>
        private void EnsureEndpointPreferencesLoaded()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_settingsLoaded)
            {
                throw new InvalidOperationException("Load preferences before editing endpoints.");
            }
        }
    }
}
