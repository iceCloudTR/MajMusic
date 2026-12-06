#nullable enable

using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;
using static MajMusicView.PlayfieldCoordinates;

namespace MajMusicView
{
    /// <summary>Shares immutable effect bitmaps without creating the playfield's thread-affine drawing geometry.</summary>
    public static class PlayfieldEffectTextures
    {
        internal const double RingJudgeExtent = 4.9;
        internal static readonly Lazy<Bitmap> ImpactHexagon = new(() => LoadEffectBitmap("Hex.png"));
        internal static readonly Lazy<Bitmap> ImpactStar = new(() => LoadEffectBitmap("StarEffect.png"));
        internal static readonly Lazy<Bitmap> HoldRing = new(() => LoadEffectBitmap("HoldRing.png"));
        internal static readonly Lazy<RingJudgeTexture> NormalRingJudge = new(() => CreateRingJudgeTrail(false));
        internal static readonly Lazy<RingJudgeTexture> BreakRingJudge = new(() => CreateRingJudgeTrail(true));

        /// <summary>Decodes the shared impact sprites and builds both judgement trails on a worker.</summary>
        public static void Prepare()
        {
            _ = ImpactHexagon.Value;
            _ = ImpactStar.Value;
            _ = HoldRing.Value;
            _ = NormalRingJudge.Value;
            _ = BreakRingJudge.Value;
        }

        private static Bitmap LoadEffectBitmap(string fileName)
        {
            using var asset = AssetLoader.Open(new Uri($"avares://MajMusicView/Assets/Effects/{fileName}"));
            return new Bitmap(asset);
        }

        private static RingJudgeTexture CreateRingJudgeTrail(bool isBreak)
        {
            const int size = 512;
            var image = new WriteableBitmap(new PixelSize(size, size), new Vector(96, 96), PixelFormats.Bgra8888, AlphaFormat.Premul);
            using var pixels = image.Lock();
            var row = new byte[size * 4];
            for (var y = 0; y < size; y++)
            {
                var vertical = (2d * y + 1 - size) / size;
                for (var x = 0; x < size; x++)
                {
                    var horizontal = (2d * x + 1 - size) / size;
                    var strength = SampleTrail(horizontal, vertical);
                    var offset = x * 4;
                    row[offset] = isBreak ? (byte)0 : (byte)Math.Round(254 * strength);
                    row[offset + 1] = isBreak ? (byte)0 : (byte)Math.Round(109 * strength);
                    row[offset + 2] = (byte)Math.Round(254 * strength);
                    row[offset + 3] = (byte)Math.Round(255 * strength);
                }
                Marshal.Copy(row, 0, IntPtr.Add(pixels.Address, y * pixels.RowBytes), row.Length);
            }
            var info = new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var nativeImage = SKImage.FromPixelCopy(info, pixels.Address, pixels.RowBytes);
            var samplesToWorld = SKMatrix.CreateScale((float)(2 * RingJudgeExtent / size), (float)(2 * RingJudgeExtent / size));
            samplesToWorld.TransX = samplesToWorld.TransY = (float)-RingJudgeExtent;
            using var shader = nativeImage.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp,
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None), samplesToWorld);
            var paints = new SKPaint[256];
            for (var alpha = 0; alpha < paints.Length; alpha++)
            {
                paints[alpha] = new SKPaint { Shader = shader, Color = SKColors.White.WithAlpha((byte)alpha) };
            }
            return new RingJudgeTexture(image, paints);
        }

        private static double SampleTrail(double x, double y)
        {
            // The emitter is outside the aperture. Only the inner half of the circle can be seen.
            if (y < 0)
            {
                return 0;
            }
            var radius = Math.Sqrt(x * x + y * y) * RingJudgeExtent;
            var distance = (radius - JudgmentRadius) / .020;
            if (Math.Abs(distance) > 3)
            {
                return 0;
            }
            var deviation = Math.Asin(Math.Min(y * RingJudgeExtent / radius, 1));
            return .055 * Math.Exp(-2.22 * deviation - .5 * distance * distance);
        }

        internal sealed record RingJudgeTexture(Bitmap Bitmap, SKPaint[] Paints);
    }
}
