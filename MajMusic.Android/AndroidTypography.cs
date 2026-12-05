#nullable enable

using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace MajMusic.Android
{
    /// <summary>Uses the bundled Noto Sans SC family for default Android UI text.</summary>
    internal static class AndroidTypography
    {
        private const string FamilyName = "Noto Sans SC";

        /// <summary>Resolves the default text family directly from the bundled Avalonia resource.</summary>
        /// <param name="builder">The Android app builder.</param>
        /// <returns>The builder with the bundled default family.</returns>
        internal static AppBuilder Configure(AppBuilder builder) => builder.With(new FontManagerOptions
        {
            DefaultFamilyName = $"avares://{typeof(AndroidTypography).Assembly.GetName().Name}/Assets/Fonts#{FamilyName}"
        });

        /// <summary>Reports glyph coverage for fixed UI text without logging system font names.</summary>
        /// <returns>The diagnostic summary for heading and body text.</returns>
        internal static string DescribeCoverage()
        {
            const string probe = "MajMusic 外观 静音 媒体目录 版本 30天 かな";
            return string.Join(Environment.NewLine,
                Describe(FontWeight.SemiBold), Describe(FontWeight.Normal));

            static string Describe(FontWeight weight)
            {
                using var layout = new TextLayout(probe, new Typeface(FontFamily.Default, weight: weight), 14, Brushes.White);
                var runs = layout.TextLines.SelectMany(line => line.TextRuns).OfType<ShapedTextRun>();
                var glyphs = 0;
                var missing = 0;
                var fonts = new HashSet<string>(StringComparer.Ordinal);
                foreach (var run in runs)
                {
                    var row = run.GlyphRun;
                    var family = row.GlyphTypeface.FamilyName;
                    fonts.Add(family == FamilyName ? family : "system");
                    foreach (var glyph in row.GlyphInfos)
                    {
                        glyphs++;
                        if (glyph.GlyphIndex == 0)
                        {
                            missing++;
                        }
                    }
                }

                return FormattableString.Invariant($"font {weight}: glyphs={glyphs}, missing={missing}, families={string.Join(", ", fonts)}");
            }
        }
    }
}
