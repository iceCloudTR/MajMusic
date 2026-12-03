#nullable enable

using MajMusic.Core.Models;

namespace MajMusic.Infrastructure.Application
{
    public sealed partial class MusicWorkspace
    {
        // The settings writer serializes edits; logins consult this set under the state lock.
        private readonly HashSet<string> _editingCredentialEndpoints = new(StringComparer.Ordinal);

        private readonly struct VaultEdit(string endpointId, string key, string? password, bool replacesRemembered = true)
        {
            public string EndpointId { get; } = endpointId;
            public string Key { get; } = key;
            public string? Password { get; } = password;
            public bool ReplacesRemembered { get; } = replacesRemembered;
        }

        /// <summary>Gets the protected key referenced by a single-account source.</summary>
        /// <param name="settings">The settings before or after the edit.</param>
        /// <param name="endpointId">The edited endpoint identity.</param>
        /// <returns>The referenced key, or null when there is no remembered password.</returns>
        private static string? RememberedCredentialKey(AppSettings settings, string endpointId)
        {
            var endpoint = settings.Endpoints.FirstOrDefault(item => item.Id == endpointId);
            return endpoint?.Accounts.FirstOrDefault() is { RememberPassword: true } account ? GetCredentialKey(endpoint, account.Id) : null;
        }

        /// <summary>Retires only passwords no longer owned by the same endpoint, address and username.</summary>
        private static List<VaultEdit> RetiredCredentials(AppSettings previous, AppSettings next)
        {
            var edits = new List<VaultEdit>();
            foreach (var endpoint in previous.Endpoints)
            {
                var retained = next.Endpoints.FirstOrDefault(item => item.Id == endpoint.Id && item.BaseUri == endpoint.BaseUri);
                foreach (var account in endpoint.Accounts)
                {
                    if (account.RememberPassword && retained?.Accounts.Any(item => item.Id == account.Id
                        && item.Username == account.Username && item.RememberPassword) != true)
                    {
                        edits.Add(new VaultEdit(endpoint.Id, GetCredentialKey(endpoint, account.Id), null));
                    }
                }
            }
            return edits;
        }

        /// <summary>Saves one source's account edit together with its password changes under the settings writer gate.</summary>
        private Task PersistCredentialSettingsAsync(AppSettings settings, string endpointId, CancellationToken cancellationToken, string? password = null)
        {
            var newKey = RememberedCredentialKey(settings, endpointId);
            string? oldKey;
            lock (_stateGate)
            {
                oldKey = RememberedCredentialKey(_settings, endpointId);
            }
            var edits = new List<VaultEdit>(2);
            if (newKey is not null && password is not null)
            {
                edits.Add(new VaultEdit(endpointId, newKey, password, replacesRemembered: newKey == oldKey));
            }
            if (oldKey is not null && oldKey != newKey)
            {
                edits.Add(new VaultEdit(endpointId, oldKey, null));
            }
            return ApplyCredentialEditsAsync(edits, settings, () => PersistSettingsAsync(settings, null, cancellationToken), cancellationToken);
        }

        /// <summary>Stages vault edits before replacing their owning settings. Failed or cancelled settings writes restore the original secrets.</summary>
        private async Task ApplyCredentialEditsAsync(List<VaultEdit> edits, AppSettings next, Func<Task> persist, CancellationToken token)
        {
            if (edits.Count == 0)
            {
                await persist().ConfigureAwait(false);
                return;
            }
            lock (_stateGate)
            {
                foreach (var edit in edits)
                {
                    if (_editingCredentialEndpoints.Add(edit.EndpointId))
                    {
                        _accountChoices[edit.EndpointId] = _accountChoices.GetValueOrDefault(edit.EndpointId) + 1;
                    }
                }
            }

            var undo = new Stack<(string Key, string? Password)>();
            try
            {
                foreach (var edit in edits)
                {
                    var original = edit.ReplacesRemembered ? await _credentialStore.ReadAsync(edit.Key, token).ConfigureAwait(false) : null;
                    if (edit.Password is not null)
                    {
                        await _credentialStore.WriteAsync(edit.Key, edit.Password, token).ConfigureAwait(false);
                    }
                    else if (original is not null)
                    {
                        await _credentialStore.DeleteAsync(edit.Key, token).ConfigureAwait(false);
                    }
                    else
                    {
                        continue;
                    }
                    undo.Push((edit.Key, original));
                }
                await persist().ConfigureAwait(false);
            }
            catch (Exception failure)
            {
                // An online-mode correction can fail after the first atomic settings replacement succeeded.
                lock (_stateGate)
                {
                    if (ReferenceEquals(_settings.Endpoints, next.Endpoints))
                    {
                        throw;
                    }
                }
                List<Exception>? rollbackErrors = null;
                foreach (var (key, original) in undo)
                {
                    try
                    {
                        if (original is null)
                        {
                            await _credentialStore.DeleteAsync(key, CancellationToken.None).ConfigureAwait(false);
                        }
                        else
                        {
                            await _credentialStore.WriteAsync(key, original, CancellationToken.None).ConfigureAwait(false);
                        }
                    }
                    catch (Exception rollbackError)
                    {
                        (rollbackErrors ??= [failure]).Add(rollbackError);
                    }
                }
                if (rollbackErrors is not null)
                {
                    throw new AggregateException("账号设置和凭据恢复未完成。", rollbackErrors);
                }
                throw;
            }
            finally
            {
                lock (_stateGate)
                {
                    _editingCredentialEndpoints.Clear();
                }
            }
        }
    }
}
