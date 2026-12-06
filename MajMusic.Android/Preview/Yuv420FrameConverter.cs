#nullable enable

using System.Runtime.Intrinsics;
using Avalonia;

namespace MajMusic.Android.Preview;

/// <summary>Samples cropped YUV 4:2:0 planes into the preview's rotated BGRA bitmap.</summary>
internal sealed class Yuv420FrameConverter
{
    // The fixed-point transform's extreme channel values fit within [-270, 547].
    // This padded table clamps and packs those values without branching per sample.
    private const int ClampBias = 512;
    private const int ChannelTableLength = 1280;
    private static readonly int[] PackedChannels = BuildPackedChannels();
    private static readonly (int Offset, int Scale, int RedV, int BlueU, int GreenU, int GreenV)[] ColorTransforms =
    [
        (16, 298, 409, 516, 100, 208),
        (16, 298, 459, 541, 55, 136),
        (0, 256, 359, 454, 88, 183),
        (0, 256, 403, 475, 48, 120)
    ];
    private static readonly int[][] ColorTables = Array.ConvertAll(ColorTransforms, BuildColorTable);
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

        var format = (fullRange ? 2 : 0) | (bt709 ? 1 : 0);
        // Keep pointer accesses within the validated planes and a contiguous destination.
        if (rotation == 0 && width > 0 && height > 0
            && crop.X >= 0 && crop.Y >= 0 && crop.Width > 0 && crop.Height > 0
            && (long)crop.X + crop.Width <= int.MaxValue && (long)crop.Y + crop.Height <= int.MaxValue
            && crop.Width <= int.MaxValue / width && crop.Height <= int.MaxValue / height
            && pixels.Length >= (long)width * height)
        {
            if (Vector128.IsHardwareAccelerated)
            {
                ConvertUnrotatedVector(luma, cb, cr, crop, size, columns, format, pixels);
            }
            else
            {
                ConvertUnrotated(luma, cb, cr, crop, size, columns, ColorTables[format], pixels);
            }
            return;
        }

        var (start, rowStep, columnStep) = rotation switch
        {
            90 => (height - 1, -1, height),
            180 => (width * height - 1, -width, -1),
            270 => ((width - 1) * height, 1, -height),
            _ => (0, width, 1)
        };
        var (lumaOffset, lumaScale, redV, blueU, greenU, greenV) = ColorTransforms[format];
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

    /// <summary>Writes every unrotated pixel with the original fixed-point coefficients and rounding.</summary>
    private static unsafe void ConvertUnrotated(Plane luma, Plane cb, Plane cr, PixelRect crop,
        PixelSize size, ReadOnlySpan<Column> columns, int[] colorTable, Span<int> pixels)
    {
        fixed (Column* samples = columns)
        fixed (int* output = pixels, color = colorTable, packed = PackedChannels)
        {
            var red = packed + ClampBias;
            var green = red + ChannelTableLength;
            var blue = green + ChannelTableLength;
            var redV = color + 256;
            var greenU = redV + 256;
            var greenV = greenU + 256;
            var blueU = greenV + 256;
            var target = output;
            for (var row = 0; row < size.Height; row++)
            {
                var sourceRow = crop.Y + row * crop.Height / size.Height;
                fixed (byte* lumaRow = luma.Row(sourceRow), cbRow = cb.Row(sourceRow / 2), crRow = cr.Row(sourceRow / 2))
                {
                    for (var column = 0; column < size.Width; column++)
                    {
                        ref readonly var sample = ref samples[column];
                        var light = color[lumaRow[sample.Luma]];
                        var u = cbRow[sample.Cb];
                        var v = crRow[sample.Cr];
                        var r = (light + redV[v]) >> 8;
                        var g = (light + greenU[u] + greenV[v]) >> 8;
                        var b = (light + blueU[u]) >> 8;
                        *target++ = red[r] | green[g] | blue[b];
                    }
                }
            }
        }
    }

