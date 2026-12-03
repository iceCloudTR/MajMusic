#nullable enable

using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Markup.Xaml.MarkupExtensions;
using TKCode.Arc;
using TKCode.Arc.Primitives;

namespace MajMusic.Presentation.Views
{
    /// <summary>Styles Arc's moving selection as a raised marker using the current control material.</summary>
    public class MusicSegmentedControl : SegmentedControl
    {
        /// <inheritdoc />
        protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
        {
            base.OnApplyTemplate(e);
            // Arc assigns local resources to this template part. Rebind them once per template so an open window follows theme changes.
            if (e.NameScope.Find<GlidingIndicator>(SelectionPart) is { } lens)
            {
                lens[!GlidingIndicator.FillProperty] = new DynamicResourceExtension("MusicSelectionFace");
                lens[!GlidingIndicator.StrokeProperty] = new DynamicResourceExtension("MusicRimLeading");
                lens.StrokeThickness = 1;
                lens.BoxShadow = default;
            }
        }
    }
}
