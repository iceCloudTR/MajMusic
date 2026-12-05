#nullable enable

using MajMusic.Core.Models;
using MajMusic.Presentation.Commands;

namespace MajMusic.Presentation.ViewModels
{
    /// <summary>Keeps cancellable playback intents separate from local-library operations.</summary>
    public sealed partial class MainViewModel
    {
        /// <summary>Exposes completion of the latest observed transport intent.</summary>
        private Task _transportUpdate = Task.CompletedTask;
        /// <summary>Gets completion of the most recently requested playback or timeline operation.</summary>
        public Task TransportUpdate => Volatile.Read(ref _transportUpdate);

        /// <summary>Plays a song in browse order, or on its own when its inspector outlives the list it came from.</summary>
        /// <param name="track">The song selected in the inspector or captured by the context menu.</param>
        /// <returns>A task representing the queue change and audio preparation.</returns>
        private async Task StartBrowseTrackAsync(MusicTrack track)
        {
            var key = (track.Id, track.SourceId, track.EndpointId);
            var batch = IsRecommendationsMode ? _recommendationTracks : null;
            var index = batch is null
                ? _cardIndexes.GetValueOrDefault(key, -1)
                : batch.FindIndex(item => (item.Id, item.SourceId, item.EndpointId) == key);
            var owner = index >= 0 && batch is not null ? CurrentRecommendationOwner() : null;
            var entries = index < 0 ? [track] : batch?.ToArray() ?? Tracks.ToArray();
            SelectedTrack = track;
            await _playback.SetQueueAsync(entries, Math.Max(0, index), _lifetime.Token);
            OnPlaybackQueueStarted(owner, entries);
        }

        /// <summary>Creates a reentrant playback intent whose observed work does not disable other player controls.</summary>
        /// <param name="action">The transport operation that may supersede preceding preparation.</param>
        /// <param name="canExecute">The resource or backend availability check.</param>
        /// <param name="cancelSeek">Whether the command supersedes the timeline gesture and its pending position.</param>
        /// <returns>A command whose tracked operation is exposed through <see cref="TransportUpdate"/>.</returns>
        private AsyncCommand CreateTransportCommand(Func<Task> action, Func<bool>? canExecute = null, bool cancelSeek = true)
        {
            return new AsyncCommand(() =>
            {
                if (cancelSeek)
                {
                    CancelSeek();
                }
                RunTransportAsync(action);
                return Task.CompletedTask;
            }, ReportError, () => !Volatile.Read(ref _isDisposing) && (canExecute?.Invoke() ?? true));
        }

        /// <summary>Registers an independent player operation and observes cancellation or failure through the view lifetime.</summary>
        /// <param name="action">The playback or timeline operation.</param>
        /// <returns>The tracked completion, including its error reporting and cleanup.</returns>
        private Task RunTransportAsync(Func<Task> action)
        {
            var operation = RunTrackedAsync(async () =>
            {
                try
                {
                    await action();
                }
                catch (OperationCanceledException)
                {
                    // A newer playback intent or the view lifetime canceled this operation.
                }
                catch (Exception exception)
                {
                    try
                    {
                        await ReconcileExpiredSessionsAsync();
                    }
                    catch (Exception)
                    {
                        // Keep the original playback failure observable if optional source reconciliation also fails.
                    }

                    ReportError(exception);
                }
            });
            Volatile.Write(ref _transportUpdate, operation);
            return operation;
        }

    }
}
