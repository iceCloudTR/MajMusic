#nullable enable

using System.Buffers;
using System.IO.Compression;
using System.Net;
using MajMusic.Core.Abstractions;
using MajMusic.Core.Models;

namespace MajMusic.Infrastructure.Application
{
    public sealed partial class MusicWorkspace : ITrackArchiveWorkspace
    {
        /// <summary>Caps a full-size artwork response before it can be added to an archive.</summary>
        private const int MaximumArchiveCoverBytes = 32 * 1024 * 1024;

        /// <summary>Preserves the document provider's cover size limit when streaming an imported original.</summary>
        private const int MaximumDocumentCoverBytes = 64 * 1024 * 1024;

        /// <inheritdoc />
        public async Task WriteTrackArchiveAsync(MusicTrack track, Stream destination, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(track);
            ArgumentNullException.ThrowIfNull(destination);
            await WithChartPreviewSourceAsync(track, true, async (source, token) =>
            {
                var audio = await ResolveArchiveAudioAsync(source, token).ConfigureAwait(false);
                await using (var archive = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true))
                {
                    await WriteArchiveEntryAsync(archive, "track", audio, token).ConfigureAwait(false);
                    await WriteArchiveEntryAsync(archive, "maidata", source.ChartPath, token).ConfigureAwait(false);
                    await WriteArchiveCoverAsync(archive, source.Track, token).ConfigureAwait(false);
                    await WriteArchiveEntryAsync(archive, "pv", source.VideoPath, token).ConfigureAwait(false);
                }

                await ValidatePreviewSourceAsync(source, token).ConfigureAwait(false);
                return true;
            }, cancellationToken, allowMissingChart: track.RemoteId is null || !IsOnline).ConfigureAwait(false);
        }

