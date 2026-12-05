#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using MajMusic.Android;
using MajMusic.Presentation.Theme;
using TKCode.Arc.Motion;
using ArcSelect = TKCode.Arc.Select;

namespace MajMusic.Tests
{
    /// <summary>Verifies the Android default family with the bundled resource and Skia text shaper.</summary>
    internal static class AndroidFontFallbackTests
    {
        /// <summary>Checks mixed-script text in a heading and an Arc selection after layout.</summary>
        /// <returns>The asynchronous headless verification.</returns>
        internal static async Task RunAsync()
        {
            await using var session = HeadlessUnitTestSession.StartNew(typeof(AndroidFontFallbackApplication));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await session.Dispatch(() =>
            {
                const string label = "MajMusic 版本 0.4.0";
                var defaultFamily = FontManager.Current.DefaultFontFamily;
                TestAssert.Equal("Noto Sans SC", defaultFamily.Name, "Android's default text family must be Noto Sans SC");
                var bundledSource = new Uri($"avares://{typeof(AndroidTypography).Assembly.GetName().Name}/Assets/Fonts");
                TestAssert.Equal(bundledSource, defaultFamily.Key?.Source,
                    "Android must resolve the default family directly from the bundled resource");

                var heading = new TextBlock { Text = label, FontWeight = FontWeight.SemiBold };
                var picker = new ArcSelect { ItemsSource = new[] { label }, SelectedIndex = 0 };
                var window = new Window
                {
                    Width = 400,
                    Height = 240,
                    Content = new StackPanel { Children = { heading, picker } }
                };

                window.Show();
                try
                {
                    window.UpdateLayout();
                    VerifyFont(heading.TextLayout, "heading");
                    var selection = picker.GetVisualDescendants().OfType<Control>()
                        .Single(control => control.Name == "PART_Value");
                    var selectTypeface = new Typeface(TextElement.GetFontFamily(selection), TextElement.GetFontStyle(selection),
                        TextElement.GetFontWeight(selection), TextElement.GetFontStretch(selection));
                    using var selectedText = new TextLayout(label, selectTypeface, TextElement.GetFontSize(selection), Brushes.White);
                    VerifyFont(selectedText, "selected item");

                    var coverage = AndroidTypography.DescribeCoverage().Split(Environment.NewLine);
                    TestAssert.True(coverage is [_, _] && coverage.All(line => line.EndsWith(
                        "missing=0, families=Noto Sans SC", StringComparison.Ordinal)),
                        $"Body and heading probes must resolve only the bundled family: {string.Join(" | ", coverage)}");
                }
                finally
                {
                    window.Close();
                }

                return true;
            }, timeout.Token);
        }

        /// <summary>Checks the actual shaped glyphs, including Latin letters and digits.</summary>
        /// <param name="layout">The control's text layout.</param>
        /// <param name="control">Identifies the tested control in failures.</param>
        private static void VerifyFont(TextLayout layout, string control)
        {
            var runs = layout.TextLines.SelectMany(line => line.TextRuns).OfType<ShapedTextRun>().ToArray();
            TestAssert.True(runs.Length > 0, $"The {control} must contain shaped text");
            foreach (var run in runs)
            {
                TestAssert.Equal("Noto Sans SC", run.GlyphRun.GlyphTypeface.FamilyName,
                    $"The {control} must use the same family for every run");
                TestAssert.True(run.GlyphRun.GlyphInfos.All(info => info.GlyphIndex != 0),
                    $"The {control} must shape all letters, punctuation and ideographs");
            }
        }
    }

    /// <summary>Applies the Android font setup in an isolated Skia and Arc host.</summary>
    public sealed class AndroidFontFallbackApplication : Application
    {
        /// <summary>Configures and supplies the isolated Avalonia builder.</summary>
        /// <returns>The builder configured with Android typography.</returns>
        public static AppBuilder BuildAvaloniaApp() => AndroidTypography.Configure(AppBuilder.Configure<AndroidFontFallbackApplication>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }))
            .UseMajMusicArc(ArcMotionLevel.Off);
    }
}
