#nullable enable

using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using MajMusic.Core.Models;
using MajMusic.Presentation.Converters;
using MajMusic.Presentation.Commands;
using MajMusic.Presentation.ViewModels;
using MajMusic.Presentation.Storage;
using TKCode.Arc;

namespace MajMusic.Presentation.Views
{
    /// <summary>Builds object-specific Arc menus without redirecting actions through unrelated global selections.</summary>
    internal static class MusicContextMenus
    {
        private const int InlinePlaylistLimit = 16;

        private static readonly IValueConverter PlaylistDestinationLabel = new FuncValueConverter<MusicPlaylist, string?>(MusicSelectLabels.Playlist);

        /// <summary>Keeps at most one live menu per attached interaction target.</summary>
        private static readonly ConditionalWeakTable<Control, MenuState> Menus = new();

        /// <summary>Gets a target's open menu for native input and accessibility verification.</summary>
        /// <param name="target">The music card or playlist list that opened the menu.</param>
        /// <returns>The current menu, or null after it closes.</returns>
        internal static MenuSurface? GetOpenMenu(Control target)
        {
            return Menus.TryGetValue(target, out var state) && state.Menu is { IsOpen: true } menu ? menu : null;
        }

        /// <summary>Closes a recycled or detached target's menu before it can retain another row's data.</summary>
        /// <param name="target">The changed interaction target.</param>
        internal static void Close(Control target)
        {
            if (Menus.TryGetValue(target, out var state))
            {
                state.Menu?.Close(returnFocus: false);
                state.Menu = null;
            }
        }

        /// <summary>Opens music actions against the descriptor captured by this exact gesture.</summary>
        /// <param name="target">The actual artwork card.</param>
        /// <param name="owner">The shared music presentation.</param>
        /// <param name="track">The song underneath the pointer or keyboard focus.</param>
        /// <param name="position">The optional pointer location relative to the target.</param>
        internal static void OpenTrack(Control target, MainViewModel owner, MusicTrack track, Point? position)
        {
            var menu = Surface("歌曲操作");
            menu.Items.Add(Action("播放", owner, () => owner.PlayTrackFromMenuAsync(track), () => owner.CanPlay, ArcIcons.Play));
            var destinations = owner.GetPlaylistDestinations(InlinePlaylistLimit + 1);
            if (destinations.Length > InlinePlaylistLimit)
            {
                menu.Items.Add(Action("加入歌单", owner, () => ChoosePlaylistAsync(target, owner, track, owner.GetPlaylistDestinations()),
                    () => owner.IsIdle, ArcIcons.Plus));
            }
            else
            {
                var add = new MenuEntry { Header = "加入歌单", Icon = LocalIcon(ArcIcons.Plus), IsEnabled = destinations.Length > 0 };
                foreach (var entry in PlaylistDestinations(owner, track, destinations))
                {
                    add.Items.Add(entry);
                }
                menu.Items.Add(add);
            }
            menu.Items.Add(Action(owner.IsTrackFavoriteForMenu(track) ? "取消喜欢" : "喜欢", owner,
                () => owner.ToggleTrackFavoriteFromMenuAsync(track), () => owner.IsIdle && owner.HasFavorites, ArcIcons.Heart));
            if (owner.CanDownloadTrackForMenu(track))
            {
                menu.Items.Add(Action("下载", owner, () => owner.DownloadTrackFromMenuAsync(track),
                    () => owner.CanDownloadTrackForMenu(track), ArcIcons.Download));
            }
            var topLevel = TopLevel.GetTopLevel(target);
            var nativeArchive = owner.TrackArchiveDestination;
            var archive = nativeArchive ?? (topLevel is null || OperatingSystem.IsAndroid() ? null : new DesktopTrackArchiveDestination(topLevel));
            if (archive is not null)
            {
                var save = Action("保存到本地", owner, () => owner.ExportTrackFromMenuAsync(track, archive, share: false),
                    () => owner.CanPrepareTrackArchive && (nativeArchive is not null || topLevel?.StorageProvider.CanSave == true), ArcIcons.Archive);
                save.HasSeparatorBefore = true;
                menu.Items.Add(save);
                menu.Items.Add(Action("分享", owner, () => owner.ExportTrackFromMenuAsync(track, archive, share: true),
                    () => owner.CanPrepareTrackArchive && (nativeArchive is not null || topLevel?.Clipboard is not null), ArcIcons.Share2));
            }
            if (owner.CanRemoveTrackMediaForMenu(track))
            {
                var removeLocal = Action("删除本地文件", owner, () => owner.RemoveTrackMediaFromMenuAsync(track),
                    () => owner.CanRemoveTrackMediaForMenu(track), ArcIcons.Trash2);
                removeLocal.HasSeparatorBefore = true;
                menu.Items.Add(removeLocal);
            }
            if (owner.BrowsedPlaylistForMenu is { } browsed)
            {
                var remove = Action("从当前歌单移除", owner, () => owner.RemoveTrackFromPlaylistFromMenuAsync(track, browsed),
                    () => owner.CanRemoveTrackForMenu(track, browsed), ArcIcons.Minus);
                remove.HasSeparatorBefore = true;
                menu.Items.Add(remove);
            }

            Open(target, menu, position);
        }

