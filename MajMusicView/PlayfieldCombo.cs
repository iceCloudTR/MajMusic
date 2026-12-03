#nullable enable

using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using SkiaSharp;

namespace MajMusicView
{
    /// <summary>Draws the practice counter using cached outlines of the bundled rounded font.</summary>
    internal static class PlayfieldCombo
    {
        private const double WorldUnit = 2 * PlayfieldCoordinates.DiscRadius / 480;
        private const double DigitWidthScale = .88;
        private const double DigitGap = 3;
        private static readonly Uri FontUri = new("avares://MajMusicView/Assets/Fonts/MajMusicCombo.ttf");
        private static readonly IBrush Ink = new SolidColorBrush(Color.FromRgb(202, 62, 124)).ToImmutable();
        private static readonly IBrush Outline = new SolidColorBrush(Color.FromRgb(221, 221, 221)).ToImmutable();
        private static readonly GlyphPaint HeaderPaint = new(1.5, new Vector(.8, 1.4));
        private static readonly GlyphPaint DigitPaint = new(2.2, new Vector(1.2, 1.8));
        private static readonly Lazy<ComboFace> Face = new(LoadFace);

        internal static void Prepare()
        {
            _ = Face.Value;
        }

        internal static void Draw(DrawingContext context, int value)
        {
            using var scale = context.PushTransform(Matrix.CreateScale(WorldUnit, WorldUnit));
            var face = Face.Value;
            DrawGlyph(context, face.Header, HeaderPaint, face.HeaderPosition);
            if (value <= 0)
            {
                return;
            }

            Span<char> buffer = stackalloc char[10];
            value.TryFormat(buffer, out var length, provider: CultureInfo.InvariantCulture);
            var number = buffer[..length];
            var width = 0d;
            foreach (var digit in number)
            {
                width += face.Digits[digit - '0'].Advance;
            }
            var left = -width / 2;
            foreach (var digit in number)
            {
                var glyph = face.Digits[digit - '0'];
                DrawGlyph(context, glyph.Shape, DigitPaint, new Vector(left, 11.5));
                left += glyph.Advance;
            }
        }

        private static ComboFace LoadFace()
        {
            using var asset = AssetLoader.Open(FontUri);
            using var face = SKTypeface.FromStream(asset);
            using var titleFont = new SKFont(face, 19) { LinearMetrics = true };
            using var numberFont = new SKFont(face, 40) { LinearMetrics = true };
            var header = ReadHeader(titleFont);
            var bounds = header.Bounds;
            var digits = new NumberGlyph[10];
            for (var index = 0; index < digits.Length; index++)
            {
                var shape = ReadGeometry(numberFont, numberFont.GetGlyph('0' + index));
                var ink = shape.Bounds;
                shape.Transform = new MatrixTransform(Matrix.CreateScale(DigitWidthScale, 1)
                    * Matrix.CreateTranslation(DigitGap / 2 - ink.Left * DigitWidthScale, 0));
                digits[index] = new NumberGlyph(shape, ink.Width * DigitWidthScale + DigitGap);
            }

            return new ComboFace(header, new Vector(-bounds.Center.X, -27.5 - bounds.Bottom), digits);
        }

        private static Geometry ReadHeader(SKFont font)
        {
            var header = new GeometryGroup { FillRule = FillRule.NonZero };
            var left = 0d;
            foreach (var character in "COMBO")
            {
                var glyph = font.GetGlyph(character);
                var shape = ReadGeometry(font, glyph);
                shape.Transform = new TranslateTransform(left, 0);
                header.Children.Add(shape);
                left += font.GetGlyphWidths([glyph])[0];
            }
            header.Transform = new ScaleTransform(.86, 1);
            return header;
        }

        private static Geometry ReadGeometry(SKFont font, ushort glyph)
        {
            using var path = font.GetGlyphPath(glyph);
            return Geometry.Parse("F1 " + path.ToSvgPathData());
        }

        private static void DrawGlyph(DrawingContext context, Geometry shape, GlyphPaint paint, Vector position)
        {
            using var placement = context.PushTransform(Matrix.CreateTranslation(position));
            using (context.PushTransform(Matrix.CreateTranslation(paint.ShadowOffset)))
            {
                context.DrawGeometry(Brushes.Black, paint.Shadow, shape);
            }
            context.DrawGeometry(Outline, paint.Rim, shape);
            context.DrawGeometry(Ink, null, shape);
        }

        private sealed class GlyphPaint(double thickness, Vector shadowOffset)
        {
            internal IPen Rim { get; } = new Pen(Outline, thickness, lineJoin: PenLineJoin.Round).ToImmutable();
            internal IPen Shadow { get; } = new Pen(Brushes.Black, thickness, lineJoin: PenLineJoin.Round).ToImmutable();
            internal Vector ShadowOffset { get; } = shadowOffset;
        }

        private sealed record ComboFace(Geometry Header, Vector HeaderPosition, NumberGlyph[] Digits);
        private readonly record struct NumberGlyph(Geometry Shape, double Advance);
    }
}
