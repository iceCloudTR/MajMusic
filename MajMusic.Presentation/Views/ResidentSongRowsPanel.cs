#nullable enable

using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Generators;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;
using MajMusic.Core.Models;
using MajMusic.Presentation.Theme;
using MajMusic.Presentation.ViewModels;

namespace MajMusic.Presentation.Views
{
    /// <summary>Virtualizes equal-height rows while retaining reusable controls in the styled tree.</summary>
    public sealed partial class ResidentSongRowsPanel : VirtualizingPanel
    {
        private const double CardMargin = 12;
        // RecommendationPagination has a 44-DIP control, 20-DIP outer margin and 16-DIP padding.
        private static readonly double EstimatedFooterHeight = 44 + 20 + 16 + MusicGeometry.OutlineWidth * 2;
        private readonly List<RowSlot> _pool = new();
        private readonly Dictionary<int, RowSlot> _realized = new();
        private Rect _viewport;
        private int _first;
        private int _end;
        private double _rowHeight;
        private double _footerHeight;
        private IScrollAnchorProvider? _anchorProvider;
        private bool _inLayout;

        /// <summary>Tracks the native scroll presenter's physical viewport.</summary>
        public ResidentSongRowsPanel()
        {
            EffectiveViewportChanged += OnEffectiveViewportChanged;
        }

        private int MusicRowCount => Items.Count - (HasFooter ? 1 : 0);
        private bool HasFooter => Items.Count > 0 && Items[^1] is RecommendationFooterRow;

        /// <inheritdoc />
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _anchorProvider = this.FindAncestorOfType<IScrollAnchorProvider>();
        }

