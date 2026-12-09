#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Documents;
using System.Globalization;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Avalonia.Styling;
using TKCode.Arc.Primitives;
using TKCode.Arc.Motion;
using MajMusic.Core.Models;
using MajMusic.Presentation.Theme;
using MajMusic.Presentation.ViewModels;
using SettingsPopover = TKCode.Arc.Popover;

namespace MajMusic.Presentation.Views
{
    public partial class ChartPreviewPane
    {
        private TopLevel? _top;
        private bool _ownsBackInput;
        private SettingsPopover? _settingsMenu;
        private ChartPracticeDialog? _settingsContent;
        private SettingsPopover? _speedMenu;
        private Control? _speedAnchor;
        private (bool Full, bool Wide)? _layout;
        private bool? _previousSystemBars;
        private bool _ownsSystemBars;

        private MotionValue<double>? _aperture;
        private bool? _fullscreenTarget;
        private int _transitionVersion;

        private void RequestFullscreen(bool target)
        {
            if (_owner is not { IsPracticeLocked: false } owner || _displayedAddress is null)
            {
                return;
            }
            owner.PauseChart();
            var version = ++_transitionVersion;
            _fullscreenTarget = target;
            if (_aperture is null || ArcMotion.GetEffectiveLevel(this) != ArcMotionLevel.Full)
            {
                ResetFullscreenMotion();
                owner.IsChartFullscreen = target;
                return;
            }
            _ = AnimateFullscreenAsync(owner, target, version, _aperture);
        }

        /// <summary>Closes the live disc before changing layout and reveals it afterwards. A reverse tap takes over from the current aperture.</summary>
        private async Task AnimateFullscreenAsync(MainViewModel owner, bool target, int version, MotionValue<double> motion)
        {
            if (owner.IsChartFullscreen != target)
            {
                if (!await motion.AnimateTo(0, MotionSpec.Tween(TimeSpan.FromMilliseconds(110), ArcEasings.Standard)) || version != _transitionVersion)
                {
                    return;
                }
                owner.IsChartFullscreen = target;
                _top?.UpdateLayout();
            }
            if (await motion.AnimateTo(1, MotionSpec.Tween(TimeSpan.FromMilliseconds(185), ArcEasings.Standard)) && version == _transitionVersion)
            {
                _fullscreenTarget = null;
            }
        }

        private void ApplyAperture(double fraction)
        {
            if (_surface.Child is IPracticeDisc renderer)
            {
                renderer.SetAperture(fraction);
            }
            Stage.Opacity = fraction;
        }

        private void ResetFullscreenMotion()
        {
            _transitionVersion++;
            _fullscreenTarget = null;
            _aperture?.Jump(1);
        }

        private void InitializePracticeLayout()
        {
            ArcMotion.SetTracks(this, true);
            SizeChanged += (_, _) => ArrangePractice();
            ActualThemeVariantChanged += (_, _) =>
            {
                if (_displayedAddress is not null && _owner is not null)
                {
                    _owner.SetChartTheme(ActualThemeVariant == Avalonia.Styling.ThemeVariant.Light);
                }
            };
        }

        private static readonly string[] NoteNames = ["TAP", "HOLD", "SLIDE", "EX", "TOUCH", "BREAK"];
        private static readonly int[] InlineLeftNotes = [0, 1, 2];
        private static readonly int[] InlineRightNotes = [3, 4, 5];
        private static readonly int[] FullscreenNotes = [0, 1, 2, 3, 4, 5];

        private const string PendingCount = "—/—";
        private readonly Run[] _noteValues = Array.ConvertAll(NoteNames, _ => new Run(PendingCount));
        private readonly int[] _lastCounts = new int[NoteNames.Length];
        private IReadOnlyList<int>? _legendTotals;
        private bool? _legendInline;