        /// <summary>Opens writable destinations directly from the inspected song, including removal from its current list.</summary>
        internal static void OpenSongPlaylists(Control target, MainViewModel owner, MusicTrack track)
        {
            var destinations = owner.GetPlaylistDestinations();
            var current = owner.BrowsedPlaylistForMenu;
            var removable = current is not null && owner.CanRemoveTrackForMenu(track, current) ? current : null;
            if (destinations.Length > InlinePlaylistLimit)
            {
                new AsyncCommand(() => ChoosePlaylistAsync(target, owner, track, destinations, removable), owner.ReportError).Execute(null);
                return;
            }

            var menu = Surface("加入歌单");
            foreach (var entry in PlaylistDestinations(owner, track, destinations))
            {
                menu.Items.Add(entry);
            }
            if (menu.Items.Count == 0)
            {
                var create = new MenuEntry { Header = "去创建歌单", Icon = LocalIcon(ArcIcons.Plus) };
                create.Click += (_, _) =>
                {
                    if (target.FindAncestorOfType<MobileMusicView>() is { } mobile)
                    {
                        mobile.SelectedSectionIndex = 1;
                    }
                };
                menu.Items.Add(create);
            }
            if (removable is not null)
            {
                var remove = Action("从当前歌单移除", owner, () => owner.RemoveTrackFromPlaylistFromMenuAsync(track, removable),
                    () => owner.CanRemoveTrackForMenu(track, removable), ArcIcons.Minus);
                remove.HasSeparatorBefore = true;
                menu.Items.Add(remove);
            }
            Open(target, menu, null);
        }

        /// <summary>Builds fresh menu entries bound to the captured track and each editable playlist.</summary>
        private static IEnumerable<MenuEntry> PlaylistDestinations(MainViewModel owner, MusicTrack track, IEnumerable<MusicPlaylist> destinations)
        {
            foreach (var playlist in destinations)
            {
                yield return Action(MusicSelectLabels.Playlist(playlist) ?? playlist.Name, owner,
                    () => owner.AddTrackToPlaylistFromMenuAsync(track, playlist), () => owner.CanEditPlaylistForMenu(playlist));
            }
        }

