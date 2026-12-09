#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using MajMusic.Android;
using MajMusic.Core.Models;
using MajMusic.Presentation.Theme;
using MajMusic.Presentation.ViewModels;
using MajMusic.Presentation.Views;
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
            await session.Dispatch<bool>(async () =>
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

                await VerifySongCardTypographyAsync();
                return true;
            }, timeout.Token);
        }

        /// <summary>Checks mixed-script ink in dense cards using the exact Android typeface and display layout.</summary>
        /// <returns>The asynchronous card-fixture verification.</returns>
        private static async Task VerifySongCardTypographyAsync()
        {
            await using var cache = new CoverThumbnailCache(new LibraryExperienceTests.ExperienceWorkspace(), CancellationToken.None);
            using var model = new SongCardViewModel(new MusicTrack
            {
                Id = "typography",
                Title = "\rHeavy Q\n汉字底部\r\n",
                Artist = "\r\ngypQ汉字",
                SourceName = "底部 gypQ",
                RemoteId = "typography",
                Duration = TimeSpan.FromMinutes(3),
                Audio = new MediaResource()
            }, cache);
            model.RestoreDownloadState(new SongDownloadState { IsAvailable = true });

            var card = new SongCard { IsBrowsingActive = false, DataContext = model };
            var window = new Window { Width = 420, Height = 300, Content = card };
            window.Show();
            try
            {
                foreach (var (layout, width, lines) in new[]
                {
                    (SongCardLayout.Small, 140d, 1), (SongCardLayout.Small, 180d, 2),
                    (SongCardLayout.Compact, 200d, 1), (SongCardLayout.Compact, 244d, 2),
                    (SongCardLayout.Loose, 280d, 2)
                })
                {
                    card.CardLayout = layout;
                    card.Width = width;
                    card.Height = SongCardGeometry.GetHeight(width, layout);
                    window.UpdateLayout();
                    var metadata = card.GetVisualDescendants().OfType<Grid>().Single(grid => grid.Classes.Contains("cardMetadata"));
                    var title = metadata.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Classes.Contains("cardTitle"));
                    TestAssert.Equal(lines, title.TextLayout.TextLines.Count, $"The {layout} card should use the title lines that fit above its footer.");
                    foreach (var text in metadata.GetVisualDescendants().OfType<TextBlock>().Where(text =>
                        text.IsEffectivelyVisible && !string.IsNullOrEmpty(text.Text)))
                    {
                        VerifyInkFits(text, metadata, $"{layout} card");
                    }
                }

                var caption = new TransportCaption();
                var captionTitle = caption.FindControl<TextBlock>("TransportCaptionTitle")!;
                var captionArtist = caption.FindControl<TextBlock>("TransportCaptionArtist")!;
                captionTitle.Text = "Heavy Q 汉字底部\n第二行";
                captionArtist.Text = "gypQ 汉字\n备注";
                var player = new Grid { Height = 44, ClipToBounds = true, Children = { caption } };
                window.Content = player;
                window.UpdateLayout();
                TestAssert.Equal(1, captionTitle.TextLayout.TextLines.Count, "The transport should keep the title on one line.");
                TestAssert.Equal(1, captionArtist.TextLayout.TextLines.Count, "The transport should keep the credit on one line.");
                VerifyInkFits(captionTitle, player, "player caption");
                VerifyInkFits(captionArtist, player, "player caption");
            }
            finally
            {
                window.Close();
            }
        }

        /// <summary>Checks the shaped ink against its control and the surrounding visible text region.</summary>
        /// <param name="text">A rendered text control carrying the fixture's label.</param>
        /// <param name="region">The region that can clip the text.</param>
        /// <param name="description">The UI surface named in a failure.</param>
        private static void VerifyInkFits(TextBlock text, Control region, string description)
        {
            var origin = text.TranslatePoint(default, region)!.Value;
            var ink = text.TextLayout.Height + text.TextLayout.OverhangAfter;
            TestAssert.True(ink <= text.Bounds.Height + .5 && origin.Y + ink <= region.Bounds.Height + .5,
                $"The {description} cuts the bottom of '{text.Text}': ink={ink}, text height={text.Bounds.Height}, y={origin.Y}, region height={region.Bounds.Height}.");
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
