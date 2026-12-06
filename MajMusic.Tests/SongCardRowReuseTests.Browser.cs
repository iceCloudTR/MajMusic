#nullable enable

using System.Collections.Specialized;
using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using MajMusic.Core.Models;
using MajMusic.Core.Playback;
using MajMusic.Presentation.ViewModels;
using MajMusic.Presentation.Views;
using TKCode.Arc.Motion;

namespace MajMusic.Tests
{
    /// <summary>Checks actual virtualized browser recycling independently of song-view-model reuse.</summary>
    internal static partial class SongCardRowReuseTests
    {
        /// <summary>Switches disjoint playlists through a real browser and checks recycled children, input and responsive grouping.</summary>
        /// <param name="redCover">A generated artwork file for the first playlist.</param>
        /// <param name="greenCover">A generated artwork file for the second playlist.</param>
        /// <returns>A task representing the complete browser recycling checks.</returns>
        private static async Task ValidateBrowserReuseAsync(string redCover, string greenCover)
        {
            var workspace = new CardDownloadPresentationTests.DownloadWorkspace();
            for (var index = 0; index < 100; index++)
            {
                workspace.Inner.Library.Add(new MusicTrack
                {
                    Id = "row-browser-" + index.ToString("D3"),
                    Title = "Recycled browser song " + index.ToString("D3"),
                    Artist = "Generated artist",
                    Audio = new MediaResource(),
                    Cover = new MediaResource { LocalPath = index < 50 ? redCover : greenCover },
                    Duration = TimeSpan.FromMinutes(3),
                    AudioInfo = new AudioStreamInfo { BitrateBitsPerSecond = 320000, SampleRateHz = 44100 }
                });
            }

            foreach (var group in new[] { 0, 1 })
            {
                var id = "row-browser-playlist-" + group;
                workspace.Inner.LocalPlaylists[id] = new MusicPlaylist
                {
                    Id = id,
                    Name = "Recycled playlist " + group,
                    TrackIds = workspace.Inner.Library.Skip(group * 50).Take(50).Select(track => track.Id).ToArray()
                };
            }

            await using var model = new MainViewModel(workspace, new PlaybackService(new UnavailablePlaybackBackend()));
            workspace.Inner.Settings = workspace.Inner.Settings with { CardLayout = SongCardLayout.Loose };
            await model.InitializeAsync();
            await model.OpenPlaylistFromMenuAsync(model.Playlists.Single(item => item.Id == "row-browser-playlist-0"));
            var view = new MainView { DataContext = model };
            var window = new Window { Content = view, Width = 1100, Height = 800 };
            ArcMotion.SetLevel(window, ArcMotionLevel.Off);
            var resets = 0;
            NotifyCollectionChangedEventHandler observeReset = (_, change) =>
            {
                if (change.Action == NotifyCollectionChangedAction.Reset)
                {
                    resets++;
                }
            };
            try
            {
                window.Show();
                Pump(window);
                await UntilAsync(window, () => !model.IsBrowsePlaceholderVisible && model.CardTracks.Count == 50
                    && BrowserCards(view.GetVisualDescendants().OfType<BrowseTracksView>().Single()).Any(card => ((SongCardViewModel)card.DataContext!).Cover is not null),
                    "The first real playlist must realize its local artwork before recording control references.");
                var browser = view.GetVisualDescendants().OfType<BrowseTracksView>().Single();
                var list = (BrowseCardListBox)browser.ActiveList;
                var original = new HashSet<SongCard>(BrowserCards(browser), ReferenceEqualityComparer.Instance);
                TestAssert.True(original.Count > 0 && list.GetVisualDescendants().OfType<ResidentSongRowsPanel>().Any(),
                    "The fixture must use actual realized song controls under the native virtualizing panel.");
                model.BrowseRows.CollectionChanged += observeReset;
                await model.OpenPlaylistFromMenuAsync(model.Playlists.Single(item => item.Id == "row-browser-playlist-1"));
                await UntilAsync(window, () => !model.IsBrowsePlaceholderVisible && model.CardTracks.Count == 50
                    && BrowserCards(browser).Any(card => ((SongCardViewModel)card.DataContext!).Track.Id == "row-browser-050"),
                    "The second disjoint playlist must replace the actual visible catalog.");
                var replacement = BrowserCards(browser);
                TestAssert.True(resets == 0 && replacement.Count > 0 && replacement.All(original.Contains),
                    $"A real catalog change must update stable row slots without a native Reset: resets={resets}, original={original.Count}, replacement={replacement.Count}, reused={replacement.Count(original.Contains)}.");
                TestAssert.True(replacement.All(card => int.Parse(((SongCardViewModel)card.DataContext!).Track.Id[12..]) >= 50),
                    "Every reused visible card must own the replacement playlist rather than its previous row.");
                await ValidateFirstTouchScrollAsync(window, list);
                ValidateResidentScroll(window, list);
                await ValidateRapidTouchSkipAsync(window, list);
                ValidateRapidScrollbarSkip(window, list);
                ValidateResidentCollectionChanges(window, list);

                list.Focus();
                window.KeyPressQwerty(PhysicalKey.End, RawInputModifiers.None);
                window.KeyReleaseQwerty(PhysicalKey.End, RawInputModifiers.None);
                Pump(window);
                TestAssert.Equal("row-browser-099", model.SelectedBrowseTrack?.Id,
                    "End navigation must still select the last song after row-container recycling.");
                TestAssert.True(list.ContainerFromIndex(list.Items.Count - 1) is { } last && ReferenceEquals(last.DataContext, list.Items[^1]),
                    "End navigation must bring the corresponding final row into the real viewport.");
                var looseColumns = model.BrowseColumns;
                model.SelectedCardLayout = SongCardLayout.Small;
                Pump(window);
                await UntilAsync(window, () => model.BrowseColumns > looseColumns,
                    "Desktop Small must regroup the real virtualized rows into more columns.");
                ValidateBrowserRows(browser, model.BrowseColumns, SongCardLayout.Small);

                var originalSource = list.ItemsSource;
                try
                {
                    list.ItemsSource = new object[] { model.BrowseRows[0], new RecommendationFooterRow(model) };
                    Pump(window);
                    list.ScrollIntoView(list.Items[1]!);
                    Pump(window);
                    var musicContainer = (ListBoxItem)list.ContainerFromIndex(0)!;
                    var footerContainer = (ListBoxItem)list.ContainerFromIndex(1)!;
                    TestAssert.True(musicContainer.Content is SongCardRowView && footerContainer.Content is RecommendationFooterRow
                        && !footerContainer.GetVisualDescendants().OfType<SongCard>().Any(),
                        "Music rows must keep their fixed song panel while pagination uses a separate ordinary container and template.");
                }
                finally
                {
                    list.ItemsSource = originalSource;
                    Pump(window);
                }

                window.Width = 390;
                window.Height = 844;
                Pump(window);
                await UntilAsync(window, () => view.IsMobileLayout && model.BrowseColumns == 2,
                    "A phone Small browser must retain its two-column grouping.");
                var mobileBrowser = view.GetVisualDescendants().OfType<BrowseTracksView>().Single();
                ValidateBrowserRows(mobileBrowser, 2, SongCardLayout.Small);
                model.SelectedCardLayout = SongCardLayout.Loose;
                Pump(window);
                await UntilAsync(window, () => model.BrowseColumns == 1,
                    "A phone Loose browser must return to one real song per row.");
                ValidateBrowserRows(mobileBrowser, 1, SongCardLayout.Loose);
                TestAssert.True(model.SelectedBrowseTrack?.Id == "row-browser-099",
                    "Responsive row regrouping must preserve the song selected through keyboard navigation.");
            }
            finally
            {
                model.BrowseRows.CollectionChanged -= observeReset;
                window.Close();
            }
        }

