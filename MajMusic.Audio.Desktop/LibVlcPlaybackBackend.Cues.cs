#nullable enable

using LibVLCSharp.Shared;
using MajMusic.Core.Playback;

namespace MajMusic.Audio.Desktop
{
    /// <summary>Shares the audio output with a short independent voice, leaving the media clock with the song player.</summary>
    public sealed partial class LibVlcPlaybackBackend : IPlaybackCueOutput
    {
        private Task _cueTask = Task.CompletedTask;
        private MediaPlayer? _cuePlayer;

        /// <inheritdoc />
        public Task PlayCueAsync(Stream audio, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(audio);
            lock (_disposalGate)
            {
                ObjectDisposedException.ThrowIf(_disposed != 0, this);
                cancellationToken.ThrowIfCancellationRequested();
                if (!_cueTask.IsCompleted || Preferences is { Muted: true } or { Volume: 0 })
                {
                    return Task.CompletedTask;
                }
                return _cueTask = Task.Run(() => PlayCueCoreAsync(audio, cancellationToken));
            }
        }

        private async Task PlayCueCoreAsync(Stream audio, CancellationToken cancellationToken)
        {
            using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
            var token = request.Token;
            token.ThrowIfCancellationRequested();
            using var input = new StreamMediaInput(audio);
            using var media = new Media(_engine, input);
            using var player = new MediaPlayer(media);
            var ended = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            player.EndReached += (_, _) => ended.TrySetResult(true);
            player.EncounteredError += (_, _) => ended.TrySetResult(false);
            try
            {
                await _commands.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    token.ThrowIfCancellationRequested();
                    if (Preferences is { Muted: true } or { Volume: 0 })
                    {
                        return;
                    }
                    _cuePlayer = player;
                    ApplyOutputPreferences(player, true);
                    if (!player.Play())
                    {
                        throw new IOException("Could not play the voice clip.");
                    }
                }
                finally
                {
                    _commands.Release();
                }
                await WaitForStateAsync(player, VLCState.Playing, token).ConfigureAwait(false);
                await _commands.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    ApplyOutputPreferences(player, false);
                }
                finally
                {
                    _commands.Release();
                }
                if (!await ended.Task.WaitAsync(TimeSpan.FromSeconds(20), token).ConfigureAwait(false))
                {
                    throw new IOException("Could not decode the voice clip.");
                }
            }
            finally
            {
                await _commands.WaitAsync().ConfigureAwait(false);
                try
                {
                    _cuePlayer = null;
                    player.Stop();
                }
                finally
                {
                    _commands.Release();
                }
            }
        }
    }
}
