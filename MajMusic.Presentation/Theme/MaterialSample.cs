#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using MajMusic.Core.Models;

namespace MajMusic.Presentation.Theme
{
    /// <summary>Shows the same record sleeve through each material using the album button's optics.</summary>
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

    }
}