        /// <summary>Keeps each category's live counter when regrouping its row for inline or fullscreen practice.</summary>
        private void UpdateNoteLegend()
        {
            var owner = _owner;
            var totals = owner?.NoteTotals;
            var inline = owner?.IsChartFullscreen != true;
            if (_legendInline != inline)
            {
                _legendInline = inline;
                // Detach both groups before placing the six existing counters in their new rows.
                PracticeNotes.Inlines!.Clear();
                PracticeNotesRight.Inlines!.Clear();
                PracticeNotesRight.IsVisible = inline;
                BuildLegend(PracticeNotes, inline ? InlineLeftNotes : FullscreenNotes);
                if (inline)
                {
                    BuildLegend(PracticeNotesRight, InlineRightNotes);
                }
            }
            if (!ReferenceEquals(totals, _legendTotals))
            {
                _legendTotals = totals;
                Array.Fill(_lastCounts, -1);
                if (totals is not { Count: ChartNoteTimeline.TypeCount })
                {
                    foreach (var value in _noteValues)
                    {
                        value.Text = PendingCount;
                    }
                }
            }
            if (owner is null || totals is not { Count: ChartNoteTimeline.TypeCount })
            {
                return;
            }
            for (var index = 0; index < NoteNames.Length; index++)
            {
                var passed = owner.PassedNotes[index];
                if (passed != _lastCounts[index])
                {
                    _lastCounts[index] = passed;
                    var total = totals[index].ToString(CultureInfo.InvariantCulture);
                    var current = passed.ToString(CultureInfo.InvariantCulture).PadLeft(total.Length, '\u2007');
                    _noteValues[index].Text = $"{current}/{total}";
                }
            }
        }

        private void BuildLegend(TextBlock target, IReadOnlyList<int> indexes)
        {
            var inlines = target.Inlines!;
            for (var row = 0; row < indexes.Count; row++)
            {
                if (row > 0)
                {
                    inlines.Add(new LineBreak());
                }

                var index = indexes[row];
                inlines.Add(new Run("●") { Foreground = PracticeTimeline.Types[index] });
                inlines.Add(new Run(" " + NoteNames[index] + " "));
                inlines.Add(_noteValues[index]);
            }
        }

        private void ArrangePractice()
        {
            var full = _owner?.IsChartFullscreen == true && _owner.IsSongChartPreviewSelected && IsEffectivelyVisible;
            var wide = full && (_top?.ClientSize.Width ?? Bounds.Width) > (_top?.ClientSize.Height ?? Bounds.Height);
            if (_layout == (full, wide))
            {
                return;
            }

            _layout = (full, wide);
            Stage.SetLayout(wide ? PracticeLayout.Landscape : full ? PracticeLayout.Portrait : PracticeLayout.Inline);
            PracticeNavigation.Orientation = full ? Orientation.Horizontal : Orientation.Vertical;
            PracticeOverview.Vertical = wide;
            if (OperatingSystem.IsAndroid() && full && !_ownsSystemBars && _top?.InsetsManager is { } insets)
            {
                _previousSystemBars = insets.IsSystemBarVisible;
                _ownsSystemBars = true;
                insets.IsSystemBarVisible = false;
            }
            if (!full)
            {
                RestoreSystemBars();
            }
        }

