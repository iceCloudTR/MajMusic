#nullable enable

using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MajMusic.Core.Models;
using MajMusic.Presentation.ViewModels;

namespace MajMusic.Presentation.Views
{
    /// <summary>Keeps each virtualized music-row container's real card controls when native list recycling clears its item.</summary>
    public sealed class BrowseCardListBox : ResidentListBox
    {
        /// <summary>Identifies the density inherited by current and newly recycled music rows.</summary>
        public static readonly StyledProperty<SongCardLayout> CardLayoutProperty =
            AvaloniaProperty.Register<BrowseCardListBox, SongCardLayout>(nameof(CardLayout));
        /// <summary>Separates persistent song-row containers from ordinary pagination and other list items.</summary>
        private static readonly object SongRowRecycleKey = new();
        private readonly HashSet<SongCard> _deferredCards = new();
        private DispatcherTimer? _scrollIdle;
        private long _lastScroll;
        private long _lastTouchScroll;
        private double _touchScrollOffset;
        private int _touchScrollId;
        internal bool IsScrollbarDragging { get; private set; }
        internal bool IsRecentTouchOffset(double offset) => _lastTouchScroll != 0 && Math.Abs(_touchScrollOffset - offset) <= 1
            && Stopwatch.GetElapsedTime(_lastTouchScroll).TotalMilliseconds <= 50;

        /// <summary>Tracks native scrollbar drags separately from short wheel and touch motions.</summary>
        public BrowseCardListBox()
        {
            AddHandler(Thumb.DragStartedEvent, OnScrollbarDragStarted, RoutingStrategies.Bubble, handledEventsToo: true);
            AddHandler(Thumb.DragCompletedEvent, OnScrollbarDragCompleted, RoutingStrategies.Bubble, handledEventsToo: true);
            AddHandler(ScrollGestureEvent, OnContentScrolled, RoutingStrategies.Bubble, handledEventsToo: true);
            AddHandler(ScrollGestureEndedEvent, OnContentScrollEnded, RoutingStrategies.Bubble, handledEventsToo: true);
        }

        /// <summary>Gets or sets the shared proportions used by current and reused song cards.</summary>
        public SongCardLayout CardLayout
        {
            get => GetValue(CardLayoutProperty);
            set => SetValue(CardLayoutProperty, value);
        }

        internal static SongCardRowView? GetCardRow(Control container) => (container as SongRowContainer)?.Row;

        /// <summary>Postpones optional media work while the viewport is moving.</summary>
        internal void DeferScrollingResources()
        {
            _lastScroll = Stopwatch.GetTimestamp();
            _scrollIdle ??= new DispatcherTimer(TimeSpan.FromMilliseconds(20), DispatcherPriority.Background, ResumeCardLoads);
            _scrollIdle.Start();
        }

        internal bool TryDeferCard(SongCard card) => _scrollIdle?.IsEnabled == true && _deferredCards.Add(card);

        internal void CancelDeferredCard(SongCard card) => _deferredCards.Remove(card);

        private void OnContentScrolled(object? sender, ScrollGestureEventArgs args)
        {
            if (args.Handled && args.Delta.Y != 0 && !args.ShouldEndScrollGesture)
            {
                DeferScrollingResources();
                if (args.Source is ScrollContentPresenter presenter && ReferenceEquals(presenter.TemplatedParent, Scroll))
                {
                    // Track the offset already applied by this presenter, separately from programmatic jumps.
                    _lastTouchScroll = _lastScroll;
                    _touchScrollOffset = presenter.Offset.Y;
                    _touchScrollId = args.Id;
                }
            }
        }

        private void OnContentScrollEnded(object? sender, ScrollGestureEndedEventArgs args)
        {
            if (_lastTouchScroll == 0 || _touchScrollId != args.Id)
            {
                return;
            }
            _lastTouchScroll = 0;
            if (!IsScrollbarDragging)
            {
                (ItemsPanelRoot as ResidentSongRowsPanel)?.RestoreRapidRows();
            }
        }

