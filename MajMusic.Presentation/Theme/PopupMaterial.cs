#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using TKCode.Arc.Primitives;

namespace MajMusic.Presentation.Theme
{
    /// <summary>Applies application brushes to Arc's lazily constructed select panel in its own popup root.</summary>
    public sealed class PopupMaterial : AvaloniaObject
    {
        /// <summary>Enables material projection on a popup owned by the music theme.</summary>
        public static readonly AttachedProperty<bool> FollowProperty = AvaloniaProperty.RegisterAttached<PopupMaterial, ArcPopup, bool>("Follow");
        private static readonly AttachedProperty<bool> InstalledProperty = AvaloniaProperty.RegisterAttached<PopupMaterial, Border, bool>("Installed");

        private static readonly AttachedProperty<GlassLighting?> LightOwnerProperty =
            AvaloniaProperty.RegisterAttached<PopupMaterial, ArcPopup, GlassLighting?>("LightOwner");

        static PopupMaterial()
        {
            FollowProperty.Changed.AddClassHandler<ArcPopup>((popup, change) =>
            {
                popup.Opened -= ApplySurface;
                popup.Closed -= ReleaseLight;
                if (change.NewValue is true)
                {
                    popup.Opened += ApplySurface;
                    popup.Closed += ReleaseLight;
                    if (popup.IsOpen)
                    {
                        ApplySurface(popup, EventArgs.Empty);
                    }
                }
                else
                {
                    ReleaseLight(popup, EventArgs.Empty);
                }
            });
        }

        private PopupMaterial() { }

        /// <summary>Gets whether the popup participates in the music material palette.</summary>
        public static bool GetFollow(ArcPopup popup) => popup.GetValue(FollowProperty);

        /// <summary>Sets whether the popup participates in the music material palette.</summary>
        public static void SetFollow(ArcPopup popup, bool value) => popup.SetValue(FollowProperty, value);

        private static void ApplySurface(object? sender, EventArgs args)
        {
            if (sender is not ArcPopup popup)
            {
                return;
            }
            if (popup.GetValue(LightOwnerProperty) is null && (GlassLighting.Find(popup.PlacementTarget) ?? GlassLighting.Find(popup)) is { } light)
            {
                popup.SetValue(LightOwnerProperty, light);
                light.OpenMenu(popup, popup.PlacementTarget);
            }
            if (popup.Surface is not Border { Name: "PART_Surface" } panel || panel.GetValue(InstalledProperty))
            {
                return;
            }
            // Arc binds these two brushes at template priority when constructing the list on first open.
            panel[!Border.BackgroundProperty] = new DynamicResourceExtension("MusicPopupBrush");
            panel[!Border.BorderBrushProperty] = new DynamicResourceExtension("MusicOpticalEdgeBrush");
            panel.SetValue(InstalledProperty, true);
        }

        private static void ReleaseLight(object? sender, EventArgs args)
        {
            if (sender is ArcPopup popup && popup.GetValue(LightOwnerProperty) is { } light)
            {
                popup.ClearValue(LightOwnerProperty);
                light.CloseMenu(popup);
            }
        }
    }
}
