#nullable enable

using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using MajMusic.Presentation.ViewModels;
using ArcButton = TKCode.Arc.Button;
using ArcSlider = TKCode.Arc.Slider;

namespace MajMusic.Presentation.Views
{
    /// <summary>Provides the speed values shared by the inline popup and the fullscreen practice controls.</summary>
    internal static class ChartSpeedPresets
    {
        /// <summary>Gets the compact playback multipliers offered without opening settings.</summary>
        internal static readonly double[] Values = [0.5, 0.75, 0.9, 1, 1.1];

        /// <summary>Formats one playback multiplier for the compact practice controls.</summary>
        /// <param name="value">The playback multiplier.</param>
        /// <returns>The localized-independent compact label.</returns>
        internal static string Format(double value) => value.ToString("0.##", CultureInfo.InvariantCulture) + "×";
    }

    /// <summary>Displays the compact speed presets in the same animated surface style as practice settings.</summary>
    internal sealed class ChartSpeedPicker : Grid
    {
        /// <summary>Creates a speed picker for one practice owner.</summary>
        /// <param name="owner">The chart practice owner.</param>
        /// <param name="close">Closes the containing popup.</param>
        public ChartSpeedPicker(MainViewModel owner, Action close)
        {
            this[!TextElement.ForegroundProperty] = new DynamicResourceExtension("MusicTextBrush");
            Width = 250;
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto");
            var badge = new TextBlock { Text = ChartSpeedPresets.Format(owner.ChartOptions.Speed), FontSize = 11, FontWeight = FontWeight.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            badge[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("MusicTextBrush");
            Children.Add(PracticePopoverChrome.CreateHeading("播放速度", badge));

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
            foreach (var value in ChartSpeedPresets.Values)
            {
                var selected = Math.Abs(owner.ChartOptions.Speed - value) < 0.0001;
                var button = new ArcButton { Content = ChartSpeedPresets.Format(value), MinWidth = 44, MinHeight = 34,
                    Padding = new Thickness(5, 2), Variant = TKCode.Arc.ButtonVariant.Ghost };
                if (selected)
                {
                    PracticePopoverChrome.SetAccentAction(button);
                }
                else
                {
                    button[!ArcButton.ForegroundProperty] = new DynamicResourceExtension("MusicMutedBrush");
                }
                AutomationProperties.SetName(button, "播放速度 " + ChartSpeedPresets.Format(value));

                button.Click += async (_, _) => await ApplyAsync(button, value);
                buttons.Children.Add(button);
            }

            Grid.SetRow(buttons, 1);
            Children.Add(buttons);

            var customTitle = new TextBlock { Text = "自定义速度", FontSize = 12, FontWeight = FontWeight.SemiBold,
                Margin = new Thickness(0, 10, 0, 4) };
            Grid.SetRow(customTitle, 2);
            Children.Add(customTitle);

            var slider = new ArcSlider { Minimum = 0.1, Maximum = 2, SmallChange = 0.05, IsValueVisible = false,
                ThumbDiameter = 14, TrackThickness = 3, MinHeight = 36, Value = Math.Clamp(owner.ChartOptions.Speed, 0.1, 2) };
            AutomationProperties.SetName(slider, "自定义播放速度");
            var customValueText = new TextBlock { Text = ChartSpeedPresets.Format(slider.Value), FontSize = 12, FontWeight = FontWeight.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var valueChip = PracticePopoverChrome.CreateReadout(customValueText);
            slider.ValueChanged += (_, args) => customValueText.Text = ChartSpeedPresets.Format(args.NewValue);

            var sliderRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,54"), ColumnSpacing = 8,
                Children = { slider, valueChip } };
            Grid.SetColumn(valueChip, 1);
            Grid.SetRow(sliderRow, 3);
            Children.Add(sliderRow);

            var apply = new ArcButton { Content = "应用", MinHeight = 34, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 6, 0, 0) };
            PracticePopoverChrome.SetAccentAction(apply);
            AutomationProperties.SetName(apply, "应用自定义播放速度");
            apply.Click += async (_, _) =>
            {
                var custom = Math.Clamp(Math.Round(slider.Value / 0.05, MidpointRounding.AwayFromZero) * 0.05, 0.1, 2);
                await ApplyAsync(apply, custom);
            };

            async Task ApplyAsync(ArcButton button, double value)
            {
                button.IsEnabled = false;
                try
                {
                    if (await owner.TrySetChartSpeedAsync(value))
                    {
                        close();
                    }
                }
                finally
                {
                    button.IsEnabled = true;
                }
            }
            Grid.SetRow(apply, 4);
            Children.Add(apply);
        }
    }
}
