#nullable enable

using MajMusic.Core.Abstractions;
using MajMusic.Core.Models;

namespace MajMusic.Infrastructure.Application
{
    /// <summary>Persists cloud-collection authorization without editing credentials or changing the selected account.</summary>
    public sealed partial class MusicWorkspace : ICloudCollectionWorkspace
    {
        /// <inheritdoc />
        public async Task<EndpointConfiguration> SetCloudCollectionUsageAsync(EndpointConfiguration endpoint, string accountId,
            bool enabled, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
            await _settingsGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var current = ReadAccountEndpoint(endpoint);
                var account = current.Accounts.FirstOrDefault(item => item.Id == accountId)
                    ?? throw new InvalidOperationException("所选账号已移除。");
                if (account.UseCloudCollections == enabled)
                {
                    return current;
                }

                var updated = current with { Accounts = [account with { UseCloudCollections = enabled }] };
                var settings = WithAccountEndpoint(updated);
                if (enabled)
                {
                    await PersistSettingsAsync(settings, null, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await RevokeCloudCollectionUsageAsync(settings, current.Id, accountId, cancellationToken).ConfigureAwait(false);
                }

                return updated;
            }
            finally
            {
                _settingsGate.Release();
            }
        }
    }
}
