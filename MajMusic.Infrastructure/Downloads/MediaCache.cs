#nullable enable

using MajMusic.Core.Models;
using MajMusic.Core.Network;
using MajMusic.Infrastructure.Network;
using System.Buffers;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace MajMusic.Infrastructure.Downloads
{
    /// <summary>Publishes validated audio and covers atomically, separating evictable cache entries from pinned downloads.</summary>
    public sealed partial class MediaCache : IDisposable
    {
        /// <summary>Stores managed objects and an index containing no resource addresses or credentials.</summary>
        private readonly string _root;

        /// <summary>Keeps MajMusic's private aliases beside its own application data when media is shared.</summary>
        private readonly string _indexRoot;

        /// <summary>Requires the application's private alias index to claim an object before it can be reused.</summary>
        private readonly bool _requireIndexOwnership;

        /// <summary>Transports explicit downloads; its ownership stays with the composition root.</summary>
        private readonly HttpClient _client;

        /// <summary>Gates cache misses without preventing offline cache hits.</summary>
        private readonly NetworkAccessPolicy _policy;

        /// <summary>Serializes index access, atomic publication and cleanup without covering network transfers.</summary>
        private readonly SemaphoreSlim _gate = new(1, 1);

        /// <summary>Protects short reservations for per-resource transfer gates.</summary>
        private readonly object _resourceGate = new();

        /// <summary>Coalesces only requests for the same resource identity.</summary>
        private readonly Dictionary<string, ResourceTransfer> _transfers = new(StringComparer.Ordinal);

        /// <summary>Protects completed objects from cleanup while their integrity is checked outside the index gate.</summary>
        private readonly Dictionary<string, int> _validationReaders = new(StringComparer.Ordinal);

        /// <summary>Limits a stalled response read without limiting a continuously advancing transfer.</summary>
        private readonly TimeSpan _bodyIdleTimeout;

        /// <summary>Creates an idle managed cache without issuing requests.</summary>
        /// <param name="root">The application's managed cache directory.</param>
        /// <param name="client">An anonymous or endpoint-isolated media client; the caller owns it.</param>
        /// <param name="policy">The shared online/offline gate.</param>
        /// <param name="bodyIdleTimeout">The maximum response-read idle interval, or null for thirty seconds.</param>
        /// <param name="indexDirectory">The private alias directory, or null to retain the original cache-local index.</param>
        /// <param name="requireIndexOwnership">Whether an unindexed object must remain outside this cache's ownership.</param>
        /// <exception cref="ArgumentException">The directory is empty.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The idle interval is not positive.</exception>
        public MediaCache(string root, HttpClient client, NetworkAccessPolicy policy, TimeSpan? bodyIdleTimeout = null, string? indexDirectory = null, bool requireIndexOwnership = false)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(root);
            ArgumentNullException.ThrowIfNull(client);
            ArgumentNullException.ThrowIfNull(policy);
            _root = Path.GetFullPath(root);
            _indexRoot = Path.GetFullPath(indexDirectory ?? root);
            _requireIndexOwnership = requireIndexOwnership;
            _client = client;
            _policy = policy;
            _bodyIdleTimeout = bodyIdleTimeout ?? TimeSpan.FromSeconds(30);
            if (_bodyIdleTimeout <= TimeSpan.Zero || _bodyIdleTimeout.TotalMilliseconds > uint.MaxValue - 1)
            {
                throw new ArgumentOutOfRangeException(nameof(bodyIdleTimeout));
            }
        }

        /// <summary>Resolves an imported file or a validated completed object, downloading only on an online cache miss.</summary>
        /// <param name="resource">The audio or cover descriptor.</param>
        /// <param name="keepOffline">Legacy retention preference. Completed downloads are retained for either value.</param>
        /// <param name="cancellationToken">Cancels waiting, transfer, validation and publication.</param>
        /// <param name="downloadClient">An optional endpoint-isolated transport for this cache miss; its caller retains ownership.</param>
        /// <param name="progress">An optional observer of actual response bytes, including an already running transfer for this resource.</param>
        /// <returns>The fully validated local file path.</returns>
        /// <exception cref="InvalidOperationException">An uncached resource is requested in offline mode.</exception>
        /// <exception cref="InvalidDataException">A length, digest or cache index is invalid.</exception>
        /// <exception cref="HttpRequestException">The download fails.</exception>
        /// <exception cref="TimeoutException">The response body stops supplying bytes for the configured idle interval.</exception>
        /// <exception cref="FileNotFoundException">Neither a readable local file nor a remote address is available.</exception>
        public async Task<string> GetAsync(MediaResource resource, bool keepOffline = false, CancellationToken cancellationToken = default, HttpClient? downloadClient = null,
            IProgress<MediaTransferProgress>? progress = null)
        {
            return await GetCoreAsync(resource, cancellationToken, downloadClient, progress, true).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The resource is not available locally or remotely.");
        }

        internal async Task<string> GetPreviewAsync(MediaResource resource, Uri requestAddress, long maximumTransferLength,
            HttpClient client, CancellationToken token)
        {
            return await GetCoreAsync(resource, token, client, null, true, maximumTransferLength, requestAddress).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The preview file is unavailable.");
        }

        /// <summary>Reads or pins a completed local resource without requiring a session or allowing an HTTP request.</summary>
        /// <param name="resource">The complete descriptor, including its revision-scoped address alias.</param>
        /// <param name="keepOffline">Legacy retention preference. A verified managed object is retained for either value.</param>
        /// <param name="cancellationToken">Cancels validation and publication.</param>
        /// <returns>The validated local path, or null when no complete valid object is cached.</returns>
        public Task<string?> TryGetCachedAsync(MediaResource resource, bool keepOffline = false, CancellationToken cancellationToken = default)
        {
            return GetCoreAsync(resource, cancellationToken, null, null, false);
        }

        /// <summary>Checks the retention decision for an existing managed object without downloading or hashing audio again.</summary>
        /// <param name="resource">The resource identity or stored managed local path.</param>
        /// <param name="cancellationToken">Cancels the index read.</param>
        /// <returns>Whether the index retains this resource's existing object as an explicit offline download.</returns>
        public async Task<bool> IsKeptOfflineAsync(MediaResource resource, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(resource);
            var hash = NormalizeHash(resource.Sha256);
            if (hash is null && resource.LocalPath is { Length: > 0 } path)
            {
                var fileName = Path.GetFileName(path);
                if (fileName.Length == 64 && fileName.All(Uri.IsHexDigit)
                    && string.Equals(Path.GetFullPath(path), GetObjectPath(fileName.ToLowerInvariant()),
                        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                {
                    hash = fileName.ToLowerInvariant();
                }
            }

            var uriKey = GetUriKey(resource);
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var index = await LoadIndexAsync(cancellationToken).ConfigureAwait(false);
                hash ??= uriKey is null ? null : index.GetValueOrDefault(uriKey)?.ContentHash;
                return hash is not null && File.Exists(GetObjectPath(hash)) && index.GetValueOrDefault("sha256:" + hash)?.KeepOffline == true;
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>Shares validation, alias identity and atomic publication between local-only reads and explicit transfers.</summary>
        /// <param name="resource">The audio or image descriptor.</param>
        /// <param name="cancellationToken">Cancels the complete operation.</param>
        /// <param name="downloadClient">The optional borrowed authenticated media transport.</param>
        /// <param name="progress">The optional actual-transfer observer.</param>
        /// <param name="allowDownload">Whether a cache miss may issue a request.</param>
        /// <param name="maximumTransferLength">The optional ceiling on an uncached response body.</param>
        /// <param name="requestAddress">The optional transient preview URL, independent of the stable index alias.</param>
        /// <returns>The completed local path, or null for a local-only cache miss.</returns>
        private async Task<string?> GetCoreAsync(MediaResource resource, CancellationToken cancellationToken, HttpClient? downloadClient,
            IProgress<MediaTransferProgress>? progress, bool allowDownload, long? maximumTransferLength = null, Uri? requestAddress = null)
        {
            ArgumentNullException.ThrowIfNull(resource);
            var expectedHash = NormalizeHash(resource.Sha256);
            if (_requireIndexOwnership && resource.LocalPath is { Length: > 0 } && !await IsOwnedResourceAsync(resource, cancellationToken).ConfigureAwait(false))
            {
                resource = resource with { LocalPath = null };
            }
            if (resource.LocalPath is { Length: > 0 } localPath && File.Exists(localPath))
            {
                var absolutePath = Path.GetFullPath(localPath);
                var objectRoot = Path.Combine(_root, "Objects") + Path.DirectorySeparatorChar;
                if (!absolutePath.StartsWith(objectRoot, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                {
                    await ValidateFileAsync(absolutePath, expectedHash, resource.Length, cancellationToken).ConfigureAwait(false);
                    return absolutePath;
                }

                var fileName = Path.GetFileName(absolutePath);
                var objectHash = expectedHash ?? (fileName.Length == 64 && fileName.All(Uri.IsHexDigit) ? fileName.ToLowerInvariant() : null);
                if (objectHash is null || !string.Equals(absolutePath, GetObjectPath(objectHash),
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                {
                    await ValidateFileAsync(absolutePath, expectedHash, resource.Length, cancellationToken).ConfigureAwait(false);
                    return absolutePath;
                }

                // Canonical objects are validated once under a short cleanup lease in the normal cache-hit path.
                expectedHash = objectHash;
            }

            var address = requestAddress ?? resource.RemoteUri;
            var uriKey = GetUriKey(resource);
            var key = expectedHash is not null ? $"sha256:{expectedHash}" : uriKey;
            if (key is null)
            {
                return allowDownload ? throw new FileNotFoundException("The resource has no readable local file or remote address.") : null;
            }

            var reservation = ReserveTransfer(key, progress);
            var transfer = reservation.Transfer;
            var entered = false;
            try
            {
                await transfer.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                entered = true;
                var cached = await TryGetCachedPathAsync(key, uriKey, expectedHash, resource.Length, cancellationToken).ConfigureAwait(false);
                if (cached is not null)
                {
                    return cached;
                }

                if (!allowDownload)
                {
                    return null;
                }

                if (address is null)
                {
                    throw new FileNotFoundException("The cached resource is unavailable and has no remote address.");
                }

                using var lifetime = _policy.CreateRequestCancellation(cancellationToken);
                Directory.CreateDirectory(Path.Combine(_root, "partial"));
                var partialPath = Path.Combine(_root, "partial", Guid.NewGuid().ToString("N"));
                try
                {
                    using var response = await (downloadClient ?? _client).GetAsync(address, HttpCompletionOption.ResponseHeadersRead, lifetime.Token).ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                    {
                        throw new HttpRequestException($"The media source returned HTTP {(int)response.StatusCode}.", null, response.StatusCode);
                    }

                    var contentLength = response.Content.Headers.ContentLength ?? resource.Length;
                    if (maximumTransferLength is { } limit && contentLength > limit)
                    {
                        throw new InvalidDataException("The media file exceeds its allowed size.");
                    }

                    MediaTransferProgress completed;
                    string contentHash;
                    await using (var source = await response.Content.ReadAsStreamAsync(lifetime.Token).ConfigureAwait(false))
                    await using (var destination = new FileStream(partialPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
                    {
                        (completed, contentHash) = await CopyResponseAsync(source, destination, contentLength,
                            transfer, lifetime.Token, maximumTransferLength).ConfigureAwait(false);
                    }

                    lifetime.Token.ThrowIfCancellationRequested();
                    var length = completed.ReceivedBytes;
                    ValidateLength(length, resource.Length);
                    ValidateDigest(contentHash, expectedHash);
                    var finalPath = GetObjectPath(contentHash);
                    await _gate.WaitAsync(lifetime.Token).ConfigureAwait(false);
                    try
                    {
                        var index = await LoadIndexAsync(lifetime.Token).ConfigureAwait(false);
                        lifetime.Token.ThrowIfCancellationRequested();
                        Directory.CreateDirectory(Path.GetDirectoryName(finalPath)!);
                        var objectAlreadyExisted = File.Exists(finalPath);
                        if (_requireIndexOwnership && objectAlreadyExisted && !index.ContainsKey("sha256:" + contentHash))
                        {
                            throw new IOException("The media directory contains an unmanaged file at the destination.");
                        }
                        File.Move(partialPath, finalPath, true);
                        try
                        {
                            await PublishAliasesAsync(index, uriKey, contentHash, length, lifetime.Token).ConfigureAwait(false);
                        }
                        catch
                        {
                            if (!objectAlreadyExisted && !index.ContainsKey("sha256:" + contentHash))
                            {
                                File.Delete(finalPath);
                            }

                            throw;
                        }
                    }
                    finally
                    {
                        _gate.Release();
                    }

                    ReportProgress(transfer, completed with { IsCompleted = true });
                    return finalPath;
                }
                finally
                {
                    File.Delete(partialPath);
                }
            }
            finally
            {
                ReleaseTransfer(key, transfer, reservation.Subscription, entered);
            }
        }

        /// <summary>Builds the same opaque revision-scoped address identity for cache reads, retention checks and transfers.</summary>
        /// <param name="resource">The original source resource.</param>
        /// <returns>The opaque address alias, or null when no remote route is known.</returns>
        internal static string? GetUriKey(MediaResource resource)
        {
            if (resource.RemoteUri is not { } address)
            {
                return null;
            }

            MajNetClient.ValidateAddress(address);
            var context = string.IsNullOrEmpty(resource.CacheVersion) ? address.AbsoluteUri : string.Concat(address.AbsoluteUri, "\0", resource.CacheVersion);
            return $"uri:{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(context)))}";
        }

        /// <summary>Validates a completed object without keeping unrelated requests behind its disk read.</summary>
        /// <param name="key">The authoritative digest or revision-scoped lookup alias.</param>
        /// <param name="uriKey">The optional address alias to publish after validation.</param>
        /// <param name="expectedHash">The authoritative expected digest, when supplied.</param>
        /// <param name="expectedLength">The expected byte count, when supplied.</param>
        /// <param name="cancellationToken">Cancels validation and publication.</param>
        /// <returns>The validated object path, or null for an unavailable or damaged object.</returns>
        private async Task<string?> TryGetCachedPathAsync(string key, string? uriKey, string? expectedHash, long? expectedLength,
            CancellationToken cancellationToken)
        {
            string? objectHash;
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var index = await LoadIndexAsync(cancellationToken).ConfigureAwait(false);
                objectHash = expectedHash ?? index.GetValueOrDefault(key)?.ContentHash;
                if (objectHash is null || _requireIndexOwnership && !index.ContainsKey("sha256:" + objectHash) || !File.Exists(GetObjectPath(objectHash)))
                {
                    return null;
                }

                _validationReaders[objectHash] = _validationReaders.GetValueOrDefault(objectHash) + 1;
            }
            finally
            {
                _gate.Release();
            }

            try
            {
                var path = GetObjectPath(objectHash);
                long length;
                try
                {
                    length = await ValidateFileAsync(path, objectHash, expectedLength, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException or FileNotFoundException or DirectoryNotFoundException)
                {
                    return null;
                }

                await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    var latest = await LoadIndexAsync(cancellationToken).ConfigureAwait(false);
                    // Only a transfer from the URI can replace its known revision. Replaying an old digest cannot.
                    if (uriKey is not null && latest.TryGetValue(uriKey, out var alias) && alias.ContentHash != objectHash)
                    {
                        uriKey = null;
                    }
                    await PublishAliasesAsync(latest, uriKey, objectHash, length, cancellationToken).ConfigureAwait(false);
                    return path;
                }
                finally
                {
                    _gate.Release();
                }
            }
            finally
            {
                await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                try
                {
                    var readers = _validationReaders[objectHash] - 1;
                    if (readers == 0)
                    {
                        _validationReaders.Remove(objectHash);
                    }
                    else
                    {
                        _validationReaders[objectHash] = readers;
                    }
                }
                finally
                {
                    _gate.Release();
                }
            }
        }

        /// <summary>Receives response bytes with a per-read idle deadline and throttled progress.</summary>
        /// <param name="source">The response body owned by the current request.</param>
        /// <param name="destination">The private, unpublished temporary file.</param>
        /// <param name="totalBytes">The expected body length, when known.</param>
        /// <param name="transfer">The resource-specific progress subscribers.</param>
        /// <param name="cancellationToken">Cancels the current online request.</param>
        /// <param name="maximumTransferLength">The maximum allowed transfer size, when provided.</param>
        /// <returns>The final byte counters and SHA-256 digest of the bytes written.</returns>
        private async Task<(MediaTransferProgress Progress, string ContentHash)> CopyResponseAsync(Stream source, Stream destination, long? totalBytes,
            ResourceTransfer transfer, CancellationToken cancellationToken, long? maximumTransferLength)
        {
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = ArrayPool<byte>.Shared.Rent(81920);
            var clock = Stopwatch.StartNew();
            var lastReport = TimeSpan.Zero;
            long received = 0;
            ReportProgress(transfer, new MediaTransferProgress { TotalBytes = totalBytes });
            try
            {
                while (true)
                {
                    using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    idle.CancelAfter(_bodyIdleTimeout);
                    int count;
                    try
                    {
                        count = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), idle.Token).ConfigureAwait(false);
                    }
                    catch (Exception exception) when (SourceRequestTimeoutException.IsTransportTimeout(exception)
                        || (exception is OperationCanceledException && idle.IsCancellationRequested && !cancellationToken.IsCancellationRequested))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        throw new SourceRequestTimeoutException(exception);
                    }

                    if (count == 0)
                    {
                        break;
                    }

                    if (maximumTransferLength is { } limit && count > limit - received)
                    {
                        throw new InvalidDataException("The media file exceeds its allowed size.");
                    }

                    await destination.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                    digest.AppendData(buffer, 0, count);
                    received += count;
                    if (clock.Elapsed - lastReport >= TimeSpan.FromMilliseconds(100))
                    {
                        lastReport = clock.Elapsed;
                        ReportProgress(transfer, TransferSnapshot(received, totalBytes, clock.Elapsed));
                    }
                }

                if (totalBytes is { } expected && received != expected)
                {
                    throw new InvalidDataException("The response body length does not match its descriptor.");
                }

                return (TransferSnapshot(received, totalBytes, clock.Elapsed), Convert.ToHexStringLower(digest.GetHashAndReset()));
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        /// <summary>Creates an immutable measured transfer snapshot.</summary>
        /// <param name="received">The number of bytes written successfully.</param>
        /// <param name="total">The expected response length, when known.</param>
        /// <param name="elapsed">The elapsed receive time.</param>
        /// <returns>The current byte count and average transfer rate.</returns>
        private static MediaTransferProgress TransferSnapshot(long received, long? total, TimeSpan elapsed)
        {
            return new MediaTransferProgress
            {
                ReceivedBytes = received,
                TotalBytes = total,
                BytesPerSecond = elapsed.TotalSeconds > 0 ? received / elapsed.TotalSeconds : null
            };
        }

        /// <summary>Reserves a resource gate and subscribes to its current and subsequent transfer snapshots.</summary>
        /// <param name="key">The authoritative resource lookup identity.</param>
        /// <param name="progress">The optional observer joining this request.</param>
        /// <returns>The reserved gate and optional subscription retained until this caller completes or cancels.</returns>
        private (ResourceTransfer Transfer, ProgressSubscription? Subscription) ReserveTransfer(string key, IProgress<MediaTransferProgress>? progress)
        {
            ResourceTransfer transfer;
            lock (_resourceGate)
            {
                if (!_transfers.TryGetValue(key, out transfer!))
                {
                    transfer = new ResourceTransfer();
                    _transfers.Add(key, transfer);
                }

                transfer.Users++;
            }

            ProgressSubscription? subscription = null;
            if (progress is not null)
            {
                subscription = new ProgressSubscription(progress);
                MediaTransferProgress? latest;
                long version;
                lock (transfer.ProgressGate)
                {
                    transfer.Observers.Add(subscription);
                    latest = transfer.Latest;
                    version = transfer.ProgressVersion;
                }

                if (latest is not null)
                {
                    NotifyProgress(subscription, latest, version);
                }
            }

            return (transfer, subscription);
        }

        /// <summary>Releases one subscription and removes unused resource gates without retaining an unbounded map.</summary>
        /// <param name="key">The resource identity originally reserved.</param>
        /// <param name="transfer">The exact reserved gate.</param>
        /// <param name="subscription">The optional observer leaving this request.</param>
        /// <param name="entered">Whether this caller acquired the resource semaphore.</param>
        private void ReleaseTransfer(string key, ResourceTransfer transfer, ProgressSubscription? subscription, bool entered)
        {
            if (subscription is not null)
            {
                lock (transfer.ProgressGate)
                {
                    transfer.Observers.Remove(subscription);
                }

                lock (subscription.Gate)
                {
                    subscription.IsDisposed = true;
                    subscription.Pending = null;
                }
            }

            if (entered)
            {
                transfer.Gate.Release();
            }

            lock (_resourceGate)
            {
                transfer.Users--;
                if (transfer.Users == 0)
                {
                    _transfers.Remove(key);
                    transfer.Gate.Dispose();
                }
            }
        }

        /// <summary>Serializes snapshots so a joining observer never receives an older snapshot after a newer one.</summary>
        /// <param name="transfer">The resource-specific subscribers.</param>
        /// <param name="snapshot">The measured transfer state.</param>
        private static void ReportProgress(ResourceTransfer transfer, MediaTransferProgress snapshot)
        {
            ProgressSubscription[] observers;
            long version;
            lock (transfer.ProgressGate)
            {
                transfer.Latest = snapshot;
                version = ++transfer.ProgressVersion;
                observers = transfer.Observers.ToArray();
            }

            foreach (var observer in observers)
            {
                NotifyProgress(observer, snapshot, version);
            }
        }

        /// <summary>Keeps an observer failure from aborting a validated media transfer shared by other callers.</summary>
        /// <param name="subscription">The progress receiver and its ordered pending state.</param>
        /// <param name="snapshot">The measured state to deliver.</param>
        /// <param name="version">The snapshot's monotonic transfer version.</param>
        private static void NotifyProgress(ProgressSubscription subscription, MediaTransferProgress snapshot, long version)
        {
            lock (subscription.Gate)
            {
                if (subscription.IsDisposed || version <= subscription.LatestVersion)
                {
                    return;
                }

                subscription.LatestVersion = version;
                subscription.Pending = snapshot;
                if (subscription.IsReporting)
                {
                    return;
                }

                subscription.IsReporting = true;
            }

            while (true)
            {
                MediaTransferProgress? pending;
                lock (subscription.Gate)
                {
                    pending = subscription.IsDisposed ? null : subscription.Pending;
                    subscription.Pending = null;
                    if (pending is null)
                    {
                        subscription.IsReporting = false;
                        return;
                    }
                }

                try
                {
                    subscription.Observer.Report(pending);
                }
                catch (Exception)
                {
                    // Progress observers do not own the transfer or its cache publication.
                }
            }
        }

        /// <summary>Removes evictable aliases and files while preserving pinned downloads and imported files.</summary>
        /// <param name="cancellationToken">Cancels cleanup.</param>
        /// <returns>The number of physical objects removed.</returns>
        public async Task<int> ClearCacheAsync(CancellationToken cancellationToken = default)
        {
            return await EnforceLimitAsync(0, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Evicts least-recently-used unpinned objects to meet an automatic-cache byte budget.</summary>
        /// <param name="maxBytes">The allowed number of unpinned bytes, excluding pinned downloads.</param>
        /// <param name="cancellationToken">Cancels cleanup.</param>
        /// <returns>The number of physical objects removed.</returns>
        /// <exception cref="ArgumentOutOfRangeException">The budget is negative.</exception>
        public async Task<int> EnforceLimitAsync(long maxBytes, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(maxBytes);
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var index = await LoadIndexAsync(cancellationToken).ConfigureAwait(false);
                var objects = index.Values.GroupBy(entry => entry.ContentHash, StringComparer.Ordinal)
                    .Where(group => !group.Any(entry => entry.KeepOffline))
                    .Select(group => new { Hash = group.Key, Length = group.Max(entry => entry.Length), LastUse = group.Max(entry => entry.LastAccessUtc) })
                    .OrderBy(item => item.LastUse).ToArray();
                var total = objects.Sum(item => item.Length);
                var removedObjects = new HashSet<string>(StringComparer.Ordinal);
                foreach (var item in objects)
                {
                    if (maxBytes != 0 && total <= maxBytes)
                    {
                        break;
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    if (_validationReaders.ContainsKey(item.Hash))
                    {
                        continue;
                    }

                    removedObjects.Add(item.Hash);
                    total -= item.Length;
                }

                if (removedObjects.Count == 0)
                {
                    return 0;
                }

                var candidates = index.Where(pair => !removedObjects.Contains(pair.Value.ContentHash)).ToDictionary(StringComparer.Ordinal);
                // Keep the previous index and every file intact if persisting the cleanup decision fails.
                await SaveIndexAsync(candidates, cancellationToken).ConfigureAwait(false);
                var removed = 0;
                foreach (var hash in removedObjects)
                {
                    var path = GetObjectPath(hash);
                    if (File.Exists(path))
                    {
                        File.Delete(path);
                        removed++;
                    }
                }

                return removed;
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>Releases synchronization resources; the caller retains ownership of the HTTP client.</summary>
        public void Dispose()
        {
            _gate.Dispose();
        }

        /// <summary>Builds a managed path only from a validated content digest.</summary>
        /// <param name="hash">The lowercase SHA-256 digest.</param>
        /// <returns>The content-addressed object path.</returns>
        private string GetObjectPath(string hash)
        {
            var normalized = NormalizeHash(hash) ?? throw new InvalidDataException("A cache object requires a SHA-256 digest.");
            var canonical = Path.Combine(_root, "Objects", normalized[..2], normalized);
            var legacy = Path.Combine(_root, "objects", normalized[..2], normalized);
            return !File.Exists(canonical) && File.Exists(legacy) ? legacy : canonical;
        }

        /// <summary>Validates a digest without allowing it to become a filesystem path fragment.</summary>
        /// <param name="hash">The optional expected digest.</param>
        /// <returns>The lowercase digest, or null when unknown.</returns>
        /// <exception cref="ArgumentException">The digest is not SHA-256 hexadecimal.</exception>
        private static string? NormalizeHash(string? hash)
        {
            if (string.IsNullOrWhiteSpace(hash))
            {
                return null;
            }

            if (hash.Length != 64 || !hash.All(Uri.IsHexDigit))
            {
                throw new ArgumentException("A resource SHA-256 digest must contain 64 hexadecimal characters.", nameof(hash));
            }

            return hash.ToLowerInvariant();
        }

        /// <summary>Checks a completed file against known metadata before it becomes playable.</summary>
        /// <param name="path">The file to validate.</param>
        /// <param name="expectedHash">The optional expected digest.</param>
        /// <param name="expectedLength">The optional expected byte length.</param>
        /// <param name="cancellationToken">Cancels hashing.</param>
        /// <returns>The observed byte length.</returns>
        /// <exception cref="EndOfStreamException">The media file contains no bytes.</exception>
        /// <exception cref="InvalidDataException">The file does not match its descriptor.</exception>
        private static async Task<long> ValidateFileAsync(string path, string? expectedHash, long? expectedLength, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var length = new FileInfo(path).Length;
            ValidateLength(length, expectedLength);
            if (expectedHash is not null)
            {
                await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                    81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
                var digest = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
                ValidateDigest(Convert.ToHexStringLower(digest), expectedHash);
            }

            return length;
        }

        /// <summary>Rejects empty or truncated media before either publication or reuse.</summary>
        private static void ValidateLength(long length, long? expectedLength)
        {
            if (length == 0)
            {
                throw new EndOfStreamException("The media file is empty.");
            }
            if (expectedLength is not null && expectedLength != length)
            {
                throw new InvalidDataException("The media file length does not match its descriptor.");
            }
        }

        /// <summary>Compares an observed digest with the resource's normalized expected SHA-256.</summary>
        private static void ValidateDigest(string actualHash, string? expectedHash)
        {
            if (expectedHash is not null && actualHash != expectedHash)
            {
                throw new InvalidDataException("The media file SHA-256 digest does not match its descriptor.");
            }
        }

        /// <summary>Tracks only callers currently resolving the same resource identity.</summary>
        private sealed class ResourceTransfer
        {
            /// <summary>Serializes transfer preparation for this resource alone.</summary>
            public SemaphoreSlim Gate { get; } = new(1, 1);
            /// <summary>Serializes observer registration and snapshot delivery.</summary>
            public object ProgressGate { get; } = new();
            /// <summary>Stores live observers retained by their own request lifetimes.</summary>
            public List<ProgressSubscription> Observers { get; } = new();
            /// <summary>Stores the latest actual transfer snapshot for a joining caller.</summary>
            public MediaTransferProgress? Latest { get; set; }
            /// <summary>Orders snapshots against subscription replay without holding locks during observer callbacks.</summary>
            public long ProgressVersion { get; set; }
            /// <summary>Counts owners and waiters under the cache's resource-map lock.</summary>
            public int Users { get; set; }
        }

        /// <summary>Delivers ordered, coalesced progress to one caller without invoking its code under cache locks.</summary>
        private sealed class ProgressSubscription
        {
            /// <summary>Creates one request-scoped progress receiver.</summary>
            /// <param name="observer">The caller's non-owning progress receiver.</param>
            public ProgressSubscription(IProgress<MediaTransferProgress> observer)
            {
                Observer = observer;
            }

            /// <summary>Protects only pending notification state.</summary>
            public object Gate { get; } = new();
            /// <summary>Gets the receiver owned by the requesting caller.</summary>
            public IProgress<MediaTransferProgress> Observer { get; }
            /// <summary>Stores the newest pending snapshot while another callback is reporting.</summary>
            public MediaTransferProgress? Pending { get; set; }
            /// <summary>Rejects an older replay that arrives after a newer snapshot.</summary>
            public long LatestVersion { get; set; } = -1;
            /// <summary>Allows only one callback drainer per subscriber.</summary>
            public bool IsReporting { get; set; }
            /// <summary>Rejects pending delivery after the caller has left the resource gate.</summary>
            public bool IsDisposed { get; set; }
        }
    }
}
