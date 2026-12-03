#nullable enable

using MajMusic.Core.Abstractions;
using MajMusic.Core.Models;

namespace MajMusic.Infrastructure.Application
{
    public sealed partial class MusicWorkspace : IMajViewPreviewHost
    {
        private readonly Func<ChartPreviewAssets, Func<string, CancellationToken, Task<Stream>>, IMajViewPreviewSession>? _createNativePreview;

        /// <inheritdoc />
        public bool UsesNativeChartPreview => _createNativePreview is not null;

        /// <inheritdoc />
        public Task<CachedNativeChartPreview?> TryPrepareCachedNativePreviewAsync(MusicTrack track, bool includeVideo,
            CancellationToken cancellationToken = default)
        {
            return UsesNativeChartPreview
                ? WithChartPreviewSourceAsync(track, includeVideo, PrepareCachedNativePreviewAsync, cancellationToken,
                    allowMissingChart: true, cachedOnly: true)
                : Task.FromResult<CachedNativeChartPreview?>(null);

            async Task<CachedNativeChartPreview?> PrepareCachedNativePreviewAsync(ChartPreviewSource source, CancellationToken token)
            {
                var selected = source.Track;
                var managed = RequiresManagedMedia(selected);
                // When an online PV still needs resolution, let the explicit opening keep its normal retrieval path.
                if (source.ChartPath is not { } chartPath
                    || includeVideo && IsOnline && selected.RemoteId is not null && source.VideoPath is null)
                {
                    return null;
                }
                var audioPath = managed
                    ? await ReadPreviewCacheAsync(selected, selected.Audio, token).ConfigureAwait(false)
                    : selected.Audio.LocalPath;
                var coverPath = managed
                    ? await ReadPreviewCacheAsync(selected, selected.Cover, token).ConfigureAwait(false)
                    : selected.Cover?.LocalPath;
                if (audioPath is null || managed && IsOnline && selected.Cover is not null && coverPath is null
                    || ReadPreviewStamp(chartPath) is not { } chartStamp || ReadPreviewStamp(audioPath) is not { } audioStamp)
                {
                    return null;
                }
                var coverStamp = ReadPreviewStamp(coverPath);
                var videoStamp = ReadPreviewStamp(source.VideoPath);
                var (text, difficulties) = await ReadPlayableChartAsync(chartPath, token).ConfigureAwait(false);
                await ValidatePreviewSourceAsync(source, token).ConfigureAwait(false);
                var assets = new ChartPreviewAssets(text, audioPath, coverStamp is null ? null : coverPath,
                    videoStamp is null ? null : source.VideoPath, difficulties);
                return new CachedNativeChartPreview(CreatePreviewSession(assets), async validation =>
                {
                    await ValidatePreviewSourceAsync(source, validation).ConfigureAwait(false);
                    if (!managed && (FindLocalPreviewAsset(selected.Chart, audioPath, "maidata.txt") != chartPath
                        || includeVideo && FindLocalPreviewAsset(selected.Video, audioPath, "pv.mp4", "mv.mp4", "bg.mp4") != source.VideoPath))
                    {
                        return false;
                    }
                    return ReadPreviewStamp(chartPath) == chartStamp && ReadPreviewStamp(audioPath) == audioStamp
                        && ReadPreviewStamp(coverPath) == coverStamp && ReadPreviewStamp(source.VideoPath) == videoStamp;
                });
            }
        }

        private static (long Length, long Modified)? ReadPreviewStamp(string? path)
        {
            if (path is null || DocumentReference.IsContentUri(path))
            {
                return null;
            }
            var file = new FileInfo(path);
            return file.Exists ? (file.Length, file.LastWriteTimeUtc.Ticks) : null;
        }

        /// <inheritdoc />
        public async Task<IMajViewPreviewSession> CreateMajViewPreviewAsync(MusicTrack track, bool includeVideo,
            CancellationToken cancellationToken = default)
        {
            EnsureMajViewAvailable(cancellationToken);
            var assets = await ResolveChartPreviewAsync(track, includeVideo, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return CreatePreviewSession(assets);
        }

        private IMajViewPreviewSession CreatePreviewSession(ChartPreviewAssets assets) =>
            (_createNativePreview ?? throw new NotSupportedException("当前宿主没有配置谱面预览。"))(assets, OpenPreviewMediaAsync);

        private void EnsureMajViewAvailable(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_stateGate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
            }
        }

        private Task<Stream> OpenPreviewMediaAsync(string path, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (DocumentReference.IsContentUri(path))
            {
                if (_documentStorage?.CanHandle(path) == true)
                {
                    return _documentStorage.OpenReadAsync(path, cancellationToken);
                }
                if (_mediaStorageAccess?.CanHandle(path) == true)
                {
                    return _mediaStorageAccess.OpenReadAsync(path, cancellationToken);
                }
                throw new FileNotFoundException("无法读取预览资源。");
            }
            return Task.FromResult<Stream>(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                64 * 1024, FileOptions.Asynchronous));
        }
    }
}
