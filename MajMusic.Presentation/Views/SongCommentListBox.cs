#nullable enable

using Avalonia.Controls;
using Avalonia.Data;
using MajMusic.Presentation.ViewModels;

namespace MajMusic.Presentation.Views
{
    /// <summary>Keeps the comment view and its action buttons when the virtualized list rebinds a container.</summary>
    public sealed class SongCommentListBox : ListBox
    {
        private static readonly object CommentRecycleKey = new();

        /// <inheritdoc />
        protected override Type StyleKeyOverride => typeof(ListBox);

        /// <inheritdoc />
        protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey)
        {
            if (item is SongCommentItemViewModel)
            {
                recycleKey = CommentRecycleKey;
                return true;
            }
            return base.NeedsContainerOverride(item, index, out recycleKey);
        }

        /// <inheritdoc />
        protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey)
        {
            if (!ReferenceEquals(recycleKey, CommentRecycleKey))
            {
                return base.CreateContainerForItemOverride(item, index, recycleKey);
            }

            var row = new SongCommentRow();
            row.Classes.Set("mobileActions", Classes.Contains("mobileActions"));
            var container = new ListBoxItem();
            // The list generator clears local content on recycle; the reusable view stays in place.
            container.SetValue(ContentControl.ContentProperty, row, BindingPriority.Template);
            return container;
        }

        /// <inheritdoc />
        protected override void ClearContainerForItemOverride(Control container)
        {
            if (container is ListBoxItem { Content: SongCommentRow })
            {
                container.DataContext = null;
            }
            base.ClearContainerForItemOverride(container);
        }
    }
}
