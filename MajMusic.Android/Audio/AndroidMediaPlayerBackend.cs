#nullable enable

using Android.Content;
using Android.Media;
using Android.OS;
using MajMusic.Android.Services;
using MajMusic.Core.Models;
using MajMusic.Core.Playback;
using OperationCanceledException = System.OperationCanceledException;

namespace MajMusic.Android.Audio
{
    /// <summary>Owns local Android audio on a dedicated native looper independently of activities and views.</summary>
    public sealed class AndroidMediaPlayerBackend : IPlaybackBackend, IAudioOutputControl
    {
        /// <summary>Retains only the application context for native media ownership.</summary>
        private readonly Context _context;
        private readonly Func<CancellationToken, Task<bool>> _acquireFocus;
        private readonly Action _releaseFocus;
        /// <summary>Tracks native presentation time for chart playback on the audio looper.</summary>
        private readonly AndroidChartClock? _chartClock;
        private float _playbackRate = 1;
        /// <summary>Serializes media commands and cancellation cleanup.</summary>
        private readonly SemaphoreSlim _commands = new(1, 1);
        /// <summary>Ends pending native operations and timeline polling.</summary>
        private readonly CancellationTokenSource _lifetime = new();
        /// <summary>Owns the native media callback looper.</summary>
        private readonly HandlerThread _thread;
        /// <summary>Dispatches every player operation to its owning looper.</summary>
        private readonly Handler _handler;
        /// <summary>Protects exactly-once asynchronous shutdown.</summary>
        private readonly object _disposalGate = new();
        /// <summary>Polls the authoritative native clock without requiring a visible activity.</summary>
        private readonly Task _polling;
        /// <summary>Stores the current native player, accessed only on the audio looper.</summary>
        private MediaPlayer? _player;
        /// <summary>Completes preparation for the current player.</summary>
        private TaskCompletionSource? _preparation;
        /// <summary>Retains ownership of a native seek callback even if its caller stops waiting.</summary>
        private readonly MediaPlayerSeek _seek = new();
        /// <summary>Indicates that the current native player accepts transport commands.</summary>
        private bool _prepared;
        /// <summary>Publishes native state without reading JNI properties on the UI thread.</summary>
        private PlaybackSnapshot _snapshot = new() { State = PlaybackState.Empty };
        /// <summary>Publishes application-local volume independently of the system music volume.</summary>
        private AudioOutputPreferences _preferences = new();
        /// <summary>Publishes a system-route fallback after a desktop device preference is restored.</summary>
        private string? _outputNotice;
        /// <summary>Retains the exactly-once shutdown task.</summary>
        private Task? _disposal;
        /// <summary>Rejects new operations after shutdown begins.</summary>
        private int _disposed;

        /// <summary>Starts a process-owned Android audio looper without opening media or requesting network access.</summary>
        /// <param name="context">The application or activity context; only its application context is retained.</param>
        public AndroidMediaPlayerBackend(Context context)
            : this(context, PlaybackMediaService.AcquireAudioFocusAsync, PlaybackMediaService.Disconnect)
        {
        }

        internal AndroidMediaPlayerBackend(Context context, Func<CancellationToken, Task<bool>> acquireFocus, Action releaseFocus,
            bool useChartClock = false)
        {
            ArgumentNullException.ThrowIfNull(context);
            _context = context.ApplicationContext ?? context;
            _acquireFocus = acquireFocus;
            _releaseFocus = releaseFocus;
            _chartClock = useChartClock ? new AndroidChartClock(TimeProvider.System) : null;
            _thread = new HandlerThread("MajMusic audio");
            _thread.Start();
            _handler = new Handler(_thread.Looper!);
            _polling = Task.Run(PollClockAsync);
        }

        /// <inheritdoc />
        public bool IsAvailable => Volatile.Read(ref _disposed) == 0;
        /// <inheritdoc />
        public PlaybackCapabilities Capabilities => PlaybackCapabilities.Playback | PlaybackCapabilities.Seeking;
        /// <inheritdoc />
        public PlaybackSnapshot Snapshot => Volatile.Read(ref _snapshot);
        /// <inheritdoc />
        public AudioOutputPreferences Preferences => Volatile.Read(ref _preferences);
        /// <summary>Gets one observation of the soundtrack clock used by chart drawing and judgement scheduling.</summary>
        internal (double Position, double Rate) ChartClock => _chartClock?.Read() ?? (Snapshot.Position.TotalSeconds, 0);
        /// <inheritdoc />
        public string? OutputDeviceNotice => Volatile.Read(ref _outputNotice);
        /// <inheritdoc />
        public event EventHandler? StateChanged;

