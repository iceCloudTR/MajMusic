#nullable enable

namespace MajMusic.Android.Audio
{
    /// <summary>Pairs Android's unnumbered seek callbacks with one issued request at a time.</summary>
    internal sealed class MediaPlayerSeek
    {
        private TaskCompletionSource<bool>? _issued;

        /// <summary>Waits for the previous native seek to settle, then issues one seek and waits for its callback.</summary>
        /// <param name="issue">Dispatches to the looper and returns after issuing the native seek or throwing.</param>
        /// <param name="token">Cancels the caller's wait. An issued seek still owns its callback.</param>
        /// <remarks>The backend command gate serializes callers. Completion may arrive on the native looper.</remarks>
        public async Task RunAsync(Func<Task> issue, CancellationToken token)
        {
            if (Volatile.Read(ref _issued) is { } previous)
            {
                await previous.Task.WaitAsync(token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            var issued = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _issued, issued);
            try
            {
                await issue().ConfigureAwait(false);
            }
            catch
            {
                Interlocked.CompareExchange(ref _issued, null, issued);
                throw;
            }

            if (!await issued.Task.WaitAsync(token).ConfigureAwait(false))
            {
                throw new IOException("Android could not complete the audio seek.");
            }
        }

        /// <summary>Consumes the current player's native completion or error.</summary>
        public void Complete(bool success) => Interlocked.Exchange(ref _issued, null)?.TrySetResult(success);

        /// <summary>Retires any pending callback when its native player is released.</summary>
        public void Reset() => Interlocked.Exchange(ref _issued, null)?.TrySetCanceled();
    }
}
