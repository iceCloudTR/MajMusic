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
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _updated = new(0, 1);
    private Task _worker = Task.CompletedTask;
    private WriteableBitmap? _frame;
    private int[] _pixels = [];
    private PixelSize _size;
    internal WriteableBitmap? Frame => Volatile.Read(ref _frame);
    internal event EventHandler? FrameChanged;

    internal void Start(Context context, string path, Func<double> clock, Func<bool> playing, Action onUnavailable)
    {
        _worker = Task.Run(() => DecodeAsync(context, path, clock, playing, onUnavailable, _lifetime.Token));
    }

    internal void Refresh()
    {
        try { _updated.Release(); }
        catch (SemaphoreFullException) { }
    }

    private async Task DecodeAsync(Context context, string path, Func<double> clock, Func<bool> playing, Action onUnavailable, CancellationToken token)
    {
        try
        {
            do
            {
                await DecodeWhileActiveAsync(context, path, clock, playing, token).ConfigureAwait(false);
                await _updated.WaitAsync(token).ConfigureAwait(false);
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
    private async Task DecodeWhileActiveAsync(Context context, string path, Func<double> clock, Func<bool> playing, CancellationToken token)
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
            if (lastDecoded < desired) return;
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
        while (true)
        {
            token.ThrowIfCancellationRequested();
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
            while (!decoder.Ended && lastDecoded < desired)
                decoder.Read(consume, token);
            if (changed)
            {
                await Dispatcher.UIThread.InvokeAsync(PublishFrame, DispatcherPriority.Render, token);
            }
            if (decoder.Ended && Frame is null)
            {
                throw new InvalidDataException("背景视频没有可显示的画面。");
            }
            var advancing = playing() && !decoder.Ended && target < decoder.DurationUs - 2 * decoder.HalfFrameUs;
            if (!await _updated.WaitAsync(advancing ? 33 : 5_000, token).ConfigureAwait(false) && !advancing) return;
        }
    }

    private unsafe void ConvertFrame(Image image, int rotation, bool bt709, bool fullRange)
    {
        using var crop = image.CropRect ?? new global::Android.Graphics.Rect(0, 0, image.Width, image.Height);
        var left = crop.Left;
        var top = crop.Top;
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
        var y = new Plane(yPlane, yBuffer);
        var u = new Plane(uPlane, uBuffer);
        var v = new Plane(vPlane, vBuffer);
        y.Validate(crop.Right - 1, crop.Bottom - 1);
        u.Validate((crop.Right - 1) / 2, (crop.Bottom - 1) / 2);
        v.Validate((crop.Right - 1) / 2, (crop.Bottom - 1) / 2);

        var redV = bt709 ? 459 : 409;
        var blueU = bt709 ? 541 : 516;
        var greenU = bt709 ? 55 : 100;
        var greenV = bt709 ? 136 : 208;
        if (fullRange)
        {
            redV = bt709 ? 403 : 359;
            blueU = bt709 ? 475 : 454;
            greenU = bt709 ? 48 : 88;
            greenV = bt709 ? 120 : 183;
        }
        for (var row = 0; row < h; row++)
        {
            var sy = top + row * height / h;
            for (var col = 0; col < w; col++)
            {
                var sx = left + col * width / w;
                var sample = y.At(sx, sy);
                var luma = (fullRange ? sample * 256 : Math.Max(0, sample - 16) * 298) + 128;
                var cb = u.At(sx / 2, sy / 2) - 128;
                var cr = v.At(sx / 2, sy / 2) - 128;
                var r = Math.Clamp((luma + redV * cr) >> 8, 0, 255);
                var g = Math.Clamp((luma - greenU * cb - greenV * cr) >> 8, 0, 255);
                var b = Math.Clamp((luma + blueU * cb) >> 8, 0, 255);
                var index = rotation switch
                {
                    90 => col * h + h - row - 1,
                    180 => (h - row - 1) * w + w - col - 1,
                    270 => (w - col - 1) * h + row,
                    _ => row * w + col
                };
                _pixels[index] = unchecked((int)0xff000000) | r << 16 | g << 8 | b;
            }
        }
    }

    private readonly unsafe ref struct Plane(Image.Plane plane, Java.Nio.ByteBuffer buffer)
    {
        private readonly byte* _data = (byte*)JniEnvironment.IO.GetDirectBufferAddress(buffer.PeerReference) + buffer.Position();
        private readonly int _length = buffer.Remaining();
        private readonly int _stride = plane.RowStride;
        private readonly int _step = plane.PixelStride;
        internal void Validate(int x, int y)
        {
            if (_data == null || x < 0 || y < 0 || _stride <= 0 || _step <= 0 || (long)y * _stride + (long)x * _step >= _length)
                throw new InvalidDataException("Invalid decoded video plane.");
        }
        internal int At(int x, int y) => _data[y * _stride + x * _step];
    }

    private unsafe void PublishFrame()
    {
        if (_frame?.PixelSize != _size)
        {
            var next = new WriteableBitmap(_size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            Interlocked.Exchange(ref _frame, next)?.Dispose();
        }
        using (var target = _frame!.Lock())
        fixed (int* source = _pixels)
        {
            var bytes = _size.Width * sizeof(int);
            for (var row = 0; row < _size.Height; row++)
            {
                Buffer.MemoryCopy(source + row * _size.Width, (byte*)target.Address + target.RowBytes * row, bytes, bytes);
            }
        }
        FrameChanged?.Invoke(this, EventArgs.Empty);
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