    /// <summary>Converts four mapped samples at a time with the original clamping and integer rounding.</summary>
    private static unsafe void ConvertUnrotatedVector(Plane luma, Plane cb, Plane cr, PixelRect crop,
        PixelSize size, ReadOnlySpan<Column> columns, int format, Span<int> pixels)
    {
        var (lumaOffset, lumaScale, redV, blueU, greenU, greenV) = ColorTransforms[format];
        var offset = Vector128.Create(lumaOffset);
        var lightScale = Vector128.Create(lumaScale);
        var half = Vector128.Create(128);
        var zero = Vector128<int>.Zero;
        var maximum = Vector128.Create(255);
        var alpha = Vector128.Create(unchecked((int)0xff000000));
        var redScale = Vector128.Create(redV);
        var greenUScale = Vector128.Create(greenU);
        var greenVScale = Vector128.Create(greenV);
        var blueScale = Vector128.Create(blueU);
        fixed (Column* samples = columns)
        fixed (int* output = pixels)
        {
            var target = output;
            for (var row = 0; row < size.Height; row++)
            {
                var sourceRow = crop.Y + row * crop.Height / size.Height;
                fixed (byte* lumaRow = luma.Row(sourceRow), cbRow = cb.Row(sourceRow / 2), crRow = cr.Row(sourceRow / 2))
                {
                    var column = 0;
                    for (; column + 4 <= size.Width; column += 4, target += 4)
                    {
                        var samples4 = samples + column;
                        var y = Vector128.Create((int)lumaRow[samples4[0].Luma], lumaRow[samples4[1].Luma],
                            lumaRow[samples4[2].Luma], lumaRow[samples4[3].Luma]);
                        var u = Vector128.Create((int)cbRow[samples4[0].Cb], cbRow[samples4[1].Cb],
                            cbRow[samples4[2].Cb], cbRow[samples4[3].Cb]) - half;
                        var v = Vector128.Create((int)crRow[samples4[0].Cr], crRow[samples4[1].Cr],
                            crRow[samples4[2].Cr], crRow[samples4[3].Cr]) - half;
                        var light = Vector128.Max(y - offset, zero) * lightScale + half;
                        var r = Vector128.Min(Vector128.Max(Vector128.ShiftRightArithmetic(light + v * redScale, 8), zero), maximum);
                        var g = Vector128.Min(Vector128.Max(Vector128.ShiftRightArithmetic(light - u * greenUScale - v * greenVScale, 8), zero), maximum);
                        var b = Vector128.Min(Vector128.Max(Vector128.ShiftRightArithmetic(light + u * blueScale, 8), zero), maximum);
                        (alpha | Vector128.ShiftLeft(r, 16) | Vector128.ShiftLeft(g, 8) | b).Store(target);
                    }

                    for (; column < size.Width; column++)
                    {
                        ref readonly var sample = ref samples[column];
                        var light = Math.Max(0, lumaRow[sample.Luma] - lumaOffset) * lumaScale + 128;
                        var u = cbRow[sample.Cb] - 128;
                        var v = crRow[sample.Cr] - 128;
                        var r = Math.Clamp((light + redV * v) >> 8, 0, 255);
                        var g = Math.Clamp((light - greenU * u - greenV * v) >> 8, 0, 255);
                        var b = Math.Clamp((light + blueU * u) >> 8, 0, 255);
                        *target++ = unchecked((int)0xff000000) | r << 16 | g << 8 | b;
                    }
                }
            }
        }
    }

    private static int[] BuildPackedChannels()
    {
        var channels = new int[ChannelTableLength * 3];
        for (var i = 0; i < ChannelTableLength; i++)
        {
            var value = Math.Clamp(i - ClampBias, 0, 255);
            channels[i] = unchecked((int)0xff000000) | value << 16;
            channels[i + ChannelTableLength] = value << 8;
            channels[i + ChannelTableLength * 2] = value;
        }
        return channels;
    }

    private static int[] BuildColorTable((int Offset, int Scale, int RedV, int BlueU, int GreenU, int GreenV) transform)
    {
        var (offset, scale, redV, blueU, greenU, greenV) = transform;
        var table = new int[5 * 256];
        for (var sample = 0; sample < 256; sample++)
        {
            var chroma = sample - 128;
            table[sample] = Math.Max(0, sample - offset) * scale + 128;
            table[sample + 256] = redV * chroma;
            table[sample + 512] = -greenU * chroma;
            table[sample + 768] = -greenV * chroma;
            table[sample + 1024] = blueU * chroma;
        }
        return table;
    }

    private readonly struct Column(int luma, int cb, int cr)
    {
        internal readonly int Luma = luma;
        internal readonly int Cb = cb;
        internal readonly int Cr = cr;
    }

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
