#nullable enable

using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LibVLCSharp.Shared;

namespace MajMusic.Preview
{
    /// <summary>Decodes an optional, muted PV independently of loading and displaying the note field.</summary>
    internal sealed class DesktopChartVideo(LibVLC engine, Func<double> clock, Func<double> rate, Func<bool> playing,
        Func<bool> active) : IAsyncDisposable
    {
        private const int LongEdge = 960;
        private readonly CancellationTokenSource _lifetime = new();
        private readonly SemaphoreSlim _updated = new(0, 1);
        private readonly SemaphoreSlim _pixels = new(1, 1);
        private readonly TaskCompletionSource _firstFrame = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Media? _media;
        private MediaPlayer? _player;
        private Task _sync = Task.CompletedTask;
        private WriteableBitmap? _frame;
        private IntPtr _allocation, _plane;
        private PixelSize _size;
        private int _pitch;
        private int _frameQueued;
        private int _dirty = 1;
        private int _seek = 1;
        private int _disposed;

        internal IImage? Frame => Volatile.Read(ref _frame);

        internal event EventHandler? FrameChanged;

        internal Task<bool> OpenAsync(string path, CancellationToken cancellationToken) => Task.Run(async () =>
        {
            using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
            var token = request.Token;
            try
            {
                _media = new Media(engine, path, FromType.FromPath, ":no-audio", ":no-spu", ":avcodec-hw=none");
                var status = await _media.Parse(MediaParseOptions.ParseLocal, 5000, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                var track = _media.Tracks.FirstOrDefault(track => track.TrackType == TrackType.Video);
                if (status != MediaParsedStatus.Done || track.TrackType != TrackType.Video)
                {
                    return false;
                }
                var video = track.Data.Video;
                var scale = Math.Min(1, LongEdge / (double)Math.Max(1u, Math.Max(video.Width, video.Height)));
                var width = Math.Max(1, (int)Math.Round(video.Width * scale));
                var height = Math.Max(1, (int)Math.Round(video.Height * scale));
                _size = new PixelSize(width, height);
                _pitch = (width * 4 + 31) & ~31;
                _allocation = Marshal.AllocHGlobal(checked(_pitch * height + 31));
                _plane = new IntPtr((_allocation.ToInt64() + 31) & ~31L);
                var position = Math.Min(clock(), Math.Max(0, _media.Duration / 1000d - .04));
                if (position > .035)
                {
                    _media.AddOption(FormattableString.Invariant($":start-time={position:F3}"));
                }
                // The media has no audio track. Muting this player would also mute the shared VLC audio output.
                _player = new MediaPlayer(_media);
                _player.SetVideoFormat("RV32", (uint)width, (uint)height, (uint)_pitch);
                _player.SetVideoCallbacks(Lock, Unlock, Display);
                if (!_player.Play())
                {
                    throw new IOException("无法启动背景视频。");
                }
                await DesktopChartMedia.WaitUntilPlayingAsync(_player, token).ConfigureAwait(false);
                await _firstFrame.Task.WaitAsync(TimeSpan.FromSeconds(3), token).ConfigureAwait(false);
                _sync = RunSynchronizationAsync(_player, _lifetime.Token);
                return true;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception exception) when (exception is VLCException or IOException or TimeoutException)
            {
                Trace.TraceWarning("MajMusic chart PV could not start: {0}", exception.Message);
                return false;
            }
        });

        internal void Refresh(bool seek = false)
        {
            if (seek)
            {
                Volatile.Write(ref _seek, 1);
            }
            if (Interlocked.Exchange(ref _dirty, 1) == 0 && Volatile.Read(ref _disposed) == 0 && _updated.CurrentCount == 0)
            {
                _updated.Release();
            }
        }

        private async Task RunSynchronizationAsync(MediaPlayer player, CancellationToken token)
        {
            var lastRate = 0d;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    var updated = Interlocked.Exchange(ref _dirty, 0) != 0;
                    var visible = active();
                    var seek = Interlocked.Exchange(ref _seek, 0) != 0 && visible;
                    var shouldPlay = visible && playing();
                    var position = clock();
                    var duration = player.Length / 1000d;
                    if (duration > 0 && position >= duration)
                    {
                        position = Math.Max(0, duration - .04);
                        shouldPlay = false;
                    }

                    var newRate = shouldPlay ? rate() : 1;
                    if (newRate != lastRate && player.SetRate((float)newRate) == 0)
                    {
                        lastRate = newRate;
                    }

                    if (player.State is VLCState.Ended or VLCState.Stopped)
                    {
                        if (seek || shouldPlay)
                        {
                            player.Play();
                            await DesktopChartMedia.WaitUntilPlayingAsync(player, token).ConfigureAwait(false);
                            player.SetRate((float)newRate);
                        }
                    }
                    if (player.IsSeekable && (seek || shouldPlay) && Math.Abs(player.Time / 1000d - position) > (shouldPlay ? .20 : .035))
                    {
                        player.Time = DesktopChartMedia.ToMilliseconds(position);
                        if (!shouldPlay && player.State == VLCState.Paused)
                        {
                            player.NextFrame();
                        }
                    }
                    if (shouldPlay && player.State == VLCState.Paused)
                    {
                        player.SetPause(false);
                    }
                    else if (!shouldPlay && player.IsPlaying)
                    {
                        if (seek && updated)
                        {
                            await Task.Delay(35, token).ConfigureAwait(false);
                        }
                        player.SetPause(true);
                    }
                    if (shouldPlay)
                    {
                        await _updated.WaitAsync(TimeSpan.FromMilliseconds(350), token).ConfigureAwait(false);
                    }
                    else
                    {
                        await _updated.WaitAsync(token).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception exception) when (exception is VLCException or IOException)
            {
                Trace.TraceWarning("MajMusic chart PV stopped: {0}", exception.Message);
            }
        }

        private nint Lock(nint opaque, nint planes)
        {
            _pixels.Wait();
            Marshal.WriteIntPtr(planes, _plane);
            return _plane;
        }

        private void Unlock(nint opaque, nint picture, nint planes) => _pixels.Release();

        private void Display(nint opaque, nint picture)
        {
            _firstFrame.TrySetResult();
            if (active() && Volatile.Read(ref _disposed) == 0 && Interlocked.Exchange(ref _frameQueued, 1) == 0)
            {
                // Keep video copies off the UI thread. The chart surface coalesces the resulting notifications.
                ThreadPool.UnsafeQueueUserWorkItem(static video => video.PublishFrame(), this, preferLocal: false);
            }
        }

        private void PublishFrame()
        {
            try
            {
                if (!active() || Volatile.Read(ref _disposed) != 0 || !_pixels.Wait(0))
                {
                    return;
                }
                try
                {
                    if (Volatile.Read(ref _disposed) != 0)
                    {
                        return;
                    }
                    var frame = _frame ?? new WriteableBitmap(_size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
                    using (var target = frame.Lock())
                    {
                        CopyFrame(target);
                    }
                    Volatile.Write(ref _frame, frame);
                }
                finally
                {
                    _pixels.Release();
                }
                if (Volatile.Read(ref _disposed) == 0 && active())
                {
                    FrameChanged?.Invoke(this, EventArgs.Empty);
                }
            }
            finally
            {
                Volatile.Write(ref _frameQueued, 0);
            }
        }

        private unsafe void CopyFrame(ILockedFramebuffer target)
        {
            // Both buffers stay locked by PublishFrame until this copy returns.
            var source = (byte*)_plane;
            var destination = (byte*)target.Address;
            var targetStride = target.RowBytes;
            if (targetStride == _pitch)
            {
                var length = _pitch * _size.Height;
                Buffer.MemoryCopy(source, destination, length, length);
                return;
            }

            var rowBytes = _size.Width * 4;
            for (var row = 0; row < _size.Height; row++)
            {
                Buffer.MemoryCopy(source + row * _pitch, destination + row * targetStride, targetStride, rowBytes);
            }
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }
            _lifetime.Cancel();
            await _sync.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            _player?.Stop();
            _player?.Dispose();
            _media?.Dispose();
            await _pixels.WaitAsync().ConfigureAwait(false);
            try
            {
                _frame?.Dispose();
                Marshal.FreeHGlobal(_allocation);
            }
            finally
            {
                _pixels.Release();
            }
            _lifetime.Dispose();
        }
    }
}
