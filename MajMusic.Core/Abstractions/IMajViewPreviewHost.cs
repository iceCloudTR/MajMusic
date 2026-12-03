#nullable enable

using MajMusic.Core.Models;

namespace MajMusic.Core.Abstractions
{
    /// <summary>Prepares a separate MajView session using the selected song's resolved media.</summary>
    public interface IMajViewPreviewHost
    {
        /// <summary>Gets whether the host displays chart previews with native drawing.</summary>
        bool UsesNativeChartPreview => false;

        /// <summary>Prepares an immediately local native preview without starting network transfers.</summary>
        /// <param name="track">The current selection.</param>
        /// <param name="includeVideo">Whether the preview expects its optional background video.</param>
        /// <param name="cancellationToken">Cancels preparation when the selection changes.</param>
        /// <returns>The local preview and its freshness check, if every required file is available.</returns>
        Task<CachedNativeChartPreview?> TryPrepareCachedNativePreviewAsync(MusicTrack track, bool includeVideo,
            CancellationToken cancellationToken = default) => Task.FromResult<CachedNativeChartPreview?>(null);

        /// <summary>Creates a browser preview scoped to the selected song.</summary>
        /// <param name="track">The exact song to preview.</param>
        /// <param name="includeVideo">Whether to use its PV when available.</param>
        /// <param name="cancellationToken">Cancels before opening the session.</param>
        /// <returns>The prepared transient preview session.</returns>
        Task<IMajViewPreviewSession> CreateMajViewPreviewAsync(MusicTrack track, bool includeVideo,
            CancellationToken cancellationToken = default);
    }

    /// <summary>A local session that has not yet taken ownership of the active transport.</summary>
    /// <param name="Session">The caller-owned session.</param>
    /// <param name="IsCurrentAsync">Checks that the warmed resources still belong to the current source revision.</param>
    public sealed record CachedNativeChartPreview(IMajViewPreviewSession Session, Func<CancellationToken, Task<bool>> IsCurrentAsync);

    /// <summary>Owns one loopback preview and its access to the chosen song.</summary>
    public interface IMajViewPreviewSession : IAsyncDisposable
    {
        /// <summary>Gets the address to open using the device browser.</summary>
        Uri Address { get; }

        /// <summary>Gets the original chart and resolved media served by this session.</summary>
        ChartPreviewAssets? Assets => null;

        /// <summary>Stages an edited chart under a revision-specific address using the original media.</summary>
        /// <param name="assets">The prepared chart and unchanged media references.</param>
        /// <param name="revision">The increasing positive revision placed in the preview address.</param>
        /// <returns>Whether this session can serve the staged revision.</returns>
        bool TryStageChartDraft(ChartPreviewAssets assets, int revision) => false;

        /// <summary>Publishes renderer feedback from the session thread.</summary>
        event Action<ChartFrame>? FrameReceived;

        /// <summary>Replaces any unconsumed transport request with the latest native intent.</summary>
        void SetIntent(ChartIntent intent);
    }
}
