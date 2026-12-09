#nullable enable

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using MajMusic.Core.Models;
using MajMusic.Presentation.ViewModels;
using ArcButton = TKCode.Arc.Button;
using ArcCheckbox = TKCode.Arc.Checkbox;
using ArcSlider = TKCode.Arc.Slider;
using GlyphPath = Avalonia.Controls.Shapes.Path;

namespace MajMusic.Presentation.Views
{
    /// <summary>Interactive contents of the settings popover. Edits remain a draft until saved.</summary>
    internal sealed class ChartPracticeDialog : Grid
    {
        /// <summary>Opens a draft of the display and sound settings for the current practice session.</summary>
        /// <param name="owner">The model that supplies and saves settings.</param>
        /// <param name="close">Closes the surrounding popover.</param>
        /// <param name="hideVerticalScrollBar">Whether the popover belongs to the portrait shell.</param>
        public ChartPracticeDialog(MainViewModel owner, Action close, bool hideVerticalScrollBar)
        {
            this[!TextElement.ForegroundProperty] = new DynamicResourceExtension("MusicTextBrush");
            RowDefinitions = new RowDefinitions("Auto,*,Auto");
            var gear = new GlyphPath { Data = TKCode.Arc.ArcIcons.Settings.Clone(), Width = 18, Height = 18,
                Stretch = Stretch.Uniform, StrokeThickness = 1.6, VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center };
            gear[!GlyphPath.StrokeProperty] = new DynamicResourceExtension("MusicTextBrush");
            Children.Add(PracticePopoverChrome.CreateHeading("谱面设置", gear));

            var draft = owner.ChartOptions;
            var rows = new StackPanel();
            AddSection(rows, "谱面显示");
            var skin = owner.NativeChartPreview is not null ? AddSkinPicker(rows, draft.Skin) : null;
            var note = AddSlider(rows, "音符流速", draft.NoteSpeed, 0.1, 20, 0.1, "0.0");
            var touch = AddSlider(rows, "触摸流速", draft.TouchSpeed, 0.1, 20, 0.1, "0.0");
            var shade = AddSlider(rows, "背景遮罩", draft.Shade * 100, 0, 100, 10, "0'%'");

            AddSection(rows, "播放与音效");
            var offset = AddSlider(rows, "打击音偏移", draft.OffsetMs, -500, 500, 5, "0' ms'");
            var effects = AddSlider(rows, "音效总音量", draft.Effects * 100, 0, 100, 1, "0'%'");
            var bgm = AddSlider(rows, "BGM 音量", draft.BgmVolume * 100, 0, 100, 1, "0'%'");
            AddSection(rows, "音效通道");
            var answer = AddSlider(rows, "Answer 音效", draft.AnswerVolume * 100, 0, 100, 1, "0'%'");
            var judge = AddSlider(rows, "Judge 音效", draft.JudgeVolume * 100, 0, 100, 1, "0'%'");
            var slide = AddSlider(rows, "Slide 音效", draft.SlideVolume * 100, 0, 100, 1, "0'%'");
            var breakSound = AddSlider(rows, "Break 音效", draft.BreakVolume * 100, 0, 100, 1, "0'%'");
            var ex = AddSlider(rows, "EX / 触摸长条", draft.ExVolume * 100, 0, 100, 1, "0'%'");
            var touchSound = AddSlider(rows, "Touch 音效", draft.TouchVolume * 100, 0, 100, 1, "0'%'");
            var hanabi = AddSlider(rows, "Hanabi 音效", draft.HanabiVolume * 100, 0, 100, 1, "0'%'");
            var others = AddSlider(rows, "其他音效", draft.OthersVolume * 100, 0, 100, 1, "0'%'");
            AddSection(rows, "界面显示");
            var combo = AddToggle(rows, "显示 COMBO", draft.ShowCombo);
            var scroll = new ScrollViewer { Content = rows,
                VerticalScrollBarVisibility = hideVerticalScrollBar ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            SetRow(scroll, 1);
            Children.Add(scroll);

            var cancel = new ArcButton { Content = "取消", Variant = TKCode.Arc.ButtonVariant.Ghost, MinHeight = 36 };
            cancel[!ArcButton.ForegroundProperty] = new DynamicResourceExtension("MusicMutedBrush");
            var save = new ArcButton { Content = "保存", MinHeight = 36 };
            PracticePopoverChrome.SetAccentAction(save);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right,
                Children = { cancel, save } };
            var footer = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(0, 6, 0, 0), Padding = new Thickness(0, 8, 0, 0), Child = actions };
            footer[!Border.BorderBrushProperty] = new DynamicResourceExtension("MusicHairlineBrush");
            SetRow(footer, 2);
            Children.Add(footer);
            cancel.Click += (_, _) => close();

            save.Click += async (_, _) =>
            {
                save.IsEnabled = false;
                try
                {
                    var edited = draft with
                    {
                        NoteSpeed = note.Value,
                        TouchSpeed = touch.Value,
                        Shade = shade.Value / 100,
                        OffsetMs = offset.Value,
                        Effects = effects.Value / 100,
                        BgmVolume = bgm.Value / 100,
                        AnswerVolume = answer.Value / 100,
                        JudgeVolume = judge.Value / 100,
                        SlideVolume = slide.Value / 100,
                        BreakVolume = breakSound.Value / 100,
                        ExVolume = ex.Value / 100,
                        TouchVolume = touchSound.Value / 100,
                        HanabiVolume = hanabi.Value / 100,
                        OthersVolume = others.Value / 100,
                        ShowCombo = combo.IsChecked == true,
                        Skin = skin?.SelectedItem is ChartSkinChoice selected ? selected.Preset : draft.Skin
                    };
                    await owner.UpdateChartOptionsAsync(current => edited with { Speed = current.Speed });
                    close();
                }
                catch (Exception exception)
                {
                    owner.ReportError(exception);
                }
                finally
                {
                    save.IsEnabled = true;
                }
            };
        }