        private static async Task ValidateFirstTouchScrollAsync(Window window, BrowseCardListBox list)
        {
            var scroll = list.GetVisualDescendants().OfType<ScrollViewer>()
                .First(viewer => ReferenceEquals(viewer.TemplatedParent, list));
            var presenter = scroll.GetVisualDescendants().OfType<ScrollContentPresenter>().First();
            var probe = new SongCard();
            bool ProbeDeferral()
            {
                var deferred = list.TryDeferCard(probe);
                list.CancelDeferredCard(probe);
                return deferred;
            }

            await UntilAsync(window, () => !ProbeDeferral(), "The list must start from an idle viewport.");
            var previous = presenter.Offset.Y;
            presenter.RaiseEvent(new ScrollGestureEventArgs(ScrollGestureEventArgs.GetNextFreeId(), new Vector(0, 2)));
            TestAssert.True(presenter.Offset.Y > previous && ProbeDeferral(),
                "The first small vertical touch step must defer optional card work before viewport layout.");
            Pump(window);
            TestAssert.True(list.ContainerFromIndex(0) is { } first && ReferenceEquals(first.DataContext, list.Items[0]),
                "A slow touch step must still display the actual row.");
            scroll.Offset = default;
            Pump(window);
        }

        private static async Task ValidateRapidTouchSkipAsync(Window window, BrowseCardListBox list)
        {
            var panel = list.GetVisualDescendants().OfType<ResidentSongRowsPanel>().Single();
            var scroll = list.GetVisualDescendants().OfType<ScrollViewer>()
                .First(viewer => ReferenceEquals(viewer.TemplatedParent, list));
            var presenter = scroll.GetVisualDescendants().OfType<ScrollContentPresenter>().First();
            var rowHeight = list.ContainerFromIndex(0)!.DesiredSize.Height;
            var destination = scroll.Viewport.Height + 3 * rowHeight;
            presenter.RaiseEvent(new ScrollGestureEventArgs(ScrollGestureEventArgs.GetNextFreeId(), new Vector(0, destination)));
            Pump(window);
            var index = (int)Math.Floor(scroll.Offset.Y / rowHeight);
            TestAssert.True(index >= 3 && list.ContainerFromIndex(index) is null
                && panel.Children.Any(control => !control.IsHitTestVisible && control.Bounds.Height > rowHeight),
                "A fast touch jump must keep moving using the placeholder layer before rebinding its destination chart.");
            await UntilAsync(window, () => list.ContainerFromIndex(index) is { } row && ReferenceEquals(row.DataContext, list.Items[index]),
                "After the touch goes idle, its destination must hydrate with the real song and restore container lookup.");
            var returnId = ScrollGestureEventArgs.GetNextFreeId();
            presenter.RaiseEvent(new ScrollGestureEventArgs(returnId, new Vector(0, -destination)));
            Pump(window);
            presenter.RaiseEvent(new ScrollGestureEndedEventArgs(returnId));
            Pump(window);
            TestAssert.True(scroll.Offset.Y == 0 && list.ContainerFromIndex(0) is { } first && ReferenceEquals(first.DataContext, list.Items[0]),
                "Ending the same gesture must immediately restore real rows at its final offset.");
        }