        private void UpdateSpeedPresetClasses()
        {
            var speed = _owner?.ChartOptions.Speed ?? 1;
            var presetSelected = false;
            foreach (var button in PracticeSpeedChoices.Children.OfType<Button>())
            {
                if (button == PracticeSpeedCustom)
                {
                    continue;
                }
                var selected = double.TryParse(button.Tag?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                    && Math.Abs(value - speed) < 0.0001;
                button.Classes.Set("latched", selected);
                presetSelected |= selected;
            }
            PracticeSpeedCustom.Classes.Set("latched", !presetSelected);
        }

        private void RestoreSystemBars()
        {
            if (_ownsSystemBars && _top?.InsetsManager is { } insets)
            {
                _ownsSystemBars = false;
                insets.IsSystemBarVisible = _previousSystemBars;
            }
        }

        private void OnFullscreenClick(object? sender, RoutedEventArgs args)
        {
            if (_owner is { IsPracticeLocked: false } owner)
            {
                RequestFullscreen(!(_fullscreenTarget ?? owner.IsChartFullscreen));
            }
        }

        private void OnSpeedClick(object? sender, RoutedEventArgs args)
        {
            if (_owner is not { IsPracticeLocked: false } owner || _top is null)
            {
                return;
            }
            if (_speedMenu is { } opened)
            {
                opened.Close();
                return;
            }
            DismissPracticeSettings();
            owner.PauseChart();
            var menu = new SettingsPopover
            {
                TriggerMode = TKCode.Arc.PopoverTriggerMode.Manual,
                Placement = TKCode.Arc.PopoverPlacement.Bottom,
                Alignment = _layout?.Full == true
                    ? TKCode.Arc.PopoverAlignment.End : TKCode.Arc.PopoverAlignment.Start,
                Offset = 6,
                HasShadow = true,
                IsModal = true
            };
            GraphitePopup.Apply(menu, new ChartSpeedPicker(owner, menu.Close));
            Avalonia.Automation.AutomationProperties.SetName(menu, "播放速度");
            var anchor = sender as Control ?? PracticeSpeedButton;
            _speedAnchor = anchor;
            SettingsPopover.SetAttach(anchor, menu);
            _speedMenu = menu;
            menu.ShowAt(anchor);
            if (menu.Popup is { } popup)
            {
                popup.Closed += OnSpeedPopupClosed;
            }
        }

        private async void OnSpeedPresetClick(object? sender, RoutedEventArgs args)
        {
            if (_owner is not { IsPracticeLocked: false } owner || sender is not Button button
                || !double.TryParse(button.Tag?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var speed))
            {
                return;
            }
            button.IsEnabled = false;
            try
            {
                await owner.TrySetChartSpeedAsync(speed);
            }
            finally
            {
                button.IsEnabled = true;
            }
        }

        private void OnSpeedPopupClosed(object? sender, EventArgs args)
        {
            if (_speedMenu?.Popup == sender)
            {
                DismissPracticeSpeed();
            }
        }

        private void DismissPracticeSpeed()
        {
            if (_speedMenu is not { } menu)
            {
                return;
            }
            _speedMenu = null;
            if (menu.Popup is { } popup)
            {
                popup.Closed -= OnSpeedPopupClosed;
            }
            menu.Close();
            SettingsPopover.SetAttach(_speedAnchor ?? PracticeSpeedButton, null);
            _speedAnchor = null;
        }

        private void OnSettingsClick(object? sender, RoutedEventArgs args)
        {
            if (_owner is not { IsPracticeLocked: false } owner || _top is null)
            {
                return;
            }
            if (_settingsMenu is { } opened)
            {
                opened.Close();
                return;
            }
            DismissPracticeSpeed();
            owner.PauseChart();
            var menu = new SettingsPopover
            {
                TriggerMode = TKCode.Arc.PopoverTriggerMode.Manual,
                Placement = _layout?.Full == true ? TKCode.Arc.PopoverPlacement.Right : TKCode.Arc.PopoverPlacement.Bottom,
                Alignment = _layout?.Full == true ? TKCode.Arc.PopoverAlignment.Start : TKCode.Arc.PopoverAlignment.End,
                Offset = 6,
                HasShadow = true,
                IsModal = true
            };
            _settingsContent = new ChartPracticeDialog(owner, menu.Close, this.FindAncestorOfType<MobileMusicView>() is not null);
            GraphitePopup.Apply(menu, _settingsContent);
            Avalonia.Automation.AutomationProperties.SetName(menu, "谱面设置");
            SettingsPopover.SetAttach(PracticeSettings, menu);
            _settingsMenu = menu;
            SizeSettingsMenu();
            menu.ShowAt(PracticeSettings);
            if (menu.Popup is { } popup)
            {
                popup.Closed += OnSettingsPopupClosed;
            }
        }


        private void SizeSettingsMenu()
        {
            if (_settingsContent is { } content && _top is not null)
            {
                content.Width = Math.Clamp(_top.ClientSize.Width - 64, 220, 326);
                content.MaxHeight = Math.Clamp(_top.ClientSize.Height - 88, 180, 620);
            }
        }

        private void OnSettingsPopupClosed(object? sender, EventArgs args)
        {
            if (_settingsMenu?.Popup == sender)
            {
                DismissPracticeSettings();
            }
        }

        private void DismissPracticeSettings()
        {
            if (_settingsMenu is not { } menu)
            {
                return;
            }
            _settingsMenu = null;
            _settingsContent = null;
            if (menu.Popup is { } popup)
            {
                popup.Closed -= OnSettingsPopupClosed;
            }
            menu.Close();
            SettingsPopover.SetAttach(PracticeSettings, null);
        }

        private void ConnectPracticeInput()
        {
            _top = TopLevel.GetTopLevel(this);
            if (_top is null)
            {
                return;
            }

            _aperture = new MotionValue<double>(this, 1, MotionVectors.Double);
            _aperture.Changed += ApplyAperture;
            // The mobile shell asks the active pane first when routing a back press through its layers.
            _ownsBackInput = this.FindAncestorOfType<MobileMusicView>() is null;
            if (_ownsBackInput)
            {
                _top.BackRequested += OnPracticeBack;
            }
            _top.SizeChanged += OnPracticeResize;
            _top.AddHandler(PointerPressedEvent, FilterPointer, RoutingStrategies.Tunnel);
            _top.AddHandler(PointerReleasedEvent, FilterPointer, RoutingStrategies.Tunnel);
            _top.AddHandler(PointerMovedEvent, FilterPointer, RoutingStrategies.Tunnel);
            _top.AddHandler(PointerWheelChangedEvent, FilterPointer, RoutingStrategies.Tunnel);
            _top.AddHandler(KeyDownEvent, FilterKey, RoutingStrategies.Tunnel);
        }

        private void DisconnectPracticeInput()
        {
            DismissPracticeSpeed();
            DismissPracticeSettings();
            RestoreSystemBars();
            if (_top is null)
            {
                return;
            }

            ResetFullscreenMotion();
            if (_aperture is { } motion)
            {
                motion.Changed -= ApplyAperture;
                motion.Dispose();
                _aperture = null;
            }
            _layout = null;
            if (_ownsBackInput)
            {
                _top.BackRequested -= OnPracticeBack;
            }
            _top.SizeChanged -= OnPracticeResize;
            _top.RemoveHandler(PointerPressedEvent, FilterPointer);
            _top.RemoveHandler(PointerReleasedEvent, FilterPointer);
            _top.RemoveHandler(PointerMovedEvent, FilterPointer);
            _top.RemoveHandler(PointerWheelChangedEvent, FilterPointer);
            _top.RemoveHandler(KeyDownEvent, FilterKey);
            _top = null;
        }

        private void OnPracticeResize(object? sender, SizeChangedEventArgs args)
        {
            ArrangePractice();
            SizeSettingsMenu();
        }

        /// <summary>Consumes a practice lock, the pane’s own foreground menu, or a fullscreen transition.</summary>
        internal bool TryHandlePracticeBack(Popup? foregroundPopup = null)
        {
            if (!IsEffectivelyVisible || _owner is null ||
                (foregroundPopup is not null && foregroundPopup != _settingsMenu?.Popup && foregroundPopup != _speedMenu?.Popup))
            {
                return false;
            }

            if (_owner.IsPracticeLocked)
            {
                return true;
            }

            if (_settingsMenu is { } menu)
            {
                menu.Close();
                return true;
            }
            if (_speedMenu is { } speed)
            {
                speed.Close();
                return true;
            }
            if (!_owner.IsChartFullscreen && _fullscreenTarget is null)
            {
                return false;
            }

            if (_fullscreenTarget != false)
            {
                RequestFullscreen(false);
            }
            return true;
        }

        private void OnPracticeBack(object? sender, RoutedEventArgs args)
        {
            if (TryHandlePracticeBack())
            {
                args.Handled = true;
            }
        }

        private bool OutsideLock(object? source) => _owner?.IsPracticeLocked == true && IsEffectivelyVisible &&
            !(source is Visual visual && (visual == PracticeLock || visual.GetVisualAncestors().Contains(PracticeLock)));

        private void FilterPointer(object? sender, PointerEventArgs args)
        {
            if (OutsideLock(args.Source))
            { args.PreventGestureRecognition(); args.Handled = true; }
        }
        private void FilterKey(object? sender, KeyEventArgs args)
        {
            if (args.Key == Key.Escape && !_ownsBackInput)
            {
                return;
            }
            if ((args.Key == Key.Escape && TryHandlePracticeBack()) || OutsideLock(args.Source) ||
                _owner?.IsPracticeLocked == true && args.Key is not (Key.Space or Key.Enter))
            {
                args.Handled = true;
            }
        }
    }
}
