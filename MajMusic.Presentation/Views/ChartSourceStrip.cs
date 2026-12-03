#nullable enable

using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.VisualTree;
using MajMusic.Presentation.ViewModels;

namespace MajMusic.Presentation.Views
{
    /// <summary>Follows the preview's current Simai line inside the mobile transport.</summary>
    public sealed class ChartSourceStrip : ChartSourceReader
    {
        private MainViewModel? _owner;

        /// <summary>Creates a one-line viewport with the reader's note selection and horizontal pan gestures.</summary>
        public ChartSourceStrip()
        {
            Height = 32;
            AutomationProperties.SetName(this, "谱面时序");
            NoteInvoked += (note, additive) => _owner?.SelectChartSourceNote(note, additive);
        }

        private protected override bool IsSingleLine => true;

        /// <inheritdoc />
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            Observe(IsVisible ? DataContext as MainViewModel : null);
        }

        /// <inheritdoc />
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            Observe(null);
            base.OnDetachedFromVisualTree(e);
        }

        /// <inheritdoc />
        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if ((change.Property == DataContextProperty || change.Property == IsVisibleProperty) && this.IsAttachedToVisualTree())
            {
                Observe(IsVisible ? DataContext as MainViewModel : null);
            }
        }

        private void Observe(MainViewModel? owner)
        {
            if (ReferenceEquals(_owner, owner))
            {
                return;
            }
            if (_owner is not null)
            {
                _owner.PropertyChanged -= OnOwnerChanged;
            }
            _owner = owner;
            if (owner is not null)
            {
                owner.PropertyChanged += OnOwnerChanged;
            }
            RefreshSource(owner);
            SetSelectedNotes(owner?.SelectedChartSourceNotes);
        }

        private void RefreshSource(MainViewModel? owner)
        {
            var cached = owner?.DrawerChartSource;
            var live = owner is { IsSongChartPreviewSelected: true, SelectedMajViewDifficulty: > 0, ChartSourceDocument: not null };
            var document = live ? owner!.ChartSourceDocument : cached?.Document;
            var level = live ? owner!.SelectedMajViewDifficulty : cached?.Difficulties.LastOrDefault()?.Number ?? 0;
            SetDocument(document);
            SetDifficulty(level);
            if (!live && document is not null)
            {
                var seconds = owner!.DrawerPreviewSession is not null ? owner.DrawerPreviewPosition :
                    MainViewModel.SamePreviewTrack(owner.SelectedTrack, owner.MusicTransportTrack) ? owner.PositionSeconds : 0;
                var (line, note) = document.GetActiveSourcePosition(level, seconds);
                SetCursor(line, note);
            }
            else
            {
                SetCursor(owner?.ChartSourceActiveLine, owner?.ChartSourceActiveNote);
            }
        }

        private void OnOwnerChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (sender is not MainViewModel owner)
            {
                return;
            }
            switch (e.PropertyName)
            {
                case nameof(MainViewModel.ChartSourceDocument):
                case nameof(MainViewModel.DrawerChartSource):
                case nameof(MainViewModel.DrawerPreviewSession):
                case nameof(MainViewModel.IsSongChartPreviewSelected):
                case nameof(MainViewModel.SelectedMajViewDifficulty):
                    RefreshSource(owner);
                    break;
                case nameof(MainViewModel.SelectedChartSourceNotes):
                    SetSelectedNotes(owner.SelectedChartSourceNotes);
                    break;
                case nameof(MainViewModel.ChartSourceActiveLine):
                case nameof(MainViewModel.ChartSourceActiveNote):
                    if (owner.IsSongChartPreviewSelected && owner.SelectedMajViewDifficulty > 0)
                    {
                        RefreshSource(owner);
                    }
                    break;
            }
        }
    }
}