        private void OnScrollbarDragStarted(object? sender, RoutedEventArgs args)
        {
            if (args.Source is Thumb { TemplatedParent: ScrollBar })
            {
                IsScrollbarDragging = true;
            }
        }

        private void OnScrollbarDragCompleted(object? sender, RoutedEventArgs args)
        {
            if (IsScrollbarDragging && args.Source is Thumb { TemplatedParent: ScrollBar })
            {
                IsScrollbarDragging = false;
                (ItemsPanelRoot as ResidentSongRowsPanel)?.RestoreRapidRows();
            }
        }

        private void ResumeCardLoads(object? sender, EventArgs args)
        {
            if (Stopwatch.GetElapsedTime(_lastScroll) < TimeSpan.FromMilliseconds(75))
            {
                return;
            }

            // Spread cold artwork and metadata across idle dispatcher turns.
            for (var count = 0; count < 3 && _deferredCards.Count > 0; count++)
            {
                var card = _deferredCards.First();
                _deferredCards.Remove(card);
                card.ResumeDeferredResources();
            }
            if (_deferredCards.Count == 0)
            {
                _scrollIdle?.Stop();
            }
        }

        /// <inheritdoc />
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            _scrollIdle?.Stop();
            _deferredCards.Clear();
            _lastTouchScroll = 0;
            IsScrollbarDragging = false;
            base.OnDetachedFromVisualTree(e);
        }

        /// <inheritdoc />
        protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey)
        {
            if (item is SongCardRow)
            {
                recycleKey = SongRowRecycleKey;
                return true;
            }
            return base.NeedsContainerOverride(item, index, out recycleKey);
        }

        /// <inheritdoc />
        protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey)
        {
            return ReferenceEquals(recycleKey, SongRowRecycleKey) ? new SongRowContainer()
                : base.CreateContainerForItemOverride(item, index, recycleKey);
        }

        /// <inheritdoc />
        protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
        {
            if (container is SongRowContainer music && item is SongCardRow row)
            {
                music.Row.Columns = row.Columns;
                music.Row.CardLayout = CardLayout;
                base.PrepareContainerForItemOverride(container, item, index);
                music.Row.IsBrowsingActive = IsVisible;
            }
            else
            {
                base.PrepareContainerForItemOverride(container, item, index);
            }
        }

        /// <inheritdoc />
        protected override void ClearContainerForItemOverride(Control container)
        {
            if (container is SongRowContainer music)
            {
                music.Row.IsBrowsingActive = false;
                music.DataContext = null;
            }
            // The base selection implementation must keep its own suppression guard while clearing IsSelected.
            base.ClearContainerForItemOverride(container);
        }

        /// <inheritdoc />
        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == CardLayoutProperty || change.Property == IsVisibleProperty)
            {
                foreach (var container in GetRealizedContainers())
                {
                    if (container is SongRowContainer music)
                    {
                        music.Row.CardLayout = CardLayout;
                        music.Row.IsBrowsingActive = IsVisible;
                    }
                }
            }
        }

        /// <summary>Retains exactly one row panel through the native generator's local Content clearing operation.</summary>
        private sealed class SongRowContainer : ListBoxItem
        {
            /// <summary>Installs fixed template-priority content while allowing the standard container lifecycle to run.</summary>
            public SongRowContainer()
            {
                Row = new SongCardRowView { IsBrowsingActive = false };
                // ItemsControl clears local Content during recycling. This lower-priority fixed child survives that clear.
                SetValue(ContentProperty, Row, BindingPriority.Template);
            }

            /// <summary>Gets the original lightweight panel and its bounded reusable song-control prefix.</summary>
            public SongCardRowView Row { get; }
            /// <inheritdoc />
            protected override Type StyleKeyOverride => typeof(ListBoxItem);
        }
    }
}
