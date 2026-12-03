#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Platform;
using SkiaSharp;

namespace MajMusic.Tests
{
    /// <summary>Reads physical pixels from the Avalonia headless compositor.</summary>
    internal static class HeadlessFrames
    {
        /// <summary>Copies the current frame without advancing the animation clock.</summary>
        /// <param name="window">The rendered window.</param>
        /// <returns>A caller-owned copy of the frame.</returns>
        public static SKBitmap Capture(Window window)
        {
            using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("The Skia compositor did not produce a frame.");
            var size = frame.PixelSize;
            var format = frame.Format;
            if (format != PixelFormat.Bgra8888 && format != PixelFormat.Rgba8888)
            {
                using var stream = new MemoryStream();
                frame.Save(stream, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                stream.Position = 0;
                return SKBitmap.Decode(stream) ?? throw new InvalidOperationException("Cannot decode the headless frame.");
            }
            var type = format == PixelFormat.Bgra8888 ? SKColorType.Bgra8888 : SKColorType.Rgba8888;
            var bitmap = new SKBitmap(size.Width, size.Height, type, SKAlphaType.Premul);
            try
            {
                frame.CopyPixels(new PixelRect(size), bitmap.GetPixels(), bitmap.ByteCount, bitmap.RowBytes);
                return bitmap;
            }
            catch
            {
                bitmap.Dispose();
                throw;
            }
        }
    }
}