        /// <summary>Uses a bounded, keyboard-navigable viewport instead of mounting a menu row for every playlist.</summary>
        private static async Task ChoosePlaylistAsync(Control target, MainViewModel owner, MusicTrack track,
            IReadOnlyList<MusicPlaylist> destinations, MusicPlaylist? removable = null)
        {
            if (destinations.Count == 0)
            {
                return;
            }
            Close(target);
            var height = TopLevel.GetTopLevel(target)?.ClientSize.Height ?? 440;
            var list = new ListBox
            {
                Name = "PlaylistDestinationList",
                ItemsSource = destinations,
                SelectedIndex = 0,
                MaxHeight = Math.Clamp(height - (removable is null ? 112 : 164), 96, 420),
                IsTextSearchEnabled = true,
                ItemsPanel = new FuncTemplate<Panel?>(static () => new VirtualizingStackPanel { CacheLength = .25 }),
                ItemTemplate = new FuncDataTemplate<MusicPlaylist>((_, _) =>
                {
                    var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                    label.Bind(TextBlock.TextProperty, new Binding { Converter = PlaylistDestinationLabel });
                    return new Border { MinHeight = 44, Padding = new Thickness(12, 0), Child = label };
                }, supportsRecycling: true)
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            ScrollViewer.SetVerticalScrollBarVisibility(list, target.FindAncestorOfType<MobileMusicView>() is null
                ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden);
            TextSearch.SetTextBinding(list, new Binding(nameof(MusicPlaylist.Name)));
            Avalonia.Automation.AutomationProperties.SetName(list, "可编辑歌单");
            var dialog = new MusicMenuDialog { Title = "加入歌单", Content = list, BackdropBlur = 0 };
            if (removable is not null)
            {
                var remove = new TKCode.Arc.Button { Content = "从当前歌单移除", Variant = ButtonVariant.Danger };
                Dialog.SetResult(remove, true);
                dialog.Actions = remove;
            }
            list.Loaded += (_, _) =>
            {
                if (list.ContainerFromIndex(0)?.Focus(NavigationMethod.Tab) != true)
                {
                    list.Focus(NavigationMethod.Tab);
                }
            };
            list.Tapped += (_, args) =>
            {
                if (args.Source is Visual visual && visual.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is MusicPlaylist playlist)
                {
                    dialog.Close(playlist);
                    args.Handled = true;
                }
            };
            list.KeyDown += (_, args) =>
            {
                if (args.Key is Key.Enter or Key.Space && list.SelectedItem is MusicPlaylist playlist)
                {
                    dialog.Close(playlist);
                    args.Handled = true;
                }
            };

            switch (await dialog.ShowAsync(target))
            {
                case MusicPlaylist chosen:
                    await owner.AddTrackToPlaylistFromMenuAsync(track, chosen);
                    break;
                case true when removable is not null:
                    await owner.RemoveTrackFromPlaylistFromMenuAsync(track, removable);
                    break;
            }
        }

        /// <summary>Offers queue ordering and repeat actions through the compact mobile menu.</summary>
        internal static void OpenPlaybackModes(Control target, MainViewModel owner, Geometry shuffle, Geometry repeat)
        {
            var menu = Surface("播放方式");
            menu.Items.Add(new MenuEntry { Header = owner.IsShuffle ? "关闭随机播放" : "开启随机播放", Icon = LocalIcon(shuffle), Command = owner.ToggleShuffleCommand });
            menu.Items.Add(new MenuEntry { Header = owner.IsRepeating ? $"循环 · {owner.RepeatModeText}" : "循环 · 关闭", Icon = LocalIcon(repeat), Command = owner.CycleRepeatModeCommand });
            Open(target, menu, null);
        }

        /// <summary>Opens list-management actions for the row underneath the request rather than the previous selection.</summary>
        /// <param name="list">The scrolling playlist menu.</param>
        /// <param name="owner">The shared music presentation.</param>
        /// <param name="source">The original routed input target.</param>
        /// <param name="position">The optional pointer location relative to the list.</param>
        /// <returns>Whether a real playlist row was found.</returns>
        internal static bool OpenPlaylist(ListBox list, MainViewModel owner, Control? source, Point? position)
        {
            if (position is { } point)
            {
                source = list.InputHitTest(point) as Control ?? source;
            }

            var item = source as ListBoxItem ?? source?.FindAncestorOfType<ListBoxItem>();
            var playlist = item?.DataContext as MusicPlaylist ?? (position is null ? list.SelectedItem as MusicPlaylist : null);
            if (playlist is null)
            {
                return false;
            }

            var captured = playlist;
            var menu = Surface("歌单操作");
            menu.Items.Add(Action("打开", owner, async () =>
            {
                OpenHome(list);
                await owner.OpenPlaylistFromMenuAsync(captured);
            }, () => owner.IsIdle, ArcIcons.FolderOpen));
            menu.Items.Add(Action("播放", owner, () => owner.PlayPlaylistFromMenuAsync(captured), () => owner.CanPlay, ArcIcons.Play));
            menu.Items.Add(Action("重命名", owner, () => RenameAsync(list, owner, captured),
                () => owner.CanRenamePlaylistForMenu(captured), ArcIcons.Pencil));
            menu.Items.Add(Action("导出", owner, () => ExportAsync(list, owner, captured),
                () => owner.CanExchangeCollections && TopLevel.GetTopLevel(list)?.StorageProvider.CanSave == true, ArcIcons.ArrowUpFromLine));
            var delete = Action("删除", owner, () => owner.DeletePlaylistFromMenuAsync(captured),
                () => owner.CanDeletePlaylistForMenu(captured), ArcIcons.Trash2);
            delete.HasSeparatorBefore = true;
            delete.IsDestructive = true;
            menu.Items.Add(delete);
            Open(list, menu, position ?? item?.TranslatePoint(new Point(12, item.Bounds.Height), list));
            return true;
        }

        /// <summary>Creates one observed menu action whose target remains captured while asynchronous UI changes occur.</summary>
        /// <param name="header">The concise menu label.</param>
        /// <param name="owner">The lifetime and error owner.</param>
        /// <param name="execute">The captured-target operation.</param>
        /// <param name="canExecute">The current capability check.</param>
        /// <param name="icon">The action glyph, or a playlist glyph for an insertion destination.</param>
        /// <returns>A native Arc menu row.</returns>
        private static MenuEntry Action(string header, MainViewModel owner, Func<Task> execute, Func<bool> canExecute, Geometry? icon = null)
        {
            return new MenuEntry { Header = header, Icon = LocalIcon(icon ?? ArcIcons.List), Command = new AsyncCommand(execute, owner.ReportError, canExecute) };
        }

        /// <summary>Gives each menu an icon owned by its own rendering dispatcher.</summary>
        /// <param name="icon">The shared Arc icon path.</param>
        /// <returns>An independent geometry for this menu.</returns>
        private static Geometry LocalIcon(Geometry icon)
        {
            return icon.Clone();
        }

        /// <summary>Creates a viewport-bounded native Arc context surface without wrapping its target's normal click.</summary>
        /// <param name="name">The accessible action-group name.</param>
        /// <returns>The empty context surface.</returns>
        private static MenuSurface Surface(string name)
        {
            var menu = new MenuSurface { Variant = MenuSurfaceVariant.Context, ClosesOnViewportChange = true };
            Avalonia.Automation.AutomationProperties.SetName(menu, name);
            return menu;
        }

        /// <summary>Replaces the preceding target menu and preserves its normal left-click interaction.</summary>
        /// <param name="target">The pointer or focus anchor.</param>
        /// <param name="menu">The newly captured menu.</param>
        /// <param name="position">The optional local pointer location.</param>
        private static void Open(Control target, MenuSurface menu, Point? position)
        {
            var state = Menus.GetValue(target, static control => new MenuState(control));
            state.Menu?.Close(returnFocus: false);
            state.Menu = menu;
            menu.Closed += (_, _) =>
            {
                if (ReferenceEquals(state.Menu, menu))
                {
                    state.Menu = null;
                }
            };
            if (position is { } point)
            {
                menu.OpenAt(target, point);
            }
            else
            {
                menu.Open(target, MenuOpenFocus.First);
            }
        }

        /// <summary>Returns to the existing browser before starting a captured playlist action.</summary>
        /// <param name="target">The playlist list in either responsive presentation.</param>
        private static void OpenHome(Control target)
        {
            if (target.FindAncestorOfType<MainView>() is { } main)
            {
                main.NavigateToSection(0);
            }
            else if (target.FindAncestorOfType<MobileMusicView>() is { } mobile)
            {
                mobile.SelectedSectionIndex = 0;
            }
        }

        /// <summary>Edits one captured local name in a temporary Arc form.</summary>
        /// <param name="target">The current UI anchor.</param>
        /// <param name="owner">The local playlist operation owner.</param>
        /// <param name="playlist">The playlist captured when its menu opened.</param>
        /// <returns>A task representing dismissal or the exact playlist rename.</returns>
        private static async Task RenameAsync(Control target, MainViewModel owner, MusicPlaylist playlist)
        {
            var input = new TKCode.Arc.Input { Name = "RenamePlaylistInput", Text = playlist.Name, Placeholder = "歌单名称", MinHeight = 44 };
            input.AttachedToVisualTree += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                input.Focus();
                input.SelectAll();
            }, Avalonia.Threading.DispatcherPriority.Input);
            var save = new TKCode.Arc.Button
            {
                Name = "RenamePlaylistSave",
                Content = "保存",
                Variant = ButtonVariant.Primary,
                IsDefault = true,
                IsEnabled = !string.IsNullOrWhiteSpace(input.Text)
            };
            var cancel = new TKCode.Arc.Button { Content = "取消", IsCancel = true };
            TKCode.Arc.Dialog.SetResult(save, true);
            TKCode.Arc.Dialog.SetResult(cancel, false);
            input.TextChanged += (_, _) => save.IsEnabled = !string.IsNullOrWhiteSpace(input.Text);
            var dialog = new MusicMenuDialog
            {
                Name = "RenamePlaylistDialog",
                Title = "重命名歌单",
                Content = input,
                Actions = new StackPanel
                {
                    Orientation = Avalonia.Layout.Orientation.Horizontal,
                    Spacing = 8,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                    Children = { cancel, save }
                }
            };
            var result = await dialog.ShowAsync(target);
            if (result is true)
            {
                await owner.RenamePlaylistFromMenuAsync(playlist, input.Text ?? string.Empty);
            }
        }

