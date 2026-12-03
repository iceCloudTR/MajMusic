#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace MajMusic.Presentation.Views
{
    /// <summary>Expands Arc select popups enough for their labels while respecting the current window.</summary>
    internal static class SelectPopupSurfaceSizing
    {
        /// <summary>Attaches a minimum popup width to a select control.</summary>
        /// <param name="picker">The select control whose popup should be widened.</param>
        /// <param name="minimumWidth">The preferred popup width in logical pixels.</param>
        public static void Attach(TKCode.Arc.Select picker, double minimumWidth)
        {
            picker.PropertyChanged += (_, change) =>
            {
                if (change.Property == TKCode.Arc.Select.IsOpenProperty && picker.IsOpen)
                {
                    ResizeWhenOpened(picker, minimumWidth);
                }
            };
        }

        /// <summary>Resizes the popup after Arc has created its separate visual surface.</summary>
        /// <param name="picker">The opened select control.</param>
        /// <param name="minimumWidth">The preferred popup width.</param>
        private static void ResizeWhenOpened(TKCode.Arc.Select picker, double minimumWidth)
        {
            Dispatcher.UIThread.Post(() =>
            {
                var surface = picker.GetVisualDescendants().OfType<TKCode.Arc.Primitives.ArcPopup>().FirstOrDefault()?.Surface as Border;
                if (surface is null)
                {
                    var popup = picker.GetVisualDescendants().OfType<Popup>().FirstOrDefault();
                    surface = popup?.Child as Border ?? popup?.Child?.GetVisualDescendants().OfType<Border>().FirstOrDefault();
                }

                if (surface is null)
                {
                    return;
                }

                var topLevel = TopLevel.GetTopLevel(picker);
                var width = topLevel?.ClientSize.Width ?? 0;
                var availableWidth = width > 0 ? Math.Max(picker.Bounds.Width, width - 24) : double.PositiveInfinity;
                surface.Width = Math.Min(Math.Max(surface.Bounds.Width, minimumWidth), availableWidth);
            }, DispatcherPriority.Loaded);
        }
    }
}