        /// <summary>Scrubbing the thumb renders the new viewport before binding its final song rows.</summary>
        private static void ValidateRapidScrollbarSkip(Window window, ListBox list)
        {
            var panel = list.GetVisualDescendants().OfType<ResidentSongRowsPanel>().Single();
            var scroll = list.GetVisualDescendants().OfType<ScrollViewer>().First(viewer => ReferenceEquals(viewer.TemplatedParent, list));
            var thumb = scroll.GetVisualDescendants().OfType<Thumb>()
                .First(control => control.TemplatedParent is ScrollBar { Orientation: Avalonia.Layout.Orientation.Vertical } && control.IsEffectivelyVisible);
            var scrollbar = (ScrollBar)thumb.TemplatedParent!;
            var start = thumb.TranslatePoint(new Point(thumb.Bounds.Width / 2, thumb.Bounds.Height / 2), window)!.Value;
            var destination = start + new Vector(0, scrollbar.Bounds.Height * .6);
            var rowHeight = list.ContainerFromIndex(0)!.DesiredSize.Height;
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left);
            try
            {
                window.MouseMove(destination, RawInputModifiers.LeftMouseButton);
                Pump(window);
                var index = (int)Math.Floor(scroll.Offset.Y / rowHeight);
                TestAssert.True(index > 3 && list.ContainerFromIndex(index) is null,
                    "A rapid thumb drag must move to its destination without synchronously reformatting every traversed row.");
                TestAssert.True(panel.Children.Any(control => !control.IsHitTestVisible && control.Bounds.Height > rowHeight),
                    "The rapid-drag placeholder layer must fill the visible viewport while real rows are pending.");
                window.MouseUp(destination, MouseButton.Left);
                Pump(window);
                TestAssert.True(list.ContainerFromIndex(index) is { } realized && ReferenceEquals(realized.DataContext, list.Items[index]),
                    "Releasing the thumb must hydrate the actual destination chart and update its selection mapping.");
            }
            finally
            {
                if (list is BrowseCardListBox { IsScrollbarDragging: true })
                {
                    window.MouseUp(destination, MouseButton.Left);
                }
                scroll.Offset = default;
                Pump(window);
            }
        }

