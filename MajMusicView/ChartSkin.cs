#nullable enable

using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using MajMusic.Core.Models;
using SkiaSharp;

namespace MajMusicView
{
    internal enum SkinPart
    {
        Tap, Star, DoubleStar, Hold, HoldEnd, Slide, Wifi, Touch, TouchPoint, TouchHold, TouchBorder, TouchHoldBorder,
        Guide, SlideGuide, EachLine, TouchJust
    }

    internal enum SkinVariant
    {
        Normal, Each, Break, Mine, BreakMine, Ex
    }

    internal enum ExTint
    {
        Tap, Each, Slide
    }

    /// <summary>Decoded sprite layers belonging to a bundled playfield skin.</summary>
    public sealed class ChartSkin : IDisposable
    {
        private readonly record struct Key(SkinPart Part, SkinVariant Variant, int Index);
        private static readonly (Key Key, string File)[] Files = CreateFileMap();
        private readonly Dictionary<Key, Bitmap> _textures = new();
        private readonly Dictionary<Key, GuideSpriteTexture> _guides = new();
        private readonly Dictionary<Bitmap, SpriteShineTexture> _shineTextures = new();
        private ChartSkinPreset Preset { get; init; }

        /// <summary>Decodes the resources for one of the two bundled skins.</summary>
        /// <param name="preset">The selected appearance.</param>
        /// <param name="cancellationToken">Cancels loading between images.</param>
        /// <returns>The owned bitmap set, or null when the preset uses only its built-in vector artwork.</returns>
        public static ChartSkin? LoadBuiltIn(ChartSkinPreset preset, CancellationToken cancellationToken = default)
        {
            var name = preset == ChartSkinPreset.Dx ? "DX" : "Standard";
            var root = new Uri($"avares://MajMusicView/Assets/Skins/{name}/");
            return Load(file =>
            {
                var uri = new Uri(root, file);
                return AssetLoader.Exists(uri) ? AssetLoader.Open(uri) : null;
            }, cancellationToken, useReferencePalette: true, preset: preset);
        }

        internal static ChartSkin? Load(Func<string, Stream?> open, CancellationToken cancellationToken = default,
            bool useReferencePalette = false, ChartSkinPreset preset = ChartSkinPreset.Standard)
        {
            var skin = new ChartSkin { Preset = preset };
            try
            {
                foreach (var (key, file) in Files)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    using var source = open(file);
                    if (source is null)
                    {
                        continue;
                    }
                    try
                    {
                        if (key.Variant != SkinVariant.Ex)
                        {
                            skin.LoadTexture(key, source, useReferencePalette);
                            continue;
                        }
                        using var ex = new Bitmap(source);
                        skin._textures.Add(key, Tint(ex, Color.FromRgb(255, 172, 225)));
                        skin._textures.Add(key with { Index = (int)ExTint.Each }, Tint(ex, Color.FromRgb(255, 254, 119)));
                        if (key.Part is SkinPart.Star or SkinPart.DoubleStar)
                        {
                            skin._textures.Add(key with { Index = (int)ExTint.Slide }, Tint(ex, Color.FromRgb(172, 251, 255)));
                        }
                    }
                    catch (Exception exception) when (exception is ArgumentException or IOException or InvalidOperationException)
                    {
                        throw new InvalidDataException($"无法读取皮肤图片 {file}。", exception);
                    }
                }
                if (skin._textures.Count == 0 && skin._guides.Count == 0)
                {
                    return null;
                }
                return skin;
            }
            catch
            {
                skin.Dispose();
                throw;
            }
        }

