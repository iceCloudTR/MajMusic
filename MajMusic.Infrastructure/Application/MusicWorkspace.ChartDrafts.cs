#nullable enable

using System.Text;
using MajMusic.Core.Abstractions;
using MajMusic.Core.Models;
using MajMusic.Infrastructure.Import;

namespace MajMusic.Infrastructure.Application
{
    public sealed partial class MusicWorkspace : IChartDraftWorkspace
    {
        private static readonly UTF8Encoding DraftEncoding = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        /// <inheritdoc />
        public ChartPreviewAssets PrepareChartDraft(ChartPreviewAssets assets, string chartText, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(assets);
            ArgumentNullException.ThrowIfNull(chartText);
            cancellationToken.ThrowIfCancellationRequested();
            if (DraftEncoding.GetByteCount(chartText) > MaximumChartBytes)
            {
                throw new InvalidDataException("谱面文件过大。");
            }

            var difficulties = FindChartDifficulties(chartText, cancellationToken);
            if (difficulties.Count == 0)
            {
                throw new InvalidDataException("至少保留一个含音符的难度。");
            }

            return assets with { ChartText = chartText, Difficulties = difficulties };
        }

        /// <inheritdoc />
        public Task<IMajViewPreviewSession> CreateDraftMajViewPreviewAsync(ChartPreviewAssets assets, string chartText,
            CancellationToken cancellationToken = default)
        {
            EnsureMajViewAvailable(cancellationToken);
            var draft = PrepareChartDraft(assets, chartText, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(CreatePreviewSession(draft));
        }

        /// <inheritdoc />
        public async Task<ChartPreviewAssets> CreateBlankChartAsync(string audioPath, string? title = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(audioPath);
            cancellationToken.ThrowIfCancellationRequested();
            string fileName;
            if (DocumentReference.IsContentUri(audioPath))
            {
                var storage = _documentStorage ?? throw new NotSupportedException("当前平台无法打开此音频文件。");
                fileName = (await storage.GetFileReferenceAsync(audioPath, cancellationToken).ConfigureAwait(false)).Name;
            }
            else
            {
                audioPath = Path.GetFullPath(audioPath);
                fileName = Path.GetFileName(audioPath);
            }

            if (!LocalMusicScanner.SupportsAudio(fileName))
            {
                throw new NotSupportedException("请选择 MP3、WAV、OGG、Opus、AAC、FLAC 或 M4A 音频。");
            }

            await using var stream = await OpenPreviewMediaAsync(audioPath, cancellationToken).ConfigureAwait(false);
            if (await stream.ReadAsync(new byte[1], cancellationToken).ConfigureAwait(false) == 0)
            {
                throw new InvalidDataException("音频文件为空。");
            }

            var chartTitle = string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(fileName) : title;
            chartTitle = chartTitle.Replace('\r', ' ').Replace('\n', ' ').Trim();
            var text = $$"""
                &title={{chartTitle}}
                &artist=
                &des=
                &first=0
                &wholebpm=120
                &lv_5=1
                &inote_5=(120){4}
                1,,,,
                E
                """;
            return PrepareChartDraft(new ChartPreviewAssets(text, audioPath, null, null, []), text, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<MusicTrack> SaveChartCopyAsync(ChartPreviewAssets assets, string chartText, string? folderName,
            CancellationToken cancellationToken = default)
        {
            var draft = PrepareChartDraft(assets, chartText, cancellationToken);
            var chartBytes = DraftEncoding.GetBytes(draft.ChartText);
            using var chart = new MemoryStream(chartBytes, writable: false);
            var header = await MaidataHeader.ReadAsync(chart, cancellationToken, headerOnly: false).ConfigureAwait(false);
            var preferredName = ResolveChartFolderName(folderName, header.Title);
            var charts = Path.Combine(DataDirectory, "MaiCharts");
            var staging = Path.Combine(DataDirectory, ".chart-copy-" + Guid.NewGuid().ToString("N"));
            lock (_stateGate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
            }

            Directory.CreateDirectory(charts);
            if ((File.GetAttributes(charts) & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("无法在链接目录中保存谱面副本。");
            }

            Directory.CreateDirectory(staging);
            string? incomplete = staging;
            try
            {
                await File.WriteAllBytesAsync(Path.Combine(staging, "maidata.txt"), chartBytes, cancellationToken).ConfigureAwait(false);
                await CopyChartAssetAsync(staging, "track", draft.AudioPath, cancellationToken).ConfigureAwait(false);
                if (draft.CoverPath is { } cover)
                {
                    await CopyChartAssetAsync(staging, "bg", cover, cancellationToken).ConfigureAwait(false);
                }
                if (draft.VideoPath is { } video)
                {
                    await CopyChartAssetAsync(staging, "pv", video, cancellationToken).ConfigureAwait(false);
                }

                await _metadataGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    incomplete = PublishChartDirectory(staging, charts, preferredName);
                    var scan = await _scanner.ScanAsync(incomplete, cancellationToken).ConfigureAwait(false);
                    var track = scan.Tracks.SingleOrDefault() ?? throw new InvalidDataException("无法将谱面副本加入本地曲库。");
                    track = track with
                    {
                        Title = header.Title.Length == 0 ? track.Title : header.Title,
                        Artist = header.Artist,
                        Designer = header.Designer
                    };
                    await _library.UpsertTracksAsync([track], cancellationToken).ConfigureAwait(false);
                    incomplete = null;
                    return track;
                }
                finally
                {
                    // Complete cleanup before unlocking so another import cannot index a partial save.
                    if (incomplete is not null && !string.Equals(incomplete, staging, StringComparison.Ordinal))
                    {
                        DeleteIncompleteChartDirectory(incomplete);
                        incomplete = null;
                    }
                    _metadataGate.Release();
                }
            }
            finally
            {
                if (incomplete is not null)
                {
                    DeleteIncompleteChartDirectory(incomplete);
                }
            }
        }

        private async Task CopyChartAssetAsync(string destination, string stem, string reference, CancellationToken token)
        {
            await using var input = await OpenPreviewMediaAsync(reference, token).ConfigureAwait(false);
            var prefix = new byte[12];
            var count = await input.ReadAtLeastAsync(prefix, prefix.Length, throwOnEndOfStream: false, token).ConfigureAwait(false);
            if (count == 0)
            {
                throw new InvalidDataException("谱面使用的媒体文件为空。");
            }

            var name = stem == "track" && _documentStorage?.CanHandle(reference) == true
                ? (await _documentStorage.GetFileReferenceAsync(reference, token).ConfigureAwait(false)).Name
                : reference;
            var extension = ArchiveAssetExtension(stem, name, prefix.AsSpan(0, count));
            await using var output = new FileStream(Path.Combine(destination, stem + extension), FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await output.WriteAsync(prefix.AsMemory(0, count), token).ConfigureAwait(false);
            await input.CopyToAsync(output, token).ConfigureAwait(false);
        }

        private static string ResolveChartFolderName(string? preferred, string title)
        {
            if (string.IsNullOrWhiteSpace(preferred))
            {
                var length = Math.Min(title.Length, 70);
                if (length > 0 && char.IsHighSurrogate(title[length - 1]))
                {
                    length--;
                }
                var name = string.Concat(title[..length].Select(character => IsInvalidChartNameCharacter(character) ? '_' : character)).Trim(' ', '.');
                return (name.Length == 0 ? "新谱面" : name) + " - 编辑版";
            }

            var trimmed = preferred.Trim();
            var prefix = trimmed.Split('.', 2)[0].TrimEnd().ToUpperInvariant();
            if (DraftEncoding.GetByteCount(trimmed) > 235 || trimmed.EndsWith('.') || trimmed.Any(IsInvalidChartNameCharacter)
                || prefix is "CON" or "PRN" or "AUX" or "NUL"
                || (prefix.Length == 4 && prefix[3] is >= '1' and <= '9' && prefix[..3] is "COM" or "LPT"))
            {
                throw new InvalidDataException("请输入有效的谱面文件夹名称。");
            }
            return trimmed;
        }

        private static bool IsInvalidChartNameCharacter(char character) =>
            char.IsControl(character) || character is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*';

        private static string PublishChartDirectory(string staging, string root, string name)
        {
            for (var number = 1; ; number++)
            {
                var path = Path.Combine(root, number == 1 ? name : $"{name} ({number})");
                try
                {
                    Directory.Move(staging, path);
                    return path;
                }
                catch (IOException) when (Path.Exists(path))
                {
                    // Prefer a numbered sibling while preserving all existing song folders.
                }
            }
        }

        private static void DeleteIncompleteChartDirectory(string directory)
        {
            try
            {
                if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) == 0)
                {
                    foreach (var file in Directory.EnumerateFiles(directory))
                    {
                        File.Delete(file);
                    }
                    Directory.Delete(directory);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning("Could not remove an incomplete local chart copy: {0}", exception.GetType().Name);
            }
        }
    }
}
