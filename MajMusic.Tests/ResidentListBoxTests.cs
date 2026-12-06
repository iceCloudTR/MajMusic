#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MajMusic.Core.Models;
using MajMusic.Presentation.Views;

namespace MajMusic.Tests
{
    /// <summary>Exercises native selection and row data through fast scrolling in simple lists.</summary>
    internal static class ResidentListBoxTests
    {
        internal static async Task RunAsync()
        {
            await using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestApplication));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await session.Dispatch(() =>
            {
                var items = Enumerable.Range(0, 600)
                    .Select(index => new MusicPlaylist { Id = $"row-{index}", Name = $"Playlist {index}" }).ToArray();
                var list = new ResidentListBox
                {
                    RowHeight = 52,
                    ItemsSource = items,
                    ItemTemplate = new FuncDataTemplate<MusicPlaylist>((_, _) => new TextBlock
                    {
                        [!TextBlock.TextProperty] = new Binding(nameof(MusicPlaylist.Name))
                    }, supportsRecycling: true)
                };
                var window = new Window { Content = list, Width = 600, Height = 420 };
                try
                {
                    window.Show();
                    Pump();
                    var panel = list.GetVisualDescendants().OfType<ResidentSongRowsPanel>().Single();
                    var scroll = list.GetVisualDescendants().OfType<ScrollViewer>().First(viewer => ReferenceEquals(viewer.TemplatedParent, list));
                    var detached = 0;
                    foreach (var row in panel.Children)
                    {
                        row.DetachedFromVisualTree += (_, _) => detached++;
                        foreach (var text in row.GetVisualDescendants().OfType<TextBlock>())
                        {
                            text.DetachedFromVisualTree += (_, _) => detached++;
                        }
                    }

                    list.SelectedItem = items[0];
                    Pump();
                    foreach (var index in new[] { 220, 410, 55, 510, 0 })
                    {
                        scroll.Offset = new Vector(0, index * list.RowHeight);
                        Pump();
                        var container = list.ContainerFromIndex(index);
                        var title = container?.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault()?.Text;
                        TestAssert.True(ReferenceEquals(items[index], container?.DataContext)
                            && title == items[index].Name,
                            $"A recycled simple row must expose the current item visually and through its context (index {index}, Y {scroll.Offset.Y}, title '{title}', row '{(container?.DataContext as MusicPlaylist)?.Id}', range {string.Join(',', list.GetRealizedContainers().Select(list.IndexFromContainer))}).");
                        TestAssert.True(ReferenceEquals(list.SelectedItem, items[0]) && panel.Children.Count <= 12 && detached == 0,
                            "Scroll jumps must retain native selection and a bounded set of attached simple rows.");
                    }

                    TestAssert.True(list.ContainerFromIndex(0)!.Focus(), "The primary list row must accept keyboard focus.");
                    Pump();
                    window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
                    window.KeyReleaseQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
                    Pump();
                    TestAssert.True(ReferenceEquals(list.SelectedItem, items[1]),
                        $"Directional keyboard navigation must select the next native item (selected index {list.SelectedIndex}).");

                    list.ScrollIntoView(items[^1]);
                    Pump();
                    TestAssert.True(ReferenceEquals(list.ContainerFromIndex(items.Length - 1)?.DataContext, items[^1]),
                        "Bring-into-view must realize the last item through the same pool.");
                }
                finally
                {
                    window.Close();
                }
                return true;

                void Pump()
                {
                    window.UpdateLayout();
                    Dispatcher.UIThread.RunJobs();
                }
            }, timeout.Token);
        }
    }
}
