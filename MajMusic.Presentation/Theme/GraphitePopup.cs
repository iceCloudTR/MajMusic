#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using TKCode.Arc.Primitives;

namespace MajMusic.Presentation.Theme
{
    /// <summary>Applies the dark MAJI card finish to selected floating controls only.</summary>
    internal static class GraphitePopup
    {
        private static readonly Uri Palette = new("avares://MajMusic.Presentation/Styles/MajiGraphite.axaml");
        private static readonly IBrush Track = new ImmutableSolidColorBrush(Color.Parse("#8591A2"));
        private static readonly IBrush Ink = new ImmutableSolidColorBrush(Color.Parse("#F7F3E8"));
        private static readonly IBrush Accent = new ImmutableSolidColorBrush(Color.Parse("#D2E0EB"));
        private static readonly IBrush OnAccent = new ImmutableSolidColorBrush(Color.Parse("#303944"));
        private static readonly IBrush Checked = new ImmutableSolidColorBrush(Color.Parse("#5E7693"));
        private static readonly IBrush Stitch = new ImmutableSolidColorBrush(Color.Parse("#9EA9B5"));

        /// <summary>Styles a specific menu without changing other context menus.</summary>
        internal static void Apply(MenuSurface menu)
        {
            InstallPalette(menu);
            menu[!TemplatedControl.BackgroundProperty] = new DynamicResourceExtension("MusicPanelBrush");
            menu[!TemplatedControl.BorderBrushProperty] = new DynamicResourceExtension("MusicPanelCardBorderBrush");
            menu[!TemplatedControl.ForegroundProperty] = new DynamicResourceExtension("MusicTextBrush");
            menu.TemplateApplied += (_, args) =>
            {
                if (args.NameScope.Find<GlidingIndicator>("PART_Highlight") is { } highlight)
                {
                    highlight[!GlidingIndicator.FillProperty] = new DynamicResourceExtension("MusicSelectionBrush");
                    highlight[!GlidingIndicator.StrokeProperty] = new DynamicResourceExtension("MusicPanelCardBorderBrush");
                }
                if (args.NameScope.Find<Border>("PART_Frame") is { } frame)
                {
                    AdornerLayer.SetAdorner(frame, new InsetOutlineBorder
                    {
                        CornerRadius = menu.CornerRadius,
                        InsetOutlineBrush = Stitch,
                        IsHitTestVisible = false
                    });
                }
            };
        }

        /// <summary>Mounts the practice controls in an opaque dark card inside Arc's floating host.</summary>
        internal static void Apply(Popover popover, Control content)
        {
            var frame = new InsetOutlineBorder
            {
                Padding = new Thickness(12),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Child = content
            };
            frame[!Border.BackgroundProperty] = new DynamicResourceExtension("MusicPanelBrush");
            frame[!Border.BorderBrushProperty] = new DynamicResourceExtension("MusicPanelCardBorderBrush");
            frame[!InsetOutlineBorder.InsetOutlineBrushProperty] = new DynamicResourceExtension("MusicMajiPaperStitchBrush");
            var scope = new ThemeVariantScope { RequestedThemeVariant = ThemeVariant.Dark, Child = frame };
            InstallPalette(scope);
            popover.Content = scope;
            popover.Opened += (_, _) =>
            {
                if (popover.Surface is { } surface)
                {
                    surface.Background = Brushes.Transparent;
                    surface.BorderThickness = default;
                    surface.Padding = default;
                }
            };
        }

        private static void InstallPalette(Control surface)
        {
            surface.Resources.MergedDictionaries.Add(new ResourceInclude(Palette) { Source = Palette });
            surface.Resources["MusicLineBrush"] = Track;
            surface.Resources[ArcDesignTokenKind.Accent] = Accent;
            surface.Resources[ArcDesignTokenKind.AccentForeground] = OnAccent;
            surface.Resources[ArcDesignTokenKind.ControlOn] = Checked;
            surface.Resources[ArcDesignTokenKind.ControlThumbOn] = OnAccent;
            surface.Resources[ArcDesignTokenKind.ControlTrack] = Track;
            surface.Resources[ArcDesignTokenKind.ControlFill] = Ink;
        }
    }
}
