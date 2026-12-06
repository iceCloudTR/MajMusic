#nullable enable

using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using MajMusic.Core.Models;
using MajMusic.Presentation.Theme;
using MajMusic.Presentation.ViewModels;

namespace MajMusic.Presentation.Views
{
    public sealed partial class ResidentSongRowsPanel
    {
        private static readonly TimeSpan RapidIdleDelay = TimeSpan.FromMilliseconds(55);
        private DispatcherTimer? _rapidIdle;
        private long _lastRapidMovement;
        private bool _showRapidPlaceholders;
        private Size _lastMeasuredExtent;
        private RapidPlaceholderLayer? _rapidLayer;

        private bool UpdateRapidPlaceholders(Rect viewport)
        {
            if (ItemsControl is not BrowseCardListBox list || (!list.IsScrollbarDragging && !list.IsRecentTouchOffset(viewport.Top))
                || _rowHeight <= 0 || _viewport.Height <= 0 || _viewport.Size != viewport.Size)
            {
                RestoreRapidRows();
                return false;
            }

            var movement = Math.Abs(_viewport.Top - viewport.Top);
            // Keep live rows under ordinary touch tracking. Skip laying out unseen intermediate rows on a fast fling.
            var jumpThreshold = list.IsScrollbarDragging ? Math.Max(_rowHeight * .8, viewport.Height * .18) : 2 * _rowHeight;
            if (movement >= jumpThreshold)
            {
                _showRapidPlaceholders = true;
                _lastRapidMovement = Stopwatch.GetTimestamp();
                if (_rapidLayer is null)
                {
                    _rapidLayer = new RapidPlaceholderLayer(this);
                    Children.Insert(0, _rapidLayer);
                }
                _rapidIdle ??= new DispatcherTimer(TimeSpan.FromMilliseconds(18), DispatcherPriority.Background, OnRapidIdle);
                _rapidIdle.Start();
            }
            else if (movement > 0 && movement < jumpThreshold / 3)
            {
                RestoreRapidRows();
            }

            return _showRapidPlaceholders;
        }

        private void PositionRapidLayer()
        {
            if (_showRapidPlaceholders && _rapidLayer is { } layer)
            {
                // Keep the drawing surface inside the moving visible portion of the virtual extent.
                var slot = new Rect(0, _viewport.Top, Bounds.Width, _viewport.Height);
                layer.Measure(slot.Size);
                layer.Arrange(slot);
                layer.InvalidateVisual();
            }
        }

        private void OnRapidIdle(object? sender, EventArgs e)
        {
            if (Stopwatch.GetElapsedTime(_lastRapidMovement) >= RapidIdleDelay)
            {
                RestoreRapidRows();
            }
        }

        internal void RestoreRapidRows()
        {
            _rapidIdle?.Stop();
            if (_showRapidPlaceholders)
            {
                _showRapidPlaceholders = false;
                InvalidateMeasure();
                _rapidLayer?.InvalidateVisual();
            }
        }

        private void DrawRapidPlaceholders(DrawingContext context)
        {
            if (!_showRapidPlaceholders || ItemsControl is not BrowseCardListBox list)
            {
                return;
            }

            var panelBrush = this.TryFindResource("MusicPanelBrush", ActualThemeVariant, out var panel) ? panel as IBrush : null;
            var blockBrush = this.TryFindResource("MusicRaisedBrush", ActualThemeVariant, out var block) ? block as IBrush : null;
            var (first, end) = GetRange(MusicRowCount, _rowHeight);
            for (var index = first; index < end; index++)
            {
                if (_realized.ContainsKey(index) || Items[index] is not SongCardRow row)
                {
                    continue;
                }

                var cellWidth = Bounds.Width / Math.Max(1, row.Columns);
                var cardWidth = cellWidth - CardMargin;
                var cardHeight = _rowHeight - CardMargin;
                if (cardWidth <= 12 || cardHeight <= 12)
                {
                    continue;
                }
                var coverWidth = Math.Min(cardHeight, cardWidth * (list.CardLayout == SongCardLayout.Compact ? 1d / 3 : .5));
                var labelWidth = Math.Min(58, cardWidth - coverWidth - 12);
                var visibleColumns = Math.Min(row.Tracks.Count, row.Columns);
                for (var column = 0; column < visibleColumns; column++)
                {
                    var card = new Rect(column * cellWidth + CardMargin / 2,
                        index * _rowHeight - _viewport.Top + CardMargin / 2, cardWidth, cardHeight);
                    context.DrawRectangle(panelBrush, null, card, 12, 12);
                    context.DrawRectangle(blockBrush, null, new Rect(card.X + 3, card.Y + 3, coverWidth - 6, cardHeight - 6), 8, 8);
                    if (labelWidth > 0)
                    {
                        context.DrawRectangle(blockBrush, null, new Rect(card.X + coverWidth + 6, card.Y + 10, labelWidth, 6), 3, 3);
                    }
                }
            }
        }

        private sealed class RapidPlaceholderLayer : Control
        {
            private readonly ResidentSongRowsPanel _owner;

            internal RapidPlaceholderLayer(ResidentSongRowsPanel owner)
            {
                _owner = owner;
                IsHitTestVisible = false;
            }

            public override void Render(DrawingContext context) => _owner.DrawRapidPlaceholders(context);
        }
    }
}
