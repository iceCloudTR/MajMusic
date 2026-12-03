#nullable enable

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MajMusic.Core.Abstractions;
using MajMusic.Core.Models;
using MajMusic.Infrastructure.Storage;

namespace MajMusic.Infrastructure.Application
{
    /// <summary>Stores non-secret account choices separately from system-protected passwords.</summary>
    public sealed partial class MusicWorkspace
    {
        /// <summary>Reads and writes passwords in the platform's user credential vault.</summary>
        private readonly ICredentialStore _credentialStore;

        /// <summary>Coalesces automatic login requests for one explicit online period.</summary>
        private readonly SemaphoreSlim _autoLoginGate = new(1, 1);

        /// <inheritdoc />
        public async Task<EndpointConfiguration> SaveAccountAsync(EndpointConfiguration endpoint, string username, string? password,
            bool rememberPassword, bool autoLogin, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(username);
            if (autoLogin && !rememberPassword)
            {
                throw new ArgumentException("自动登录需要记住密码。", nameof(autoLogin));
            }

            await _settingsGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var current = ReadAccountEndpoint(endpoint);
                username = username.Trim();
                var previous = current.Accounts.FirstOrDefault();
                var sameAccount = previous is not null && string.Equals(previous.Username, username, StringComparison.Ordinal);
                var accountId = sameAccount ? previous!.Id : Guid.NewGuid().ToString("N");
                if (rememberPassword && password is not null)
                {
                    ArgumentException.ThrowIfNullOrWhiteSpace(password);
                }
                else if (rememberPassword && (!sameAccount || previous?.RememberPassword != true))
                {
                    throw new InvalidOperationException("请输入要记住的密码。");
                }

                var saved = new SavedEndpointAccount
                {
                    Id = accountId,
                    Username = username,
                    RememberPassword = rememberPassword,
                    AutoLogin = autoLogin,
                    UseCloudCollections = sameAccount && previous?.UseCloudCollections == true
                };
                var updated = current with { Accounts = [saved], SelectedAccountId = accountId };
                var choiceChanged = current.SelectedAccountId != accountId || previous != saved;
                if (choiceChanged || (rememberPassword && password is not null))
                {
                    var settings = WithAccountEndpoint(updated);
                    await PersistCredentialSettingsAsync(settings, current.Id, cancellationToken, rememberPassword ? password : null).ConfigureAwait(false);
                }

                if (choiceChanged || password is not null)
                {
                    InvalidateAccountChoice(updated, username);
                }

                return updated;
            }
            finally
            {
                _settingsGate.Release();
            }
        }

        /// <inheritdoc />
        public async Task<EndpointConfiguration> SelectAccountAsync(EndpointConfiguration endpoint, string? accountId,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_stateGate)
            {
                var chosen = ReadAccountEndpoint(endpoint);
                var account = accountId is null ? null : chosen.Accounts.FirstOrDefault(item => item.Id == accountId)
                    ?? throw new InvalidOperationException("所选账号已移除。");
                InvalidateAccountChoice(chosen, account?.Username);
            }

            await _settingsGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var current = ReadAccountEndpoint(endpoint);
                if (accountId is not null && !current.Accounts.Any(item => item.Id == accountId))
                {
                    throw new InvalidOperationException("所选账号已移除。");
                }

                if (current.SelectedAccountId == accountId)
                {
                    return current;
                }