        /// <summary>Verifies that long jumps rebind a bounded set of rows without detaching their styled trees.</summary>
        private static void ValidateResidentScroll(Window window, ListBox list)
        {
            var panel = list.GetVisualDescendants().OfType<ResidentSongRowsPanel>().Single();
            var scroll = list.GetVisualDescendants().OfType<ScrollViewer>().First(viewer => ReferenceEquals(viewer.TemplatedParent, list));
            var initialRows = panel.Children.ToArray();
            var rowHeight = initialRows[0].DesiredSize.Height;
            var detached = 0;
            EventHandler<VisualTreeAttachmentEventArgs> onDetach = (_, _) => detached++;
            var originalCards = list.GetVisualDescendants().OfType<SongCard>()
                .Where(card => card.IsVisible && card.DataContext is SongCardViewModel).ToArray();
            var intermediateClears = new HashSet<SongCard>();
            EventHandler onCardContext = (sender, _) =>
            {
                if (sender is SongCard { DataContext: null } card)
                {
                    intermediateClears.Add(card);
                }
            };
            foreach (var card in originalCards)
            {
                card.DataContextChanged += onCardContext;
            }
            foreach (var row in initialRows)
            {
                row.DetachedFromVisualTree += onDetach;
            }
            try
            {
                var maximum = scroll.Extent.Height - scroll.Viewport.Height;
                TestAssert.True(maximum > scroll.Viewport.Height && rowHeight > 0,
                    "The scroll fixture must cover nonoverlapping ranges of real song rows.");
                foreach (var fraction in new[] { .75, .2, .9, .0 })
                {
                    scroll.Offset = new Vector(0, maximum * fraction);
                    Pump(window);
                    var realized = list.GetRealizedContainers().ToArray();
                    TestAssert.True(realized.Length > 0 && realized.All(container =>
                        list.IndexFromContainer(container) is var index && index >= 0 && ReferenceEquals(container.DataContext, list.Items[index])),
                        "A viewport jump must display containers bound to the current indexed rows.");
                    TestAssert.True(realized.Any(container => list.IndexFromContainer(container) == (int)Math.Floor(scroll.Offset.Y / rowHeight)),
                        "A viewport jump must realize its first visible row.");
                    TestAssert.True(panel.Children.Count <= Math.Ceiling(scroll.Viewport.Height / rowHeight) + 2,
                        "The attached pool must stay bounded by the viewport as scrolling visits disjoint ranges.");
                    TestAssert.True(!intermediateClears.Any(card => card.IsVisible && card.DataContext is SongCardViewModel),
                        "Immediately reused card controls must swap straight to their next song without a null binding.");
                    intermediateClears.Clear();
                }
                TestAssert.Equal(0, detached, "The original styled rows must stay attached through repeated physical scrolling.");

                var focused = list.ContainerFromIndex(0)!;
                TestAssert.True(focused.Focus(), "The fixture's first native list item must accept keyboard focus.");
                scroll.Offset = new Vector(0, maximum * .8);
                Pump(window);
                TestAssert.True(focused.IsKeyboardFocusWithin && list.IndexFromContainer(focused) == 0,
                    "Scrolling a focused row out of view must keep its identity until focus moves.");
                list.Focus();
                scroll.Offset = default;
                Pump(window);
            }
            finally
            {
                foreach (var card in originalCards)
                {
                    card.DataContextChanged -= onCardContext;
                }
                foreach (var row in initialRows)
                {
                    row.DetachedFromVisualTree -= onDetach;
                }
            }
        }