        /// <summary>Exports the captured playlist to an explicitly chosen new file.</summary>
        /// <param name="target">The current native file-picker owner.</param>
        /// <param name="owner">The Maj collection exporter.</param>
        /// <param name="playlist">The exact playlist whose menu action was selected.</param>
        /// <returns>A task representing cancellation or the selected playlist's export.</returns>
        private static async Task ExportAsync(Control target, MainViewModel owner, MusicPlaylist playlist)
        {
            if (TopLevel.GetTopLevel(target) is not { } topLevel)
            {
                return;
            }

            using var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "导出播放列表",
                SuggestedFileName = playlist.IsFavorite ? "MyFavorites.json" : "MajMusic-playlist.json",
                DefaultExtension = OperatingSystem.IsAndroid() ? null : "json",
                FileTypeChoices = [new FilePickerFileType("Maj JSON") { Patterns = ["*.json"], MimeTypes = ["application/json"] }]
            });
            if (file is not null)
            {
                await StoragePickerBridge.ExportAsync(owner, file, playlist);
            }
        }

        /// <summary>Closes a viewport-owned popup as soon as its interaction target is detached.</summary>
        private sealed class MenuState
        {
            /// <summary>Gets or sets the target's only current context surface.</summary>
            public MenuSurface? Menu { get; set; }

            /// <summary>Registers cleanup independently of the target's data-context lifetime.</summary>
            /// <param name="target">The card or list owning the popup.</param>
            public MenuState(Control target)
            {
                target.DetachedFromVisualTree += (_, _) =>
                {
                    Menu?.Close(returnFocus: false);
                    Menu = null;
                };
            }
        }

        /// <summary>Keeps temporary menu dialogs' close glyphs on their owning rendering dispatchers.</summary>
        private sealed class MusicMenuDialog : TKCode.Arc.Dialog
        {
            /// <summary>Uses the standard Arc dialog theme for this object-specific editor.</summary>
            protected override Type StyleKeyOverride => typeof(TKCode.Arc.Dialog);

            /// <summary>Creates the themed dialog surface with an independently owned close glyph.</summary>
            /// <returns>The standard Arc surface with its normal header and close action.</returns>
            protected override ModalSurface CreateSurface()
            {
                var surface = base.CreateSurface();
                surface.TemplateApplied += (_, _) =>
                {
                    if (surface.CloseButton is { } close)
                    {
                        close.ApplyTemplate();
                        foreach (var glyph in close.GetVisualDescendants().OfType<ArcGlyph>())
                        {
                            glyph.Data = Geometry.Parse("M18 6 6 18 M6 6l12 12");
                        }
                    }
                };
                return surface;
            }
        }
    }
}