                var updated = current with { SelectedAccountId = accountId };
                await PersistSettingsAsync(WithAccountEndpoint(updated), null, cancellationToken).ConfigureAwait(false);
                return updated;
            }
            finally
            {
                _settingsGate.Release();
            }
        }

        /// <inheritdoc />
        public async Task<EndpointConfiguration> RemoveAccountAsync(EndpointConfiguration endpoint, string accountId,
            CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
            cancellationToken.ThrowIfCancellationRequested();
            lock (_stateGate)
            {
                var selected = ReadAccountEndpoint(endpoint);
                if (selected.SelectedAccountId == accountId)
                {
                    InvalidateAccountChoice(selected, null);
                }
            }

            await _settingsGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var current = ReadAccountEndpoint(endpoint);
                var removed = current.Accounts.FirstOrDefault(account => account.Id == accountId);
                if (removed is null)
                {
                    return current;
                }

                var updated = current with { Accounts = [], SelectedAccountId = null };
                await PersistCredentialSettingsAsync(WithAccountEndpoint(updated), current.Id, cancellationToken).ConfigureAwait(false);
                return updated;
            }
            finally
            {
                _settingsGate.Release();
            }
        }

        /// <inheritdoc />
        public Task LoginSavedAccountAsync(EndpointConfiguration endpoint, string accountId, CancellationToken cancellationToken = default)
        {
            return LoginSavedAccountCoreAsync(endpoint, accountId, automatic: false, cancellationToken);
        }

        /// <summary>Reads a committed credential after rechecking the current manual or automatic choice.</summary>
        /// <param name="endpoint">The saved source and API root.</param>
        /// <param name="accountId">The saved identity requested by the caller.</param>
        /// <param name="automatic">Whether the latest preferences must still authorize automatic login.</param>
        /// <param name="cancellationToken">Cancels waiting, vault lookup and authentication.</param>
        /// <returns>Whether the requested login was performed.</returns>
        private async Task<bool> LoginSavedAccountCoreAsync(EndpointConfiguration endpoint, string accountId, bool automatic, CancellationToken cancellationToken)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
            EndpointConfiguration current;
            SavedEndpointAccount account;
            long choice;
            while (true)
            {
                lock (_stateGate)
                {
                    current = ReadAccountEndpoint(endpoint);
                    var saved = current.Accounts.FirstOrDefault(item => item.Id == accountId);
                    if (automatic && (current.SelectedAccountId != accountId || saved is not { AutoLogin: true, RememberPassword: true }
                        || !_networkPolicy.IsEnabled || (_connections.TryGetValue(current.Id, out var session)
                            && session.Endpoint.BaseUri == current.BaseUri && session.Provider.IsLoggedIn && session.Username == saved.Username)))
                    {
                        return false;
                    }

                    account = saved ?? throw new InvalidOperationException("所选账号已移除。");
                    if (current.SelectedAccountId != accountId)
                    {
                        throw new InvalidOperationException("请先选择该账号。");
                    }

                    if (!_networkPolicy.IsEnabled)
                    {
                        throw new InvalidOperationException("请先开启在线模式。");
                    }

                    if (!account.RememberPassword)
                    {
                        throw new InvalidOperationException("请重新输入密码。");
                    }

                    if (!_editingCredentialEndpoints.Contains(current.Id))
                    {
                        choice = _accountChoices.GetValueOrDefault(current.Id);
                        break;
                    }
                }

                // Only this endpoint needs to wait. Never hold the settings writer across a login's vault read or HTTP.
                await _settingsGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                _settingsGate.Release();
            }

            var password = await _credentialStore.ReadAsync(GetCredentialKey(current, account.Id), cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("已保存的密码不可用，请重新输入。");
            await LoginCoreAsync(current, account.Username, password, choice, account.Id, cancellationToken).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<AutoLoginResult>> AutoLoginAsync(CancellationToken cancellationToken = default)
        {
            if (!IsOnline)
            {
                return Array.Empty<AutoLoginResult>();
            }

            await _autoLoginGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                EndpointConfiguration[] endpoints;
                lock (_stateGate)
                {
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    endpoints = _settings.Endpoints.ToArray();
                }

                var results = new List<AutoLoginResult>();
                foreach (var endpoint in endpoints)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!IsOnline)
                    {
                        break;
                    }

                    var account = endpoint.Accounts.FirstOrDefault(item => item.Id == endpoint.SelectedAccountId);
                    if (account is not { AutoLogin: true, RememberPassword: true })
                    {
                        continue;
                    }

                    try
                    {
                        if (await LoginSavedAccountCoreAsync(endpoint, account.Id, automatic: true, cancellationToken).ConfigureAwait(false))
                        {
                            results.Add(new AutoLoginResult { EndpointId = endpoint.Id, AccountId = account.Id, Succeeded = true });
                        }
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        if (!IsOnline)
                        {
                            break;
                        }

                        results.Add(new AutoLoginResult { EndpointId = endpoint.Id, AccountId = account.Id, Error = "账号选择已更改" });
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        var error = exception switch
                        {
                            MajMusic.Core.Network.LoginRejectedException login => login.UserMessage,
                            MajMusic.Core.Network.BrowserVerificationRequiredException => "接入点需要浏览器验证",
                            HttpRequestException { StatusCode: System.Net.HttpStatusCode.Forbidden } => "接入点拒绝访问",
                            _ => "自动登录未完成，请重新登录"
                        };
                        results.Add(new AutoLoginResult { EndpointId = endpoint.Id, AccountId = account.Id, Error = error });
                    }
                }

                return results;
            }
            finally
            {
                _autoLoginGate.Release();
            }
        }

        /// <summary>Retains the chosen legacy account or the first stored slot for Guest without selecting it.</summary>
        /// <param name="settings">The settings read from storage or passed to a full settings save.</param>
        /// <returns>The original snapshot when already canonical, otherwise a validated single-account snapshot.</returns>
        private static AppSettings NormalizeSingleAccountSettings(AppSettings settings)
        {
            if (settings.Endpoints?.Any(endpoint => endpoint?.Accounts is { Count: > 1 }) != true)
            {
                return settings;
            }

            JsonSettingsStore.Validate(settings, allowLegacyAccounts: true);
            return settings with
            {
                Endpoints = settings.Endpoints.Select(endpoint => endpoint.Accounts.Count <= 1 ? endpoint : endpoint with
                {
                    Accounts = [endpoint.SelectedAccountId is null ? endpoint.Accounts[0]
                        : endpoint.Accounts.Single(account => account.Id == endpoint.SelectedAccountId)]
                }).ToArray()
            };
        }

        /// <summary>Checks whether normalization replaced the legacy endpoint list.</summary>
        /// <param name="original">The settings read from storage.</param>
        /// <param name="normalized">The single-account settings snapshot.</param>
        /// <returns>Whether the migration must be persisted.</returns>
        private static bool AccountShapeChanged(AppSettings original, AppSettings normalized)
        {
            return !ReferenceEquals(original.Endpoints, normalized.Endpoints);
        }

        /// <summary>Reads the latest saved endpoint instead of trusting a stale editor snapshot.</summary>
        /// <param name="endpoint">The requested endpoint identity and API root.</param>
        /// <returns>The latest saved configuration.</returns>
        /// <exception cref="InvalidOperationException">The endpoint was removed or its address changed.</exception>
        private EndpointConfiguration ReadAccountEndpoint(EndpointConfiguration endpoint)
        {
            ArgumentNullException.ThrowIfNull(endpoint);
            lock (_stateGate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _settings.Endpoints.FirstOrDefault(item => item.Id == endpoint.Id && item.BaseUri == endpoint.BaseUri)
                    ?? throw new InvalidOperationException("请先保存接入点配置。");
            }
        }

        /// <summary>Builds a narrow account update from current settings under the writer gate.</summary>
        /// <param name="updated">The saved source carrying the new account preferences.</param>
        /// <returns>The preferences with only this endpoint replaced.</returns>
        private AppSettings WithAccountEndpoint(EndpointConfiguration updated)
        {
            lock (_stateGate)
            {
                return _settings with
                {
                    Endpoints = _settings.Endpoints.Select(item => item.Id == updated.Id ? updated : item).ToArray()
                };
            }
        }

        /// <summary>Invalidates pending logins and retains a session only when it already belongs to the chosen account.</summary>
        /// <param name="endpoint">The endpoint whose choice changed.</param>
        /// <param name="username">The chosen account name, or null for Guest.</param>
        private void InvalidateAccountChoice(EndpointConfiguration endpoint, string? username)
        {
            lock (_stateGate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                _accountChoices[endpoint.Id] = _accountChoices.GetValueOrDefault(endpoint.Id) + 1;
                if (_pendingLogins.Remove(endpoint.Id, out var pending))
                {
                    pending.Retire();
                }

                if (!_connections.TryGetValue(endpoint.Id, out var current) || (username is not null
                    && current.Endpoint.BaseUri == endpoint.BaseUri && current.Provider.IsLoggedIn && current.Username == username))
                {
                    return;
                }

                ReplaceConnection(endpoint.Id, CreateConnection(endpoint));
            }
        }

        /// <summary>Builds an opaque vault identity bound to both the saved slot and the complete configured API root.</summary>
        /// <param name="endpoint">The saved endpoint configuration.</param>
        /// <param name="accountId">The saved account identity.</param>
        /// <returns>A deterministic credential key containing no username or password.</returns>
        private static string GetCredentialKey(EndpointConfiguration endpoint, string accountId)
        {
            var scope = JsonSerializer.Serialize(new[] { endpoint.Id, accountId, endpoint.BaseUri.AbsoluteUri.TrimEnd('/') + "/" });
            return "MajMusic/account/" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(scope)));
        }

        /// <summary>Retains account names and clears saved authentication and upload choices when an API root or a retained slot's username changes.</summary>
        /// <param name="settings">The proposed non-secret preferences.</param>
        /// <param name="previousSettings">The persisted snapshot when editing before the workspace has loaded.</param>
        /// <returns>The preferences requiring new authentication and collection authorization for changed addresses.</returns>
        private AppSettings NormalizeAccountAddressChanges(AppSettings settings, AppSettings? previousSettings = null)
        {
            lock (_stateGate)
            {
                return settings with
                {
                    Endpoints = settings.Endpoints.Select(endpoint =>
                    {
                        var previous = (previousSettings ?? _settings).Endpoints.FirstOrDefault(item => item.Id == endpoint.Id);
                        var account = endpoint.Accounts.FirstOrDefault();
                        if (previous is null || account is null || (previous.BaseUri == endpoint.BaseUri
                            && !previous.Accounts.Any(item => item.Id == account.Id && item.Username != account.Username)))
                        {
                            return endpoint;
                        }

                        return endpoint with
                        {
                            Accounts = [account with { RememberPassword = false, AutoLogin = false, UseCloudCollections = false }]
                        };
                    }).ToArray()
                };
            }
        }

    }
}
