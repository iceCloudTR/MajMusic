#nullable enable

using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using MajMusic.Core.Models;
using TKCode.Arc;
using TKCode.Arc.Localization;
using TKCode.Arc.Mobile;
using TKCode.Arc.Motion;

namespace MajMusic.Presentation.Theme
{
    /// <summary>Configures one Arc design system for desktop, mobile and deterministic rendering hosts.</summary>
    public static class MajMusicTheme
    {
        private static readonly ConditionalWeakTable<Application, MaterialResources> Materials = new();
        private const string PaletteSlot = "MajMusic";
        private static readonly Color MajiAccent = Color.FromRgb(83, 103, 114);

        /// <summary>Retains the music palette and consistent corner sizes across Arc controls.</summary>
        private static readonly ArcThemePreset Palette = ArcThemePreset.Create(PaletteSlot, palette => palette
            .Token("RadiusControl", "12")
            .Token("RadiusPanel", "12")
            .Token("RadiusSurface", "12")
            .Token("EdgeThickness", "1.25")
            .ForDark(dark => dark
                .Token("Background", "#141416").Token("Surface", "#1C1C1F")
                .Token("SurfaceRaised", "#27272C").Token("SurfaceMuted", "#242428")
                .Token("Border", "#36363D").Token("Foreground", "#F4F4F5")
                .Token("TextSecondary", "#A1A1AA").Token("TextMuted", "#92929C")
                .Token("Accent", "#8B8CF8").Token("AccentSubtle", "#2D2B48")
                .Token("AccentForeground", "#161625").Token("ControlOn", "#8B8CF8")
                .Token("ControlFill", "#8B8CF8").Token("ControlThumbOn", "#161625"))
            .ForLight(light => light
                .Token("Background", "#F5F5F7").Token("Surface", "#FFFFFF")
                .Token("SurfaceRaised", "#EEEEF1").Token("SurfaceMuted", "#F0F0F3")
                .Token("Border", "#DCDCE2").Token("Foreground", "#202024")
                .Token("TextSecondary", "#66666F").Token("TextMuted", "#72727C")
                .Token("Accent", "#5B5BD6").Token("AccentSubtle", "#EBEAFB")
                .Token("AccentForeground", "#FFFFFF").Token("ControlOn", "#5B5BD6")
                .Token("ControlFill", "#5B5BD6").Token("ControlThumbOn", "#FFFFFF")), PaletteSlot);

        /// <summary>Applies the same flat MAJI palette to Arc's forms, navigation and popup controls.</summary>
        private static readonly ArcThemePreset MajiPalette = ArcThemePreset.Create("MAJI", palette => palette
            .Token("RadiusControl", "14")
            .Token("RadiusPanel", "19")
            .Token("RadiusSurface", "19")
            .Token("EdgeThickness", "1")
            .Token("Background", "#FAFBFC").Token("Surface", "#FFFEFB")
            .Token("SurfaceRaised", "#E7EDF0").Token("SurfaceMuted", "#EFF2F4")
            .Token("Border", "#CDD5DB").Token("Foreground", "#303944")
            .Token("TextSecondary", "#56616A").Token("TextMuted", "#627079")
            .Token("Accent", "#4C6578").Token("AccentSubtle", "#E2EAF0")
            .Token("AccentForeground", "#FFFFFF").Token("ControlOn", "#4C6578")
            .Token("ControlFill", "#4C6578").Token("ControlThumbOn", "#FFFFFF"), PaletteSlot);

        /// <summary>Installs Arc's controls, mobile components, language resources and the shared music palette.</summary>
        /// <param name="builder">The Avalonia host being configured.</param>
        /// <param name="motion">The application motion policy; rendering checks can disable motion.</param>
        /// <param name="appearance">The initial dark, light or system preference for adaptive materials.</param>
        /// <param name="material">The material displayed before persisted preferences are loaded.</param>
        /// <returns>The configured Avalonia builder.</returns>
        public static AppBuilder UseMajMusicArc(this AppBuilder builder, ArcMotionLevel motion = ArcMotionLevel.Full,
            ArcAppearance appearance = ArcAppearance.Dark, SurfaceStyle material = SurfaceStyle.LiquidGlass)
        {
            return builder.UseArc(arc => arc.UseArcControls().UseArcMobile()
                .UseLanguages(LanguageTags.ZhCN, [LanguageTags.ZhCN, LanguageTags.EnUS])
                .WithTheme(theme =>
                {
                    theme.Appearance(ResolveAppearance(appearance, material)).MotionLevel(motion);
                    ApplyPalette(theme, material);
                }))
                .AfterSetup(_ => InstallSharedStyles(appearance, material));
        }

