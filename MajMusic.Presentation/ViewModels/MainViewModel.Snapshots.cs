#nullable enable

using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace MajMusic.Presentation.ViewModels
{
    /// <summary>Publishes complete query and virtualized-row snapshots to the shared presentation.</summary>
    public sealed partial class MainViewModel
    {
        /// <summary>Updates a settings selector in place so unchanged rows keep their containers and selection.</summary>
        /// <typeparam name="T">The immutable choice displayed by the selector.</typeparam>
        /// <param name="rows">The choices already bound to the view.</param>
        /// <param name="choices">The complete new display order.</param>
        /// <param name="id">The stable identity of a choice.</param>
        /// <param name="equivalent">Tests the contents when two choices have the same identity.</param>
        private static void UpdateChoiceRows<T>(ObservableCollection<T> rows, IReadOnlyList<T> choices, Func<T, string?> id, Func<T, T, bool>? equivalent = null)
        {
            equivalent ??= EqualityComparer<T>.Default.Equals;
            for (var index = 0; index < choices.Count; index++)
            {
                var choice = choices[index];
                var key = id(choice);
                var existing = index;
                while (existing < rows.Count && id(rows[existing]) != key)
                {
                    existing++;
                }

                if (existing == rows.Count)
                {
                    rows.Insert(index, choice);
                    continue;
                }

                if (existing != index)
                {
                    rows.Move(existing, index);
                }
                if (!equivalent(rows[index], choice))
                {
                    rows[index] = choice;
                }
            }

            while (rows.Count > choices.Count)
            {
                rows.RemoveAt(rows.Count - 1);
            }
        }

        /// <summary>Publishes one complete library or card-row snapshot to bound controls.</summary>
        /// <typeparam name="T">The immutable item or stable row presentation.</typeparam>
        internal sealed class SnapshotCollection<T> : ObservableCollection<T>
        {
            /// <summary>Resizes an unchanged prefix with one range notification for its added or removed tail.</summary>
            /// <param name="items">The complete snapshot whose shared prefix already matches the current items.</param>
            public void ResizeMatchingPrefix(IReadOnlyList<T> items)
            {
                CheckReentrancy();
                var retained = Math.Min(Count, items.Count);
                if (Count > retained)
                {
                    var removed = new List<T>(Count - retained);
                    for (var index = retained; index < Count; index++)
                    {
                        removed.Add(Items[index]);
                    }
                    while (Items.Count > retained)
                    {
                        Items.RemoveAt(Items.Count - 1);
                    }
                    OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
                    OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
                    OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Remove, removed, retained));
                }
                else if (items.Count > retained)
                {
                    var added = new List<T>(items.Count - retained);
                    for (var index = retained; index < items.Count; index++)
                    {
                        Items.Add(items[index]);
                        added.Add(items[index]);
                    }
                    OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
                    OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
                    OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, added, retained));
                }
            }

            /// <summary>Replaces the underlying items and raises one reset after the snapshot is complete.</summary>
            /// <param name="items">The next complete snapshot in display order.</param>
            public void ReplaceAll(IReadOnlyList<T> items)
            {
                CheckReentrancy();
                Items.Clear();
                foreach (var item in items)
                {
                    Items.Add(item);
                }

                OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
                OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
                OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
            }
        }
    }
}
