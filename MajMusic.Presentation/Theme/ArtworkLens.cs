#nullable enable

using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace MajMusic.Presentation.Theme
{
    /// <summary>Paints the shared optical patch used on album controls and in the material chooser.</summary>
    internal static class ArtworkLens
    {
        /// <summary>Draws the clear face and the more strongly refracted lip from the card's existing cover.</summary>
        /// <param name="context">The active card drawing context.</param>
        /// <param name="artwork">The sharp original artwork.</param>
        /// <param name="frost">The diffused copy when using the frosted material.</param>
        /// <param name="refract">Whether to draw the clear face and optical lip.</param>
        /// <param name="cover">The bounds of the underlying UniformToFill artwork.</param>
        /// <param name="bounds">The moving button bounds.</param>
        /// <param name="corner">The corner radius of the outer lens.</param>
        internal static void Draw(DrawingContext context, IImage? artwork, Bitmap? frost, bool refract, Rect cover, Rect bounds, double corner)
        {
            if (artwork is null || !cover.Intersects(bounds))
            {
                return;
            }
            var size = artwork.Size;
            var scale = Math.Min(size.Width / cover.Width, size.Height / cover.Height);
            if (!(scale > 0))
            {
                return;
            }

            // The two small, clipped samples approximate the steep shoulder and nearly flat middle.
            // Both follow the card's UniformToFill crop, including while the play shortcut is moving.
            if (!refract)
            {
                if (frost is not null)
                {
                    PaintPatch(frost, bounds, corner, 1);
                }
                return;
            }
            var lip = Math.Clamp(bounds.Width * .055, .8, 2.4);
            PaintPatch(artwork, bounds, corner, 1.32);
            PaintPatch(artwork, bounds.Deflate(lip), Math.Max(0, corner - lip), 1.055);

            void PaintPatch(IImage texture, Rect patch, double radius, double magnification)
            {
                var visible = cover.Intersect(patch);
                if (visible.Width <= 0 || visible.Height <= 0)
                {
                    return;
                }
                var center = new Point(size.Width * .5 + (visible.Center.X - cover.Center.X) * scale,
                    size.Height * .5 + (visible.Center.Y - cover.Center.Y) * scale);
                var sample = visible.Size * (scale / magnification);
                var source = new Rect(center.X - sample.Width * .5, center.Y - sample.Height * .5, sample.Width, sample.Height);
                using (context.PushClip(new RoundedRect(patch, radius)))
                {
                    var scaleX = texture.Size.Width / size.Width;
                    var scaleY = texture.Size.Height / size.Height;
                    var mapped = new Rect(source.X * scaleX, source.Y * scaleY, source.Width * scaleX, source.Height * scaleY);
                    context.DrawImage(texture, mapped, visible);
                }
            }
        }
    }
}
