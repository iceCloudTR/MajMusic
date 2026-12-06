#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using MajMusic.Core.Models;
using MajMusicView;
using SkiaSharp;

namespace MajMusic.Tests
{
    internal static partial class MajMusicPlayfieldTests
    {
        private static void VerifyGuideMesh()
        {
            foreach (var preset in new[] { ChartSkinPreset.Standard, ChartSkinPreset.Dx })
            {
                using var skin = ChartSkin.LoadBuiltIn(preset)!;
                var skinName = preset == ChartSkinPreset.Dx ? "DX" : "Standard";
                foreach (var (part, variant, index, name) in new[]
                {
                    (SkinPart.Guide, SkinVariant.Normal, 0, "Normal"),
                    (SkinPart.Guide, SkinVariant.Each, 0, "Each"),
                    (SkinPart.Guide, SkinVariant.Break, 0, "Break"),
                    (SkinPart.Guide, SkinVariant.Mine, 0, "Mine"),
                    (SkinPart.SlideGuide, SkinVariant.Normal, 0, "Slide"),
                    (SkinPart.EachLine, SkinVariant.Normal, 0, "EachLine1"),
                    (SkinPart.EachLine, SkinVariant.Normal, 1, "EachLine2"),
                    (SkinPart.EachLine, SkinVariant.Normal, 2, "EachLine3"),
                    (SkinPart.EachLine, SkinVariant.Normal, 3, "EachLine4")
                })
                {
                    using var source = AssetLoader.Open(new Uri($"avares://MajMusicView/Assets/Skins/{skinName}/NoteGuideSkins/{name}.png"));
                    using var original = new Bitmap(source);
                    var mesh = skin.FindGuide(part, variant, index)!;
                    var views = part == SkinPart.EachLine
                        ? new[] { (6.398, 0d, 1d), (9.21, Math.PI / 4, .46) }
                        : new[] { (6.398, Math.PI / 8, 1d), (9.21, -Math.PI / 3, .46) };
                    foreach (var (size, rotation, opacity) in views)
                    {
                        var referenceControl = new GuideSample(original, null, size, rotation, opacity);
                        var meshedControl = new GuideSample(original, mesh, size, rotation, opacity);
                        referenceControl.Arrange(new Rect(0, 0, Side, Side));
                        meshedControl.Arrange(new Rect(0, 0, Side, Side));
                        using var reference = SKBitmap.Decode(Capture(referenceControl));
                        using var actual = SKBitmap.Decode(Capture(meshedControl));
                        var before = reference.GetPixelSpan();
                        var after = actual.GetPixelSpan();
                        var changed = 0;
                        var max = 0;
                        for (var i = 0; i < before.Length; i++)
                        {
                            var difference = Math.Abs(before[i] - after[i]);
                            if (difference != 0)
                            {
                                changed++;
                                max = Math.Max(max, difference);
                            }
                        }
                        // The native shader can round an interpolated channel differently by one byte.
                        TestAssert.True(max <= 1 && changed <= 32,
                            $"{preset} {name} guide at {rotation:F2} rad must preserve coverage and color, changed {changed} channels by up to {max}.");
                    }
                }
            }
        }

        private sealed class GuideSample(Bitmap original, GuideSpriteTexture? guide, double size, double rotation, double opacity) : Control
        {
            public override void Render(DrawingContext context)
            {
                context.FillRectangle(Brushes.DarkSlateGray, new Rect(0, 0, Side, Side));
                using var projection = context.PushTransform(Matrix.CreateRotation(rotation) * Matrix.CreateScale(33.14, 33.14)
                    * Matrix.CreateTranslation(Side / 2d + .41, Side / 2d - .23));
                using var fade = context.PushOpacity(opacity);
                var destination = new Rect(-size / 2, -size / 2, size, size);
                if (guide is null)
                {
                    context.DrawImage(original, new Rect(original.Size), destination);
                    return;
                }
                context.Custom(guide.Draw(destination, rotation));
            }
        }
    }
}
