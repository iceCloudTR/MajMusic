#nullable enable

using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Styling;
using MajMusic.Core.Models;
using MajMusic.Presentation.ViewModels;
using TKCode.Arc;

namespace MajMusic.Presentation.Views
{
    /// <summary>Displays comments and available Simai difficulties in the same animated tab strip.</summary>
    public sealed class SongPreviewTabs : MusicSegmentedControl
    {
        /// <summary>Enables the details tab used by the compact song sheet.</summary>
        public static readonly StyledProperty<bool> ShowOverviewProperty =
            AvaloniaProperty.Register<SongPreviewTabs, bool>(nameof(ShowOverview));

        private static readonly string[] ShortNames = ["EZ", "B", "A", "EX", "M", "Re", "宴"];
        private static readonly string[] FullNames = ["Easy", "Basic", "Advanced", "Expert", "Master", "Re:Master", "UTAGE"];
        private UniformGrid? _tabGrid;
        private int _tabRows = 1;
        private bool _compactHeight;
        internal event Action<int>? RowsChanged;

        internal void SetCompactHeight(bool compact)
        {
            if (_compactHeight != compact)
            {
                _compactHeight = compact;
                InvalidateMeasure();
            }
        }
        private MainViewModel? _owner;
        private IReadOnlyList<ChartPreviewDifficulty>? _difficulties;
        private bool _lastOverview;
        private bool _lastComments;
        private bool _lastPendingChart;
        private bool _drawerPreview;
        private const int PendingChartSlot = 8;
        private bool _attached;
        private bool _synchronizing;
        private bool _preferOverview;

        /// <summary>Projects the default difficulty into the tab strip without selecting a chart session.</summary>
        internal void SetDrawerPreview(bool preview)
        {
            if (_drawerPreview != preview)
            {
                _drawerPreview = preview;
                Synchronize();
            }
        }

        /// <summary>Creates equal-width tabs and Arc's sliding selection indicator.</summary>
        public SongPreviewTabs()
        {
            HorizontalAlignment = HorizontalAlignment.Stretch;
            VerticalAlignment = VerticalAlignment.Center;
            ItemsPanel = new FuncTemplate<Panel?>(() => _tabGrid = new UniformGrid { Rows = _tabRows });
            Styles.Add(new Style(selector => selector.Is<TogglesItem>().Class(TogglesItem.SelectedPseudoClass))
            {
                Setters = { new Setter(ForegroundProperty, new DynamicResourceExtension("MusicTextBrush")) }
            });
            SelectionChanged += OnTabSelected;
            DataContextChanged += (_, _) =>
            {
                if (_attached)
                {
                    ObserveOwner(DataContext as MainViewModel);
                }
            };
        }

        /// <summary>Gets or sets whether the strip includes the overview and hides unavailable comments.</summary>
        public bool ShowOverview
        {
            get => GetValue(ShowOverviewProperty);
            set => SetValue(ShowOverviewProperty, value);
        }

        /// <inheritdoc />
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs args)
        {
            base.OnAttachedToVisualTree(args);
            _attached = true;
            ObserveOwner(DataContext as MainViewModel);
        }

