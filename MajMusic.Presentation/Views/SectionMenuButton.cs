#nullable enable

using Avalonia;
using Avalonia.Automation;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MajMusic.Presentation.Theme;
using MajMusic.Presentation.ViewModels;
using TKCode.Arc;

namespace MajMusic.Presentation.Views
{
    /// <summary>Opens the same five navigation destinations from either responsive toolbar.</summary>
    public sealed class SectionMenuButton : Button
    {
        /// <summary>Identifies the section selected in the current shell.</summary>
        public static readonly StyledProperty<int> SectionIndexProperty = AvaloniaProperty.Register<SectionMenuButton, int>(nameof(SectionIndex));

        private MenuSurface? _menu;
        private readonly NavigationMenuGlyph _glyph;
        private long _navigationRequest;

        /// <summary>Creates the icon and defers building the popup until it is needed.</summary>
        public SectionMenuButton()
        {
            _glyph = new NavigationMenuGlyph { Width = 18, Height = 18 };
            _glyph[!NavigationMenuGlyph.ForegroundProperty] = new DynamicResourceExtension("MusicTextBrush");
            Content = _glyph;
            AutomationProperties.SetName(this, "更多");
            Click += (_, _) => ToggleMenu();
        }

        /// <summary>Gets or sets the active shell section.</summary>
        public int SectionIndex
        {
            get => GetValue(SectionIndexProperty);
            set => SetValue(SectionIndexProperty, value);
        }

        /// <summary>Gets the popup, creating its entries when first accessed.</summary>
        internal MenuSurface Menu => _menu ??= CreateMenu();

        /// <inheritdoc />
        protected override Type StyleKeyOverride => typeof(Button);

        /// <inheritdoc />
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            CloseMenu();
            base.OnDetachedFromVisualTree(e);
        }

        /// <summary>Dismisses the current menu and cancels any queued selection when the shell changes.</summary>
        internal void CloseMenu()
        {
            _navigationRequest++;
            if (_menu?.IsOpen == true)
            {
                _menu.Close(returnFocus: false);
            }
        }

        private void ToggleMenu()
        {
            var menu = Menu;
            if (menu.IsOpen)
            {
                menu.Close();
                return;
            }

            for (var section = 0; section < menu.Items.Count; section++)
            {
                ((MenuEntry)menu.Items[section]!).IsChecked = section == SectionIndex;
            }
            menu.Open(this, MenuOpenFocus.Surface);
        }

        private MenuSurface CreateMenu()
        {
            var menu = new MenuSurface { Side = MenuSide.Bottom, Alignment = MenuAlignment.End };
            GraphitePopup.Apply(menu);
            AutomationProperties.SetName(menu, "导航菜单");
            menu.PropertyChanged += (_, change) =>
            {
                if (change.Property == MenuSurface.IsOpenProperty)
                {
                    Classes.Set("open", menu.IsOpen);
                    _glyph.IsExpanded = menu.IsOpen;
                }
            };
            Add("主页", "NavigationHomeGlyph", 0);
            Add("歌单", "NavigationPlaylistGlyph", 1);
            Add("媒体库", "NavigationDirectoryGlyph", 2);
            Add("账号", "NavigationAccountGlyph", 3);
            Add("设置", "NavigationSettingsGlyph", 4);
            return menu;

            void Add(string label, string icon, int section)
            {
                var entry = new MenuEntry
                {
                    Header = label,
                    ToggleType = MenuEntryToggleType.Radio,
                    GroupName = "Navigation"
                };
                entry[!MenuEntry.IconProperty] = new DynamicResourceExtension(icon);
                entry.Click += (_, _) =>
                {
                    var request = ++_navigationRequest;
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (request == _navigationRequest)
                        {
                            Navigate(section);
                        }
                    }, DispatcherPriority.Background);
                };
                menu.Items.Add(entry);
            }
        }

        private void Navigate(int section)
        {
            if (!IsEffectivelyVisible || DataContext is not MainViewModel owner)
            {
                return;
            }

            if (section == 0)
            {
                owner.ShowHomeFromMenu();
            }
            SetCurrentValue(SectionIndexProperty, section);
        }
    }
}
