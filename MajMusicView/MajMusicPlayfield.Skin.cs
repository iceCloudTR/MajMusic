#nullable enable

using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace MajMusicView
{
    public sealed partial class MajMusicPlayfield
    {
        private ChartSkin? _skin;

        /// <summary>Applies a caller-owned skin to the playfield.</summary>
        /// <param name="skin">The decoded skin, or null to use the default visual assets.</param>
        public void SetSkin(ChartSkin? skin)
        {
            _skin = skin;
            InvalidateVisual();
        }

        private bool DrawSkinSprite(DrawingContext context, SkinPart part, SkinVariant variant, Point center,
            double width, double height, double rotation = 0, int index = 0, bool flipX = false, double brightness = 1)
        {
            if (_skin?.Find(part, variant, index) is not { } sprite || width <= 0 || height <= 0)
            {
                return false;
            }
            DrawSprite(context, sprite, center, width, height, rotation, flipX, brightness);
            return true;
        }

        private bool DrawGuideSprite(DrawingContext context, SkinPart part, SkinVariant variant, double size, double rotation, int index = 0)
        {
            if (_skin?.FindGuide(part, variant, index) is not { } guide)
            {
                return DrawSkinSprite(context, part, variant, default, size, size, rotation, index);
            }

            using var transform = context.PushTransform(Matrix.CreateRotation(rotation));
            context.Custom(guide.Draw(new Rect(-size / 2, -size / 2, size, size), rotation));
            return true;
        }

        private void DrawRingSprite(DrawingContext context, SkinPart part, Bitmap sprite, Point center, double scale,
            double rotation, double brightness = 1)
        {
            var size = _skin!.RingSpriteSize(part, sprite, scale);
            DrawSprite(context, sprite, center, size.Width, size.Height, rotation, false, brightness);
        }

        private void DrawSprite(DrawingContext context, Bitmap sprite, Point center, double width, double height,
            double rotation, bool flipX, double brightness = 1)
        {
            if (rotation == 0 && !flipX)
            {
                DrawSkinImage(context, sprite, new Rect(sprite.Size), new Rect(center.X - width / 2, center.Y - height / 2, width, height), brightness);
                return;
            }
            using var transform = context.PushTransform(Matrix.CreateScale(flipX ? -1 : 1, 1)
                * Matrix.CreateRotation(rotation) * Matrix.CreateTranslation(center.X, center.Y));
            DrawSkinImage(context, sprite, new Rect(sprite.Size), new Rect(-width / 2, -height / 2, width, height), brightness);
        }

        private bool DrawSkinHold(DrawingContext context, SkinVariant variant, ExTint? exTint, Point center,
            PlayfieldPose.HoldNote pose, double rotation, double brightness)
        {
            var sprite = _skin?.Find(SkinPart.Hold, variant);
            if (sprite is null)
            {
                return false;
            }
            using var transform = context.PushTransform(Matrix.CreateRotation(rotation) * Matrix.CreateTranslation(center.X, center.Y));
            DrawHoldSlices(context, sprite, pose, brightness);
            if (exTint is { } tint && _skin?.FindEx(SkinPart.Hold, tint) is { } exSprite)
            {
                DrawHoldSlices(context, exSprite, pose, 1);
            }
            return true;
        }

        private void DrawHoldSlices(DrawingContext context, Bitmap sprite, PlayfieldPose.HoldNote pose, double brightness)
        {
            // The spawn scale also applies to the caps. As the HOLD length changes,
            // only the center slice stretches.
            var cap = _ringAppearance.HoldCapPixels;
            var slices = new SpriteSlices(new Rect(sprite.Size),
                new Rect(-pose.Width / 2, -pose.Length / 2, pose.Width, pose.Length),
                sprite.Size.Height * (cap / 200), cap / 100 * pose.Scale);
            if (_skin?.FindShineTexture(sprite) is { } texture)
            {
                context.Custom(SpriteShineDrawing.ForSlices(texture, slices, brightness));
                return;
            }

            var first = slices.First;
            var middle = slices.Middle;
            var last = slices.Last;
            context.DrawImage(sprite, first.Source, first.Destination);
            context.DrawImage(sprite, middle.Source, middle.Destination);
            context.DrawImage(sprite, last.Source, last.Destination);
        }

        private void DrawSkinImage(DrawingContext context, Bitmap sprite, Rect source, Rect destination, double brightness)
        {
            if (brightness <= SpriteShineDrawing.MinimumShine || _skin?.FindShineTexture(sprite) is not { } texture)
            {
                context.DrawImage(sprite, source, destination);
                return;
            }

            context.Custom(new SpriteShineDrawing(texture, source, destination, brightness));
        }
    }
}
