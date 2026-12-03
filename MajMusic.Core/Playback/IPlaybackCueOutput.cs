#nullable enable

namespace MajMusic.Core.Playback
{
    /// <summary>Plays a short bundled sound through the current output alongside the music transport.</summary>
    public interface IPlaybackCueOutput
    {
        /// <summary>Plays at most one cue at a time and applies the current device, volume and mute settings.</summary>
        /// <param name="audio">An encoded, seekable audio stream owned by the caller until this task completes.</param>
        /// <param name="cancellationToken">Stops the cue when its visual owner goes away.</param>
        /// <returns>A task completing when playback ends or is skipped.</returns>
        Task PlayCueAsync(Stream audio, CancellationToken cancellationToken);
    }
}