        /// <inheritdoc />
        public async Task OpenAsync(string localPath, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(localPath);
            using var contentUri = IsContentUri(localPath) ? global::Android.Net.Uri.Parse(localPath) : null;
            if (contentUri is null && (!Path.IsPathFullyQualified(localPath) || !File.Exists(localPath)))
            {
                throw new FileNotFoundException("The local audio file is unavailable.", localPath);
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
            await _commands.WaitAsync(linked.Token).ConfigureAwait(false);
            MediaPlayer? opening = null;
            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                var prepared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                await InvokeAsync(() =>
                {
                    ReleasePlayer();
                    opening = new MediaPlayer();
                    _player = opening;
                    _preparation = prepared;
                    opening.SetAudioAttributes(new AudioAttributes.Builder()!
                        .SetUsage(AudioUsageKind.Media)!
                        .SetContentType(AudioContentType.Music)!
                        .Build());
                    opening.SetWakeMode(_context, WakeLockFlags.Partial);
                    opening.Prepared += OnPrepared;
                    opening.Completion += OnCompleted;
                    opening.Error += OnPlayerError;
                    opening.SeekComplete += OnSeekCompleted;
                    if (contentUri is not null)
                    {
                        opening.SetDataSource(_context, contentUri);
                    }
                    else
                    {
                        using var file = new Java.IO.FileInputStream(localPath);
                        opening.SetDataSource(file.FD!);
                    }
                    ApplyVolume();
                    Publish(new PlaybackSnapshot { State = PlaybackState.Loading });
                    opening.PrepareAsync();
                }, linked.Token).ConfigureAwait(false);
                await prepared.Task.WaitAsync(linked.Token).ConfigureAwait(false);
            }
            catch
            {
                await InvokeAsync(() =>
                {
                    if (opening is not null && ReferenceEquals(_player, opening))
                    {
                        ReleasePlayer();
                        Publish(new PlaybackSnapshot { State = PlaybackState.Empty });
                    }
                }, CancellationToken.None).ConfigureAwait(false);
                throw;
            }
            finally
            {
                _commands.Release();
            }
        }

        /// <inheritdoc />
        public Task PlayAsync(CancellationToken cancellationToken = default)
        {
            return ExecuteAsync(async token =>
            {
                if (!await _acquireFocus(token).ConfigureAwait(false))
                {
                    throw new InvalidOperationException("Audio focus is unavailable.");
                }

                await InvokeAsync(() =>
                {
                    EnsurePrepared();
                    _player!.Start();
                    if (_playbackRate != 1 || _rateApplied)
                    {
                        ApplyPlaybackRate();
                    }
                    Publish(Snapshot with { State = PlaybackState.Playing, Position = ReadPosition(), Error = null });
                }, token).ConfigureAwait(false);
            }, cancellationToken);
        }

        /// <inheritdoc />
        public Task PauseAsync(CancellationToken cancellationToken = default)
        {
            return ExecuteAsync(token => InvokeAsync(() =>
            {
                EnsurePrepared();
                if (_player!.IsPlaying)
                {
                    _player.Pause();
                }

                Publish(Snapshot with { State = PlaybackState.Paused, Position = ReadPosition() });
            }, token), cancellationToken);
        }

        /// <inheritdoc />
        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            return ExecuteAsync(async token =>
            {
                var rewind = false;
                await InvokeAsync(() =>
                {
                    if (_prepared && _player is { } player)
                    {
                        if (player.IsPlaying)
                        {
                            player.Pause();
                        }
                        rewind = true;
                    }
                    Publish(Snapshot with { State = PlaybackState.Stopped, Position = TimeSpan.Zero });
                }, token).ConfigureAwait(false);
                if (rewind)
                {
                    await SeekPreparedAsync(TimeSpan.Zero, token).ConfigureAwait(false);
                }
            }, cancellationToken);
        }