        private void LoadTexture(Key key, Stream source, bool useReferencePalette)
        {
            if (useReferencePalette && key.Part is SkinPart.Guide or SkinPart.SlideGuide or SkinPart.EachLine)
            {
                _guides.Add(key, GuideSpriteTexture.Load(source));
                return;
            }

            if (useReferencePalette && key.Part == SkinPart.Wifi && key.Variant == SkinVariant.Mine)
            {
                // The mine atlas uses a flat dark gray while keeping the selected skin's alpha shape.
                using var original = new Bitmap(source);
                var masked = Tint(original, Color.FromRgb(75, 75, 75), useAlpha: true);
                _textures.Add(key, masked);
                using var pixels = masked.Lock();
                var info = new SKImageInfo(pixels.Size.Width, pixels.Size.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
                if (SKImage.FromPixelCopy(info, pixels.Address, pixels.RowBytes) is { } maskedImage)
                {
                    _shineTextures.Add(masked, new SpriteShineTexture(masked, maskedImage));
                }
                return;
            }

            if (!NeedsSpriteTexture(key))
            {
                _textures.Add(key, new Bitmap(source));
                return;
            }

            using var encoded = new MemoryStream();
            source.CopyTo(encoded);
            encoded.Position = 0;
            var bitmap = new Bitmap(encoded);
            _textures.Add(key, bitmap);
            if (SKImage.FromEncodedData(encoded.GetBuffer().AsSpan(0, checked((int)encoded.Length))) is { } image)
            {
                if (useReferencePalette && image.ToRasterImage(ensurePixelData: true) is { } raster && !ReferenceEquals(raster, image))
                {
                    // Loaded on the skin worker. Keep PNG decoding off the render thread when a variant first appears.
                    image.Dispose();
                    image = raster;
                }
                _shineTextures.Add(bitmap, new SpriteShineTexture(bitmap, image));
            }
        }

        private static bool NeedsSpriteTexture(Key key) =>
            (key.Part == SkinPart.Hold && key.Variant != SkinVariant.Mine)
            || key.Part == SkinPart.Slide
            || (key.Part == SkinPart.Wifi && key.Variant == SkinVariant.Mine)
            || ((key.Variant is SkinVariant.Break or SkinVariant.BreakMine)
                && key.Part is SkinPart.Tap or SkinPart.Star or SkinPart.DoubleStar or SkinPart.Wifi);

        /// <summary>Calculates ring sprite bounds from the skin pixels and the note's current scale.</summary>
        /// <param name="part">The ring note family used to calibrate paired layers.</param>
        /// <param name="sprite">The base or EX sprite to draw.</param>
        /// <param name="scale">The note's animated scale in chart units.</param>
        /// <returns>The sprite dimensions in chart units.</returns>
        internal Size RingSpriteSize(SkinPart part, Bitmap sprite, double scale)
        {
            // The normal DX single star has 108 px of visible width in its padded canvas.
            // Match the Standard single star's 112 px width and use one scale for both layers.
            var skinScale = Preset == ChartSkinPreset.Dx && part == SkinPart.Star ? 112d / 108 : 1;
            var unitsPerPixel = scale * skinScale / 100;
            return new Size(sprite.PixelSize.Width * unitsPerPixel, sprite.PixelSize.Height * unitsPerPixel);
        }

        internal SpriteShineTexture? FindShineTexture(Bitmap sprite) => _shineTextures.GetValueOrDefault(sprite);

        internal GuideSpriteTexture? FindGuide(SkinPart part, SkinVariant variant, int index = 0) =>
            _guides.GetValueOrDefault(new Key(part, variant, index)) ?? _guides.GetValueOrDefault(new Key(part, SkinVariant.Normal, index));

        internal Bitmap? FindEx(SkinPart part, ExTint tint) => Find(part, SkinVariant.Ex, (int)tint);

        private static WriteableBitmap Tint(Bitmap source, Color color, bool useAlpha = false)
        {
            var result = new WriteableBitmap(source.PixelSize, source.Dpi, PixelFormats.Bgra8888, AlphaFormat.Premul);
            try
            {
                using var pixels = result.Lock();
                source.CopyPixels(pixels);
                var row = new byte[pixels.Size.Width * 4];
                for (var y = 0; y < pixels.Size.Height; y++)
                {
                    var address = IntPtr.Add(pixels.Address, y * pixels.RowBytes);
                    Marshal.Copy(address, row, 0, row.Length);
                    for (var x = 0; x < row.Length; x += 4)
                    {
                        row[x] = (byte)(((useAlpha ? row[x + 3] : row[x]) * color.B + 127) / 255);
                        row[x + 1] = (byte)(((useAlpha ? row[x + 3] : row[x + 1]) * color.G + 127) / 255);
                        row[x + 2] = (byte)(((useAlpha ? row[x + 3] : row[x + 2]) * color.R + 127) / 255);
                    }
                    Marshal.Copy(row, 0, address, row.Length);
                }
                return result;
            }
            catch
            {
                result.Dispose();
                throw;
            }
        }

        internal Bitmap? Find(SkinPart part, SkinVariant variant, int index = 0)
        {
            if (_textures.TryGetValue(new Key(part, variant, index), out var bitmap) || variant == SkinVariant.Ex)
            {
                return bitmap;
            }
            if (variant == SkinVariant.BreakMine)
            {
                // Hold caps and Wi-Fi arrows share the MINE texture for BREAK MINE notes.
                if ((part is SkinPart.HoldEnd or SkinPart.Wifi
                        && _textures.TryGetValue(new Key(part, SkinVariant.Mine, index), out bitmap))
                    || _textures.TryGetValue(new Key(part, SkinVariant.Break, index), out bitmap))
                {
                    return bitmap;
                }
            }
            return _textures.GetValueOrDefault(new Key(part, SkinVariant.Normal, index));
        }

        internal static SkinVariant Variant(MajMusicNoteModifier modifiers, bool each)
        {
            var mine = (modifiers & MajMusicNoteModifier.Mine) != 0;
            if ((modifiers & MajMusicNoteModifier.Break) != 0)
            {
                return mine ? SkinVariant.BreakMine : SkinVariant.Break;
            }
            return mine ? SkinVariant.Mine : each ? SkinVariant.Each : SkinVariant.Normal;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            foreach (var guide in _guides.Values)
            {
                guide.Dispose();
            }
            _guides.Clear();
            foreach (var bitmap in _textures.Values)
            {
                if (_shineTextures.TryGetValue(bitmap, out var texture))
                {
                    texture.Release();
                }
                else
                {
                    bitmap.Dispose();
                }
            }
            _shineTextures.Clear();
            _textures.Clear();
        }

        private static (Key, string)[] CreateFileMap()
        {
            var files = new List<(Key, string)>();
            void Add(SkinPart part, string path, SkinVariant variant = SkinVariant.Normal, int index = 0) =>
                files.Add((new Key(part, variant, index), path));
            void AddVariants(SkinPart part, string stem, string end = "", int index = 0, bool ex = false)
            {
                Add(part, stem + end + ".png", index: index);
                Add(part, stem + "_each" + end + ".png", SkinVariant.Each, index);
                Add(part, stem + "_break" + end + ".png", SkinVariant.Break, index);
                Add(part, stem + "_mine" + end + ".png", SkinVariant.Mine, index);
                Add(part, stem + "_break_mine" + end + ".png", SkinVariant.BreakMine, index);
                if (ex)
                {
                    Add(part, stem + "_ex" + end + ".png", SkinVariant.Ex, index);
                }
            }

            AddVariants(SkinPart.Tap, "TapSkins/tap", ex: true);
            AddVariants(SkinPart.Hold, "HoldSkins/hold", ex: true);
            AddVariants(SkinPart.Star, "StarSkins/star", ex: true);
            Add(SkinPart.DoubleStar, "StarSkins/star_double.png");
            Add(SkinPart.DoubleStar, "StarSkins/star_each_double.png", SkinVariant.Each);
            Add(SkinPart.DoubleStar, "StarSkins/star_break_double.png", SkinVariant.Break);
            Add(SkinPart.DoubleStar, "StarSkins/star_double_mine.png", SkinVariant.Mine);
            Add(SkinPart.DoubleStar, "StarSkins/star_break_double_mine.png", SkinVariant.BreakMine);
            Add(SkinPart.DoubleStar, "StarSkins/star_ex_double.png", SkinVariant.Ex);
            AddVariants(SkinPart.Slide, "SlideSkins/slide");
            for (var index = 0; index < 11; index++)
            {
                AddVariants(SkinPart.Wifi, "WifiSkins/wifi", $"_{index}", index);
            }
            AddVariants(SkinPart.Touch, "TouchSkins/touch");
            Add(SkinPart.TouchPoint, "TouchSkins/touch_point.png");
            Add(SkinPart.TouchPoint, "TouchSkins/touch_point_each.png", SkinVariant.Each);
            Add(SkinPart.TouchPoint, "TouchSkins/touch_break_point.png", SkinVariant.Break);
            Add(SkinPart.TouchPoint, "TouchSkins/touch_break_point_mine.png", SkinVariant.BreakMine);
            for (var index = 0; index < 2; index++)
            {
                var suffix = index + 2;
                Add(SkinPart.TouchBorder, $"TouchSkins/touch_border_{suffix}.png", index: index);
                Add(SkinPart.TouchBorder, $"TouchSkins/touch_border_{suffix}_each.png", SkinVariant.Each, index);
                Add(SkinPart.TouchBorder, $"TouchSkins/touch_break_border_{suffix}.png", SkinVariant.Break, index);
                Add(SkinPart.TouchBorder, $"TouchSkins/touch_break_mine_border_{suffix}.png", SkinVariant.BreakMine, index);
            }
            Add(SkinPart.TouchBorder, "TouchSkins/touch_mine_border_2.png", SkinVariant.Mine);
            Add(SkinPart.TouchBorder, "TouchSkins/touch_mine_border_3.png", SkinVariant.Mine, 1);
            for (var index = 0; index < 4; index++)
            {
                AddVariants(SkinPart.TouchHold, "TouchHoldSkins/touchhold", $"_{index}", index);
            }
            Add(SkinPart.TouchHoldBorder, "TouchHoldSkins/touchhold_border.png");
            Add(SkinPart.TouchHoldBorder, "TouchHoldSkins/touchhold_each_border.png", SkinVariant.Each);
            Add(SkinPart.TouchHoldBorder, "TouchHoldSkins/touchhold_break_border.png", SkinVariant.Break);
            Add(SkinPart.TouchHoldBorder, "TouchHoldSkins/touchhold_break_mine.png", SkinVariant.Mine);
            Add(SkinPart.TouchJust, "TouchSkins/touch_just.png");
            Add(SkinPart.Guide, "NoteGuideSkins/Normal.png");
            Add(SkinPart.Guide, "NoteGuideSkins/Each.png", SkinVariant.Each);
            Add(SkinPart.Guide, "NoteGuideSkins/Break.png", SkinVariant.Break);
            Add(SkinPart.Guide, "NoteGuideSkins/Mine.png", SkinVariant.Mine);
            Add(SkinPart.SlideGuide, "NoteGuideSkins/Slide.png");
            for (var index = 0; index < 4; index++)
            {
                Add(SkinPart.EachLine, $"NoteGuideSkins/EachLine{index + 1}.png", index: index);
            }
            Add(SkinPart.HoldEnd, "NoteGuideSkins/Hold_End.png");
            Add(SkinPart.HoldEnd, "NoteGuideSkins/Hold_Each_End.png", SkinVariant.Each);
            Add(SkinPart.HoldEnd, "NoteGuideSkins/Hold_Break_End.png", SkinVariant.Break);
            Add(SkinPart.HoldEnd, "NoteGuideSkins/Hold_Mine_End.png", SkinVariant.Mine);
            return files.ToArray();
        }
    }
}
