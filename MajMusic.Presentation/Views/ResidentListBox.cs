#nullable enable

using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Data;

namespace MajMusic.Presentation.Views
{
    /// <summary>Hosts native list selection over rows that can stay attached while their items change.</summary>
    public class ResidentListBox : ListBox
    {
        static ResidentListBox()
        {
            ItemsPanelProperty.OverrideDefaultValue<ResidentListBox>(new FuncTemplate<Panel?>(() => new ResidentSongRowsPanel()));
        }

        /// <summary>Gets or sets the fixed height of simple rows. The music browser measures its own rows.</summary>
        public double RowHeight { get; set; }

        /// <inheritdoc />
        protected override Type StyleKeyOverride => typeof(ListBox);

        /// <inheritdoc />
        protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey)
        {
            if (RowHeight > 0 && DisplayMemberBinding is null)
            {
                return new FixedRowContainer(RowHeight, ItemTemplate);
            }
            var container = base.CreateContainerForItemOverride(item, index, recycleKey);
            if (RowHeight > 0)
            {
                container.Height = RowHeight;
            }
            return container;
        }

        private sealed class FixedRowContainer : ListBoxItem
        {
            internal FixedRowContainer(double height, IDataTemplate? itemTemplate)
            {
                Height = height;
                var content = new ContentPresenter { ContentTemplate = itemTemplate };
                content[!ContentPresenter.ContentProperty] = new Binding(nameof(DataContext)) { Source = this };
                // Keep the presenter during the native generator's local content reset. Only its item changes.
                SetValue(ContentTemplateProperty, null, BindingPriority.Template);
                SetValue(ContentProperty, content, BindingPriority.Template);
            }

            protected override Type StyleKeyOverride => typeof(ListBoxItem);
        }

        /// <summary>Unparents a retired row when the ItemsPresenter replaces the whole panel.</summary>
        /// <param name="container">The former panel's pooled row.</param>
        internal void ReleaseLogicalRow(Control container) => LogicalChildren.Remove(container);
    }
}
