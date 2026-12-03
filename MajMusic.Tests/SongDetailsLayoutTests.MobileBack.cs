#nullable enable

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using MajMusic.Core.Playback;
using MajMusic.Presentation.Theme;
using MajMusic.Presentation.ViewModels;
using MajMusic.Presentation.Views;
using TKCode.Arc.Motion;

namespace MajMusic.Tests
{
    internal static partial class SongDetailsLayoutTests
    {
        /// <summary>Raises the same event, on the same element, as Avalonia's Android navigation manager.</summary>
        private static bool RequestSystemBack(TopLevel host)
        {
            var request = new RoutedEventArgs(TopLevel.BackRequestedEvent);
            host.RaiseEvent(request);
            return request.Handled;
        }

        /// <summary>Exercises platform back and physical key routing against the live mobile shell and playing queue.</summary>
        private static async Task ValidateMobileBackAsync(Window window, MainView main, MobileMusicView mobile,
            InterruptibleSongSheet sheet, MainViewModel model, PlaybackService playback, CancellationToken token)
        {
            ArcMotion.SetLevel(sheet, ArcMotionLevel.Off);
            await playback.ResumeAsync(token);
            TestAssert.True(sheet.IsOpen && !sheet.IsExpanded && RequestSystemBack(window) && !sheet.IsOpen,
                "Back from the compact song card closes only the drawer.");
            TestAssert.True(!RequestSystemBack(window), "The platform owns back on the unobstructed home page.");

            var idleSlider = (TKCode.Arc.Slider)Find(mobile, "MobilePlaybackTimeline");
            var idleEscape = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
            ArcTestVisuals.SliderThumb(idleSlider).RaiseEvent(idleEscape);
            TestAssert.True(!idleEscape.Handled, "An idle transport slider at home also leaves Escape to the platform.");

            Tap(window, Find(mobile, "MobileSearchButton"));
            var suggestions = (LibrarySearchSuggestions)Find(mobile, "MobileSearchSuggestions");
            var editor = suggestions.Editor!;
            editor.Focus();
            editor.Text = "unsubmitted";
            editor.SelectionStart = 2;
            editor.SelectionEnd = 5;
            TestAssert.True(suggestions.IsHitTestVisible && RequestSystemBack(window), "The open suggestions must claim platform back.");
            await Task.Delay(160, token); // A cancelled autocomplete read must not reopen the menu.
            Layout(window);
            TestAssert.True(!suggestions.IsHitTestVisible && model.IsSearchExpanded && editor.IsFocused && editor.SelectedText == "sub"
                && editor.Text == "unsubmitted" && model.SearchText == editor.Text, "Dismissing suggestions preserves the exact draft and selection.");

            mobile.OpenTrackDetails();
            sheet.IsExpanded = true;
            Layout(window);
            TestAssert.True(RequestSystemBack(window) && sheet.IsOpen && !sheet.IsExpanded && model.IsSearchExpanded,
                "A top-level back request collapses expanded details and preserves the search behind them.");
            sheet.IsExpanded = true;
            Layout(window);
            sheet.Focus();
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            TestAssert.True(!sheet.IsExpanded && sheet.IsOpen && model.IsSearchExpanded,
                "A held Android-style Escape collapses only to the compact detent, ahead of the search behind it.");
            window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            TestAssert.True(RequestSystemBack(window) && !sheet.IsOpen && model.SearchText == "unsubmitted",
                "Closing the drawer must not cancel a search underneath it.");
            TestAssert.True(RequestSystemBack(window) && !model.IsSearchExpanded && !RequestSystemBack(window),
                "The next back closes search. Another request belongs to the system.");

            Tap(window, Find(mobile, "MobileSearchButton"));
            editor.Focus();
            TestAssert.True(string.IsNullOrEmpty(editor.Text) && suggestions.IsHitTestVisible && RequestSystemBack(window) && model.IsSearchExpanded,
                "Even empty-query field suggestions are a separate back step.");
            editor.Text = "retained";
            main.NavigateToSection(4);
            Layout(window);
            var picker = (TKCode.Arc.Select)Find(mobile, "MobileCardLayoutPicker");
            picker.IsOpen = true;
            Layout(window);
            TestAssert.True(RequestSystemBack(window) && !picker.IsOpen && main.SelectedSectionIndex == 4,
                "Back from a settings selector closes the menu and keeps the settings page.");

            var dialog = new TKCode.Arc.Dialog { Title = "Back routing", Content = new TextBox() };
            var veto = true;
            dialog.Closing += (_, args) => args.Cancel = veto;
            var closed = dialog.ShowAsync(picker);
            try
            {
                Layout(window);
                TestAssert.True(RequestSystemBack(window) && dialog.IsOpen && main.SelectedSectionIndex == 4,
                    "A modal may refuse back without navigating the page underneath it.");
                veto = false;
                TestAssert.True(RequestSystemBack(window), "The dialog must handle the next dismissal request.");
                await closed.WaitAsync(token);
                TestAssert.True(main.SelectedSectionIndex == 4, "Dismissing a modal cannot also leave settings.");
            }
            finally
            {
                veto = false;
                dialog.Close();
            }
            window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
            window.KeyReleaseQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
            Layout(window);
            TestAssert.True(main.SelectedSectionIndex == 0 && model.IsSearchExpanded && model.SearchText == "retained",
                "A raw platform Back gesture from settings returns to the home search without clearing its draft.");

            main.NavigateToSection(2);
            window.Width = 1050;
            Layout(window);
            TestAssert.True(!main.IsMobileLayout && !RequestSystemBack(window) && main.SelectedSectionIndex == 2,
                "A detached mobile shell cannot navigate its desktop host.");
            window.Width = 390;
            Layout(window);
            TestAssert.True(main.IsMobileLayout && RequestSystemBack(window) && main.SelectedSectionIndex == 0 && model.IsSearchExpanded,
                "Reattaching the same shell routes a back request once, without also closing the search.");
        }
    }
}