        /// <summary>Uses an imported original directly and resolves managed audio through its owning cache or endpoint.</summary>
        /// <param name="source">The source captured for this archive.</param>
        /// <param name="token">Cancels managed audio resolution.</param>
        /// <returns>The original file or granted document reference to stream into the ZIP.</returns>
        private async Task<string> ResolveArchiveAudioAsync(ChartPreviewSource source, CancellationToken token)
        {
            if (!RequiresManagedMedia(source.Track) && source.Track.Audio.LocalPath is { Length: > 0 } original)
            {
                return original;
            }

            try
            {
                return await ResolvePreviewAudioAsync(source, token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is FileNotFoundException or InvalidOperationException
                && !IsOnline && source.Track.RemoteId is not null)
            {
                throw new InvalidOperationException("这首歌尚未下载，请开启在线模式后再试。", exception);
            }
        }

        /// <summary>Streams imported artwork directly, using the usual managed or cached fallback when needed.</summary>
        /// <param name="archive">The private ZIP receiving the optional cover.</param>
        /// <param name="track">The source-scoped track being exported.</param>
        /// <param name="token">Cancels cover resolution and copying.</param>
        /// <returns>A task representing the optional cover entry.</returns>
        private async Task WriteArchiveCoverAsync(ZipArchive archive, MusicTrack track, CancellationToken token)
        {
            if (!RequiresManagedMedia(track) && track.Cover?.LocalPath is { Length: > 0 } original)
            {
                Stream? input;
                try
                {
                    input = await OpenArchiveAssetAsync(original, token).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // A previously cached display cover may still exist when its original is unavailable.
                    input = null;
                }

                if (input is not null)
                {
                    await using (input)
                    {
                        await CopyArchiveEntryAsync(archive, "bg", original, input, token).ConfigureAwait(false);
                    }
                    return;
                }
            }

            var cover = await ResolveArchiveCoverAsync(track, token).ConfigureAwait(false);
            await WriteArchiveEntryAsync(archive, "bg", cover, token).ConfigureAwait(false);
        }

        /// <summary>Prefers original artwork from the current endpoint and falls back when the route is unavailable.</summary>
        /// <param name="track">The source-scoped chart being packaged.</param>
        /// <param name="token">Cancels cover resolution.</param>
        /// <returns>The original artwork, an available cached cover, or null.</returns>
        private async Task<string?> ResolveArchiveCoverAsync(MusicTrack track, CancellationToken token)
        {
            if (IsOnline && track.RemoteId is { } remoteId)
            {
                var connection = GetConnection(GetEndpointForTrack(track));
                using var lifetime = connection.CreateCancellation(token);
                var server = await connection.Provider.GetServerAsync(lifetime.Token).ConfigureAwait(false);
                if (server.Id != track.SourceId)
                {
                    throw new InvalidOperationException("接入点的音乐来源已更改，请重新同步音乐库。");
                }

                var address = connection.Provider.GetFullCoverAddress(remoteId);
                try
                {
                    return await _cache.GetPreviewAsync(ScopeResourceForCache(track, new MediaResource { RemoteUri = address }),
                        address, MaximumArchiveCoverBytes, connection.MediaClient, lifetime.Token).ConfigureAwait(false);
                }
                catch (Exception exception) when (IsMissingArchiveAsset(exception))
                {
                }
            }

            try
            {
                return await ResolveCoverAsync(track, token).ConfigureAwait(false);
            }
            catch (Exception exception) when (IsMissingArchiveAsset(exception))
            {
                return null;
            }
        }

        /// <summary>Checks whether this source does not provide an optional asset route.</summary>
        /// <param name="exception">The asset request failure.</param>
        /// <returns>Whether the request should be treated as absence.</returns>
        private static bool IsMissingArchiveAsset(Exception exception)
        {
            return exception is FileNotFoundException or EndOfStreamException
                or HttpRequestException { StatusCode: HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented };
        }

        /// <summary>Copies one available source into a conventional entry without re-encoding its bytes.</summary>
        /// <param name="archive">The staged ZIP receiving the entry.</param>
        /// <param name="stem">The fixed Maj filename stem.</param>
        /// <param name="reference">The local file or granted document URI, or null for an absent sidecar.</param>
        /// <param name="token">Cancels opening and copying the stream.</param>
        /// <returns>A task that completes when the entry is closed.</returns>
        private async Task WriteArchiveEntryAsync(ZipArchive archive, string stem, string? reference, CancellationToken token)
        {
            if (reference is null)
            {
                return;
            }

            await using var source = await OpenArchiveAssetAsync(reference, token).ConfigureAwait(false);
            await CopyArchiveEntryAsync(archive, stem, reference, source, token).ConfigureAwait(false);
        }

        /// <summary>Copies an open source into a named ZIP entry, preserving its original bytes and format.</summary>
        /// <param name="archive">The staged ZIP receiving the entry.</param>
        /// <param name="stem">The conventional asset name without its extension.</param>
        /// <param name="reference">The source path or document URI used to identify its format.</param>
        /// <param name="source">The caller-owned stream positioned at the start of the asset.</param>
        /// <param name="token">Cancels reading or writing the asset.</param>
        /// <returns>A task that completes after the entry has been closed.</returns>
        private async Task CopyArchiveEntryAsync(ZipArchive archive, string stem, string reference, Stream source, CancellationToken token)
        {
            var prefix = new byte[12];
            var size = await source.ReadAtLeastAsync(prefix, prefix.Length, false, token).ConfigureAwait(false);
            if (size == 0)
            {
                throw new InvalidDataException("歌曲包包含空文件。");
            }

            var name = reference;
            if (stem == "track" && _documentStorage?.CanHandle(reference) == true)
            {
                name = (await _documentStorage.GetFileReferenceAsync(reference, token).ConfigureAwait(false)).Name;
            }
            var extension = ArchiveAssetExtension(stem, name, prefix.AsSpan(0, size));
            var compression = stem == "maidata" ? CompressionLevel.Fastest : CompressionLevel.NoCompression;
            var entry = archive.CreateEntry(stem + extension, compression);
            await using var output = await entry.OpenAsync(token).ConfigureAwait(false);
            await output.WriteAsync(prefix.AsMemory(0, size), token).ConfigureAwait(false);
            if (stem != "bg" || !DocumentReference.IsContentUri(reference))
            {
                await source.CopyToAsync(output, token).ConfigureAwait(false);
                return;
            }

            var remaining = MaximumDocumentCoverBytes - size;
            var buffer = ArrayPool<byte>.Shared.Rent(81920);
            try
            {
                int count;
                while ((count = await source.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
                {
                    if (count > remaining)
                    {
                        throw new InvalidDataException("歌曲封面文件过大。");
                    }
                    remaining -= count;
                    await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        /// <summary>Reads an original document through its grant, or a regular file through the filesystem.</summary>
        /// <param name="reference">The source file or content URI.</param>
        /// <param name="token">Cancels opening the source.</param>
        /// <returns>The caller-owned read stream.</returns>
        private async Task<Stream> OpenArchiveAssetAsync(string reference, CancellationToken token)
        {
            if (!DocumentReference.IsContentUri(reference))
            {
                return new FileStream(reference, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
            }

            if (_documentStorage?.CanHandle(reference) == true)
            {
                return await _documentStorage.OpenReadAsync(reference, token).ConfigureAwait(false);
            }

            return await (_mediaStorageAccess ?? throw new NotSupportedException("无法读取此歌曲文件。"))
                .OpenReadAsync(reference, token).ConfigureAwait(false);
        }

        /// <summary>Identifies common stored formats even when the cache or document URI omits an extension.</summary>
        /// <param name="stem">The archive's conventional entry stem.</param>
        /// <param name="name">The original local path, document display name, or opaque reference.</param>
        /// <param name="prefix">The leading bytes already read from the file.</param>
        /// <returns>The extension for the portable entry.</returns>
        private static string ArchiveAssetExtension(string stem, string name, ReadOnlySpan<byte> prefix)
        {
            if (stem == "maidata")
            {
                return ".txt";
            }
            if (stem == "pv")
            {
                return ".mp4";
            }

            var extension = DocumentReference.IsContentUri(name) ? string.Empty : Path.GetExtension(name).ToLowerInvariant();
            if (stem == "bg")
            {
                if (prefix.Length >= 4 && prefix[0] == 137 && prefix[1..].StartsWith("PNG"u8))
                {
                    return ".png";
                }
                if (prefix.Length >= 12 && prefix[8..].StartsWith("WEBP"u8))
                {
                    return ".webp";
                }
                return extension is ".jpeg" or ".png" or ".webp" ? extension : ".jpg";
            }

            if (prefix.StartsWith("OggS"u8))
            {
                return ".ogg";
            }
            if (prefix.StartsWith("fLaC"u8))
            {
                return ".flac";
            }
            if (prefix.Length >= 12 && prefix[8..].StartsWith("WAVE"u8))
            {
                return ".wav";
            }
            if (prefix.Length >= 8 && prefix[4..].StartsWith("ftyp"u8))
            {
                return ".m4a";
            }
            if (prefix.Length >= 2 && prefix[0] == 255 && (prefix[1] & 0xf6) == 0xf0)
            {
                return ".aac";
            }
            return extension is ".ogg" or ".opus" or ".wav" or ".aac" or ".flac" or ".m4a" ? extension : ".mp3";
        }
    }
}