        private static ComboBox AddSkinPicker(Panel rows, ChartSkinPreset preset)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("84,*"), Margin = new Thickness(0, 6, 0, 4) };
            row.Children.Add(new TextBlock { Text = "音符皮肤", FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
            var picker = new ComboBox
            {
                ItemsSource = new ChartSkinChoice[] { new(ChartSkinPreset.Standard, "标准"), new(ChartSkinPreset.Dx, "DX") },
                SelectedIndex = preset == ChartSkinPreset.Dx ? 1 : 0,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            AutomationProperties.SetName(picker, "音符皮肤");
            SetColumn(picker, 1);
            row.Children.Add(picker);
            rows.Children.Add(row);
            return picker;
        }

        private sealed record ChartSkinChoice(ChartSkinPreset Preset, string Label)
        {
            public override string ToString() => Label;
        }

        private static void AddSection(Panel rows, string name)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 9, Margin = new Thickness(0, 5, 0, 2) };
            var label = new TextBlock { Text = name, FontSize = 11, FontWeight = FontWeight.SemiBold };
            label[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("MusicMutedBrush");
            var rule = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Center };
            rule[!Border.BackgroundProperty] = new DynamicResourceExtension("MusicLineBrush");
            SetColumn(rule, 1);
            row.Children.Add(label);
            row.Children.Add(rule);
            rows.Children.Add(row);
        }

        private static ArcSlider AddSlider(Panel rows, string name, double value, double min, double max, double step, string format)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("84,*,56"), ColumnSpacing = 6, MinHeight = 38 };
            row.Children.Add(new TextBlock { Text = name, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
            var slider = new ArcSlider { Minimum = min, Maximum = max, SmallChange = step, IsValueVisible = false,
                ThumbDiameter = 14, TrackThickness = 3, MinHeight = 36, Value = value };
            AutomationProperties.SetName(slider, name);
            SetColumn(slider, 1);
            row.Children.Add(slider);
            var label = new TextBlock { Text = value.ToString(format), FontSize = 12, FontWeight = FontWeight.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var chip = PracticePopoverChrome.CreateReadout(label);
            SetColumn(chip, 2);
            row.Children.Add(chip);
            slider.ValueChanged += (_, args) => label.Text = args.NewValue.ToString(format);
            rows.Children.Add(row);
            return slider;
        }

        private static ArcCheckbox AddToggle(Panel rows, string name, bool value)
        {
            var toggle = new ArcCheckbox { Content = name, IsChecked = value, MinHeight = 38, FontSize = 13 };
            toggle[!ArcCheckbox.ForegroundProperty] = new DynamicResourceExtension("MusicTextBrush");
            AutomationProperties.SetName(toggle, name);
            rows.Children.Add(toggle);
            return toggle;
        }
    }

    /// <summary>Shares the static glass treatments inside the two practice popovers.</summary>
    internal static class PracticePopoverChrome
    {
        /// <summary>Places the heading glyph or current speed in a small glass tile.</summary>
        /// <param name="title">The popover title.</param>
        /// <param name="symbol">The centered glyph or speed label.</param>
        /// <returns>The heading row.</returns>
        internal static StackPanel CreateHeading(string title, Control symbol)
        {
            var tile = CreateReadout(symbol);
            tile.MinWidth = 32;
            tile.Height = 32;
            tile.CornerRadius = new CornerRadius(9);
            var heading = new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, FontSize = 16,
                VerticalAlignment = VerticalAlignment.Center };
            return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9,
                Margin = new Thickness(0, 0, 0, 8), Children = { tile, heading } };
        }

        /// <summary>Gives a numeric value a compact solid surface inside its popup.</summary>
        /// <param name="content">The value or glyph displayed in the face.</param>
        /// <returns>A compact noninteractive readout.</returns>
        internal static Border CreateReadout(Control content)
        {
            var face = new Border { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1),
                Padding = new Thickness(3, 2), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Child = content };
            face[!Border.BackgroundProperty] = new DynamicResourceExtension("MusicWellBrush");
            face[!Border.BorderBrushProperty] = new DynamicResourceExtension("MusicHairlineBrush");
            return face;
        }

        /// <summary>Pairs the accent face with its ink while keeping Arc's primary interaction states.</summary>
        /// <param name="button">The active preset or confirmation action.</param>
        internal static void SetAccentAction(ArcButton button)
        {
            button.Variant = TKCode.Arc.ButtonVariant.Primary;
            button[!ArcButton.BackgroundProperty] = new DynamicResourceExtension("MusicActionBrush");
            button[!ArcButton.ForegroundProperty] = new DynamicResourceExtension("MusicActionInkBrush");
            button[!ArcButton.BorderBrushProperty] = new DynamicResourceExtension("MusicHairlineBrush");
        }
    }
}
