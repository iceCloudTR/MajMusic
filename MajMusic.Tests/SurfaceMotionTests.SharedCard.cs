#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using MajMusic.Core.Models;
using MajMusic.Core.Playback;
using MajMusic.Presentation.Theme;
using MajMusic.Presentation.ViewModels;
using MajMusic.Presentation.Views;
using TKCode.Arc.Motion;

namespace MajMusic.Tests
{
    /// <summary>Checks that desktop expansion flies one real information card between its existing layout slots.</summary>
    internal static partial class SurfaceMotionTests
    {
        /// <summary>Exercises uninterrupted, reversed, disabled and detached flights through the actual bound desktop view.</summary>
        /// <param name="clock">The installed deterministic Arc frame clock.</param>
        /// <returns>A task representing real-control ownership and painted-geometry assertions.</returns>
        private static async Task ValidateSharedSongCardFlightAsync(ManualFrameClock clock)
        {
            ValidateStaticIconContents(clock);
            var workspace = new SocialPresentationTests.SocialWorkspace();
            var playback = new PlaybackService(new LibraryExperienceTests.ExperienceBackend(),
                resolveAudioPath: (track, token) => workspace.ResolveAudioAsync(track, false, token));
            await using var model = new MainViewModel(workspace, playback);
            await model.InitializeAsync();
            model.MaterialPreference = SurfaceStyle.Maji;
            model.ShowLibraryModeCommand.Execute(null);
            await model.HomeUpdate;
            model.SelectedTrack = workspace.Library[0];
            var main = new MainView { DataContext = model };
            var window = new Window { Content = main, Width = 1100, Height = 800 };
            try
            {
                window.Show();
                Pump(window);
                var source = main.FindControl<ContentControl>("DesktopSidebarDetailsSlot")!;
                var details = main.FindControl<DesktopSongDetailsView>("DesktopSongDetails")!;
                var destination = details.FindControl<ContentControl>("DesktopSongSummarySlot")!;
                var flight = main.FindControl<SharedSongCardFlight>("DesktopSongCardFlight")!;
                var card = main.FindControl<InsetOutlineBorder>("LibraryDetails")!;
                var metadata = main.FindControl<StackPanel>("DesktopSongMetadata")!;
                var original = BoundsIn(card, window);
                var originalWidth = card.Width;
                var originalHeight = card.Height;
                var originalTransform = card.RenderTransform;
                TestAssert.True(ReferenceEquals(source.Content, card), "The real sidebar must initially own the only information card.");
                TestAssert.True(metadata.GetVisualAncestors().Contains(card), "The song metadata must belong to the shared card.");
                AssertDetailCardFinish(false, card);
                await playback.SetQueueAsync(workspace.Library.ToArray());
                Pump(window);
                AssertDetailCardFinish(true, card);
                await playback.PauseAsync();
                Pump(window);
                AssertDetailCardFinish(true, card);

                model.OpenExpandedSongDetailsCommand.Execute(null);
                var firstOpening = flight.MoveUpdate;
                var firstParent = (card.Parent as Control)?.Name;
                Pump(window);
                var opening = flight.MoveUpdate;
                var targetBounds = BoundsIn(destination, window);
                TestAssert.True(!opening.IsCompleted && ReferenceEquals(card.Parent, flight)
                    && source.Content is null && destination.Content is null && card.Bounds.Size == original.Size,
                    $"Opening details must immediately transfer the original, unchanged-size card to the live flight layer. " +
                    $"completed={opening.IsCompleted}, beforePumpCompleted={firstOpening.IsCompleted}, beforePumpParent={firstParent}, parent={card.Parent?.GetType().Name}/{(card.Parent as Control)?.Name}, " +
                    $"sourceOwns={ReferenceEquals(source.Content, card)}, destinationOwns={ReferenceEquals(destination.Content, card)}, " +
                    $"original={original}, card={BoundsIn(card, window)}, source={source.Bounds}, destination={destination.Bounds}, " +
                    $"flight={flight.Bounds}, visible={flight.IsEffectivelyVisible}, level={ArcMotion.GetEffectiveLevel(flight)}.");
                AssertDetailCardFinish(true, card);
                TestAssert.True(targetBounds.Width > original.Width + 20 && Math.Abs(targetBounds.Height - original.Height) < 1,
                    "The expanded slot must be wider while sharing the home sidebar's top and bottom edges.");
                clock.Advance(TimeSpan.FromMilliseconds(180), TimeSpan.FromMilliseconds(5));
                Pump(window);
                var middle = BoundsIn(card, window);
                var matrix = card.RenderTransform?.Value ?? Matrix.Identity;
                TestAssert.True(!opening.IsCompleted && middle.X < original.X - 40 && middle.X > destination.TranslatePoint(default, window)!.Value.X
                    && Math.Abs(middle.Y - original.Y) < .1
                    && middle.Width > original.Width && middle.Width < targetBounds.Width
                    && Math.Abs(middle.Height - original.Height) < 1
                    && matrix.M11 == 1 && matrix.M22 == 1 && matrix.M12 == 0 && matrix.M21 == 0,
                    "The card must move left and lay out an intermediate width while retaining its top and bottom edges without scaling text.");
                TestAssert.Equal(1, main.GetVisualDescendants().OfType<Border>().Count(control => control.Name == "LibraryDetails"),
                    "The flight must move the existing card rather than introduce a duplicate interactive tree.");

                model.CloseExpandedSongDetailsCommand.Execute(null);
                Pump(window);
                var reversal = flight.MoveUpdate;
                var reversedStart = BoundsIn(card, window);
                TestAssert.True(opening.IsCompleted && !await opening && !reversal.IsCompleted
                    && Math.Abs(reversedStart.X - middle.X) < .1 && Math.Abs(reversedStart.Y - middle.Y) < .1
                    && Math.Abs(reversedStart.Width - middle.Width) < .1 && Math.Abs(reversedStart.Height - middle.Height) < .1,
                    "A fast reversal must retire the old move and begin at the exact currently painted position and size.");
                clock.Advance(TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(5));
                Pump(window);
                TestAssert.True(await reversal.WaitAsync(TimeSpan.FromSeconds(3)) && ReferenceEquals(source.Content, card)
                    && ReferenceEquals(card.Parent, source) && destination.Content is null && flight.Children.Count == 0
                    && card.Width.Equals(originalWidth) && card.Height.Equals(originalHeight) && ReferenceEquals(card.RenderTransform, originalTransform)
                    && BoundsIn(card, window) == original,
                    "The reversed flight must return the same card and restore its original layout expressions and resting transform.");

                model.OpenExpandedSongDetailsCommand.Execute(null);
                Pump(window);
                var completeOpening = flight.MoveUpdate;
                // Arc seeds an idle scheduler's first frame with 1/60 second, independently of the requested clock subdivision.
                var firstFrame = TimeSpan.FromSeconds(1d / 60);
                clock.Advance(firstFrame, firstFrame);
                AdvanceSharedCardClock(clock, TimeSpan.FromMilliseconds(350) - firstFrame);
                Pump(window);
                var beforeDock = CaptureSharedCardElements(main, window, card);
                AdvanceSharedCardClock(clock, TimeSpan.FromMilliseconds(9));
                Pump(window);
                var lastFlying = CaptureSharedCardElements(main, window, card);
                TestAssert.True(!completeOpening.IsCompleted && ReferenceEquals(card.Parent, flight),
                    "The 359ms sample must still inspect the real flying card, before the destination takes ownership.");
                AdvanceSharedCardClock(clock, TimeSpan.FromMilliseconds(6));
                Pump(window);
                var firstDocked = CaptureSharedCardElements(main, window, card);
                TestAssert.True(completeOpening.IsCompleted && ReferenceEquals(card.Parent, destination),
                    "The 365ms sample must inspect the first committed layout after the real-card flight.");
                AssertSharedCardDockContinuity(beforeDock, lastFlying, firstDocked);
                AdvanceSharedCardClock(clock, TimeSpan.FromMilliseconds(35));
                Pump(window);
                var settled = CaptureSharedCardElements(main, window, card);
                TestAssert.True(SharedCardRectDifference(firstDocked.Card, settled.Card) < .1
                    && SharedCardRectDifference(firstDocked.Entry, settled.Entry) < .1
                    && SharedCardRectDifference(firstDocked.Artwork, settled.Artwork) < .1,
                    "The card, details entry and cover must not rearrange again after their first docked frame.");
                TestAssert.True(await completeOpening.WaitAsync(TimeSpan.FromSeconds(3)) && ReferenceEquals(destination.Content, card)
                    && ReferenceEquals(card.Parent, destination) && source.Content is null && flight.Children.Count == 0
                    && BoundsIn(card, window) == BoundsIn(destination, window) && Math.Abs(BoundsIn(card, window).Y - original.Y) < .1,
                    "A complete expansion must land the original card flush with the wider, taller left slot without leaving an overlay child.");
                TestAssert.True(metadata.GetVisualAncestors().Contains(destination)
                    && ReferenceEquals(main.FindControl<StackPanel>("DesktopSongMetadata"), metadata),
                    "The song metadata must land with the shared card after reparenting.");
                var discussion = details.FindControl<InsetOutlineBorder>("DesktopDiscussionPane")!;
                var composer = details.FindControl<InsetOutlineBorder>("DesktopComposerPane")!;
                AssertDetailCardFinish(true, card, discussion, composer);
                model.SelectedTrack = workspace.Library[1];
                Pump(window);
                AssertDetailCardFinish(false, card, discussion, composer);
                model.SelectedTrack = workspace.Library[0];
                Pump(window);
                AssertDetailCardFinish(true, card, discussion, composer);

                ArcMotion.SetLevel(flight, ArcMotionLevel.Off);
                model.CloseExpandedSongDetailsCommand.Execute(null);
                Pump(window);
                TestAssert.True(flight.MoveUpdate.IsCompleted && await flight.MoveUpdate && ReferenceEquals(source.Content, card)
                    && ReferenceEquals(card.Parent, source) && destination.Content is null && flight.Children.Count == 0
                    && BoundsIn(card, window) == original,
                    "Motion Off must place the real card directly in its requested slot without retaining a driver or orphan.");

                ArcMotion.SetLevel(flight, ArcMotionLevel.Full);
                model.OpenExpandedSongDetailsCommand.Execute(null);
                Pump(window);
                var detached = flight.MoveUpdate;
                TestAssert.True(!detached.IsCompleted && ReferenceEquals(card.Parent, flight),
                    "The detach fixture must interrupt a real in-progress card flight.");
                window.Content = null;
                Pump(window);
                TestAssert.True(!await detached.WaitAsync(TimeSpan.FromSeconds(3)) && ReferenceEquals(destination.Content, card)
                    && ReferenceEquals(card.Parent, destination) && source.Content is null && flight.Children.Count == 0
                    && ReferenceEquals(card.RenderTransform, originalTransform),
                    "Detachment must supersede motion, restore the resting transform and return the original card to exactly one slot.");
            }
            finally
            {
                window.Close();
            }
        }

