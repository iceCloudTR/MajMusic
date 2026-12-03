#nullable enable

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using MajMusic.Core.Models;
using MajMusic.Core.Playback;
using MajMusic.Presentation.Theme;
using MajMusic.Presentation.ViewModels;
using MajMusic.Presentation.Views;
using ArcButton = TKCode.Arc.Button;

namespace MajMusic.Tests
{
    /// <summary>Checks the visible and accessible music owner independently of inspection, virtualization and metadata ticks.</summary>
    internal static class CardPlaybackIndicatorTests
    {
        /// <summary>Exercises matching IDs from two endpoints on actual card controls.</summary>
        /// <returns>A task representing the state and input regressions.</returns>
        public static async Task RunAsync()
        {
            await using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestApplication));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await session.Dispatch<bool>(async () =>
            {
                var first = new MusicTrack { Id = "net:a:shared", SourceId = "net", EndpointId = "a", RemoteId = "shared", Title = "Song A", Revision = "1", Audio = new MediaResource() };
                var second = first with { Id = "net:b:shared", EndpointId = "b", Title = "Song B" };
                var workspace = new LibraryExperienceTests.ExperienceWorkspace();
                workspace.Library.AddRange([first, second]);
                workspace.Library.AddRange(Enumerable.Range(0, 150).Select(i => first with { Id = "tail-" + i, Title = "Other " + i }));
                var backend = new HeadlessTests.TimelineBackend();
                var service = new PlaybackService(backend, resolveAudioPath: (track, _) => Task.FromResult(track.EndpointId + ".mp3"));
                await service.PlayAsync(first);
                await using var model = new MainViewModel(workspace, service);
                await model.InitializeAsync();
                model.ShowLibraryModeCommand.Execute(null);
                await model.HomeUpdate;
                SongCardViewModel CardFor(MusicTrack track)
                {
                    var row = model.Tracks.FirstOrDefault(item => item.Id == track.Id && item.EndpointId == track.EndpointId);
                    TestAssert.True(row is not null, $"The library must contain {track.Title} ({model.Tracks.Count} tracks, {model.HomeMode}, {model.Status}).");
                    return model.CardTracks[model.Tracks.IndexOf(row!)];
                }
                var a = CardFor(first);
                var b = CardFor(second);
                model.SelectedTrack = second;
                TestAssert.True(a.HasPlaybackBadge && !a.IsSelected && !b.HasPlaybackBadge && b.IsSelected,
                    "Mounting the library during playback and inspecting the other endpoint must keep each indicator on its owner.");

                var card = new SongCard { CardLayout = SongCardLayout.Small, DataContext = a, Width = 160 };
                var window = new Window { Width = 160, Height = 82, Content = card };
                try
                {
                    window.Show();
                    var badge = card.FindControl<Border>("CardPlaybackBadge")!;
                    var tile = card.FindControl<ArcButton>("SongTile")!;
                    var glyph = (Avalonia.Controls.Shapes.Path)badge.Child!;
                    var playingGlyph = glyph.Data;
                    var size = card.Bounds.Size;
                    var quickPlay = card.FindControl<CoverPlayGesture>("CardQuickPlay")!;
                    var artwork = (Border)card.FindControl<Grid>("CardArtGrid")!.Children[0];
                    var corner = artwork.TranslatePoint(new Point(artwork.Bounds.Width, artwork.Bounds.Height), quickPlay)!.Value;
                    TestAssert.True(quickPlay.HitTest(new Point(corner.X - 45, corner.Y - 22))
                        && quickPlay.HitTest(new Point(corner.X - 5, corner.Y - 22))
                        && !quickPlay.HitTest(new Point(corner.X, corner.Y - 22)),
                        "The small quick-play target must use the artwork space without taking taps intended for the song title.");
                    TestAssert.True(badge.IsEffectivelyVisible && !badge.IsHitTestVisible && AutomationProperties.GetItemStatus(tile) == "正在播放",
                        "The playing badge must be visible and accessible without intercepting a card press.");
                    await service.PauseAsync();
                    await UntilAsync(() => a.IsPlaybackPaused && AutomationProperties.GetItemStatus(tile) == "已暂停", timeout.Token);
                    TestAssert.True(playingGlyph is not null && glyph.Data is not null && glyph.Data != playingGlyph,
                        "Paused and playing must remain distinguishable by shape in both appearance modes.");
                    await service.ResumeAsync();
                    await UntilAsync(() => !a.IsPlaybackPaused && a.HasPlaybackBadge, timeout.Token);
                    var notifications = 0;
                    a.PropertyChanged += (_, change) =>
                    {
                        if (change.PropertyName is nameof(a.PlaybackStatus) or nameof(a.HasPlaybackBadge) or nameof(a.IsPlaybackPaused))
                        {
                            notifications++;
                        }
                    };
                    backend.SetPosition(TimeSpan.FromSeconds(12));
                    await UntilAsync(() => model.PositionSeconds == 12, timeout.Token);
                    TestAssert.Equal(0, notifications, "A playback clock update must not refresh card indicators.");
                    var realized = model.MaterializedCardCount;
                    // A retained queue can outlive the catalog from which it was built.
                    await service.PlayAsync(second with { EndpointId = "old-source" });
                    await UntilAsync(() => !a.HasPlaybackBadge && !b.HasPlaybackBadge, timeout.Token);
                    await model.PlaySelectedAsync();
                    await UntilAsync(() => b.HasPlaybackBadge && !a.HasPlaybackBadge, timeout.Token);
                    TestAssert.Equal(second.EndpointId, service.Snapshot.Track?.EndpointId, "Play this song must honor a different endpoint with the same ID.");
                    TestAssert.True(!badge.IsVisible && AutomationProperties.GetItemStatus(tile) == string.Empty,
                        "The previous audio owner must lose both the visual and accessible status.");
                    await service.PlayAsync(second with { Revision = "older" });
                    await UntilAsync(() => !b.HasPlaybackBadge, timeout.Token);
                    await model.PlaySelectedAsync();
                    await UntilAsync(() => b.HasPlaybackBadge, timeout.Token);
                    TestAssert.Equal(second.Revision, service.Snapshot.Track?.Revision, "A newly indexed revision must be playable while the previous revision is still loaded.");
                    card.DataContext = b;
                    window.UpdateLayout();
                    TestAssert.True(badge.IsEffectivelyVisible && card.Bounds.Size == size && AutomationProperties.GetName(tile) == second.Title,
                        "A recycled card must show the current song without changing its geometry or accessible title.");
                    await service.PlayAsync(workspace.Library[^1]);
                    await UntilAsync(() => !b.HasPlaybackBadge, timeout.Token);
                    TestAssert.Equal(realized, model.MaterializedCardCount, "Playing an offscreen entry must not realize a card or enumerate the catalog.");
                    var tail = CardFor(workspace.Library[^1]);
                    TestAssert.True(tail.HasPlaybackBadge, "The current audio owner must be marked when its card is first realized.");
                    await service.StopAsync();
                    await UntilAsync(() => !tail.HasPlaybackBadge, timeout.Token);
                }
                finally
                {
                    window.Close();
                }
                return true;
            }, timeout.Token);
        }

        /// <summary>Waits for a backend notification to reach the UI dispatcher.</summary>
        /// <param name="ready">The expected published UI state.</param>
        /// <param name="token">Cancels an unfulfilled observation.</param>
        /// <returns>A task that completes once the state is visible.</returns>
        private static async Task UntilAsync(Func<bool> ready, CancellationToken token)
        {
            while (!ready())
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(5, token);
            }
        }
    }
}
