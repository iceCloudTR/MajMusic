#nullable enable

using System.Text;
using MajMusic.Core.Models;
using MajMusic.Infrastructure.Application;

namespace MajMusic.Tests
{
    /// <summary>Verifies portable chart copies and isolated live draft routes with local fixtures.</summary>
    internal static class ChartDraftWorkspaceTests
    {
        /// <summary>Exercises draft staging, source preservation and catalog publication.</summary>
        /// <returns>The completed workspace regression.</returns>
        public static async Task RunAsync()
        {
            var temporary = Directory.CreateTempSubdirectory("MajMusic-chart-drafts-");
            try
            {
                var originals = Directory.CreateDirectory(Path.Combine(temporary.FullName, "originals")).FullName;
                var audio = Path.Combine(originals, "track.mp3");
                var chart = Path.Combine(originals, "maidata.txt");
                var cover = Path.Combine(originals, "bg.png");
                var video = Path.Combine(originals, "pv.mp4");
                var originalAudio = "ID3fixture audio"u8.ToArray();
                var originalCover = new byte[] { 137, 80, 78, 71, 0 };
                var originalVideo = "fixture video"u8.ToArray();
                const string original = "&title=Original\r\n&lv_2=4\r\n&inote_2=(120){4}1,2,E\r\n";
                var originalChart = new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(original)).ToArray();
                await File.WriteAllBytesAsync(audio, originalAudio);
                await File.WriteAllBytesAsync(chart, originalChart);
                await File.WriteAllBytesAsync(cover, originalCover);
                await File.WriteAllBytesAsync(video, originalVideo);

                using var workspace = new MusicWorkspace(Path.Combine(temporary.FullName, "data"),
                    createNativePreview: (assets, open) => new MajMusicView.MajMusicPreviewSession(assets, () => new NativeChartSessionTests.TestMedia(), open));
                await workspace.LoadSettingsAsync();
                var indexed = await workspace.ImportDirectoryAsync(originals);
                await using var preview = await workspace.CreateMajViewPreviewAsync(indexed, includeVideo: true);
                var assets = preview.Assets!;
                TestAssert.True(assets.ChartText == original && assets.AudioPath == audio && assets.VideoPath == video,
                    "Editing must use the exact already-resolved preview rather than changing the source.");

                const string edited = "&title=编辑：新名称\r\n&first=0.375\r\n&lv_6=14+\r\n&inote_6=(132){8}1/8,2h[8:1],E\r\n&artist=新作曲\r\n&des=新谱师\r\n&custom=保留原始字段\r\n";
                var draft = workspace.PrepareChartDraft(assets, edited);
                TestAssert.True(draft.ChartText == edited && draft.Difficulties.SequenceEqual([new ChartPreviewDifficulty(6, "14+")]),
                    "The prepared draft must preserve text and expose the edited difficulty list.");
                TestAssert.True(!preview.TryStageChartDraft(draft with { AudioPath = "different" }, 1)
                    && preview.TryStageChartDraft(draft, 1), "Only a draft with identical media can reuse the current session.");
                TestAssert.True(preview.Address.Scheme == "majmusic-view" && assets.ChartText == original,
                    "Staging a revision must preserve the source in the native preview session.");
                var second = draft with { ChartText = draft.ChartText.Replace("1/8", "3/7", StringComparison.Ordinal) };
                TestAssert.True(preview.TryStageChartDraft(second, 2) && !preview.TryStageChartDraft(draft, 1)
                    && !preview.TryStageChartDraft(draft, 2), "Only newer edits can replace the staged chart.");

                var copied = await workspace.SaveChartCopyAsync(assets, edited, "我的谱面");
                var duplicate = await workspace.SaveChartCopyAsync(assets, edited, "我的谱面");
                var root = Path.Combine(workspace.DataDirectory, "MaiCharts");
                var first = Path.Combine(root, "我的谱面");
                TestAssert.Equal(first, Path.GetDirectoryName(copied.Chart!.LocalPath), "The user can name the local chart folder.");
                TestAssert.Equal(Path.Combine(root, "我的谱面 (2)"), Path.GetDirectoryName(duplicate.Chart!.LocalPath),
                    "Saving twice creates independent catalog identities and preserves the first folder.");
                TestAssert.True(copied.Id != indexed.Id && copied.Id != duplicate.Id, "A copy must not replace its source or sibling.");
                TestAssert.True(copied.Title == "编辑：新名称" && copied.Artist == "新作曲" && copied.Designer == "新谱师",
                    "Edited metadata, including trailing fields, must be indexed.");
                TestAssert.True((await File.ReadAllBytesAsync(copied.Chart.LocalPath!)).SequenceEqual(Encoding.UTF8.GetBytes(edited))
                    && (await File.ReadAllBytesAsync(copied.Audio.LocalPath!)).SequenceEqual(originalAudio)
                    && (await File.ReadAllBytesAsync(copied.Cover!.LocalPath!)).SequenceEqual(originalCover)
                    && (await File.ReadAllBytesAsync(copied.Video!.LocalPath!)).SequenceEqual(originalVideo),
                    "The new standard folder must contain the complete source, audio, cover, and PV.");
                TestAssert.True((await File.ReadAllBytesAsync(chart)).SequenceEqual(originalChart)
                    && (await File.ReadAllBytesAsync(audio)).SequenceEqual(originalAudio)
                    && (await File.ReadAllBytesAsync(cover)).SequenceEqual(originalCover)
                    && (await File.ReadAllBytesAsync(video)).SequenceEqual(originalVideo), "Saving never changes the imported originals.");
                var library = await workspace.SearchAsync(null);
                TestAssert.True(library.Any(track => track.Id == copied.Id) && library.Any(track => track.Id == duplicate.Id),
                    "A saved source must be discoverable in the local catalog immediately.");

                await TestAssert.ThrowsAsync<InvalidDataException>(() => workspace.SaveChartCopyAsync(assets, edited, "../bad"));
                await TestAssert.ThrowsAsync<InvalidDataException>(() => workspace.SaveChartCopyAsync(assets, "&title=empty", "bad"));
                await TestAssert.ThrowsAsync<FileNotFoundException>(() => workspace.SaveChartCopyAsync(
                    assets with { CoverPath = Path.Combine(originals, "missing.png") }, edited, "bad"));
                TestAssert.True(Directory.GetDirectories(root).Length == 2
                    && Directory.GetDirectories(workspace.DataDirectory, ".chart-copy-*").Length == 0,
                    "Invalid text, invalid names and failed media copies must leave no partial catalog folder.");

                var blank = await workspace.CreateBlankChartAsync(audio, "从零作谱");
                TestAssert.True(blank.Difficulties.SequenceEqual([new ChartPreviewDifficulty(5, "1")])
                    && blank.ChartText.Contains("&title=从零作谱", StringComparison.Ordinal), "Blank creation must provide a playable starting template.");
                await using var newPreview = await workspace.CreateDraftMajViewPreviewAsync(blank, blank.ChartText);
                TestAssert.Equal(blank.ChartText, newPreview.Assets!.ChartText, "The starter template can open in an independent preview.");
                var newTrack = await workspace.SaveChartCopyAsync(blank, blank.ChartText, null);
                TestAssert.Equal(Path.Combine(root, "从零作谱 - 编辑版"), Path.GetDirectoryName(newTrack.Chart!.LocalPath),
                    "Automatic naming must derive a portable folder name from the current metadata.");
            }
            finally
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                temporary.Delete(recursive: true);
            }
        }
    }
}