        private static void AssertDetailCardFinish(bool graphite, params InsetOutlineBorder[] cards)
        {
            var fill = Color.Parse(graphite ? "#4B5363" : "#FFFEFB");
            var edge = Color.Parse(graphite ? "#6E7987" : "#D3D7D8");
            var stitch = Color.Parse(graphite ? "#9EA9B5" : "#C8CFD3");
            foreach (var card in cards)
            {
                TestAssert.True(card.Background is ISolidColorBrush background && background.Color == fill
                    && card.BorderBrush is ISolidColorBrush border && border.Color == edge
                    && card.InsetOutlineBrush is ISolidColorBrush outline && outline.Color == stitch
                    && card.CornerRadius == new CornerRadius(19) && card.BorderThickness == MusicGeometry.OutlineThickness,
                    $"{card.Name} must use the shared {(graphite ? "graphite" : "paper")} fill, edge, stitch and radius. " +
                    $"Fill={card.Background}, edge={card.BorderBrush}, stitch={card.InsetOutlineBrush}, radius={card.CornerRadius}.");
            }
        }

        /// <summary>Reads actual painted cover coordinates through the Viewbox's scale as well as the details entry and outer card.</summary>
        /// <param name="main">The production desktop view.</param>
        /// <param name="window">The rendering viewport.</param>
        /// <param name="card">The same real information card throughout the move.</param>
        /// <returns>The card, details entry and artwork rectangles.</returns>
        private static (Rect Card, Rect Entry, Rect Artwork) CaptureSharedCardElements(MainView main, Window window, Border card)
        {
            var entry = main.FindControl<Control>("DesktopExpandDetailsButton")!;
            var artwork = main.FindControl<Viewbox>("DesktopDetailsCover")!.Child!;
            var artworkStart = artwork.TranslatePoint(default, window)!.Value;
            var artworkEnd = artwork.TranslatePoint(new Point(artwork.Bounds.Width, artwork.Bounds.Height), window)!.Value;
            return (BoundsIn(card, window), BoundsIn(entry, window), new Rect(artworkStart, artworkEnd));
        }