        /// <inheritdoc />
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            RestoreRapidRows();
            foreach (var slot in _realized.Values)
            {
                _anchorProvider?.UnregisterAnchorCandidate(slot.Control);
            }
            _anchorProvider = null;
            base.OnDetachedFromVisualTree(e);
        }

        /// <inheritdoc />
        protected override Size MeasureOverride(Size availableSize)
        {
            if (ItemContainerGenerator is not { } generator)
            {
                return default;
            }

            _inLayout = true;
            try
            {
                var count = MusicRowCount;
                var fixedHeight = (ItemsControl as ResidentListBox)?.RowHeight ?? 0;
                var layout = (ItemsControl as BrowseCardListBox)?.CardLayout ?? SongCardLayout.Loose;
                var width = fixedHeight > 0
                    ? double.IsFinite(availableSize.Width) ? availableSize.Width : Bounds.Width
                    : SongCardGeometry.GetMeasureWidth(availableSize.Width, Bounds.Width, layout);
                if (_showRapidPlaceholders && width == _lastMeasuredExtent.Width)
                {
                    return _lastMeasuredExtent;
                }
                RestoreRapidRows();
                var constraint = new Size(width, double.PositiveInfinity);
                if (fixedHeight > 0)
                {
                    _rowHeight = fixedHeight;
                }
                else if (count > 0)
                {
                    var columns = Math.Max(1, (Items[0] as SongCardRow)?.Columns ?? 1);
                    var estimate = SongCardGeometry.GetHeight(Math.Max(0, width / columns - CardMargin), layout) + CardMargin;
                    var sampleIndex = Math.Min(count - 1, GetRange(count, _rowHeight > 0 ? _rowHeight : estimate).First);
                    var sample = ContainerFromIndex(sampleIndex) ?? _pool.FirstOrDefault(slot => slot.Index >= 0 && !slot.Footer)?.Control;
                    if (sample is null)
                    {
                        sample = Realize(generator, sampleIndex, footer: false).Control;
                    }
                    sample.Measure(constraint);
                    _rowHeight = sample.DesiredSize.Height > 0 ? sample.DesiredSize.Height : estimate;
                }
                else
                {
                    _rowHeight = 0;
                }

                (_first, _end) = GetRange(count, _rowHeight);
                var nextMissing = _first;
                foreach (var slot in _pool)
                {
                    if (slot.Index >= 0 && !slot.Footer && (slot.Index < _first || slot.Index >= _end) && !slot.Control.IsKeyboardFocusWithin)
                    {
                        while (nextMissing < _end && _realized.ContainsKey(nextMissing))
                        {
                            nextMissing++;
                        }
                        if (nextMissing < _end)
                        {
                            Rebind(generator, slot, nextMissing++);
                        }
                        else
                        {
                            Clear(generator, slot);
                        }
                    }
                }
                for (var index = _first; index < _end; index++)
                {
                    Realize(generator, index, footer: false).Control.Measure(constraint);
                }
                if (HasFooter)
                {
                    if (_footerHeight <= 0)
                    {
                        _footerHeight = EstimatedFooterHeight;
                    }
                    if (_viewport.Bottom > count * _rowHeight)
                    {
                        var footer = Realize(generator, count, footer: true).Control;
                        footer.Measure(constraint);
                        _footerHeight = footer.DesiredSize.Height;
                    }
                    else if (_realized.GetValueOrDefault(count) is { } footer && !footer.Control.IsKeyboardFocusWithin)
                    {
                        Clear(generator, footer);
                    }
                }
                else
                {
                    _footerHeight = 0;
                }

                // Keep adjacent fractional offsets and one focused offscreen row within a bounded pool.
                var viewportHeight = double.IsFinite(_viewport.Height) ? _viewport.Height : 0;
                var capacity = _rowHeight > 0 ? Math.Min(count, (int)Math.Ceiling(viewportHeight / _rowHeight) + 2) : 0;
                TrimPool(capacity);
                return _lastMeasuredExtent = new Size(width, _rowHeight * count + _footerHeight);
            }
            finally
            {
                _inLayout = false;
            }
        }

        /// <inheritdoc />
        protected override Size ArrangeOverride(Size finalSize)
        {
            _inLayout = true;
            try
            {
                PositionRapidLayer();
                foreach (var slot in _realized.Values)
                {
                    var rect = new Rect(0, slot.Index * _rowHeight, finalSize.Width, slot.Footer ? _footerHeight : _rowHeight);
                    slot.Control.Arrange(rect);
                    if (_viewport.Intersects(rect))
                    {
                        _anchorProvider?.RegisterAnchorCandidate(slot.Control);
                    }
                    else
                    {
                        _anchorProvider?.UnregisterAnchorCandidate(slot.Control);
                    }
                }
                return finalSize;
            }
            finally
            {
                _inLayout = false;
            }
        }

        /// <inheritdoc />
        protected override Control? ContainerFromIndex(int index) => _realized.GetValueOrDefault(index)?.Control;

        /// <inheritdoc />
        protected override int IndexFromContainer(Control container)
        {
            foreach (var slot in _pool)
            {
                if (ReferenceEquals(slot.Control, container))
                {
                    return slot.Index;
                }
            }
            return -1;
        }

        /// <inheritdoc />
        protected override IEnumerable<Control> GetRealizedContainers() =>
            _realized.OrderBy(pair => pair.Key).Select(pair => pair.Value.Control);

        /// <inheritdoc />
        protected override Control? ScrollIntoView(int index)
        {
            if (_inLayout || index < 0 || index >= Items.Count || !IsEffectivelyVisible || this.FindAncestorOfType<ScrollViewer>() is not { } scroll)
            {
                return null;
            }

            RestoreRapidRows();
            UpdateLayout();
            var top = index * _rowHeight;
            var bottom = top + (index < MusicRowCount ? _rowHeight : _footerHeight);
            var offset = scroll.Offset.Y;
            if (top < offset || bottom > offset + scroll.Viewport.Height)
            {
                scroll.Offset = new Vector(scroll.Offset.X, top < offset ? top : Math.Max(0, bottom - scroll.Viewport.Height));
                UpdateLayout();
            }
            return ContainerFromIndex(index);
        }

        /// <inheritdoc />
        protected override IInputElement? GetControl(NavigationDirection direction, IInputElement? from, bool wrap)
        {
            var index = from is Control control ? IndexFromContainer(control) : -1;
            var next = direction switch
            {
                NavigationDirection.First => 0,
                NavigationDirection.Last => Items.Count - 1,
                NavigationDirection.Next or NavigationDirection.Down when index >= 0 => index + 1,
                NavigationDirection.Previous or NavigationDirection.Up when index >= 0 => index - 1,
                _ => index
            };
            if (wrap && next != index && Items.Count > 0)
            {
                next = next < 0 ? Items.Count - 1 : next >= Items.Count ? 0 : next;
            }
            return next == index ? from : ScrollIntoView(next);
        }

        /// <inheritdoc />
        protected override void OnItemsChanged(IReadOnlyList<object?> items, NotifyCollectionChangedEventArgs e)
        {
            RestoreRapidRows();
            if (ItemContainerGenerator is not { } generator)
            {
                return;
            }

            // Rebuild the index map before notifying selection, keeping unchanged item owners alive.
            _realized.Clear();
            var shifted = new List<(RowSlot Slot, int Previous)>();
            foreach (var slot in _pool)
            {
                var previous = slot.Index;
                if (previous < 0)
                {
                    continue;
                }
                var next = ShiftIndex(previous, e);
                if (next < 0 || next >= items.Count || !ReferenceEquals(items[next], slot.Item))
                {
                    Clear(generator, slot);
                    continue;
                }
                slot.Index = next;
                _realized[next] = slot;
                if (previous != next)
                {
                    shifted.Add((slot, previous));
                }
            }
            foreach (var (slot, previous) in shifted)
            {
                generator.ItemContainerIndexChanged(slot.Control, previous, slot.Index);
            }
            InvalidateMeasure();
        }

        /// <inheritdoc />
        protected override void OnItemsControlChanged(ItemsControl? oldValue)
        {
            RestoreRapidRows();
            if (_rapidLayer is { } layer)
            {
                Children.Remove(layer);
                _rapidLayer = null;
            }
            base.OnItemsControlChanged(oldValue);
            _realized.Clear();
            if (oldValue is not null)
            {
                foreach (var slot in _pool)
                {
                    Clear(oldValue.ItemContainerGenerator, slot);
                    // VirtualizingPanel.Detach clears the visual collection after dropping its owner reference.
                    (oldValue as ResidentListBox)?.ReleaseLogicalRow(slot.Control);
                }
            }
            _pool.Clear();
            _viewport = default;
            _first = _end = 0;
            _rowHeight = _footerHeight = 0;
            _lastMeasuredExtent = default;
        }

        private void OnEffectiveViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
        {
            var viewport = e.EffectiveViewport;
            if (viewport.Width <= 0 || !double.IsFinite(viewport.Height))
            {
                return;
            }
            if (_viewport.Height > 0 && Math.Abs(viewport.Top - _viewport.Top) >= 8 && ItemsControl is BrowseCardListBox cards)
            {
                cards.DeferScrollingResources();
            }
            var placeholders = UpdateRapidPlaceholders(viewport);
            _viewport = viewport;
            if (placeholders)
            {
                PositionRapidLayer();
                return;
            }
            var count = MusicRowCount;
            var footer = HasFooter ? _realized.GetValueOrDefault(count) : null;
            var changeFooter = HasFooter && (viewport.Bottom > count * _rowHeight) != (footer is not null)
                && footer?.Control.IsKeyboardFocusWithin != true;
            if (changeFooter || GetRange(count, _rowHeight) != (_first, _end))
            {
                InvalidateMeasure();
            }
        }

        private (int First, int End) GetRange(int count, double height)
        {
            if (count == 0)
            {
                return default;
            }
            if (height <= 0 || _viewport.Height <= 0)
            {
                return (0, 1);
            }
            var first = Math.Clamp((int)Math.Floor(_viewport.Top / height), 0, count - 1);
            var end = Math.Clamp((int)Math.Ceiling(_viewport.Bottom / height), first + 1, count);
            return (first, end);
        }

        private RowSlot Realize(ItemContainerGenerator generator, int index, bool footer)
        {
            if (_realized.TryGetValue(index, out var existing))
            {
                return existing;
            }

            var slot = _pool.Find(entry => entry.Index < 0 && entry.Footer == footer);
            if (slot is not null)
            {
                Bind(generator, slot, index, attach: false);
                return slot;
            }

            var item = Items[index];
            generator.NeedsContainer(item, index, out var key);
            slot = new RowSlot(generator.CreateContainer(item, index, key), footer);
            _pool.Add(slot);
            Bind(generator, slot, index, attach: true);
            return slot;
        }

        private void Bind(ItemContainerGenerator generator, RowSlot slot, int index, bool attach)
        {
            var item = Items[index];
            slot.Index = index;
            slot.Item = item;
            _realized[index] = slot;
            slot.Control.SetCurrentValue(IsVisibleProperty, true);
            generator.PrepareItemContainer(slot.Control, item, index);
            if (attach)
            {
                AddInternalChild(slot.Control);
            }
            generator.ItemContainerPrepared(slot.Control, item, index);
        }

        private void Rebind(ItemContainerGenerator generator, RowSlot slot, int index)
        {
            var row = BrowseCardListBox.GetCardRow(slot.Control);
            row?.BeginRebind();
            try
            {
                // Keep the generator's selection lifecycle, but publish only the final card bindings.
                Clear(generator, slot, hide: false);
                Bind(generator, slot, index, attach: false);
            }
            finally
            {
                row?.EndRebind();
            }
        }

        private void Clear(ItemContainerGenerator generator, RowSlot slot, bool hide = true)
        {
            if (slot.Index < 0)
            {
                return;
            }
            _anchorProvider?.UnregisterAnchorCandidate(slot.Control);
            if (_realized.TryGetValue(slot.Index, out var indexed) && ReferenceEquals(indexed, slot))
            {
                _realized.Remove(slot.Index);
            }
            slot.Index = -1;
            slot.Item = null;
            generator.ClearItemContainer(slot.Control);
            if (hide)
            {
                slot.Control.SetCurrentValue(IsVisibleProperty, false);
            }
        }

        private void TrimPool(int capacity)
        {
            var musicCount = _pool.Count - (_pool.Exists(slot => slot.Footer) ? 1 : 0);
            for (var index = _pool.Count - 1; index >= 0; index--)
            {
                var slot = _pool[index];
                if (slot.Index >= 0 || (slot.Footer ? HasFooter : musicCount <= capacity))
                {
                    continue;
                }
                RemoveInternalChild(slot.Control);
                _pool.RemoveAt(index);
                if (!slot.Footer)
                {
                    musicCount--;
                }
            }
        }

        private static int ShiftIndex(int index, NotifyCollectionChangedEventArgs e)
        {
            var oldStart = e.OldStartingIndex;
            var newStart = e.NewStartingIndex;
            var oldCount = e.OldItems?.Count ?? 0;
            var newCount = e.NewItems?.Count ?? 0;
            if (e.Action == NotifyCollectionChangedAction.Reset)
            {
                return -1;
            }
            if (e.Action == NotifyCollectionChangedAction.Add && newStart >= 0 && index >= newStart)
            {
                return index + newCount;
            }
            if (e.Action == NotifyCollectionChangedAction.Remove && oldStart >= 0 && index >= oldStart)
            {
                return index < oldStart + oldCount ? -1 : index - oldCount;
            }
            if (e.Action == NotifyCollectionChangedAction.Replace && oldStart >= 0 && index >= oldStart + oldCount)
            {
                return index + newCount - oldCount;
            }
            if (e.Action == NotifyCollectionChangedAction.Move && oldStart >= 0 && newStart >= 0)
            {
                if (index >= oldStart && index < oldStart + oldCount)
                {
                    return newStart + index - oldStart;
                }
                if (index >= Math.Min(oldStart, newStart) && index < Math.Max(oldStart, newStart) + oldCount)
                {
                    return index + (oldStart < newStart ? -oldCount : oldCount);
                }
            }
            return index;
        }

        private sealed class RowSlot(Control control, bool footer)
        {
            internal Control Control { get; } = control;
            internal bool Footer { get; } = footer;
            internal int Index { get; set; } = -1;
            internal object? Item { get; set; }
        }
    }
}
