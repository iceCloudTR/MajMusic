#nullable enable

using Vector4 = System.Numerics.Vector4;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace MajMusic.Presentation.Theme
{
    /// <summary>Diffuses a small copy of each cover once. Weak keys follow the existing cover cache's lifetime.</summary>
    internal sealed class FrostedArtwork
    {
        private const int Side = 40;
        private const int Radius = 9;
        private static readonly PixelSize Size = new(Side, Side);
        private static readonly Vector Dpi = new(96, 96);
        private static readonly float[] Kernel = MakeKernel();
        private static readonly ConditionalWeakTable<Bitmap, FrostedArtwork> Covers = new();
        private readonly Vector4[] _pixels;

        private FrostedArtwork(Bitmap cover)
        {
            using var scaled = cover.CreateScaledBitmap(Size, BitmapInterpolationMode.HighQuality);
            using var converted = NewBitmap();
            var input = new Vector4[Side * Side];
            using (var buffer = converted.Lock())
            {
                scaled.CopyPixels(buffer);
                var row = new byte[Side * 4];
                for (var y = 0; y < Side; y++)
                {
                    Marshal.Copy(buffer.Address + y * buffer.RowBytes, row, 0, row.Length);
                    for (var x = 0; x < Side; x++)
                    {
                        var i = x * 4;
                        input[y * Side + x] = new Vector4(row[i], row[i + 1], row[i + 2], row[i + 3]);
                    }
                }
            }
            var intermediate = new Vector4[input.Length];
            _pixels = new Vector4[input.Length];
            Convolve(input, intermediate, horizontal: true);
            Convolve(intermediate, _pixels, horizontal: false);
        }

        /// <summary>Creates a caller-owned small texture. A neutral theme tint protects lettering on the player.</summary>
        public static Bitmap? CreateImage(Bitmap cover, Color? tint = null)
        {
            try
            {
                return Covers.GetValue(cover, static source => new FrostedArtwork(source)).Paint(tint);
            }
            catch (Exception exception) when (exception is NotSupportedException or NotImplementedException)
            {
                // An artwork-less renderer still gets the material's neutral face and ink.
                return null;
            }
        }

        private Bitmap Paint(Color? tint)
        {
            var result = NewBitmap();
            using var buffer = result.Lock();
            var row = new byte[Side * 4];
            for (var y = 0; y < Side; y++)
            {
                for (var x = 0; x < Side; x++)
                {
                    var pixel = _pixels[y * Side + x];
                    if (tint is { } body)
                    {
                        pixel = TintPlayer(pixel, body, x);
                    }
                    var i = x * 4;
                    row[i] = Channel(pixel.X);
                    row[i + 1] = Channel(pixel.Y);
                    row[i + 2] = Channel(pixel.Z);
                    row[i + 3] = Channel(pixel.W);
                }
                Marshal.Copy(row, 0, buffer.Address + y * buffer.RowBytes, row.Length);
            }
            return result;
        }

        /// <summary>Lets the sleeve tint the near end of the player, with separate limits on brightness and color cast.</summary>
        private static Vector4 TintPlayer(Vector4 cover, Color body, int x)
        {
            var paper = new Vector4(body.B, body.G, body.R, 255);
            // The Gaussian samples are premultiplied. Transparent artwork contributes no color.
            var delta = cover - paper * (cover.W / 255f);
            var luma = .0722f * delta.X + .7152f * delta.Y + .2126f * delta.Z;
            var chroma = delta - new Vector4(luma, luma, luma, 0);
            var peak = Math.Max(Math.Abs(chroma.X), Math.Max(Math.Abs(chroma.Y), Math.Abs(chroma.Z)));
            var dark = body.R < 128;
            var lift = dark ? Math.Clamp(luma * .17f, -7, 18) : Math.Clamp(luma * .12f, -13, 5);
            var colorWeight = Math.Min(dark ? .14f : .10f, (dark ? 15f : 10f) / Math.Max(1f, peak));
            var distance = Math.Min(1f, x / (.76f * (Side - 1)));
            var spill = 1f - distance * distance * (3f - 2f * distance);
            return paper + spill * (new Vector4(lift, lift, lift, 0) + chroma * colorWeight);
        }

        private static byte Channel(float value) => (byte)Math.Clamp((int)(value + .5f), 0, 255);

        private static WriteableBitmap NewBitmap() => new(Size, Dpi, PixelFormat.Bgra8888, AlphaFormat.Premul);

        private static float[] MakeKernel()
        {
            const double sigma = 3.4;
            var weights = new float[Radius * 2 + 1];
            for (var i = -Radius; i <= Radius; i++)
            {
                weights[i + Radius] = (float)Math.Exp(-i * i / (2 * sigma * sigma));
            }
            var sum = weights.Sum();
            for (var i = 0; i < weights.Length; i++)
            {
                weights[i] /= sum;
            }
            return weights;
        }

        private static void Convolve(Vector4[] source, Vector4[] destination, bool horizontal)
        {
            for (var y = 0; y < Side; y++)
            {
                for (var x = 0; x < Side; x++)
                {
                    var sum = Vector4.Zero;
                    for (var d = -Radius; d <= Radius; d++)
                    {
                        var index = horizontal ? y * Side + Math.Clamp(x + d, 0, Side - 1)
                                               : Math.Clamp(y + d, 0, Side - 1) * Side + x;
                        sum += source[index] * Kernel[d + Radius];
                    }
                    destination[y * Side + x] = sum;
                }
            }
        }
    }
}
