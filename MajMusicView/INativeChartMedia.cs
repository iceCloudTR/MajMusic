#nullable enable

using Avalonia.Media;
using MajMusic.Core.Models;

namespace MajMusicView
{
    /// <summary>Connects the native playfield to platform audio, video and effect output.</summary>
    public interface INativeChartMedia : IAsyncDisposable
    {
        /// <summary>Gets audio duration in original song seconds.</summary>
        double Duration { get; }

        /// <summary>Gets the current position of the platform audio clock.</summary>
        double Position { get; }

        /// <summary>Gets one coherent sample for drawing and scheduling chart events.</summary>
        /// <param name="requestedRate">The active practice rate for platforms without a separate clock rate.</param>
        /// <returns>The source position and the current playback clock rate, which can be zero during an audio transition.</returns>
        (double Position, double Rate) ReadClock(double requestedRate) => (Position, Playing ? requestedRate : 0);

        /// <summary>Reads the latest projected audio clock without using native thread-affine media objects.</summary>
        /// <returns>The current position and rate from a thread-safe clock, or null when frames use the worker sample.</returns>
        (double Position, double Rate)? ReadVisualClock() => null;

        /// <summary>Gets whether the transport is in its playing state.</summary>
        bool Playing { get; }

        /// <summary>Gets the current composited video frame, when a PV is available.</summary>
        IImage? VideoFrame { get; }

        /// <summary>Reads the optional amplitude overview after the soundtrack opens.</summary>
        /// <param name="cancellationToken">Cancels decoding when the preview closes.</param>
        /// <returns>The 128 amplitude bins, or null if this media cannot provide them.</returns>
        Task<int[]?> ReadWaveformAsync(CancellationToken cancellationToken) => Task.FromResult<int[]?>(null);

        /// <summary>Notifies the playfield that the video image changed.</summary>
        event EventHandler? VideoFrameChanged;

        /// <summary>Requests fallback artwork when an optional video cannot produce its first frame.</summary>
        event EventHandler? VideoUnavailable;

        /// <summary>Prepares the resolved soundtrack and optional background video.</summary>
        Task OpenAsync(ChartPreviewAssets assets, CancellationToken cancellationToken);

        /// <summary>Starts decoding a background for the current soundtrack without replacing it.</summary>
        /// <param name="path">The resolved background path.</param>
        void StartVideo(string path) { }

        /// <summary>Allows video decoding while the preview is visible, retaining the last frame otherwise.</summary>
        /// <param name="active">Whether to decode and publish video frames.</param>
        void SetVideoActive(bool active) { }

        /// <summary>Seeks the media to an absolute position in the original song.</summary>
        Task SeekAsync(double seconds, CancellationToken cancellationToken);

        /// <summary>Plays or pauses from the current position.</summary>
        Task SetPlayingAsync(bool playing, CancellationToken cancellationToken);

        /// <summary>Applies practice speed and mix settings.</summary>
        Task ConfigureAsync(ChartPracticeOptions options, double gain, CancellationToken cancellationToken);

        /// <summary>Queues one short practice sound at the requested gain.</summary>
        void PlayEffect(ChartPracticeEffect effect, double gain);

        /// <summary>Stops a feedback channel whose note has ended.</summary>
        /// <param name="effect">The channel to stop.</param>
        void StopEffect(ChartPracticeEffect effect)
        {
        }
    }

    /// <summary>Identifies the sound channels used by native chart practice.</summary>
    public enum ChartPracticeEffect
    {
        /// <summary>A cue for the initial judgement of a note group.</summary>
        Answer,
        /// <summary>A regular judgement.</summary>
        Judge,
        /// <summary>A slide tail.</summary>
        Slide,
        /// <summary>A break accent.</summary>
        Break,
        /// <summary>An EX judgement.</summary>
        Ex,
        /// <summary>A touch judgement.</summary>
        Touch,
        /// <summary>A firework accent.</summary>
        Hanabi,
        /// <summary>An uncategorized practice sound.</summary>
        Others,
        /// <summary>A break judgement.</summary>
        JudgeBreak,
        /// <summary>A touch hold start accent.</summary>
        HoldRiser,
        /// <summary>A preroll tick.</summary>
        Clock,
        /// <summary>The beginning of the track.</summary>
        TrackStart,
        /// <summary>The completion of the chart.</summary>
        AllPerfect
    }
}
