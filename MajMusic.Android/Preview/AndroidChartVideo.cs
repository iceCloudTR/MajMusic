#nullable enable

using System.Diagnostics;
using Android.Content;
using Android.Media;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Java.Interop;

namespace MajMusic.Android.Preview;

/// <summary>Decodes only the PV's video track and composites it under the notes in the same Avalonia visual.</summary>
internal sealed class AndroidChartVideo : IAsyncDisposable
{
    private const int FrameIntervalMs = 33;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _updated = new(0, 1);
    private readonly Yuv420FrameConverter _converter = new();
    private Task _worker = Task.CompletedTask;
    private WriteableBitmap? _frame;
    private int[] _pixels = [];
    private PixelSize _size;
    internal WriteableBitmap? Frame => Volatile.Read(ref _frame);
    internal event EventHandler? FrameChanged;

    internal void Start(Context context, string path, Func<double> clock, Func<bool> playing, Func<bool> active, Action onUnavailable)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try
            {
                Decode(context, path, clock, playing, active, onUnavailable, _lifetime.Token);
                completion.SetResult();
            }
            catch (Exception exception)
            {
                completion.SetException(exception);
            }
        })
        {
            IsBackground = true,
            Name = "MajMusic PV"
        };
        _worker = completion.Task;
        worker.Start();
    }

    internal void Refresh()
    {
        try { _updated.Release(); }
        catch (SemaphoreFullException) { }
    }

    private void Decode(Context context, string path, Func<double> clock, Func<bool> playing, Func<bool> active,
        Action onUnavailable, CancellationToken token)
    {
        try
        {
            // Keep the synchronous codec and frame pacing on one worker, slightly below UI and render priority.
            global::Android.OS.Process.SetThreadPriority(global::Android.OS.ThreadPriority.LessFavorable);
        }
        catch (Java.Lang.SecurityException)
        {
            // Some devices keep app-owned threads at their default priority.
        }

        try
        {
            do
            {
                if (active())
                {
                    DecodeWhileActive(context, path, clock, playing, active, token);
                }
                _updated.Wait(token);
            } while (!token.IsCancellationRequested);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception)
        {
            Trace.TraceWarning("Android chart PV: {0}", exception.GetType().Name);
            if (Frame is null && !token.IsCancellationRequested)
            {
                onUnavailable();
            }
        }
    }

    // Retain the displayed bitmap during pauses, and give the hardware codec back while idle.
    private void DecodeWhileActive(Context context, string path, Func<double> clock, Func<bool> playing,
        Func<bool> active, CancellationToken token)
    {
        using var decoder = new AndroidChartDecoder(context, path, video: true);
        long lastDecoded = -1;
        long previousTarget = -1;
        long desired = 0;
        var changed = false;
        var bt709 = false;
        var fullRange = false;
        decoder.OutputFormatChanged += format =>
        {
            bt709 = format.ContainsKey("color-standard") && format.GetInteger("color-standard") == 1;
            fullRange = format.ContainsKey("color-range") && format.GetInteger("color-range") == 1;
        };
        void ReadFrame(MediaCodec codec, int output, MediaCodec.BufferInfo info)
        {
            lastDecoded = info.PresentationTimeUs;
            if (lastDecoded < desired || !active()) return;
            using var image = codec.GetOutputImage(output);
            if (image is null) return;
            try
            {
                ConvertFrame(image, decoder.Rotation, bt709, fullRange);
                changed = true;
            }
            finally { image.Close(); }
        }
        Action<MediaCodec, int, MediaCodec.BufferInfo> consume = ReadFrame;
        while (active())
        {
            token.ThrowIfCancellationRequested();
            var frameStarted = Stopwatch.GetTimestamp();
            var target = Math.Min((long)(Math.Max(0, clock()) * 1_000_000),
                Math.Max(0, decoder.DurationUs - 2 * decoder.HalfFrameUs));
            var seekBack = target < previousTarget && (!playing() || previousTarget - target > 30_000);
            if (previousTarget < 0 ? target > decoder.HalfFrameUs : seekBack || target - previousTarget > 600_000)
            {
                decoder.Seek(target);
                lastDecoded = -1;
            }
            previousTarget = target;
            changed = false;
            desired = Math.Max(0, target - decoder.HalfFrameUs);
            while (active() && !decoder.Ended && lastDecoded < desired)
                decoder.Read(consume, token);
            if (changed && active())
            {
                if (Frame is { } current && current.PixelSize == _size)
                {
                    CopyPixels(current);
                }
                else
                {
                    PublishReplacement(token);
                }
                // The chart surface coalesces these notifications before invalidating on the UI thread.
                if (!token.IsCancellationRequested && active())
                {
                    FrameChanged?.Invoke(this, EventArgs.Empty);
                }
            }
            if (decoder.Ended && Frame is null && active())
            {
                throw new InvalidDataException("背景视频没有可显示的画面。");
            }
            var advancing = playing() && !decoder.Ended && target < decoder.DurationUs - 2 * decoder.HalfFrameUs;
            // Keep the video period inclusive of decoding and bitmap updates.
            var delay = advancing ? Math.Max(0, FrameIntervalMs - (int)Stopwatch.GetElapsedTime(frameStarted).TotalMilliseconds) : 5_000;
            if (!_updated.Wait(delay, token) && !advancing)
            {
                return;
            }
        }
    }

    private void ConvertFrame(Image image, int rotation, bool bt709, bool fullRange)
    {
        using var crop = image.CropRect ?? new global::Android.Graphics.Rect(0, 0, image.Width, image.Height);
        var width = crop.Width();
        var height = crop.Height();
        var scale = Math.Min(1, 640d / Math.Max(width, height));
        var w = Math.Max(1, (int)Math.Round(width * scale));
        var h = Math.Max(1, (int)Math.Round(height * scale));
        _size = rotation is 90 or 270 ? new PixelSize(h, w) : new PixelSize(w, h);
        if (_pixels.Length != w * h) _pixels = new int[w * h];

        var planes = image.GetPlanes()!;
        using var yPlane = planes[0];
        using var uPlane = planes[1];
        using var vPlane = planes[2];
        using var yBuffer = yPlane.Buffer!;
        using var uBuffer = uPlane.Buffer!;
        using var vBuffer = vPlane.Buffer!;
        _converter.Convert(ReadPlane(yPlane, yBuffer), ReadPlane(uPlane, uBuffer), ReadPlane(vPlane, vBuffer),
            new PixelRect(crop.Left, crop.Top, width, height), new PixelSize(w, h), rotation, bt709, fullRange, _pixels);
    }

    private static unsafe Yuv420FrameConverter.Plane ReadPlane(Image.Plane plane, Java.Nio.ByteBuffer buffer)
    {
        var address = (byte*)JniEnvironment.IO.GetDirectBufferAddress(buffer.PeerReference);
        if (address == null)
        {
            throw new InvalidDataException("The video decoder returned a non-direct buffer.");
        }
        return new Yuv420FrameConverter.Plane(new ReadOnlySpan<byte>(address + buffer.Position(), buffer.Remaining()),
            plane.RowStride, plane.PixelStride);
    }

    /// <summary>Installs a fully prepared bitmap on the UI thread when its dimensions change.</summary>
    /// <param name="token">Cancels publishing when the preview closes.</param>
    private void PublishReplacement(CancellationToken token)
    {
        var next = new WriteableBitmap(_size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        try
        {
            CopyPixels(next);
            Dispatcher.UIThread.Invoke(() => Interlocked.Exchange(ref _frame, next)?.Dispose(),
                DispatcherPriority.Render, token);
        }
        finally
        {
            if (!ReferenceEquals(Frame, next))
            {
                next.Dispose();
            }
        }
    }

    /// <summary>Copies the converted frame without scheduling pixel work on the UI thread.</summary>
    /// <param name="frame">The bitmap that owns the destination buffer.</param>
    private unsafe void CopyPixels(WriteableBitmap frame)
    {
        // The Skia framebuffer lock also synchronizes drawing and snapshots with this worker write.
        using (var target = frame.Lock())
        fixed (int* source = _pixels)
        {
            var bytes = _size.Width * sizeof(int);
            if (bytes == target.RowBytes)
            {
                var length = bytes * _size.Height;
                Buffer.MemoryCopy(source, target.Address.ToPointer(), length, length);
            }
            else
            {
                for (var row = 0; row < _size.Height; row++)
                {
                    Buffer.MemoryCopy(source + row * _size.Width, (byte*)target.Address + target.RowBytes * row, bytes, bytes);
                }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _lifetime.Cancel();
        await _worker.ConfigureAwait(false);
        await Dispatcher.UIThread.InvokeAsync(() => Interlocked.Exchange(ref _frame, null)?.Dispose());
        _updated.Dispose();
        _lifetime.Dispose();
    }
}
