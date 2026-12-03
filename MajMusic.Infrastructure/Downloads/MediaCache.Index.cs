#nullable enable

using System.Text.Json;

namespace MajMusic.Infrastructure.Downloads
{
    public sealed partial class MediaCache
    {
        /// <summary>Contains persisted lookup aliases and their retention decisions.</summary>
        private Dictionary<string, CacheEntry>? _index;

        /// <summary>Persists a legacy index at its current location on the next successful publication.</summary>
        private bool _indexNeedsUpgrade;

        /// <summary>Serializes only local cache metadata.</summary>
        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

        /// <summary>Loads and validates persisted cache metadata without issuing network requests.</summary>
        /// <param name="cancellationToken">Cancels the local read.</param>
        /// <returns>The mutable in-memory index protected by the cache gate.</returns>
        /// <exception cref="InvalidDataException">The local cache index is malformed.</exception>
        private async Task<Dictionary<string, CacheEntry>> LoadIndexAsync(CancellationToken cancellationToken)
        {
            if (_index is not null)
            {
                return _index;
            }

            var indexPath = Path.Combine(_indexRoot, "index.json");
            var fromLegacyLocation = !File.Exists(indexPath) && File.Exists(Path.Combine(_root, "index.json"));
            if (fromLegacyLocation)
            {
                indexPath = Path.Combine(_root, "index.json");
            }
            if (!File.Exists(indexPath))
            {
                _index = new Dictionary<string, CacheEntry>(StringComparer.Ordinal);
                return _index;
            }

            try
            {
                await using var stream = File.OpenRead(indexPath);
                var index = await JsonSerializer.DeserializeAsync<Dictionary<string, CacheEntry>>(stream, JsonOptions, cancellationToken).ConfigureAwait(false)
                    ?? throw new InvalidDataException("The cache index is empty.");
                foreach (var (key, entry) in index)
                {
                    if (entry is null || NormalizeHash(entry.ContentHash) is not { } hash || hash != entry.ContentHash || entry.Length < 0
                        || key.StartsWith("sha256:", StringComparison.Ordinal) && key != "sha256:" + hash)
                    {
                        throw new InvalidDataException("The cache index contains an invalid object descriptor.");
                    }
                }

                // Upgrade indexes created before canonical hash aliases were stored, preserving every existing pin.
                var needsUpgrade = fromLegacyLocation;
                foreach (var group in index.Values.GroupBy(entry => entry.ContentHash, StringComparer.Ordinal).ToArray())
                {
                    var canonical = new CacheEntry
                    {
                        ContentHash = group.Key,
                        Length = group.Max(entry => entry.Length),
                        KeepOffline = group.Any(entry => entry.KeepOffline),
                        LastAccessUtc = group.Max(entry => entry.LastAccessUtc)
                    };
                    var key = "sha256:" + group.Key;
                    if (index.GetValueOrDefault(key) != canonical)
                    {
                        index[key] = canonical;
                        needsUpgrade = true;
                    }
                }

                _indexNeedsUpgrade = needsUpgrade;
                return _index = index;
            }
            catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidDataException)
            {
                throw new InvalidDataException("The cache index is invalid; existing files have been preserved.", exception);
            }
        }

        /// <summary>Commits verified URI and hash aliases without mutating the previous index before persistence succeeds.</summary>
        /// <param name="index">The previous validated index.</param>
        /// <param name="uriKey">The optional hashed address alias.</param>
        /// <param name="contentHash">The validated content digest.</param>
        /// <param name="length">The completed file length.</param>
        /// <param name="cancellationToken">Cancels publication before the atomic commit.</param>
        /// <returns>A task representing the durable alias update.</returns>
        private async Task PublishAliasesAsync(Dictionary<string, CacheEntry> index, string? uriKey, string contentHash, long length, CancellationToken cancellationToken)
        {
            var hashKey = "sha256:" + contentHash;
            var canonical = index.GetValueOrDefault(hashKey);
            // Pinned objects never participate in LRU eviction, so a verified hit needs no timestamp write.
            if (!_indexNeedsUpgrade && canonical is { KeepOffline: true } && canonical.Length == length
                && (uriKey is null || index.GetValueOrDefault(uriKey) is { KeepOffline: true } alias
                    && alias.ContentHash == contentHash && alias.Length == length))
            {
                return;
            }

            var entry = new CacheEntry
            {
                ContentHash = contentHash,
                Length = length,
                KeepOffline = true,
                LastAccessUtc = DateTimeOffset.UtcNow
            };
            var updated = new Dictionary<string, CacheEntry>(index, StringComparer.Ordinal) { [hashKey] = entry };
            if (uriKey is not null)
            {
                // The URI alias is only the latest verified content; it does not override an explicit expected digest.
                updated[uriKey] = entry;
            }

            await SaveIndexAsync(updated, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Publishes a candidate index by replacing it only after a successful complete write.</summary>
        /// <param name="candidate">The complete index to commit.</param>
        /// <param name="cancellationToken">Cancels serialization before publication.</param>
        /// <returns>A task representing the completed index publication.</returns>
        private async Task SaveIndexAsync(Dictionary<string, CacheEntry> candidate, CancellationToken cancellationToken)
        {
            Directory.CreateDirectory(_indexRoot);
            var temporary = Path.Combine(_indexRoot, $"index.{Guid.NewGuid():N}.tmp");
            try
            {
                await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
                {
                    await JsonSerializer.SerializeAsync(stream, candidate, JsonOptions, cancellationToken).ConfigureAwait(false);
                }

                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporary, Path.Combine(_indexRoot, "index.json"), true);
                _index = candidate;
                _indexNeedsUpgrade = false;
            }
            finally
            {
                File.Delete(temporary);
            }
        }

        /// <summary>Stores one local lookup alias and its offline-retention decision.</summary>
        private sealed record CacheEntry
        {
            /// <summary>Gets the validated SHA-256 object identity.</summary>
            public required string ContentHash { get; init; }

            /// <summary>Gets the validated completed length in bytes.</summary>
            public long Length { get; init; }

            /// <summary>Gets whether automatic cleanup must preserve this object.</summary>
            public bool KeepOffline { get; init; }

            /// <summary>Gets the latest successful access time for eviction ordering.</summary>
            public DateTimeOffset LastAccessUtc { get; init; }
        }
    }
}
