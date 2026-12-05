#nullable enable

using Avalonia;

namespace MajMusic.Android.Preview;

/// <summary>Samples cropped YUV 4:2:0 planes into the preview's rotated BGRA bitmap.</summary>
internal sealed class Yuv420FrameConverter
{
    private Column[] _columns = [];

    internal void Convert(Plane luma, Plane cb, Plane cr, PixelRect crop, PixelSize size, int rotation,
        bool bt709, bool fullRange, Span<int> pixels)
    {
        luma.Validate(crop.Right - 1, crop.Bottom - 1);
        cb.Validate((crop.Right - 1) / 2, (crop.Bottom - 1) / 2);
        cr.Validate((crop.Right - 1) / 2, (crop.Bottom - 1) / 2);

        var (width, height) = (size.Width, size.Height);
        if (_columns.Length < width)
        {
            _columns = new Column[width];
        }
        var columns = _columns.AsSpan(0, width);
        for (var col = 0; col < width; col++)
        {
            var x = crop.X + col * crop.Width / width;
            columns[col] = new Column(x * luma.PixelStride, x / 2 * cb.PixelStride, x / 2 * cr.PixelStride);
        }

        var (start, rowStep, columnStep) = rotation switch
        {
            90 => (height - 1, -1, height),
            180 => (width * height - 1, -width, -1),
            270 => ((width - 1) * height, 1, -height),
            _ => (0, width, 1)
        };
        var (redV, blueU, greenU, greenV) = (fullRange, bt709) switch
        {
            (true, true) => (403, 475, 48, 120),
            (true, false) => (359, 454, 88, 183),
            (false, true) => (459, 541, 55, 136),
            _ => (409, 516, 100, 208)
        };
        var lumaOffset = fullRange ? 0 : 16;
        var lumaScale = fullRange ? 256 : 298;
        for (var row = 0; row < height; row++, start += rowStep)
        {
            var y = crop.Y + row * crop.Height / height;
            var lumaRow = luma.Row(y);
            var cbRow = cb.Row(y / 2);
            var crRow = cr.Row(y / 2);
            var index = start;
            foreach (var column in columns)
            {
                var light = Math.Max(0, lumaRow[column.Luma] - lumaOffset) * lumaScale + 128;
                var u = cbRow[column.Cb] - 128;
                var v = crRow[column.Cr] - 128;
                var r = Math.Clamp((light + redV * v) >> 8, 0, 255);
                var g = Math.Clamp((light - greenU * u - greenV * v) >> 8, 0, 255);
                var b = Math.Clamp((light + blueU * u) >> 8, 0, 255);
                pixels[index] = unchecked((int)0xff000000) | r << 16 | g << 8 | b;
                index += columnStep;
            }
        }
    }

    private readonly record struct Column(int Luma, int Cb, int Cr);

    internal readonly ref struct Plane(ReadOnlySpan<byte> data, int rowStride, int pixelStride)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        internal int PixelStride => pixelStride;

        internal void Validate(int x, int y)
        {
            if (x < 0 || y < 0 || rowStride <= 0 || pixelStride <= 0
                || (long)y * rowStride + (long)x * pixelStride >= _data.Length)
            {
                throw new InvalidDataException("Invalid decoded video plane.");
            }
        }

        internal ReadOnlySpan<byte> Row(int y) => _data[(y * rowStride)..];
    }
}