        /// <inheritdoc />
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs args)
        {
            _attached = false;
            ObserveOwner(null);
            base.OnDetachedFromVisualTree(args);
        }

        /// <inheritdoc />
        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == ShowOverviewProperty && _attached)
            {
                Synchronize();
            }
        }

        /// <inheritdoc />
        protected override Size MeasureOverride(Size availableSize)
        {
            // Keep comments reachable when opening the furthest difficulty in a narrow preview column.
            var rows = !_compactHeight && Items.Count * 50 > availableSize.Width ? 2 : 1;
            if (rows != _tabRows)
            {
                _tabRows = rows;
                RowsChanged?.Invoke(rows);
            }
            if (_tabGrid is { } panel && panel.Rows != _tabRows)
            {
                panel.Rows = _tabRows;
            }
            return base.MeasureOverride(availableSize);
        }

        /// <inheritdoc />
        protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
        {
            base.PrepareContainerForItemOverride(container, item, index);
            if (container is ContentControl segment && item is PreviewOption option)
            {
                segment.Padding = new Thickness(2, 3);
                segment.FontSize = 12;
                ToolTip.SetTip(segment, option.FullLabel);
                AutomationProperties.SetName(segment, option.FullLabel);
            }
        }

        private void ObserveOwner(MainViewModel? owner)
        {
            if (_owner is not null)
            {
                _owner.PropertyChanged -= OnOwnerChanged;
            }
            _owner = owner;
            _preferOverview = false;
            if (owner is not null)
            {
                owner.PropertyChanged += OnOwnerChanged;
            }
            Synchronize();
        }

        private void OnOwnerChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(MainViewModel.IsSongDetailsExpanded))
            {
                _preferOverview = false;
            }
            if (args.PropertyName is nameof(MainViewModel.IsSongDetailsExpanded)
                or nameof(MainViewModel.IsSongSocialVisible) or nameof(MainViewModel.IsSongChartPreviewSelected)
                or nameof(MainViewModel.DrawerChartSource)
                or nameof(MainViewModel.MajViewDifficulties) or nameof(MainViewModel.SelectedMajViewDifficulty))
            {
                Synchronize();
            }
        }

        private void Synchronize()
        {
            var owner = _owner;
            var difficulties = owner?.MajViewDifficulties;
            if (ShowOverview && difficulties is not { Count: > 0 } && owner?.DrawerChartSource is { } cached)
            {
                difficulties = cached.Difficulties;
            }
            var showComments = owner?.IsSongSocialVisible == true;
            var chart = _drawerPreview || owner?.IsSongChartPreviewSelected == true;
            var pendingChart = difficulties is not { Count: > 0 } &&
                (chart || owner is { IsSongDetailsExpanded: true, SelectedTrack: not null });
            int? selectedValue = ShowOverview && (_preferOverview || !showComments) ? -1 : showComments ? 0 : null;
            if (chart)
            {
                var difficulty = difficulties?.FirstOrDefault(item => item.Number == owner?.SelectedMajViewDifficulty);
                if (ShowOverview)
                {
                    difficulty ??= difficulties?.LastOrDefault();
                }
                selectedValue = pendingChart ? PendingChartSlot : difficulty?.Number;
            }
            _synchronizing = true;
            try
            {
                if (ItemsSource is null || !ReferenceEquals(_difficulties, difficulties) || _lastOverview != ShowOverview
                    || _lastComments != showComments || _lastPendingChart != pendingChart)
                {
                    _difficulties = difficulties;
                    _lastOverview = ShowOverview;
                    _lastComments = showComments;
                    _lastPendingChart = pendingChart;
                    List<PreviewOption> tabs = new();
                    if (ShowOverview)
                    {
                        tabs.Add(new PreviewOption(-1, "详情", "详情"));
                    }
                    if (showComments)
                    {
                        tabs.Add(new PreviewOption(0, "评论", "评论"));
                    }
                    if (pendingChart)
                    {
                        tabs.Add(new PreviewOption(PendingChartSlot, "谱面", "谱面预览"));
                    }
                    if (difficulties is not null)
                    {
                        foreach (var difficulty in difficulties)
                        {
                            if (difficulty.Number is not (>= 1 and <= 7))
                            {
                                continue;
                            }
                            var nameIndex = difficulty.Number - 1;
                            var level = difficulty.Level?.Trim();
                            var levelSuffix = string.IsNullOrEmpty(level) ? string.Empty : $" {level}";
                            tabs.Add(new PreviewOption(difficulty.Number, ShortNames[nameIndex] + levelSuffix,
                                $"难度 {difficulty.Number} · {FullNames[nameIndex]}{levelSuffix}"));
                        }
                    }
                    ItemsSource = tabs;
                }
                SetCurrentValue(SelectedValueProperty, selectedValue);
            }
            finally
            {
                _synchronizing = false;
            }
        }

        private async void OnTabSelected(object? sender, SelectionChangedEventArgs args)
        {
            if (_synchronizing || _drawerPreview || !ReferenceEquals(args.Source, this) || SelectedValue is not int slot
                || _owner is not { IsSongDetailsExpanded: true } owner)
            {
                return;
            }
            _preferOverview = slot == -1;
            if (slot == PendingChartSlot)
            {
                await owner.OpenDefaultMajViewAsync();
            }
            else if (slot > 0)
            {
                await owner.SelectMajViewDifficultyAsync(slot);
            }
            else
            {
                owner.IsSongChartPreviewSelected = false;
            }
        }

        private sealed class PreviewOption(int slot, string label, string fullLabel) : SegmentedOption(slot, label)
        {
            public string FullLabel { get; } = fullLabel;
        }
    }
}
