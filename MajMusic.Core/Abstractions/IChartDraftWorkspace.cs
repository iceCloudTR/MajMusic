#nullable enable

using MajMusic.Core.Models;

namespace MajMusic.Core.Abstractions
{
    /// <summary>Prepares temporary chart revisions and copies finished sources into the local catalog.</summary>
    public interface IChartDraftWorkspace
    {
        /// <summary>Validates edited text and updates its difficulty list without resolving the media again.</summary>
        /// <param name="assets">The original prepared chart and media.</param>
        /// <param name="chartText">The complete edited maidata text.</param>
        /// <param name="cancellationToken">Cancels large source scans.</param>
        /// <returns>An edited chart that references the same media.</returns>
        ChartPreviewAssets PrepareChartDraft(ChartPreviewAssets assets, string chartText, CancellationToken cancellationToken = default);

        /// <summary>Opens an inline preview using draft text and resolved media.</summary>
        /// <param name="assets">The assets to retain in the draft.</param>
        /// <param name="chartText">The full temporary maidata source.</param>
        /// <param name="cancellationToken">Cancels opening the preview.</param>
        /// <returns>A separate preview session for this draft.</returns>
        Task<IMajViewPreviewSession> CreateDraftMajViewPreviewAsync(ChartPreviewAssets assets, string chartText,
            CancellationToken cancellationToken = default);

        /// <summary>Creates an in-memory starter chart for a selected local audio file.</summary>
        /// <param name="audioPath">The original file or granted document reference.</param>
        /// <param name="title">The initial title, or null to use the audio filename.</param>
        /// <param name="cancellationToken">Cancels audio validation.</param>
        /// <returns>A playable starter chart and its source audio reference.</returns>
        Task<ChartPreviewAssets> CreateBlankChartAsync(string audioPath, string? title = null,
            CancellationToken cancellationToken = default);

        /// <summary>Saves the source and preview media as a unique local song directory and indexes it.</summary>
        /// <param name="assets">The resolved media copied into the new song directory.</param>
        /// <param name="chartText">The complete maidata text, including edited metadata.</param>
        /// <param name="folderName">The preferred directory name, or null for a title-based name.</param>
        /// <param name="cancellationToken">Cancels copying and indexing.</param>
        /// <returns>The new local catalog entry.</returns>
        Task<MusicTrack> SaveChartCopyAsync(ChartPreviewAssets assets, string chartText, string? folderName,
            CancellationToken cancellationToken = default);
    }
}