        /// <summary>Shares material brushes and scroll tracks with windows, mobile hosts and detached popups.</summary>
        private static void InstallSharedStyles(ArcAppearance appearance, SurfaceStyle material)
        {
            if (Application.Current is not { } application)
            {
                return;
            }

            Materials.GetValue(application, owner => new MaterialResources(owner, appearance, material));
            foreach (var name in new[] { "MusicMaterials", "ScrollGutterStyles" })
            {
                var source = new Uri($"avares://MajMusic.Presentation/Styles/{name}.axaml");
                if (!application.Styles.OfType<StyleInclude>().Any(style => style.Source == source))
                {
                    application.Styles.Add(new StyleInclude(source) { Source = source });
                }
            }
        }

        /// <summary>Switches optical resources for the whole application, including detached popup roots.</summary>
        /// <param name="material">The chosen elevated surface style.</param>
        public static void ApplyMaterial(SurfaceStyle material) => ApplyPreferences(null, material);

        /// <summary>Remembers the requested appearance for materials that adapt to light or dark mode.</summary>
        /// <param name="appearance">The saved or newly selected preference.</param>
        public static void ApplyAppearance(AppearancePreference appearance) => ApplyPreferences(appearance, null);

        /// <summary>Updates the material and its effective appearance in the same UI turn.</summary>
        /// <param name="appearance">The adaptive appearance, or null to keep the previous preference.</param>
        /// <param name="material">The selected material, or null to keep the previous preference.</param>
        public static void ApplyPreferences(AppearancePreference? appearance, SurfaceStyle? material)
        {
            if (Application.Current is not { } application || !Materials.TryGetValue(application, out var resources))
            {
                return;
            }

            if (appearance is { } requested)
            {
                resources.Appearance = requested switch
                {
                    AppearancePreference.Light => ArcAppearance.Light,
                    AppearancePreference.System => ArcAppearance.System,
                    _ => ArcAppearance.Dark
                };
            }
            if (material is { } selected)
            {
                resources.Select(selected);
            }

            var effective = ResolveAppearance(resources.Appearance, resources.Material);
            var preset = resources.Material == SurfaceStyle.Maji ? MajiPalette : Palette;
            if (ArcThemeManager.Current is { } theme
                && (theme.State.Appearance != effective || !theme.State.Presets.Contains(preset)))
            {
                theme.Apply(builder =>
                {
                    builder.Appearance(effective);
                    ApplyPalette(builder, resources.Material);
                });
            }
        }

        private static ArcAppearance ResolveAppearance(ArcAppearance appearance, SurfaceStyle material) =>
            material == SurfaceStyle.Maji ? ArcAppearance.Light : appearance;

        private static void ApplyPalette(ArcThemeBuilder builder, SurfaceStyle material)
        {
            if (material == SurfaceStyle.Maji)
            {
                builder.Preset(MajiPalette).Accent(MajiAccent);
            }
            else
            {
                builder.Preset(Palette).Accent(ArcAccentPreset.Violet);
            }
        }

        /// <summary>Retains the user's adaptive appearance and swaps one material dictionary.</summary>
        private sealed class MaterialResources
        {
            private readonly Application _owner;
            private readonly ResourceInclude _liquid = Include("LiquidGlass");
            private readonly ResourceInclude _frost = Include("GaussianBlur");
            private readonly ResourceInclude _maji = Include("Maji");
            private ResourceInclude _active;

            public MaterialResources(Application owner, ArcAppearance appearance, SurfaceStyle material)
            {
                _owner = owner;
                Appearance = appearance;
                Material = material;
                _active = GetDictionary(material);
                owner.Resources.MergedDictionaries.Add(_active);
            }

            public ArcAppearance Appearance { get; set; }
            public SurfaceStyle Material { get; private set; }

            public void Select(SurfaceStyle material)
            {
                Material = material;
                var next = GetDictionary(material);
                if (ReferenceEquals(_active, next))
                {
                    return;
                }
                var layers = _owner.Resources.MergedDictionaries;
                var index = layers.IndexOf(_active);
                _active = next;
                layers[index] = next;
            }

            private ResourceInclude GetDictionary(SurfaceStyle material) => material switch
            {
                SurfaceStyle.GaussianBlur => _frost,
                SurfaceStyle.Maji => _maji,
                _ => _liquid
            };

            private static ResourceInclude Include(string name)
            {
                var source = new Uri($"avares://MajMusic.Presentation/Styles/{name}.axaml");
                return new ResourceInclude(source) { Source = source };
            }
        }
    }
}
