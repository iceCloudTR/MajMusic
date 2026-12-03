#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MajMusic.Core.Models;
using MajMusic.Core.Playback;
using MajMusic.Infrastructure.Application;
using MajMusic.Infrastructure.Storage;
using MajMusic.Presentation.ViewModels;
using MajMusic.Presentation.Views;
using Microsoft.Data.Sqlite;

namespace MajMusic.Tests
{
    /// <summary>Exercises the anchored menu, actual keyboard and pointer input in both responsive layouts.</summary>
    internal static class SearchMenuTests
    {
        internal static async Task RunAsync()
        {
            await using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestApplication));
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            await session.Dispatch<bool>(async () =>
            {
                var directory = Directory.CreateTempSubdirectory("MajMusic-search-menu-");
                try
                {
                    using var workspace = new MusicWorkspace(directory.FullName);
                    var index = new SqliteLibraryRepository(Path.Combine(directory.FullName, "library.db"));
                    var song = new MusicTrack { Id = "a", Title = "Chunlian", Artist = "CHUN ensemble", Designer = "CHUNITHM Chart Team",
                        Uploader = "Player", Tags = ["CHUNITHM"], Audio = new() };
                    await index.UpsertTracksAsync([song, song with { Id = "b", Title = "CHUNITHM", Designer = "Sam", Tags = ["Other"] }]);
                    await using var model = new MainViewModel(workspace, new PlaybackService(new UnavailablePlaybackBackend()));
                    await model.InitializeAsync();
                    var view = new MainView { DataContext = model };
                    var window = new Window { Content = view, Width = 1050, Height = 700 };
                    try
                    {
                        window.Show();
                        await CheckShellAsync(window, view, model, false, deadline.Token);
                        window.Width = 390;
                        window.Height = 700;
                        await CheckShellAsync(window, view, model, true, deadline.Token);
                    }
                    finally
                    {
                        window.Close();
                    }
                }
                finally
                {
                    SqliteConnection.ClearAllPools();
                    directory.Delete(true);
                }
                return true;
            }, deadline.Token);
        }

        private static async Task CheckShellAsync(Window window, MainView view, MainViewModel model, bool mobile, CancellationToken token)
        {
            Control Find(string name) => view.GetVisualDescendants().OfType<Control>().First(c => c.Name == name && c.IsEffectivelyVisible);
            await WaitAsync(window, () => view.IsMobileLayout == mobile && view.GetVisualDescendants().OfType<Control>()
                .Any(c => c.Name == (mobile ? "MobileSearchButton" : "BeginSearchButton") && c.IsEffectivelyVisible), token);
            Tap(window, Find(mobile ? "MobileSearchButton" : "BeginSearchButton"));
            await WaitAsync(window, () => model.IsSearchExpanded, token);
            var editor = (TextBox)Find(mobile ? "MobileSearchBox" : "LibrarySearch");
            var menu = (LibrarySearchSuggestions)Find(mobile ? "MobileSearchSuggestions" : "DesktopSearchSuggestions");
            var list = menu.FindControl<ListBox>("SuggestionsList")!;
            await WaitAsync(window, () => editor.IsFocused && menu.IsHitTestVisible && list.ItemCount == 4, token);
            // A bare shortcut must leave a usable, focused editor for the player's value.
            Key(window, PhysicalKey.ArrowDown);
            Key(window, PhysicalKey.Enter);
            TestAssert.True(editor.IsFocused && model.SearchText == "id:", "An empty field shortcut must keep the caret in the editor.");
            editor.Text = "obsolete";
            editor.Text = "chun";
            await WaitAsync(window, () => list.Items.OfType<SearchSuggestionRow>().Any(row => row.Label == "标签"), token);
            var rows = list.Items.OfType<SearchSuggestionRow>().ToList();
            var tag = rows.Single(row => row.Label == "标签");
            TestAssert.Equal("CHUN", tag.Match, "A match retains the source capitalization in the highlighted span.");
            var editorTop = editor.TranslatePoint(default, window)!.Value;
            var menuTop = menu.TranslatePoint(default, window)!.Value;
            TestAssert.True(menuTop.Y >= editorTop.Y + editor.Bounds.Height && menuTop.X >= 0
                && menuTop.Y + menu.Bounds.Height <= window.ClientSize.Height + 1, "The menu stays below the field and inside the app.");
            if (mobile)
            {
                var page = (TKCode.Arc.Mobile.Page)Find("MobilePage");
                var phone = view.GetVisualDescendants().OfType<MobileMusicView>().Single();
                var keyboard = new TKCode.Arc.Mobile.KeyboardInsetSource();
                TKCode.Arc.Mobile.Page.SetKeyboardInsetSource(phone, keyboard);
                keyboard.Set(210, TimeSpan.Zero);
                await WaitAsync(window, () => page.KeyboardInset == 210, token);
                var scroll = list.GetVisualDescendants().OfType<ScrollViewer>().First();
                TestAssert.True(scroll.Viewport.Height > 0 && scroll.Extent.Height > scroll.Viewport.Height,
                    "The phone keyboard leaves a scrollable menu.");
                var index = rows.IndexOf(tag);
                list.ScrollIntoView(index);
                Pump(window);
                Tap(window, list.ContainerFromIndex(index)!);
                keyboard.Set(0, TimeSpan.Zero);
                TKCode.Arc.Mobile.Page.SetKeyboardInsetSource(phone, null);
            }
            else
            {
                for (var i = 0; i <= rows.IndexOf(tag); i++)
                {
                    Key(window, PhysicalKey.ArrowDown);
                }
                Key(window, PhysicalKey.Enter);
            }
            await WaitAsync(window, () => model.SearchText == "tag:CHUNITHM" && model.Tracks.Count == 1
                && model.Tracks[0].Id == "a" && !menu.IsHitTestVisible && model.SearchCommand.CanExecute(null), token);
            editor.Focus();
            editor.Text = "chun";
            Key(window, PhysicalKey.Enter);
            await WaitAsync(window, () => model.Tracks.Count == 2 && !menu.IsHitTestVisible && model.SearchCommand.CanExecute(null), token);
            TestAssert.Equal("chun", model.SearchText, "Direct submission keeps the ordinary keyword.");
            editor.Focus();
            editor.Text = "late";
            Key(window, PhysicalKey.Escape);
            await Task.Delay(180, token);
            TestAssert.True(!menu.IsHitTestVisible && model.IsSearchExpanded, "Canceled completions cannot reopen a dismissed menu.");
            Key(window, PhysicalKey.Escape);
            await WaitAsync(window, () => !model.IsSearchExpanded, token);
            await CheckFindShortcutAsync(window, view, model, mobile, token);
        }

        /// <summary>Exercises desktop Find with both the wide shell and the narrow desktop window's on-demand pages.</summary>
        private static async Task CheckFindShortcutAsync(Window window, MainView view, MainViewModel model, bool narrow, CancellationToken token)
        {
            var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            T? Visible<T>(string name) where T : Control => view.GetVisualDescendants().OfType<T>()
                .FirstOrDefault(control => control.Name == name && control.IsEffectivelyVisible);
            var pickerName = narrow ? "MobileCardLayoutPicker" : "CardLayoutPicker";
            var menuName = narrow ? "MobileSearchSuggestions" : "DesktopSearchSuggestions";

            model.ShowPlaylistsModeCommand.Execute(null);
            view.NavigateToSection(4);
            await WaitAsync(window, () => Visible<TKCode.Arc.Select>(pickerName) is not null, token);
            var picker = Visible<TKCode.Arc.Select>(pickerName)!;
            TestAssert.True(picker.Focus(), "The settings control must own the keyboard before Find.");
            Key(window, PhysicalKey.F, OperatingSystem.IsMacOS() ? RawInputModifiers.Control : RawInputModifiers.Meta);
            Key(window, PhysicalKey.F, modifier | RawInputModifiers.Shift);
            TestAssert.True(view.SelectedSectionIndex == 4 && !model.IsSearchExpanded, "Only the exact platform Find chord should navigate.");

            if (!narrow)
            {
                picker.IsOpen = true;
                await WaitAsync(window, () => window.OpenedPopups.Any(popup => popup.Child is not ToolTip), token);
                Key(window, PhysicalKey.F, modifier);
                TestAssert.True(view.SelectedSectionIndex == 4 && !model.IsSearchExpanded && picker.IsOpen, "Find must leave the settings menu open.");
                picker.IsOpen = false;
                await WaitAsync(window, () => !window.OpenedPopups.Any(popup => popup.Child is not ToolTip), token);

                var input = new TextBox();
                var dialog = new TKCode.Arc.Dialog { Title = "编辑", Content = input };
                var closed = dialog.ShowAsync(picker);
                try
                {
                    await WaitAsync(window, () => input.IsAttachedToVisualTree() && input.Focus(), token);
                    Key(window, PhysicalKey.F, modifier);
                    TestAssert.True(view.SelectedSectionIndex == 4 && !model.IsSearchExpanded && dialog.IsOpen && input.IsFocused,
                        "An editing dialog must keep focus and leave the page behind it untouched.");
                }
                finally
                {
                    dialog.Close();
                }
                await closed.WaitAsync(token);
                picker.Focus();
            }

            Key(window, PhysicalKey.F, modifier);
            TestAssert.Equal(0, view.SelectedSectionIndex, "The owning desktop window must receive Find and navigate from Settings to Home.");
            await WaitAsync(window, () => model.HomeMode == HomeBrowseMode.Library
                && model.IsSearchExpanded && Visible<LibrarySearchSuggestions>(menuName) is { IsHitTestVisible: true, Editor.IsFocused: true }, token);
            var menu = Visible<LibrarySearchSuggestions>(menuName)!;
            var editor = menu.Editor!;
            editor.Text = "chun";
            var list = menu.FindControl<ListBox>("SuggestionsList")!;
            await WaitAsync(window, () => list.Items.OfType<SearchSuggestionRow>().Any(row => row.Label == "标签"), token);
            Key(window, PhysicalKey.ArrowDown);
            var selected = list.SelectedIndex;
            editor.SelectionStart = 1;
            editor.SelectionEnd = 3;
            Key(window, PhysicalKey.F, modifier);
            TestAssert.True(editor.IsFocused && editor.SelectedText == "hu" && model.SearchText == "chun"
                && selected >= 0 && list.SelectedIndex == selected, "Repeated Find preserves the selection in both the field and its suggestions.");

            view.NavigateToSection(2);
            var pathName = narrow ? "MobileMediaStoragePathBox" : "MediaStoragePathBox";
            await WaitAsync(window, () => Visible<TextBox>(pathName)?.Focus() == true, token);
            Key(window, PhysicalKey.F, modifier);
            await WaitAsync(window, () => view.SelectedSectionIndex == 0 && Visible<LibrarySearchSuggestions>(menuName) is
                { IsHitTestVisible: true, Editor: { IsFocused: true, Text: "chun" } }, token);
            Key(window, PhysicalKey.Escape);
            TestAssert.True(model.IsSearchExpanded && Visible<LibrarySearchSuggestions>(menuName)?.IsHitTestVisible == false,
                "The first Escape after returning to a query still dismisses suggestions.");
            Key(window, PhysicalKey.Escape);
            await WaitAsync(window, () => !model.IsSearchExpanded, token);
        }

        private static void Tap(Window window, Control control)
        {
            var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Pump(window);
        }

        private static void Key(Window window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPressQwerty(key, modifiers);
            window.KeyReleaseQwerty(key, modifiers);
            Pump(window);
        }

        private static void Pump(Window window)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }

        private static async Task WaitAsync(Window window, Func<bool> predicate, CancellationToken token)
        {
            Pump(window);
            while (!predicate())
            {
                await Task.Delay(8, token);
                Pump(window);
            }
        }
    }
}