        /// <inheritdoc />
        public Task SeekAsync(TimeSpan position, CancellationToken cancellationToken = default)
        {
            if (position < TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(position));
            }

            return ExecuteAsync(async token =>
            {
                await SeekPreparedAsync(position, token).ConfigureAwait(false);
                await InvokeAsync(() => Publish(Snapshot with { Position = ReadPosition() }), token).ConfigureAwait(false);
            }, cancellationToken);
        }

        /// <summary>Dispatches the seek to the looper and waits for its own native completion off-thread.</summary>
        private Task SeekPreparedAsync(TimeSpan position, CancellationToken token)
        {
            return _seek.RunAsync(() => InvokeAsync(() =>
            {
                token.ThrowIfCancellationRequested();
                EnsurePrepared();
                var player = _player!;
                var milliseconds = (int)Math.Clamp(position.TotalMilliseconds, 0, player.Duration);
                if (OperatingSystem.IsAndroidVersionAtLeast(26))
                {
                    player.SeekTo(milliseconds, MediaPlayerSeekMode.Closest);
                }
                else
                {
                    player.SeekTo(milliseconds);
                }
            }, CancellationToken.None), token);
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<AudioOutputDevice>> GetOutputDevicesAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<AudioOutputDevice>>([new AudioOutputDevice { Name = "系统默认" }]);
        }

        /// <inheritdoc />
        public Task SetOutputDeviceAsync(string? deviceId, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            Volatile.Write(ref _preferences, Preferences with { DeviceId = null });
            Volatile.Write(ref _outputNotice, string.IsNullOrWhiteSpace(deviceId) ? null : "已使用系统默认输出");
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task SetVolumeAsync(int volume, CancellationToken cancellationToken = default)
        {
            if (volume is < 0 or > 100)
            {
                throw new ArgumentOutOfRangeException(nameof(volume));
            }

            return ExecuteAsync(token => InvokeAsync(() =>
            {
                Volatile.Write(ref _preferences, Preferences with { Volume = volume });
                ApplyVolume();
            }, token), cancellationToken);
        }

        /// <inheritdoc />
        public Task SetMutedAsync(bool muted, CancellationToken cancellationToken = default)
        {
            return ExecuteAsync(token => InvokeAsync(() =>
            {
                Volatile.Write(ref _preferences, Preferences with { Muted = muted });
                ApplyVolume();
            }, token), cancellationToken);
        }

        /// <summary>Runs one command while retaining the native looper through cancellation cleanup.</summary>
        /// <param name="command">The command owning any native preparation or seek completion.</param>
        /// <param name="token">Cancels the caller's interest.</param>
        /// <returns>A task representing the serialized command.</returns>
        private async Task ExecuteAsync(Func<CancellationToken, Task> command, CancellationToken token)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
            await _commands.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                await command(linked.Token).ConfigureAwait(false);
            }
            finally
            {
                _commands.Release();
            }
        }

        /// <summary>Dispatches a short native operation to the sole media owner.</summary>
        /// <param name="action">The native operation, which must not wait on another looper callback.</param>
        /// <param name="token">Cancels queued work before it accesses native media.</param>
        /// <returns>A task completing after the queued native operation.</returns>
        private async Task InvokeAsync(Action action, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = token.Register(() => completion.TrySetCanceled(token));
            if (!_handler.Post(() =>
            {
                if (token.IsCancellationRequested)
                {
                    completion.TrySetCanceled(token);
                    return;
                }

                try
                {
                    action();
                    completion.TrySetResult();
                }
                catch (Exception exception)
                {
                    completion.TrySetException(exception);
                }
            }))
            {
                throw new ObjectDisposedException(nameof(AndroidMediaPlayerBackend));
            }

            await completion.Task.ConfigureAwait(false);
        }

        /// <summary>Completes the current asynchronous preparation on its native callback looper.</summary>
        /// <param name="sender">The prepared player.</param>
        /// <param name="args">The native completion arguments.</param>
        private void OnPrepared(object? sender, EventArgs args)
        {
            if (!ReferenceEquals(sender, _player))
            {
                return;
            }

            _prepared = true;
            Publish(new PlaybackSnapshot { State = PlaybackState.Paused, Duration = TimeSpan.FromMilliseconds(_player!.Duration) });
            _preparation?.TrySetResult();
            _preparation = null;
        }

        /// <summary>Publishes natural completion for the Core queue worker.</summary>
        /// <param name="sender">The completed player.</param>
        /// <param name="args">The native completion arguments.</param>
        private void OnCompleted(object? sender, EventArgs args)
        {
            if (ReferenceEquals(sender, _player))
            {
                Publish(Snapshot with { State = PlaybackState.Completed, Position = Snapshot.Duration ?? ReadPosition() });
            }
        }

        /// <summary>Completes a native seek without blocking either the main or audio looper.</summary>
        /// <param name="sender">The seeking player.</param>
        /// <param name="args">The native completion arguments.</param>
        private void OnSeekCompleted(object? sender, EventArgs args)
        {
            if (ReferenceEquals(sender, _player))
            {
                _seek.Complete(true);
            }
        }

        /// <summary>Converts a native media error into a bounded non-secret failure.</summary>
        /// <param name="sender">The player reporting the error.</param>
        /// <param name="args">The native error arguments.</param>
        private void OnPlayerError(object? sender, MediaPlayer.ErrorEventArgs args)
        {
            args.Handled = true;
            if (!ReferenceEquals(sender, _player))
            {
                return;
            }

            _prepared = false;
            var exception = new IOException("Android could not decode this audio file.");
            _preparation?.TrySetException(exception);
            _seek.Complete(false);
            _preparation = null;
            Publish(Snapshot with { State = PlaybackState.Failed, Error = exception.Message });
        }

        /// <summary>Reads timeline snapshots at a bounded frequency while actual media is playing.</summary>
        /// <returns>A task ending before the native looper is released.</returns>
        private async Task PollClockAsync()
        {
            try
            {
                using var timer = new PeriodicTimer(_chartClock is null ? TimeSpan.FromMilliseconds(250) : AndroidChartClock.SampleInterval);
                while (await timer.WaitForNextTickAsync(_lifetime.Token).ConfigureAwait(false))
                {
                    if (Snapshot.State == PlaybackState.Playing)
                    {
                        await InvokeAsync(() =>
                        {
                            if (_prepared && Snapshot.State == PlaybackState.Playing)
                            {
                                if (_chartClock is { } chartClock)
                                {
                                    UpdateChartClock(chartClock);
                                }
                                else
                                {
                                    Publish(Snapshot with { Position = ReadPosition() });
                                }
                            }
                        }, _lifetime.Token).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
            {
                // Shutdown owns cancellation and waits for this loop before releasing the looper.
            }
        }

        /// <summary>Relates Android's media timestamp to the local monotonic clock on the audio looper.</summary>
        /// <param name="clock">The chart clock that receives the observation.</param>
        private void UpdateChartClock(AndroidChartClock clock)
        {
            using var timestamp = _player!.Timestamp;
            if (timestamp is { AnchorMediaTimeUs: >= 0 })
            {
                var anchor = OperatingSystem.IsAndroidVersionAtLeast(29)
                    ? timestamp.AnchorSystemNanoTime
                    : timestamp.AnchorSytemNanoTime;
                var age = (Java.Lang.JavaSystem.NanoTime() - anchor) / 1_000_000_000d;
                clock.Observe(timestamp.AnchorMediaTimeUs / 1_000_000d, timestamp.MediaClockRate, age);
            }
            else
            {
                clock.Observe(ReadPosition().TotalSeconds, _playbackRate, 0);
            }
        }

        /// <summary>Reads the current position only from the native audio looper.</summary>
        /// <returns>The nonnegative native media clock.</returns>
        private TimeSpan ReadPosition()
        {
            return TimeSpan.FromMilliseconds(Math.Max(0, _player?.CurrentPosition ?? 0));
        }

        /// <summary>Recognizes a persisted Storage Access Framework reference without treating it as a filesystem path.</summary>
        /// <param name="path">The resolved local resource reference.</param>
        /// <returns>Whether the resource is an Android content-provider URI.</returns>
        private static bool IsContentUri(string path)
        {
            return path.StartsWith("content://", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Checks that preparation succeeded before invoking a native transport command.</summary>
        /// <exception cref="InvalidOperationException">No prepared local media is available.</exception>
        private void EnsurePrepared()
        {
            if (!_prepared || _player is null)
            {
                throw new InvalidOperationException("No audio resource is prepared.");
            }
        }

        /// <summary>Applies only this player's gain without modifying system music volume.</summary>
        private void ApplyVolume()
        {
            var preferences = Preferences;
            var gain = preferences.Muted ? 0 : preferences.Volume / 100f;
            _player?.SetVolume(gain, gain);
        }

        private bool _rateApplied;

        // Android starts a prepared/paused MediaPlayer when nonzero PlaybackParams are assigned.
        // Store the requested rate while paused and apply it on the player looper when playback starts.
        internal Task SetPlaybackRateAsync(double rate, CancellationToken token) =>
            ExecuteAsync(ct => InvokeAsync(() =>
            {
                _playbackRate = (float)rate;
                if (_prepared && _player!.IsPlaying)
                {
                    ApplyPlaybackRate();
                    if (_chartClock is { } chartClock)
                    {
                        UpdateChartClock(chartClock);
                    }
                }
            }, ct), token);

        private void ApplyPlaybackRate()
        {
            using var parameters = _player!.PlaybackParams!;
            parameters.SetSpeed(_playbackRate);
            _player.PlaybackParams = parameters;
            _rateApplied = _playbackRate != 1;
        }

        internal void PauseForFocusLoss()
        {
            if (Volatile.Read(ref _disposed) == 0)
            {
                _handler.Post(() =>
                {
                    if (_prepared && _player is { IsPlaying: true } player)
                    {
                        player.Pause();
                        Publish(Snapshot with { State = PlaybackState.Paused, Position = ReadPosition() });
                    }
                });
            }
        }

        /// <summary>Publishes a cached immutable state and isolates native callbacks from observer failures.</summary>
        /// <param name="snapshot">The authoritative media state.</param>
        private void Publish(PlaybackSnapshot snapshot)
        {
            _chartClock?.Reset(snapshot.Position.TotalSeconds);
            Volatile.Write(ref _snapshot, snapshot);
            if (StateChanged is { } changed)
            {
                foreach (EventHandler observer in changed.GetInvocationList())
                {
                    try
                    {
                        observer(this, EventArgs.Empty);
                    }
                    catch (Exception)
                    {
                        // One UI observer cannot break native playback callbacks.
                    }
                }
            }
        }

        /// <summary>Releases native resources and completes their outstanding tasks before replacing the player.</summary>
        private void ReleasePlayer()
        {
            var player = _player;
            _player = null;
            _prepared = false;
            _preparation?.TrySetCanceled();
            _seek.Reset();
            _preparation = null;
            if (player is null)
            {
                return;
            }

            player.Prepared -= OnPrepared;
            player.Completion -= OnCompleted;
            player.Error -= OnPlayerError;
            player.SeekComplete -= OnSeekCompleted;
            try
            {
                player.Release();
            }
            finally
            {
                player.Dispose();
            }
        }

        /// <inheritdoc />
        public ValueTask DisposeAsync()
        {
            lock (_disposalGate)
            {
                if (_disposal is null)
                {
                    Interlocked.Exchange(ref _disposed, 1);
                    _disposal = DisposeCoreAsync();
                }

                return new ValueTask(_disposal);
            }
        }

        /// <summary>Drains canceled operations before releasing the sole native media thread.</summary>
        /// <returns>A task representing complete native shutdown.</returns>
        private async Task DisposeCoreAsync()
        {
            await _lifetime.CancelAsync().ConfigureAwait(false);
            await _polling.ConfigureAwait(false);
            await _commands.WaitAsync().ConfigureAwait(false);
            try
            {
                await InvokeAsync(ReleasePlayer, CancellationToken.None).ConfigureAwait(false);
                _releaseFocus();
                _thread.QuitSafely();
                await Task.Run(() => _thread.Join()).ConfigureAwait(false);
                _handler.Dispose();
                _thread.Dispose();
                _lifetime.Dispose();
            }
            finally
            {
                _commands.Release();
                _commands.Dispose();
            }
        }
    }
}