        /// <summary>Checks collection index changes and retirement of an entire resident panel.</summary>
        private static void ValidateResidentCollectionChanges(Window window, ListBox list)
        {
            var originalSource = list.ItemsSource;
            var originalPanel = list.ItemsPanel;
            var rows = new ObservableCollection<object?>(list.Items);
            try
            {
                list.ItemsSource = rows;
                Pump(window);
                var retained = list.ContainerFromIndex(1)!;
                var row = (SongCardRow)rows[1]!;
                list.SelectedItem = row;
                rows.Insert(0, new SongCardRow(row.Tracks, row.Columns));
                Pump(window);
                TestAssert.True(ReferenceEquals(retained, list.ContainerFromIndex(2)) && ReferenceEquals(list.SelectedItem, row),
                    "An insert before a visible selected song row must update its index without replacing the container or selection.");
                retained.Focus();
                rows.Move(2, 0);
                Pump(window);
                TestAssert.True(ReferenceEquals(retained, list.ContainerFromIndex(0)) && ReferenceEquals(retained.DataContext, row),
                    $"Moving an attached row must carry its existing container to the destination index, found {list.IndexFromContainer(retained)}.");
                list.SelectedItem = row;
                rows.RemoveAt(0);
                Pump(window);
                TestAssert.True(!ReferenceEquals(list.SelectedItem, row), "Removing a row must clear any selection it owned.");

                var retired = ((ResidentSongRowsPanel)list.ItemsPanelRoot!).Children.ToArray();
                list.ItemsPanel = new FuncTemplate<Panel?>(() => new ResidentSongRowsPanel());
                Pump(window);
                TestAssert.True(retired.All(container => container.Parent is null && !container.IsAttachedToVisualTree()),
                    "Replacing the panel must release both the visual and logical parent of each retired pooled row.");
            }
            finally
            {
                list.ItemsPanel = originalPanel;
                list.ItemsSource = originalSource;
                Pump(window);
            }
        }

        /// <summary>Collects attached active child controls without materializing any offscreen song view models.</summary>
        /// <param name="browser">The currently rendered production browser.</param>
        /// <returns>The real visible child-control prefix.</returns>
        private static IReadOnlyList<SongCard> BrowserCards(BrowseTracksView browser)
        {
            return browser.ActiveList.GetVisualDescendants().OfType<SongCard>()
                .Where(card => card.IsVisible && card.IsBrowsingActive && card.DataContext is SongCardViewModel).ToArray();
        }

        /// <summary>Checks responsive row geometry against actual active children rather than a backing collection count.</summary>
        /// <param name="browser">The current desktop or phone browser.</param>
        /// <param name="columns">The expected number of equal-width song columns.</param>
        /// <param name="layout">The expected density applied to each existing child.</param>
        private static void ValidateBrowserRows(BrowseTracksView browser, int columns, SongCardLayout layout)
        {
            var rows = browser.ActiveList.GetVisualDescendants().OfType<SongCardRowView>()
                .Where(row => row.IsEffectivelyVisible && row.DataContext is SongCardRow).ToArray();
            TestAssert.True(rows.Length > 0, "Responsive grouping must retain actual realized music rows.");
            foreach (var row in rows)
            {
                var context = (SongCardRow)row.DataContext!;
                var children = row.Children.OfType<SongCard>().Where(card => card.IsVisible && card.DataContext is SongCardViewModel).ToArray();
                TestAssert.True(row.Columns == columns && row.Rows == 1 && children.Length == context.Tracks.Count
                    && children.Length <= columns && children.All(card => card.CardLayout == layout && card.IsBrowsingActive),
                    "Each recycled row must expose only its current bounded child prefix with the requested responsive density.");
            }
        }
    }
}