        /// <summary>Rejects a new geometry step when destination ownership replaces the flight layer at the end of a decelerating move.</summary>
        /// <param name="before">The 350ms actual frame.</param>
        /// <param name="last">The 359ms actual frame, before docking.</param>
        /// <param name="docked">The 365ms actual frame, after docking.</param>
        private static void AssertSharedCardDockContinuity((Rect Card, Rect Entry, Rect Artwork) before,
            (Rect Card, Rect Entry, Rect Artwork) last,
            (Rect Card, Rect Entry, Rect Artwork) docked)
        {
            foreach (var (name, earlier, previous, current) in new[]
            {
                ("card", before.Card, last.Card, docked.Card),
                ("details entry", before.Entry, last.Entry, docked.Entry),
                ("cover", before.Artwork, last.Artwork, docked.Artwork)
            })
            {
                var previousSpeed = SharedCardRectDifference(earlier, previous) / .009;
                var allowed = Math.Max(1.5, previousSpeed * .006 + .5);
                var actual = SharedCardRectDifference(previous, current);
                TestAssert.True(actual <= allowed,
                    $"The {name} must decelerate continuously through reparenting, rather than jump at the endpoint: {actual:0.###} DIP > {allowed:0.###} DIP; before={earlier}, last={previous}, docked={current}.");
            }
        }

        /// <summary>Measures the largest independently visible edge or size change of a visual rectangle.</summary>
        /// <param name="first">The earlier actual rectangle.</param>
        /// <param name="second">The later actual rectangle.</param>
        /// <returns>The largest displacement in logical pixels.</returns>
        private static double SharedCardRectDifference(Rect first, Rect second)
        {
            return Math.Max(Math.Max(Math.Abs(first.X - second.X), Math.Abs(first.Y - second.Y)),
                Math.Max(Math.Abs(first.Width - second.Width), Math.Abs(first.Height - second.Height)));
        }

        /// <summary>Advances exact elapsed time without the manual clock rounding a final partial interval up to a whole frame.</summary>
        /// <param name="clock">The installed Arc frame source.</param>
        /// <param name="duration">The exact remaining interval to observe.</param>
        private static void AdvanceSharedCardClock(ManualFrameClock clock, TimeSpan duration)
        {
            while (duration > TimeSpan.Zero)
            {
                var step = duration < TimeSpan.FromMilliseconds(1) ? duration : TimeSpan.FromMilliseconds(1);
                clock.Advance(step, step);
                duration -= step;
            }
        }
    }
}
