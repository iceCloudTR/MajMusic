#nullable enable

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.VisualTree;
using MajMusic.Core.Models;
using MajMusic.Core.Playback;
using MajMusic.Presentation.ViewModels;
using MajMusic.Presentation.Views;
using TKCode.Arc.Primitives;

namespace MajMusic.Tests
{
    internal static partial class GlassAppearanceTests
    {
        /// <summary>Exercises the busy recommendation shelf. Selecting a different sleeve may change the thumbnail, never the button faces.</summary>
        private static async Task ReviewRecommendationShelfAsync(GlassLibrary library, string output, CancellationToken token)
        {
            var covers = Environment.GetEnvironmentVariable("MAJMUSIC_REVIEW_SLEEVES");
            var names = new[] { "レビテト", "MEGA TSKR", "ikasu", "Still Standing Here", "Albireo", "SUPERNOVA", "花冷列車", "cat",
                "YOUNiTHM", "Raindrop", "UNUSED LEVELS", "PALETTE", "花たちに希望を", "はみ出すなよ", "Sexy Louis", "Overload" };
            var recommendations = names.Select((name, index) =>
            {
                var original = library.Library[index % 2];
                var path = covers is null ? null : Path.Combine(covers, $"{index:00}.png");
                return original with { Id = $"shelf-{index}", RemoteId = $"shelf-{index}", Title = name,
                    Cover = path is null ? original.Cover : new MediaResource { LocalPath = path } };
            }).ToArray();
            library.Recommendations[("alice", 0)] = recommendations;
            var playback = new PlaybackService(new LibraryExperienceTests.ExperienceBackend(), resolveAudioPath: (track, ct) => library.ResolveAudioAsync(track, false, ct));
            await using var model = new MainViewModel(library, playback);
            await model.InitializeAsync().WaitAsync(token);
            model.ShowRecommendationsModeCommand.Execute(null);
            await model.HomeUpdate.WaitAsync(token);
            await model.EnsureHomeRecommendationsAsync().WaitAsync(token);
            model.SelectedTrack = recommendations[0];
            await model.LoadCoverAsync().WaitAsync(token);
            await model.PlaySelectedAsync().WaitAsync(token);
            await playback.PauseAsync(token);
            var main = new MainView { DataContext = model };
            var window = new Window { Width = 1100, Height = 760, Content = main };
            try
            {
                window.Show();
                window.SetRenderScaling(1.25);
                await UntilAsync(window, () => main.GetVisualDescendants().OfType<SongCard>().Count(card => card.IsEffectivelyVisible && card.DataContext is SongCardViewModel { Cover: not null }) >= 8, token);
                foreach (var style in new[] { SurfaceStyle.LiquidGlass, SurfaceStyle.GaussianBlur, SurfaceStyle.Maji })
                {
                    model.MaterialPreference = style;
                    await model.AppearanceSettingsUpdate.WaitAsync(token);
                    Pump(window);
                    var detail = Visible<Button>(main, "DesktopExpandDetailsButton");
                    var play = Visible<Button>(main, "TransportButton");
                    var selected = Visible<Control>(main, "HomeModeSegments").GetVisualDescendants().OfType<GlidingIndicator>().Single();
                    var detailFace = detail.Background;
                    var playFace = play.Background;
                    var selectedFace = selected.Fill;
                    TestAssert.True(detailFace is ISolidColorBrush or IGradientBrush && playFace is ISolidColorBrush or IGradientBrush
                        && selectedFace is ISolidColorBrush or IGradientBrush, "Recommendation, detail and transport controls must use only neutral color brushes.");
                    using (var frame = Pixels(window))
                    {
                        var file = style switch
                        {
                            SurfaceStyle.Maji => "recommendations-maji.png",
                            SurfaceStyle.GaussianBlur => "recommendations-gaussian.png",
                            _ => "recommendations-glass.png"
                        };
                        SavePng(frame, Path.Combine(output, file));
                    }
                    model.SelectedTrack = recommendations[0] with { Cover = recommendations[1].Cover };
                    await model.LoadCoverAsync().WaitAsync(token);
                    Pump(window);
                    TestAssert.True(ReferenceEquals(detailFace, detail.Background) && ReferenceEquals(playFace, play.Background) && ReferenceEquals(selectedFace, selected.Fill),
                        "Changing a cover must leave the interactive chrome independent of its artwork.");
                    model.SelectedTrack = recommendations[0];
                    await model.LoadCoverAsync().WaitAsync(token);
                }
            }
            finally
            {
                window.Close();
            }
        }
    }
}
