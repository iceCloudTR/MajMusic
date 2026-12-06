#nullable enable

using Avalonia.Platform;
using MajMusic.Core.Models;
using MajMusicView;
using SkiaSharp;

namespace MajMusic.Tests
{
    internal static partial class MajMusicPlayfieldTests
    {
        /// <summary>Checks that predecoded sprites can outlive their skin and render exactly like encoded sources.</summary>
        private static void VerifyDecodedSkinSprites()
        {
            foreach (var preset in new[] { ChartSkinPreset.Standard, ChartSkinPreset.Dx })
            {
                var skinName = preset == ChartSkinPreset.Dx ? "DX" : "Standard";
                foreach (var (part, variant, name) in new[]
                {
                    (SkinPart.Hold, SkinVariant.Normal, "HoldSkins/hold.png"),
                    (SkinPart.Tap, SkinVariant.Break, "TapSkins/tap_break.png"),
                    (SkinPart.Slide, SkinVariant.Each, "SlideSkins/slide_each.png"),
                    (SkinPart.Star, SkinVariant.BreakMine, "StarSkins/star_break_mine.png")
                })
                {
                    var uri = new Uri($"avares://MajMusicView/Assets/Skins/{skinName}/{name}");
                    var skin = ChartSkin.Load(file => file == name ? AssetLoader.Open(uri) : null, useReferencePalette: true)!;
                    var bitmap = skin.Find(part, variant)!;
                    var texture = skin.FindShineTexture(bitmap)!.Retain();
                    skin.Dispose();
                    try
                    {
                        using var stream = AssetLoader.Open(uri);
                        using var encoded = SKImage.FromEncodedData(stream);
                        TestAssert.True(!texture.Image.IsLazyGenerated, $"{preset} {name} must be decoded before its first draw.");
                        using var before = DrawSpriteSample(encoded);
                        using var after = DrawSpriteSample(texture.Image);
                        TestAssert.True(before.GetPixelSpan().SequenceEqual(after.GetPixelSpan()),
                            $"{preset} {name} must retain its rendered color and alpha after decoding.");
                    }
                    finally
                    {
                        texture.Release();
                    }
                }
            }
        }

        /// <summary>Draws a sprite over an opaque sample background with the playfield's filtered sampling.</summary>
        /// <param name="image">The native skin image.</param>
        /// <returns>The rendered pixels owned by the caller.</returns>
        private static SKBitmap DrawSpriteSample(SKImage image)
        {
            var bitmap = new SKBitmap(128, 128);
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(new SKColor(35, 72, 80));
            canvas.RotateDegrees(27, 64, 64);
            using var paint = new SKPaint { IsAntialias = true, Color = SKColors.White.WithAlpha(209) };
            canvas.DrawImage(image, new SKRect(8.25f, 12.75f, 119.5f, 115.125f),
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None), paint);
            return bitmap;
        }
    }
}
