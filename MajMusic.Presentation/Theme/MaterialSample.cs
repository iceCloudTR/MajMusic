#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using MajMusic.Core.Models;

namespace MajMusic.Presentation.Theme
{
    /// <summary>Previews an optical material or an opaque MAJI card.</summary>
    public sealed class MaterialSample : Control
    {
        /// <summary>Identifies the sample independently of the selected application style.</summary>
        public static readonly StyledProperty<SurfaceStyle> StyleChoiceProperty = AvaloniaProperty.Register<MaterialSample, SurfaceStyle>(nameof(StyleChoice));
        /// <summary>Identifies the sample's theme-aware surface.</summary>
        public static readonly StyledProperty<IBrush?> FilmProperty = AvaloniaProperty.Register<MaterialSample, IBrush?>(nameof(Film));
        /// <summary>Identifies the sample's theme-aware outer edge.</summary>
        public static readonly StyledProperty<IBrush?> EdgeProperty = AvaloniaProperty.Register<MaterialSample, IBrush?>(nameof(Edge));
        /// <summary>Identifies the sample's theme-aware play glyph.</summary>
        public static readonly StyledProperty<IBrush?> InkProperty = AvaloniaProperty.Register<MaterialSample, IBrush?>(nameof(Ink));
        private static readonly Geometry Play = Geometry.Parse("M -3,-4.4 Q -3,-5 -2.3,-4.6 L 4.2,-.6 Q 5.1,0 4.2,.6 L -2.3,4.6 Q -3,5 -3,4.4 Z");
        private static readonly IBrush MajiPaper = new SolidColorBrush(Color.Parse("#FFFEFB")).ToImmutable();
        private static readonly IBrush MajiGraphite = new SolidColorBrush(Color.Parse("#4B5363")).ToImmutable();
        private static readonly IBrush MajiWell = new SolidColorBrush(Color.Parse("#E7EDF0")).ToImmutable();
        private static readonly IBrush MajiInk = new SolidColorBrush(Color.Parse("#F7F3E8")).ToImmutable();
        private static readonly IPen MajiEdge = new Pen(new SolidColorBrush(Color.Parse("#D3D7D8")), 1).ToImmutable();
        private static readonly IPen MajiStitch = new Pen(new SolidColorBrush(Color.Parse("#CCD2D6")), .7, DashStyle.Dash).ToImmutable();
        private Bitmap? _sleeve;
        private Bitmap? _frost;

        static MaterialSample()
        {
            AffectsRender<MaterialSample>(StyleChoiceProperty, FilmProperty, EdgeProperty, InkProperty);
        }

        /// <summary>Gets or sets the style shown by this sample.</summary>
        public SurfaceStyle StyleChoice { get => GetValue(StyleChoiceProperty); set => SetValue(StyleChoiceProperty, value); }
        /// <summary>Gets or sets the optical film.</summary>
        public IBrush? Film { get => GetValue(FilmProperty); set => SetValue(FilmProperty, value); }
        /// <summary>Gets or sets the optical edge.</summary>
        public IBrush? Edge { get => GetValue(EdgeProperty); set => SetValue(EdgeProperty, value); }
        /// <summary>Gets or sets the ink for the control.</summary>
        public IBrush? Ink { get => GetValue(InkProperty); set => SetValue(InkProperty, value); }

        /// <inheritdoc />
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            if (StyleChoice == SurfaceStyle.Maji)
            {
                return;
            }
            using var stream = AssetLoader.Open(new Uri("avares://MajMusic.Presentation/Assets/MaterialSleeve.png"));
            _sleeve = new Bitmap(stream);
            _frost = StyleChoice == SurfaceStyle.GaussianBlur ? FrostedArtwork.CreateImage(_sleeve) : null;
        }

        /// <inheritdoc />
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            _frost?.Dispose();
            _frost = null;
            _sleeve?.Dispose();
            _sleeve = null;
            base.OnDetachedFromVisualTree(e);
        }

        /// <inheritdoc />
        public override void Render(DrawingContext context)
        {
            base.Render(context);
            var bounds = new Rect(Bounds.Size);
            if (StyleChoice == SurfaceStyle.Maji)
            {
                DrawMaji(context, bounds);
                return;
            }
            if (_sleeve is not { } sleeve || bounds.Width <= 0 || bounds.Height <= 0)
            {
                return;
            }
            var scale = Math.Min(sleeve.Size.Width / bounds.Width, sleeve.Size.Height / bounds.Height);
            var crop = new Rect((sleeve.Size.Width - bounds.Width * scale) / 2, (sleeve.Size.Height - bounds.Height * scale) / 2, bounds.Width * scale, bounds.Height * scale);
            using (context.PushClip(new RoundedRect(bounds, 6)))
            {
                context.DrawImage(sleeve, crop, bounds);
                var width = Math.Min(78, bounds.Width * .58);
                var panel = new Rect(bounds.Center.X - width / 2, bounds.Center.Y - 13, width, 26);
                ArtworkLens.Draw(context, sleeve, _frost, StyleChoice == SurfaceStyle.LiquidGlass, bounds, panel, 13);
                context.DrawRectangle(Film, Edge is null ? null : new Pen(Edge, 1), new RoundedRect(panel, 13));
                using (context.PushTransform(Matrix.CreateTranslation(bounds.Center.X, bounds.Center.Y)))
                {
                    context.DrawGeometry(Ink, null, Play);
                }
            }
        }

        private static void DrawMaji(DrawingContext context, Rect bounds)
        {
            if (bounds.Width < 24 || bounds.Height < 24)
            {
                return;
            }

            context.DrawRectangle(MajiPaper, MajiEdge, new RoundedRect(bounds.Deflate(.5), 6));
            context.DrawRectangle(null, MajiStitch, new RoundedRect(bounds.Deflate(3.5), 4));

            var row = bounds.Deflate(8);
            var deck = new Rect(row.X, row.Y, (row.Width - 4) * .6, row.Height);
            var chipX = deck.Right + 4;
            var chipWidth = row.Right - chipX;
            var chipHeight = (row.Height - 4) / 2;
            context.DrawRectangle(MajiGraphite, null, new RoundedRect(deck, 5));
            context.DrawRectangle(MajiWell, null, new RoundedRect(new Rect(chipX, row.Y, chipWidth, chipHeight), 4));
            context.DrawRectangle(MajiWell, null, new RoundedRect(new Rect(chipX, row.Y + chipHeight + 4, chipWidth, chipHeight), 4));
            using (context.PushTransform(Matrix.CreateTranslation(deck.Center.X, deck.Center.Y)))
            {
                context.DrawGeometry(MajiInk, null, Play);
            }
        }
    }
}
