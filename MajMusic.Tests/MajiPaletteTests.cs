#nullable enable

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Styling;
using MajMusic.Core.Models;
using MajMusic.Presentation.Theme;
using TKCode.Arc;

namespace MajMusic.Tests
{
    internal static class MajiPaletteTests
    {
        internal static async Task RunAsync()
        {
            await using var ui = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestApplication));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await ui.Dispatch(() =>
            {
                var window = new Window();
                try
                {
                    window.Show();
                    MajMusicTheme.ApplyMaterial(SurfaceStyle.Maji);
                    foreach (var preference in new[] { AppearancePreference.Light, AppearancePreference.System, AppearancePreference.Dark })
                    {
                        MajMusicTheme.ApplyAppearance(preference);
                        AssertPalette(window);
                    }
                    MajMusicTheme.ApplyMaterial(SurfaceStyle.GaussianBlur);
                    TestAssert.Equal(Color.Parse("#141416"), Brush(window, "MusicCanvasBrush"),
                        "Switching the material must restore the original palette without changing the appearance.");
                    TestAssert.True(!Resource<bool>(window, "MusicIsMaji")
                        && Brush(window, "MusicMajiPaperStitchBrush").A == 0
                        && ArcThemeManager.Current!.State.Presets.Single(preset => preset.Slot == "MajMusic").Name == "MajMusic",
                        "Switching away from MAJI must replace its Arc preset and clear the inset outlines.");
                    return true;
                }
                finally
                {
                    window.Close();
                }
            }, timeout.Token);
        }

        private static void AssertPalette(Window window)
        {
            TestAssert.Equal(ThemeVariant.Light, window.ActualThemeVariant, "MAJI must use one fixed appearance.");
            TestAssert.Equal(Color.Parse("#FAFBFC"), Brush(window, "MusicCanvasBrush"), "MAJI must retain its near-white canvas.");
            TestAssert.Equal(Color.Parse("#FFFEFB"), Brush(window, "MusicPanelBrush"), "MAJI must supply the near-white card background.");
            TestAssert.Equal(Color.Parse("#4B5363"), Brush(window, "MusicTransportBodyBrush"), "The whole transport must use slate.");
            TestAssert.True(Resource<bool>(window, "MusicIsMaji") && !Resource<bool>(window, "MusicRefractsArtwork")
                && ArcThemeManager.Current!.State.Presets.Single(preset => preset.Slot == "MajMusic").Name == "MAJI",
                "MAJI must set its Arc controls and disable glass refraction together.");
            var shadow = Resource<BoxShadows>(window, "MusicPanelCardShadow");
            TestAssert.True(shadow.Count == 1 && shadow[0].Blur == 0,
                "MAJI card shadows must have a fixed edge and no runtime blur.");
            var panel = Brush(window, "MusicPanelBrush");
            var transport = Brush(window, "MusicTransportBodyBrush");
            TestAssert.True(Contrast(Brush(window, "MusicPanelCardBorderBrush"), panel) >= 1.3
                && Contrast(Brush(window, "MusicMajiPaperStitchBrush"), panel) >= 1.4
                && Contrast(Brush(window, "MusicMajiGraphiteStitchBrush"), transport) >= 2.5,
                "The paper and slate outlines must be distinguishable from their respective fills.");
            TestAssert.True(Contrast(Brush(window, "MusicTextBrush"), panel) >= 7
                && Contrast(Brush(window, "MusicMutedBrush"), panel) >= 4.5
                && Contrast(Brush(window, "MusicTransportInkBrush"), transport) >= 4.5
                && Contrast(Brush(window, "MusicPlayerSecondaryBrush"), transport) >= 4.5
                && Contrast(Brush(window, "MusicTransportPlayInkBrush"), Brush(window, "MusicTransportPlayFace")) >= 4.5,
                "MAJI text and controls must remain readable on paper and graphite surfaces.");
        }

        private static Color Brush(Control view, string key) => Resource<ISolidColorBrush>(view, key).Color;

        private static T Resource<T>(Control view, string key) =>
            view.TryFindResource(key, view.ActualThemeVariant, out var value) && value is T resource
                ? resource : throw new InvalidOperationException($"Unavailable MAJI resource: {key}.");

        private static double Contrast(Color first, Color second)
        {
            var a = Luminance(first);
            var b = Luminance(second);
            return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
        }

        private static double Luminance(Color color)
        {
            static double Linear(byte channel)
            {
                var value = channel / 255d;
                return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
            }

            return .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
        }
    }
}
