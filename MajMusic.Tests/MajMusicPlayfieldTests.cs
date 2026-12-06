#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using MajMusic.Core.Models;
using MajMusicView;
using SkiaSharp;

namespace MajMusic.Tests
{
    /// <summary>Checks the Avalonia playfield at sampled chart times without a browser or audio device.</summary>
    internal static partial class MajMusicPlayfieldTests
    {
        private const int Side = 420;

        internal static async Task RunAsync()
        {
            await using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessFullMotionTestApplication));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(22));
            await session.Dispatch(() =>
            {
                var field = new MajMusicPlayfield();
                field.Measure(new Size(Side, Side));
                field.Arrange(new Rect(0, 0, Side, Side));
                var settings = new ChartPracticeOptions(ShowCombo: false);
                VerifySlideChordStyles();
                VerifyPreparedWindows();
                VerifySlideTrackPoses();
                VerifySlideRailOcclusion(field, settings);
                VerifyBatchedSlideSprites();
                VerifyBatchedHoldSlices();
                VerifyDecodedSkinSprites();
                VerifyGuideMesh();
                VerifyRetainedJudgmentRing();
                VerifyMeshedRingJudgmentTrail();
                VerifyFireworkRayCulling();
                VerifyRetainedFireworkMaterial();

                field.SetChart(Chart("1,"));
                field.SetFrame(1, settings);
                var pose = Capture(field);
                using (var frame = SKBitmap.Decode(pose))
                {
                    TestAssert.True(HasPink(frame, LanePixel(1, 4.8), 26),
                        "A TAP must stop centered on its judgment dot at the exact authoring time.");
                }
                field.SetFrame(.75, settings);
                using (var approach = SKBitmap.Decode(Capture(field)))
                {
                    TestAssert.True(HasPink(approach, LanePixel(1, 1.8846), 26),
                        "A TAP must approach at the configured ring note speed.");
                }
                field.SetFrame(1.5, settings);
                using (var ended = SKBitmap.Decode(Capture(field)))
                {
                    TestAssert.True(!HasPink(ended, LanePixel(1, 4.8), 13),
                        "A TAP must disappear once its judgment effect has finished.");
                }
                field.SetFrame(1, settings);
                TestAssert.True(pose.SequenceEqual(Capture(field)), "Direct seeks must reproduce identical playfield pixels.");

                field.SetFrame(.45, settings);
                using (var beforeAppearance = SKBitmap.Decode(Capture(field)))
                {
                    TestAssert.True(!HasPink(beforeAppearance, LanePixel(1, 1.225), 25),
                        "The note must remain hidden until the reference appearance threshold.");
                }
                field.SetFrame(.55, settings);
                using (var appearing = SKBitmap.Decode(Capture(field)))
                {
                    TestAssert.True(HasPink(appearing, LanePixel(1, 1.225), 12)
                        && !HasPink(appearing, LanePixel(1, 4.8), 25),
                        "The note must grow at the initial radius before it begins moving outward.");
                }

                var hold = MajMusicChart.Parse("&first=1\n&inote_5=(120){32}1h[1:3]," + new string(',', 40) + "4,E", 5);
                field.SetChart(hold);
                field.SetFrame(5, settings);
                using (var held = SKBitmap.Decode(Capture(field)))
                {
                    TestAssert.True(HasPink(held, LanePixel(1, 4.8), 26),
                        "Seeking inside a long HOLD must retain its head at the judgment line.");
                }

                var slideShapes = Chart("1-5[4:1],1>4[4:1],1<6[4:1],1^3[4:1],1v4[4:1],1V74[4:1],"
                    + "1p5[4:1],1q4[4:1],1pp5[4:1],1qq6[4:1],1s5[4:1],1z5[4:1],1w5[4:1],"
                    + "1-4[4:1]-7[4:1],A1/Cf/E1h[2:1],");
                field.SetChart(slideShapes);
                var slides = slideShapes.Notes.Where(note => note.Kind == MajMusicNoteKind.Slide).ToArray();
                TestAssert.Equal(14, slides.Length, "The fixture must contain every slide family and a chained route.");
                foreach (var slide in slides)
                {
                    field.SetFrame((slide.SlideStart + slide.EndTime) / 2, settings);
                    using var frame = SKBitmap.Decode(Capture(field));
                    TestAssert.True(HasCyan(frame, new SKPoint(Side / 2f, Side / 2f), Side / 2),
                        $"The {slide.SlideSegments[0].Shape} route must render while its star is moving.");
                }
                var customChart = Chart("1CK5[4:4],");
                var centerTime = customChart.Notes.Single().SlideStart + 1;
                field.SetChart(customChart);
                field.SetFrame(centerTime, settings);
                var customFrame = Capture(field);
                using (var center = SKBitmap.Decode(customFrame))
                {
                    TestAssert.True(HasCyan(center, new SKPoint(Side / 2f, Side / 2f), 15),
                        "A custom Slide Code star enters the centre node at its scheduled time.");
                }
                field.SetFrame(centerTime + .75, settings);
                field.SetFrame(centerTime, settings);
                TestAssert.True(customFrame.SequenceEqual(Capture(field)),
                    "Seeking back to the same custom Slide Code pose is deterministic.");

                field.SetChart(slideShapes);
                field.SetFrame(slideShapes.Notes[^1].Time, settings);
                using (var touch = SKBitmap.Decode(Capture(field)))
                {
                    TestAssert.True(HasAmber(touch, LanePixel(1, 4.1), 16),
                        "A simultaneous TOUCH must be drawn at the board's A1 sensor.");
                }

                field.SetAperture(.5);
                using (var clipped = SKBitmap.Decode(Capture(field)))
                {
                    TestAssert.True(clipped.GetPixel(Side / 2, Side / 8).Alpha == 0,
                        "Aperture must clip the old surface without scaling its ring geometry.");
                }
                field.SetAperture(1);
                var background = new DrawingImage
                {
                    Drawing = new GeometryDrawing { Brush = Brushes.Green, Geometry = new RectangleGeometry(new Rect(0, 0, 50, 50)) }
                };
                field.SetChart(null);
                field.SetCover(background);
                field.SetFrame(0, settings with { Shade = 0 });
                using (var covered = SKBitmap.Decode(Capture(field)))
                {
                    TestAssert.True(covered.GetPixel(Side / 2, Side / 2).Green > 90, "The cover must be composed underneath the ring.");
                }
                field.SetCover(new DrawingImage
                {
                    Drawing = new GeometryDrawing { Brush = Brushes.Green, Geometry = new RectangleGeometry(new Rect(0, 0, 80, 40)) }
                });
                using (var widescreen = SKBitmap.Decode(Capture(field)))
                {
                    TestAssert.True(widescreen.GetPixel(Side / 2, Side / 2).Green > 90 &&
                        widescreen.GetPixel(Side / 2, Side / 8) == SKColors.Black,
                        "A landscape cover fits the disc width and keeps the black margins above and below it.");
                }
                using var portraitPng = MakeTexture(SKColors.Green, 40, 80);
                using var portraitFrame = new Bitmap(portraitPng);
                field.SetVideoFrame(portraitFrame);
                using (var portrait = SKBitmap.Decode(Capture(field)))
                {
                    TestAssert.True(portrait.GetPixel(Side / 8, Side / 2).Green > 90,
                        "A portrait PV fills the disc width and clips its overflow at the disc edge.");
                }
                field.SetBackgroundVisibility(.5, showCover: false);
                using (var fading = SKBitmap.Decode(Capture(field)))
                {
                    TestAssert.True(fading.GetPixel(Side / 2, Side / 2).Green is > 50 and < 80,
                        "A fading PV must blend over the black playfield, beneath the notes.");
                }
                field.SetBackgroundVisibility(0, showCover: false);
                field.SetVideoFrame(null);
                using (var collapsed = SKBitmap.Decode(Capture(field)))
                {
                    TestAssert.Equal(SKColors.Black, collapsed.GetPixel(Side / 2, Side / 2),
                        "Hiding the PV during collapse must not expose the song cover.");
                }
                field.SetBackgroundVisibility(1, showCover: true);
                field.SetCover(null);
                VerifySkin(field, settings);
                VerifyHoldPose(field, settings);
                VerifyShine(field, settings);
                VerifyComboDigitLayout(field, settings);
                VerifyEffects(field, settings);
                VerifyRingJudgment(field, settings);
                VerifyTouchHoldReleaseLayer(field, settings);
                VerifySlideJudgmentFade(field, settings);
                VerifySlideActivationFrame();
                VerifyLiveEffectClock(field, settings);
                VerifyStarFrameClock();
                VerifyRingGuideActivation();
                VerifyRenderedHoldEmitter(settings);
                VerifyHoldRingOnBrightCover(settings);
                VerifyStarTextureBounds(settings);
                VerifyRenderedRingClock(settings);
                VerifyRenderedTouchClock(settings);
                return true;
            }, timeout.Token);
        }

        private static void VerifySlideChordStyles()
        {
            var mixed = new PlayfieldSchedule(Chart("1/3>1[8:1],"));
            TestAssert.True(mixed.Style(0).EachHead && mixed.Style(1).EachHead,
                "A TAP paired with a SLIDE gives both notes an EACH head.");
            TestAssert.True(!mixed.Style(1).EachTrack,
                "A TAP paired with a SLIDE leaves the solitary track in its normal color.");

            var shared = new PlayfieldSchedule(Chart("1pp3[4:1]*qq7[4:1],"));
            TestAssert.True(shared.Style(0) is { DoubleHead: true, EachHead: false, EachTrack: true }
                && shared.Style(1).EachTrack, "Two paths sharing their only head use a normal double star and EACH tracks.");

            var sharedWithTap = new PlayfieldSchedule(Chart("1/6-4[8:1]*-8[8:1],"));
            TestAssert.True(sharedWithTap.Style(1) is { DoubleHead: true, EachHead: true, EachTrack: true },
                "A head shared by two paths uses the EACH double star when another note is present.");

            var touchChord = new PlayfieldSchedule(Chart("1/C,"));
            TestAssert.True(touchChord.Combo(1.01) == 1 && touchChord.Combo(1.06) == 2,
                "The visible combo adds TOUCH when its confirmation completes.");

            var overlapping = new PlayfieldSchedule(Chart("{128}1`2,3/Ch[4:1]/4-8[4:1],"));
            TestAssert.True(!overlapping.Style(1).EachHead && overlapping.RingPair(1) is null
                && overlapping.Style(2).EachHead && overlapping.RingPair(2) == new PlayfieldSchedule.Pair(3, 4),
                "Only notes within the same source chord can share an EACH skin and ring connector.");

            var noHeadChord = new PlayfieldSchedule(Chart("2h[4:1]/5?-1[4:1],"));
            TestAssert.True(!noHeadChord.Style(0).EachHead && noHeadChord.RingPair(0) is null,
                "A headless slide does not change a HOLD to EACH or draw a chord connector.");

            var minedChord = new PlayfieldSchedule(Chart("2m/3/8,"));
            TestAssert.True(minedChord.Style(1).EachHead && minedChord.RingPair(0) is null
                && minedChord.RingPair(1) == new PlayfieldSchedule.Pair(3, 8),
                "An ordinary chord connects its playable heads, skipping the mine.");

            var minedPath = new PlayfieldSchedule(Chart("1-3[4:1]/5-7m[4:1],"));
            TestAssert.True(!minedPath.Style(0).EachTrack && minedPath.Style(1).EachHead,
                "A mine slide path does not turn the other path yellow but its playable head still joins the chord.");
        }

        private static void VerifyPreparedWindows()
        {
            var chart = Chart("1-5[-0.75##0.25],");
            var note = chart.Notes.Single();
            TestAssert.True(note.EndTime < note.Time, "The fixture has a slide with a signed absolute wait.");
            var schedule = new PlayfieldSchedule(chart);
            var ringLead = PlayfieldPose.MajViewAppearance.Travel / PlayfieldPose.RingSpeed(7);
            var visible = new List<int>();
            foreach (var rate in new[] { .1, 1d, 2d })
            {
                var headEffectEnd = note.Time + PlayfieldEffects.RingImpactDuration * rate;
                schedule.Collect(headEffectEnd + .001, ringLead, 7, rate, visible);
                TestAssert.Equal(0, visible.Count, "The slide is culled after its head effect finishes.");
                schedule.Collect(headEffectEnd - .001, ringLead, 7, rate, visible);
                TestAssert.True(visible.SequenceEqual(new[] { 0 }),
                    "Seeking back restores the head effect even when the slide's tail was earlier.");
            }
        }

        private static void VerifySlideRailOcclusion(MajMusicPlayfield field, ChartPracticeOptions settings)
        {
            // Both halves of each mirrored loop cross near the centre before its guide star starts to move.
            using var skin = ChartSkin.LoadBuiltIn(ChartSkinPreset.Standard);
            field.SetSkin(skin);
            field.SetChart(Chart("1pp4[16:5]/8qq5[16:5],"));
            field.SetFrame(1.1, settings);
            using var frame = SKBitmap.Decode(Capture(field));
            TestAssert.True(frame.GetPixel(206, 189).Red > 210 && frame.GetPixel(198, 211).Red < 205,
                "The incoming EACH chevron covers the return leg at the mirrored pp/qq crossing.");
            field.SetSkin(null);
        }

        private static void VerifySlideTrackPoses()
        {
            var routes = new SlideRoutes();
            SlideRoutes.Track Route(string body)
            {
                var segment = Chart(body + ",").Notes.Single().SlideSegments[^1];
                return routes.Get(segment);
            }

            SlideResultPose Pose(string body) =>
                Route(body).ResultPose ?? throw new InvalidOperationException("The route is missing its completion pose.");

            TestAssert.True(Route("1p6[4:1]").Arrows.All(arrow => arrow.FlipX)
                && Route("1q4[4:1]").Arrows.All(arrow => !arrow.FlipX),
                "The p/q asset's local sprite reflection composes with the route's mirrored parent.");
            var angled = Route("1V72[4:1]").Arrows;
            var unreflectedAngle = SlideRouteCoordinates.Arrows[37][13].Degrees * Math.PI / 180;
            TestAssert.True(!angled[12].FlipX && !angled[13].FlipX
                && Math.Abs(angled[13].Rotation - unreflectedAngle - Math.PI) < .0001
                && Route("1V74[4:1]").Arrows[13].FlipX,
                "An angled route's second-leg arrows apply their template's own axis reflections.");

            var loop = Route("1pp4[4:1]");
            TestAssert.True(loop.DrawRuns.SequenceEqual(new[] { new SlideRoutes.ArrowRun(33, 49, -1), new SlideRoutes.ArrowRun(0, 33, 0) })
                && loop.FirstVisibleArrow(.8) == 40,
                "The return leg draws underneath the start, while the star removes markers in travel order.");
            var straight = Pose("1-3[4:1]");
            TestAssert.True(straight is { Kind: SlideResultKind.Straight, Right: true } && Math.Abs(straight.Center.X - 3.45) < .001
                && Math.Abs(straight.Center.Y + .2) < .001 && Math.Abs(straight.Rotation - 1.17553) < .001,
                "Straight completion uses the authored anchor and face instead of the end of the path.");

            var mirrored = Pose("5q1[4:1]");
            TestAssert.True(Math.Abs(mirrored.Center.X - .52326) < .001
                && Math.Abs(mirrored.Center.Y + 2.88500) < .001,
                "The mirrored success ribbon shifts along the normal of its final facing.");

            var clockwise = Pose("1>4[4:1]");
            var counterclockwise = Pose("1<6[4:1]");
            TestAssert.True(clockwise is { Kind: SlideResultKind.Arc, Right: true }
                && counterclockwise is { Kind: SlideResultKind.Arc, Right: false } && counterclockwise.Center.X < -4.6,
                "The mirrored arc uses the left completion sprite at the mirrored anchor.");

            var upperWifi = Pose("3w7[4:1]");
            var lowerWifi = Pose("7w3[4:1]");
            TestAssert.True(upperWifi is { Kind: SlideResultKind.Wifi, Right: true }
                && lowerWifi is { Kind: SlideResultKind.Wifi, Right: false }
                && Math.Abs(Math.Sqrt(lowerWifi.Center.X * lowerWifi.Center.X + lowerWifi.Center.Y * lowerWifi.Center.Y) - 4.1915) < .001,
                "Wi-Fi uses the up or down completion sprite at its authored radius.");

            var arc = Route("1>4[4:1]");
            var finalArrow = arc.Arrows.Length - 1;
            TestAssert.Equal(finalArrow - 1, arc.FirstVisibleArrow((finalArrow - 1.5) / arc.Arrows.Length),
                "Arc markers before the final step clear as the star passes them.");
            TestAssert.Equal(finalArrow, arc.FirstVisibleArrow(.999),
                "The final arc marker remains present until the slide segment ends.");

            var clock = new PlayfieldNoteFrames(TimeProvider.System);
            clock.SetPlayback(1, true);
            clock.BeginFrame();
            var route = arc.Routes[0];
            var previous = route.Pose((finalArrow - .4) / arc.Arrows.Length);
            clock.GuideRotation(0, 0, previous.Rotation, true);
            clock.BeginFrame();
            var tip = route.Pose(.999);
            TestAssert.True(tip.Point != previous.Point && tip.Rotation != previous.Rotation
                && clock.GuideRotation(0, 0, tip.Rotation, false) == previous.Rotation,
                "The guide star travels past the final marker without snapping to its nominal end angle.");
            TestAssert.Equal(-Math.PI / 2, clock.GuideRotation(0, 1, tip.Rotation, false),
                "A new segment cannot inherit a previous segment's tip rotation.");
            clock.SetPlayback(2, false);
            clock.BeginFrame();
            TestAssert.Equal(-Math.PI / 2, clock.GuideRotation(0, 0, tip.Rotation, false),
                "Seeking straight to the tail uses the Star_Slide prefab's initial rotation.");

            TestAssert.True(Pose("1-4[4:1]>6[4:1]").Kind == SlideResultKind.Arc,
                "The last segment supplies the completion pose of a chained slide.");

            TestAssert.True(Pose("1CK5[4:4]") is { Kind: SlideResultKind.Straight, Right: false }
                && Pose("1Q9K4[4:1]") is { Kind: SlideResultKind.Arc, Right: true },
                "A custom slide chooses its completion sprite from its terminal leg and end sensor.");
        }

        private static void VerifyLiveEffectClock(MajMusicPlayfield field, ChartPracticeOptions settings)
        {
            field.SetChart(Chart("1,"));
            field.SetPlaybackFrame(.98, settings, 1, 1);
            field.SetPlaybackFrame(1.20, settings, 1, 1);
            var started = Capture(field);
            var slow = settings with { Speed = .5 };
            field.SetPlaybackFrame(1.20, slow, 1, 1);
            TestAssert.True(started.SequenceEqual(Capture(field)),
                "A requested speed change leaves the active TAP burst unchanged while the media uses the old rate.");
            field.SetPlaybackFrame(1.20, slow, .5, 1);
            TestAssert.True(started.SequenceEqual(Capture(field)),
                "A confirmed mid-burst slowdown preserves phase and its previously accumulated visibility interval.");
            field.SetPlaybackFrame(1.23, slow, .5, 1);
            var slowed = Capture(field);
            field.SetPlaybackFrame(1.23, slow with { Speed = 2 }, 0, 1);
            TestAssert.True(slowed.SequenceEqual(Capture(field)),
                "Changing the selected speed while paused preserves the current pose.");
            field.SetPlaybackFrame(1.23, slow, 0, 2);
            var sought = Capture(field);
            TestAssert.True(!sought.SequenceEqual(slowed),
                "Seeking clears animation timing carried by the previous playback run.");
            field.SetFrame(1.23, slow);
            TestAssert.True(sought.SequenceEqual(Capture(field)), "A seek renders the same frame as direct preview.");
            field.SetFrame(1.26, settings);
            TestAssert.True(slowed.SequenceEqual(Capture(field)),
                "At half speed, .03 additional song seconds advance the running burst by .06 seconds.");

            var clock = new PlayfieldEffectClock();
            clock.Sample(5, 2, 1);
            clock.Sample(5, 1, 1);
            TestAssert.True(Math.Abs(clock.AgeAt(5.1, 2, 1) - 1.6) < 1e-8,
                "An already held note keeps its pre-boundary elapsed time even on the first rendered frame.");
            TestAssert.Equal(2d, clock.CullRate(5.2, 1), "A recent faster segment extends the candidate effect window.");
            TestAssert.Equal(1d, clock.CullRate(8, 1), "Stale faster segments do not extend the candidate window.");
        }

        private static void VerifyStarFrameClock()
        {
            var timer = new RingTestTimeProvider();
            var clock = new PlayfieldNoteFrames(timer);
            clock.Reset();
            clock.SetPlayback(0, true);
            clock.BeginFrame();
            timer.Advance(.02);
            clock.BeginFrame();
            CheckAge(1, .02);
            timer.Advance(.04);
            clock.BeginFrame();
            CheckAge(1, .06);
            CheckAge(2, .04);
            clock.SetPlayback(0, false);
            timer.Advance(.25);
            clock.BeginFrame();
            CheckAge(1, .16);
            clock.SetPlayback(1, false);
            timer.Advance(.01);
            clock.BeginFrame();
            CheckAge(1, .01);
            clock.SetPlayback(1, true);
            timer.Advance(.02);
            clock.BeginFrame();
            CheckAge(1, .02);
            TestAssert.True(Math.Abs(PlayfieldPose.StarHeadRotation(.125, .25) - Math.PI / 2) < 1e-8
                && Math.Abs(PlayfieldPose.StarHeadRotation(.00025, .0005) - Math.PI / 2) < 1e-8
                && Math.Abs(PlayfieldPose.TapStarRotation(.45) + Math.PI) < 1e-8,
                "Slide heads rotate clockwise by half a turn per segment duration and forced rotating TAPs counterclockwise at 400 degrees per second.");
            void CheckAge(int index, double expected)
            {
                TestAssert.True(Math.Abs(clock.VisibleSeconds(index) - expected) < 1e-8,
                    $"Visible head {index} must have accumulated {expected} Unity update seconds.");
            }
        }

        private static void VerifyHoldRingOnBrightCover(ChartPracticeOptions options)
        {
            using var coverStream = MakeTexture(SKColors.White);
            using var cover = new Bitmap(coverStream);
            var field = new MajMusicPlayfield();
            field.Measure(new Size(Side, Side));
            field.Arrange(new Rect(0, 0, Side, Side));
            field.SetCover(cover);
            field.SetChart(Chart("1h[4:5],"));
            field.SetFrame(1.083, options with { Shade = 0, ShowCombo = false });
            using var image = SKBitmap.Decode(Capture(field));
            var center = LanePixel(1, 4.8);
            var yellowPixels = 0;
            for (var y = (int)center.Y - 35; y <= center.Y + 35; y++)
            {
                for (var x = (int)center.X - 35; x <= center.X + 35; x++)
                {
                    // Sample beside the head, outside the width of the HOLD body.
                    var tangent = (x - center.X) * Math.Cos(Math.PI / 8) + (y - center.Y) * Math.Sin(Math.PI / 8);
                    if (tangent < .68 * Side / 10.8)
                    {
                        continue;
                    }
                    var c = image.GetPixel(x, y);
                    if (c.Red > 240 && c.Green > 220 && c.Blue < 220)
                    {
                        yellowPixels++;
                    }
                }
            }
            TestAssert.True(yellowPixels > 10, "A translucent yellow HOLD ring remains visible over white artwork.");
        }

        private static void VerifyRenderedHoldEmitter(ChartPracticeOptions options)
        {
            var timer = new RingTestTimeProvider();
            var field = new MajMusicPlayfield(timer);
            field.Measure(new Size(Side, Side));
            field.Arrange(new Rect(0, 0, Side, Side));
            Check("1h[4:5],", 1);
            Check("Ch[4:5],", 1 + PlayfieldPose.TouchConvergence(options.TouchSpeed));

            void Check(string notes, double activation)
            {
                field.SetChart(Chart(notes));
                var early = OnContact(1, .010);
                var late = OnContact(2, .050);
                TestAssert.True(!early.SequenceEqual(late),
                    $"The {notes} emitter advances by the observed frame delta when the head arrives or the fans close.");

                byte[] OnContact(int revision, double delta)
                {
                    field.SetPlaybackFrame(activation - .005, options, 1, revision);
                    Capture(field);
                    timer.Advance(delta);
                    field.SetPlaybackFrame(activation, options, 1, revision);
                    return Capture(field);
                }
            }
        }

        private static void VerifyRingGuideActivation()
        {
            var frames = new PlayfieldNoteFrames(new RingTestTimeProvider());
            frames.SetPlayback(1, true);
            frames.BeginFrame();
            TestAssert.True(frames.ShowsRingGuide(2, true), "A growing head activates its lane guide.");
            frames.BeginFrame();
            TestAssert.True(frames.ShowsRingGuide(2, false) && !frames.ShowsRingGuide(3, false),
                "An activated guide stays visible on the judgment ring and a head that skipped its growth window has no guide.");
            frames.SetPlayback(2, false);
            frames.BeginFrame();
            TestAssert.True(!frames.ShowsRingGuide(2, false), "Seeking directly to the same HOLD rebuilds it with its guide hidden.");
        }

        private static void VerifyStarTextureBounds(ChartPracticeOptions options)
        {
            // The intentionally rectangular texture makes it obvious if a saved prefab size is used instead.
            using var skin = ChartSkin.Load(file => file == "StarSkins/star.png"
                ? MakeTexture(SKColors.Lime, 160, 40) : null)!;
            var field = new MajMusicPlayfield();
            field.Measure(new Size(Side, Side));
            field.Arrange(new Rect(0, 0, Side, Side));
            field.SetSkin(skin);
            field.SetChart(Chart("1$$,"));
            field.SetScrubFrame(1, options);
            var center = LanePixel(1, 4.8);
            var unit = Side / 10.8;
            using var image = SKBitmap.Decode(Capture(field));
            bool IsGreen(double dx, double dy)
            {
                var color = image.GetPixel((int)(center.X + dx * unit), (int)(center.Y + dy * unit));
                return color.Green > 220 && color.Red < 40;
            }
            TestAssert.True(IsGreen(.7, 0) && !IsGreen(0, .3), "A newly sought rotating star starts upright at the sprite's own 100 PPU size.");
        }

        private static void VerifyRenderedTouchClock(ChartPracticeOptions settings)
        {
            var timer = new RingTestTimeProvider();
            var field = new MajMusicPlayfield(timer);
            field.Measure(new Size(Side, Side));
            field.Arrange(new Rect(0, 0, Side, Side));
            field.SetChart(Chart("E7,"));
            var trigger = 1.05;
            field.SetPlaybackFrame(trigger - .001, settings, 1, 1);
            Capture(field);
            timer.Advance(.020);
            field.SetPlaybackFrame(trigger + .001, settings, 1, 1);
            var live = Capture(field);

            field.SetFrame(trigger + .001, settings);
            TestAssert.True(!live.SequenceEqual(Capture(field)),
                "A newly spawned touch advances even when the music has only just crossed its trigger.");
            field.SetFrame(trigger + .020, settings);
            TestAssert.True(live.SequenceEqual(Capture(field)),
                "The sparks and the ring of a touch share the activation frame's full animation step.");
        }

        private static void VerifyRenderedRingClock(ChartPracticeOptions settings)
        {
            var early = Replay(.006);
            var late = Replay(.037);
            TestAssert.True(early.First.SequenceEqual(late.First) && early.Advanced.SequenceEqual(late.Advanced),
                "The same elapsed animation phase must draw the same BREAK pose regardless of when the rendered frame first crossed the note.");

            (byte[] First, byte[] Advanced) Replay(double crossing)
            {
                var clock = new RingTestTimeProvider();
                var playfield = new MajMusicPlayfield(clock);
                playfield.Measure(new Size(Side, Side));
                playfield.Arrange(new Rect(0, 0, Side, Side));
                playfield.SetChart(Chart("1b,"));
                playfield.SetPlaybackFrame(.98, settings, 1, 1);
                var before = Capture(playfield);
                clock.Advance(.02 + crossing);
                playfield.SetPlaybackFrame(1 + crossing, settings, 1, 1);
                var first = Capture(playfield);
                TestAssert.True(!first.SequenceEqual(before), "The first rendered frame after the hit starts the effect immediately.");

                clock.Advance(.07);
                playfield.SetPlaybackFrame(1.07 + crossing, settings, 1, 1);
                var advanced = Capture(playfield);
                TestAssert.True(!advanced.SequenceEqual(first), "The effect must advance after its activation frame.");

                playfield.SetPlaybackFrame(1.07 + crossing, settings, 0, 1);
                clock.Advance(2);
                TestAssert.True(advanced.SequenceEqual(Capture(playfield)), "A paused effect holds its last displayed pose.");

                playfield.SetPlaybackFrame(1.07 + crossing, settings, 0, 2);
                var sought = Capture(playfield);
                playfield.SetFrame(1.07 + crossing, settings);
                TestAssert.True(sought.SequenceEqual(Capture(playfield)), "A seek discards the live activation and samples the chart pose.");

                return (first, advanced);
            }
        }

        private sealed class RingTestTimeProvider : TimeProvider
        {
            private long _ticks;

            public override long TimestampFrequency => TimeSpan.TicksPerSecond;
            public override long GetTimestamp() => _ticks;
            internal void Advance(double seconds) => _ticks += TimeSpan.FromSeconds(seconds).Ticks;
        }

        private static void VerifySlideActivationFrame()
        {
            var timer = new RingTestTimeProvider();
            var clock = new PlayfieldJudgmentClock(timer);
            clock.SetPlayback(.982, true, 1);
            clock.BeginFrame(.982);
            clock.EndFrame();
            timer.Advance(.020);
            clock.BeginFrame(1.001);
            TestAssert.True(Math.Abs(clock.ClipAge(1, .001) - .020) < 1e-8,
                "A new slide ribbon consumes the full rendered frame even just after the audio crosses its end.");
            clock.EndFrame();
            timer.Advance(.016);
            clock.BeginFrame(1.011);
            TestAssert.True(Math.Abs(clock.ClipAge(1, .011) - .036) < 1e-8,
                "The ribbon advances on animation time as the sampled audio clock moves in uneven steps.");
            clock.EndFrame();
            timer.Advance(.250);
            clock.BeginFrame(1.041);
            TestAssert.True(Math.Abs(clock.ClipAge(1, .041) - .136) < 1e-8,
                "A slow render advances an Animator by Unity's capped frame delta.");
            clock.EndFrame();
            clock.SetPlayback(1.004, false, 2);
            clock.BeginFrame(1.004);
            TestAssert.Equal(.004, clock.ClipAge(1, .004), "A paused seek reconstructs the ribbon at the selected source time.");
        }

        private static void VerifySlideJudgmentFade(MajMusicPlayfield field, ChartPracticeOptions settings)
        {
            var chart = Chart("1-3[4:1],");
            var tail = chart.Notes.Single().EndTime;
            field.SetChart(chart);
            field.SetFrame(tail + .15, settings);
            using var opaque = SKBitmap.Decode(Capture(field));
            field.SetFrame(tail + PlayfieldEffects.SlideDuration, settings);
            var bareFrame = Capture(field);
            using var bare = SKBitmap.Decode(bareFrame);

            const double middleOfFade = (.25 + PlayfieldEffects.SlideDuration) / 2;
            field.SetFrame(tail + middleOfFade, settings);
            var halfFrame = Capture(field);
            using var half = SKBitmap.Decode(halfFrame);
            var coverage = 0;
            var differences = 0;
            for (var y = 0; y < Side; y++)
            {
                for (var x = 0; x < Side; x++)
                {
                    var full = opaque.GetPixel(x, y);
                    var background = bare.GetPixel(x, y);
                    if (Math.Abs(full.Red - background.Red) <= 60)
                    {
                        continue;
                    }
                    coverage++;
                    var faded = half.GetPixel(x, y);
                    if (Math.Abs(2 * faded.Red - full.Red - background.Red) > 4
                        || Math.Abs(2 * faded.Green - full.Green - background.Green) > 4
                        || Math.Abs(2 * faded.Blue - full.Blue - background.Blue) > 4)
                    {
                        differences++;
                    }
                }
            }
            TestAssert.True(coverage > 300 && differences < coverage / 100,
                $"The ribbon, edge and letters fade together over the board. {differences}/{coverage} pixels differed from 50% group opacity.");
            field.SetFrame(tail + middleOfFade / 2, settings with { Speed = .5 });
            TestAssert.True(halfFrame.SequenceEqual(Capture(field)), "The fade follows elapsed animation time at half speed.");
            field.SetFrame(tail + PlayfieldEffects.SlideDuration / 2, settings with { Speed = .5 });
            TestAssert.True(bareFrame.SequenceEqual(Capture(field)), "The entire ribbon disappears after the clip's last key at half speed.");
        }

        private static void VerifyComboDigitLayout(MajMusicPlayfield field, ChartPracticeOptions settings)
        {
            const string eightTaps = "1/2/3/4/5/6/7/8,";
            var narrow = Measure("{128}" + string.Concat(Enumerable.Repeat(eightTaps, 138)) + "1/2/3/4/5/6/7,");
            var wide = Measure("{128}" + string.Concat(Enumerable.Repeat(eightTaps, 1111)));
            TestAssert.True(narrow > 0 && wide > narrow + 5,
                $"Wide digits should take up more space than narrow ones. Observed 1111 and 8888 widths: {narrow}px, {wide}px.");

            int Measure(string counts)
            {
                field.SetChart(Chart(counts));
                field.SetFrame(23, settings with { ShowCombo = true });
                using var frame = SKBitmap.Decode(Capture(field));
                var left = Side;
                var right = 0;
                for (var y = Side / 2 - 17; y <= Side / 2 + 12; y++)
                {
                    for (var x = Side / 2 - 60; x <= Side / 2 + 60; x++)
                    {
                        if (frame.GetPixel(x, y) == new SKColor(0xCA, 0x3E, 0x7C))
                        {
                            left = Math.Min(left, x);
                            right = Math.Max(right, x);
                        }
                    }
                }
                TestAssert.True(left <= right && Math.Abs((left + right) / 2 - Side / 2) <= 4,
                    "The bundled combo glyphs must be visible and centered.");
                return right - left + 1;
            }
        }

        private static void VerifyEffects(MajMusicPlayfield field, ChartPracticeOptions settings)
        {
            var lane = LanePixel(1, 4.8);
            bool HasHitLight(SKBitmap frame) => HasColor(frame, lane, 51, IsGoldLight);
            bool HasHoldHalo(SKBitmap frame, SKPoint center) =>
                HasColor(frame, new SKPoint(center.X + 31, center.Y), 3, IsGoldLight);
            static bool IsGoldLight(SKColor color) => color.Red >= 65 && color.Green >= 55 && color.Green - color.Blue > 16;

            field.SetChart(Chart("1,"));
            field.SetFrame(1.26, settings);
            var impact = Capture(field);
            using (var tap = SKBitmap.Decode(impact))
            {
                TestAssert.True(HasHitLight(tap), "The tap's outline remains faintly visible during its final fade.");
            }
            field.SetFrame(1.34, settings);
            using (var settled = SKBitmap.Decode(Capture(field)))
            {
                TestAssert.True(!HasHitLight(settled), "A tap's animator is transparent by 340 ms.");
            }
            field.SetFrame(1.26, settings);
            TestAssert.True(impact.SequenceEqual(Capture(field)), "Seeking back gives the same judged tap burst.");
            field.SetFrame(1.26, settings with { Speed = .5 });
            using (var slow = SKBitmap.Decode(Capture(field)))
            {
                TestAssert.True(!HasHitLight(slow),
                    "At half speed the hit effect has already played for twice as long at the same song position.");
            }
            field.SetFrame(1.52, settings with { Speed = 2 });
            TestAssert.True(impact.SequenceEqual(Capture(field)), "The tap burst still lasts the same elapsed time at double speed.");

            field.SetChart(Chart("1h[2:1],"));
            field.SetFrame(.99, settings);
            using (var beginning = SKBitmap.Decode(Capture(field)))
            {
                TestAssert.True(!HasHitLight(beginning), "A hold does not glow before its head arrives.");
            }
            field.SetFrame(1.04, settings);
            using (var held = SKBitmap.Decode(Capture(field)))
            {
                TestAssert.True(HasHitLight(held), "A prewarmed emitter shows a soft pulse as soon as the hold begins.");
            }

            field.SetChart(Chart("1h[16:1]/4h[16:1],"));
            field.SetFrame(.998, settings);
            using (var before = SKBitmap.Decode(Capture(field)))
            {
                TestAssert.True(!HasHoldHalo(before, lane), "An advanced particle phase does not start the halo before the hold head.");
            }
            var otherLane = LanePixel(4, 4.8);
            foreach (var time in new[] { 1.097, 1.105, 1.124 })
            {
                field.SetFrame(time, settings);
                using var held = SKBitmap.Decode(Capture(field));
                TestAssert.True(HasHoldHalo(held, lane) && HasHoldHalo(held, otherLane),
                    "Both short holds stay lit across a particle emission and up to the tail.");
            }

            field.SetChart(Chart("1b,"));
            field.SetFrame(1.26, settings);
            using (var breaking = SKBitmap.Decode(Capture(field)))
            {
                TestAssert.True(HasHitLight(breaking), "A break still shows its hollow-star impact in the fade.");
            }
            field.SetFrame(1.34, settings);
            using (var settled = SKBitmap.Decode(Capture(field)))
            {
                TestAssert.True(!HasHitLight(settled), "A break is transparent at the same time as an ordinary tap.");
            }

            field.SetFrame(1.1, settings);
            var breakImpact = Capture(field);
            field.SetChart(Chart("1/1b,"));
            TestAssert.True(breakImpact.SequenceEqual(Capture(field)), "A simultaneous TAP keeps the lane's BREAK impact.");
            field.SetChart(Chart("1b/1,"));
            TestAssert.True(breakImpact.SequenceEqual(Capture(field)), "The BREAK impact is independent of chord token order.");

            var touchCenter = new SKPoint(Side / 2, Side / 2);
            static bool IsGoldEffect(SKColor color) => color.Red > 100 && color.Green > 70 && color.Green - color.Blue > 20;
            static bool IsChroma(SKColor color) => Math.Max(color.Red, Math.Max(color.Green, color.Blue)) -
                Math.Min(color.Red, Math.Min(color.Green, color.Blue)) > 50;
            field.SetChart(Chart("C,"));
            field.SetFrame(1.11, settings);
            using (var touch = SKBitmap.Decode(Capture(field)))
            {
                TestAssert.True(HasColor(touch, touchCenter, 40, IsGoldEffect),
                    "TOUCH produces the reference's gold pulse and sparks after the confirmation window.");
            }
            field.SetFrame(1.31, settings);
            using (var expired = SKBitmap.Decode(Capture(field)))
            {
                TestAssert.True(!HasColor(expired, touchCenter, 40, IsGoldEffect),
                    "The TOUCH pulse is removed at its quarter-second destruction key.");
            }

            var aboveTouch = new SKPoint(Side / 2, Side / 5);
            var comboSettings = settings with { ShowCombo = true };
            field.SetFrame(1.4, comboSettings);
            using var comboOnly = SKBitmap.Decode(Capture(field));
            field.SetChart(Chart("Cf,"));
            field.SetFrame(1.4, comboSettings);
            using (var withFireworks = SKBitmap.Decode(Capture(field)))
            {
                var tintedComboPixels = 0;
                var comboInk = new SKColor(0xCA, 0x3E, 0x7C);
                for (var y = Side / 2 - 40; y < Side / 2 + 10; y++)
                {
                    for (var x = Side / 2 - 30; x < Side / 2 + 30; x++)
                    {
                        if (comboOnly.GetPixel(x, y) == comboInk && withFireworks.GetPixel(x, y) != comboInk)
                        {
                            tintedComboPixels++;
                        }
                    }
                }
                TestAssert.True(tintedComboPixels > 20, "The active Hanabi flash blends over the combo lettering.");
            }
            field.SetFrame(1.12, settings);
            using (var flash = SKBitmap.Decode(Capture(field)))
            {
                TestAssert.True(HasColor(flash, touchCenter, 40, IsChroma) && !HasColor(flash, aboveTouch, 14, IsChroma),
                    "Hanabi begins with a local flash and waits 100 ms before drawing its rays.");
            }
            field.SetFrame(1.55, settings);
            using (var fireworks = SKBitmap.Decode(Capture(field)))
            {
                TestAssert.True(HasColor(fireworks, aboveTouch, Side / 8, IsChroma),
                    "Fireworks reach beyond a touch sensor's local hit ring and remain visible past 500 ms.");
            }

            using var skin = ChartSkin.LoadBuiltIn(ChartSkinPreset.Standard);
            field.SetSkin(skin);
            var slide = Chart("1-5[4:1],");
            field.SetChart(slide);
            field.SetFrame(slide.Notes[0].EndTime + .16, settings);
            var standardResult = Capture(field);
            using (var result = SKBitmap.Decode(standardResult))
            {
                TestAssert.True(HasColor(result, LanePixel(5, 3.55), Side / 8,
                    static color => color.Red >= 230 && color.Green is > 110 and < 200 && color.Blue < 45),
                    "The completed slide displays the orange JUST PERFECT ribbon at its directional anchor.");
            }
            using var dxSkin = ChartSkin.LoadBuiltIn(ChartSkinPreset.Dx);
            field.SetSkin(dxSkin);
            TestAssert.True(standardResult.SequenceEqual(Capture(field)),
                "The autoplay judgement ribbon is the same for both note skins.");
            field.SetSkin(null);
        }

        private static void VerifyRingJudgment(MajMusicPlayfield field, ChartPracticeOptions settings)
        {
            for (var lane = 1; lane <= 8; lane++)
            {
                field.SetChart(Chart($"{lane},"));
                field.SetFrame(1.14, settings);
                using var frame = SKBitmap.Decode(Capture(field));
                TestAssert.True(HasTrail(frame, lane, false),
                    $"The independent judgment trail must appear at its rotated position on lane {lane}.");
            }

            field.SetChart(Chart("1b,"));
            field.SetFrame(1.117, settings);
            using (var flash = SKBitmap.Decode(Capture(field)))
            {
                TestAssert.True(HasTrail(flash, 1, true), "BREAK adds a red trail on the authored flash frames.");
            }
            field.SetFrame(1.15, settings);
            using (var between = SKBitmap.Decode(Capture(field)))
            {
                TestAssert.True(HasTrail(between, 1, false)
                    && !HasTrail(between, 1, true), "BREAK keeps the pink base trail between red flashes.");
            }

            field.SetFrame(1.285, settings);
            using var expired = SKBitmap.Decode(Capture(field));
            TestAssert.True(!HasTrail(expired, 1, false) && !HasTrail(expired, 1, true),
                "The large trail fades before the smaller impact sprites finish.");

            static bool HasTrail(SKBitmap bitmap, int lane, bool breakOverlay)
            {
                var center = PlayfieldCoordinates.AtLane(lane, 3.92);
                var direction = PlayfieldCoordinates.Angle(lane) + 109 * Math.PI / 180;
                var offset = PlayfieldCoordinates.Polar(direction, PlayfieldCoordinates.JudgmentRadius);
                var point = center + new Vector(offset.X, offset.Y);
                const double projection = Side / 10.8;
                var sample = new SKPoint((float)(Side / 2 + point.X * projection),
                    (float)(Side / 2 + point.Y * projection));
                return HasColor(bitmap, sample, 3, color => breakOverlay
                    ? color.Blue >= 4 && color.Red >= color.Blue + 4 && color.Red <= 22
                    : color.Blue >= 4 && color.Red == color.Blue && color.Green < color.Blue);
            }
        }

        private static void VerifyTouchHoldReleaseLayer(MajMusicPlayfield field, ChartPracticeOptions settings)
        {
            field.SetChart(Chart("{4}Ch[4:1],"));
            field.SetFrame(1.583, settings);
            using var release = SKBitmap.Decode(Capture(field));
            field.SetChart(Chart("{4}Ch[4:1],C,"));
            field.SetFrame(1.583, settings);
            using var overlap = SKBitmap.Decode(Capture(field));

            var palePixels = 0;
            var darkenedPixels = 0;
            for (var y = Side / 2 - 39; y < Side / 2 + 39; y++)
            {
                for (var x = Side / 2 - 39; x < Side / 2 + 39; x++)
                {
                    var rim = release.GetPixel(x, y);
                    if (rim.Red < 225 || rim.Blue < 145)
                    {
                        continue;
                    }
                    palePixels++;
                    if (overlap.GetPixel(x, y).Blue < rim.Blue - 2)
                    {
                        darkenedPixels++;
                    }
                }
            }

            TestAssert.True(palePixels > 25 && darkenedPixels == 0,
                $"The release rim stays above the amber TOUCH pulse. {darkenedPixels} of {palePixels} rim pixels darkened.");
        }

        private static void VerifySkin(MajMusicPlayfield field, ChartPracticeOptions settings)
        {
            using var sample = ChartSkin.Load(file => file switch
            {
                "TapSkins/tap.png" or "StarSkins/star.png" or "HoldSkins/hold.png" or "TouchHoldSkins/touchhold_border.png"
                    => MakeTexture(new SKColor(30, 247, 34)),
                "TapSkins/tap_each.png" => MakeTexture(new SKColor(68, 85, 255)),
                "TapSkins/tap_ex.png" or "StarSkins/star_ex.png" or "HoldSkins/hold_ex.png" => MakeTexture(SKColors.White),
                "NoteGuideSkins/Each.png" => MakeGuideMark(SKColors.Yellow),
                "NoteGuideSkins/Mine.png" => MakeGuideMark(SKColors.Violet),
                "NoteGuideSkins/Hold_Mine_End.png" => MakeTexture(SKColors.Magenta),
                "NoteGuideSkins/Hold_Break_End.png" => MakeTexture(SKColors.Orange),
                "WifiSkins/wifi_mine_0.png" => MakeTexture(SKColors.DeepSkyBlue),
                "WifiSkins/wifi_break_0.png" => MakeTexture(SKColors.Orange),
                _ => null
            });
            field.SetSkin(sample);
            field.SetChart(Chart("1,"));
            field.SetFrame(1, settings);
            var normal = LanePixel(1, 4.8);
            using (var taps = SKBitmap.Decode(Capture(field)))
            {
                TestAssert.True(HasColor(taps, normal, 12, static color => color.Green > 200 && color.Red < 60),
                    "The selected TAP sprite must appear at the judgment point.");
            }
            field.SetChart(Chart("1/3,"));
            using (var chord = SKBitmap.Decode(Capture(field)))
            {
                TestAssert.True(HasColor(chord, normal, 12, static color => color.Blue > 220 && color.Red < 100 && color.Green < 110),
                    "Simultaneous taps must use the EACH sprite.");
            }
            var pink = new SKColor(255, 172, 225);
            var yellow = new SKColor(255, 254, 119);
            var cyan = new SKColor(172, 251, 255);
            foreach (var (body, tint) in new[]
                     {
                         ("1x,", pink), ("1$x,", pink), ("1$$x,", pink), ("1x-5[4:1],", cyan),
                         ("1x/3,", yellow), ("1mx/3/5,", yellow), ("1bmx/3/5,", yellow),
                         ("1hmx[4:1]/3/5,", yellow), ("1m$$x/3/5,", yellow), ("1bmx,", pink)
                     })
            {
                field.SetChart(Chart(body));
                using var frame = SKBitmap.Decode(Capture(field));
                TestAssert.True(HasColor(frame, normal, 7, color => color == tint), $"Incorrect EX tint for {body}.");
            }
            foreach (var (body, tint) in new[]
                     {
                         ("1m,", SKColors.Violet), ("1m/3/5,", SKColors.Yellow),
                         ("1bm$/3/5,", SKColors.Yellow), ("1hm[64:1]/3/5,", SKColors.Violet)
                     })
            {
                field.SetChart(Chart(body));
                using var frame = SKBitmap.Decode(Capture(field));
                TestAssert.True(HasColor(frame, LanePixel(1, 3.2), 5, color => color == tint),
                    $"Incorrect approach guide for {body}.");
            }
            field.SetChart(Chart("1h[2:1],"));
            field.SetFrame(1.25, settings);
            using (var held = SKBitmap.Decode(Capture(field)))
            {
                TestAssert.True(HasColor(held, normal, 23, static color => color.Green > 200 && color.Red < 60),
                    "HOLD must use its skin while it is stretched or held at the ring.");
            }

            var minedHold = Chart("1bhm[1:1],");
            field.SetChart(minedHold);
            field.SetFrame(2.8, settings);
            var tail = PlayfieldPose.MajViewAppearance.Ring(2.8 - minedHold.Notes[0].EndTime, PlayfieldPose.RingSpeed(settings.NoteSpeed));
            using (var mine = SKBitmap.Decode(Capture(field)))
            {
                TestAssert.True(HasColor(mine, LanePixel(1, tail.Distance), 10, static color => color == SKColors.Magenta),
                    "A BREAK MINE hold uses the MINE tail sprite.");
            }

            var minedWifi = Chart("1w5mb[4:1],");
            field.SetChart(minedWifi);
            field.SetFrame(1.1, settings);
            var firstBar = new SlideRoutes().Get(minedWifi.Notes[0].SlideSegments[0]).Arrows[0].Center;
            var firstBarPixel = new SKPoint((float)(Side / 2 + firstBar.X * Side / 10.8),
                (float)(Side / 2 + firstBar.Y * Side / 10.8));
            using (var wifi = SKBitmap.Decode(Capture(field)))
            {
                TestAssert.True(HasColor(wifi, firstBarPixel, 12,
                        static color => color.Red < 70 && color.Green >= 145 && color.Blue >= 235),
                    "BREAK MINE Wi-Fi arrows use the MINE skin while the track waits.");
            }

            field.SetChart(Chart("Ch[1:1],"));
            var right = new SKPoint(Side / 2 + 31, Side / 2);
            var left = new SKPoint(Side / 2 - 31, Side / 2);
            field.SetFrame(.95, settings);
            using (var beforeTouch = SKBitmap.Decode(Capture(field)))
            {
                TestAssert.True(!HasLime(beforeTouch, right), "The TOUCH HOLD progress border starts hidden.");
            }
            field.SetFrame(2, settings);
            using (var halfTouch = SKBitmap.Decode(Capture(field)))
            {
                TestAssert.True(HasLime(halfTouch, right) && !HasLime(halfTouch, left),
                    "Halfway through a TOUCH HOLD, the border must reveal its clockwise half.");
            }

            using var stackedTouch = ChartSkin.Load(file => file switch
            {
                "TouchSkins/touch_mine.png" => MakeTexture(SKColors.Magenta),
                "TouchSkins/touch_break_point.png" => MakeTexture(SKColors.Lime),
                _ => null
            });
            field.SetSkin(stackedTouch);
            field.SetChart(Chart("{16}Cm,Cb,"));
            field.SetFrame(1.03, settings);
            using (var stack = SKBitmap.Decode(Capture(field)))
            {
                TestAssert.Equal(SKColors.Lime, stack.GetPixel(Side / 2, Side / 2),
                    "A touch point stays in front of an earlier note's overlapping fans.");
            }

            using var standard = ChartSkin.LoadBuiltIn(ChartSkinPreset.Standard);
            using var dx = ChartSkin.LoadBuiltIn(ChartSkinPreset.Dx);
            TestAssert.True(standard is not null && dx is not null, "Both skin packs must load from the app's embedded resources.");
            VerifyDxNoteSize(standard!, dx!);
            field.SetChart(Chart("1/3/A1/6h[4:1],"));
            field.SetFrame(1, settings);
            field.SetSkin(standard);
            var standardFrame = Capture(field);
            field.SetSkin(dx);
            var dxFrame = Capture(field);
            TestAssert.True(!standardFrame.SequenceEqual(dxFrame), "DX must draw visibly different pixels at the same chart time.");
            field.SetSkin(standard);
            TestAssert.True(standardFrame.SequenceEqual(Capture(field)), "Returning to Standard must restore the same pixels.");
            field.SetChart(Chart("1,"));
            field.SetFrame(.97, settings);
            using var standardTap = ChartSkin.Load(file => file == "TapSkins/tap.png" ? MakePaddedTap(122) : null);
            using var dxTap = ChartSkin.Load(file => file == "TapSkins/tap.png" ? MakePaddedTap(180) : null);
            var standardArea = CountTapPixels(standardTap);
            var dxArea = CountTapPixels(dxTap);
            TestAssert.True(standardArea > 0 && Math.Abs(standardArea - dxArea) <= standardArea * .1,
                "A DX TAP's extra transparent padding must not shrink its visible ink.");
            VerifyDxRingGrowth();
            field.SetSkin(null);

            var options = new ChartPracticeOptions { Skin = ChartSkinPreset.Dx };
            var saved = System.Text.Json.JsonSerializer.Serialize(options.Normalize());
            TestAssert.Equal(ChartSkinPreset.Dx, System.Text.Json.JsonSerializer.Deserialize<ChartPracticeOptions>(saved)!.Normalize().Skin,
                "The selected skin must survive saving and restoring the practice settings.");

            void VerifyDxRingGrowth()
            {
                var dxSettings = settings with { Skin = ChartSkinPreset.Dx };
                var speed = PlayfieldPose.RingSpeed(settings.NoteSpeed);
                var play = PlayfieldPose.PlayAppearance;
                var standardGrowth = PlayfieldPose.MajViewAppearance;
                var growthTime = 1 - PlayfieldCoordinates.JudgmentRadius / speed;
                var dxPose = play.Ring(growthTime - 1, speed);
                var dxHold = play.Hold(growthTime - 1, growthTime - 1.5, speed);
                TestAssert.True(Math.Abs(dxPose.Scale - .675375) < 1e-10 && dxHold.Scale == dxPose.Scale,
                    "The TAP head, star head and HOLD must use the Play growth rate in DX.");

                field.SetFrame(growthTime, settings);
                var standardGrowingArea = CountTapPixels(dxTap);
                field.SetFrame(growthTime, dxSettings);
                var dxGrowingArea = CountTapPixels(dxTap);
                TestAssert.True(standardGrowingArea > 0 && dxGrowingArea > standardGrowingArea * 1.5,
                    "At the same instant the DX TAP must render at Play's larger intermediate size.");

                var earlierTime = 1 - (play.Travel + standardGrowth.Travel) / (2 * speed);
                field.SetFrame(earlierTime, settings);
                TestAssert.Equal(0, CountTapPixels(dxTap), "Standard must still use the MajView appearance window.");
                field.SetFrame(earlierTime, dxSettings);
                TestAssert.True(CountTapPixels(dxTap) > 0, "DX notes must enter the render queue at Play's earlier appearance.");

                field.SetFrame(.97, dxSettings);
                TestAssert.Equal(dxArea, CountTapPixels(dxTap), "The fully grown DX TAP must retain its original size.");
            }

            int CountTapPixels(ChartSkin? skin)
            {
                field.SetSkin(skin);
                using var frame = SKBitmap.Decode(Capture(field));
                return frame.Pixels.Count(static pixel => pixel == SKColors.Lime);
            }

            static Stream MakePaddedTap(int size)
            {
                using var bitmap = new SKBitmap(size, size);
                bitmap.Erase(SKColors.Transparent);
                var edge = size / 2;
                bitmap.Erase(SKColors.Lime, new SKRectI(edge - 24, edge - 24, edge + 24, edge + 24));
                using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                return new MemoryStream(data.ToArray(), writable: false);
            }
        }

        /// <summary>Measures the playable ink in both shipped skin packs in chart units.</summary>
        /// <param name="standard">The Standard reference skin.</param>
        /// <param name="dx">The DX skin with its padded ring sprites.</param>
        private static void VerifyDxNoteSize(ChartSkin standard, ChartSkin dx)
        {
            VerifySameWidth(SkinPart.Tap, "TapSkins/tap.png");
            VerifySameWidth(SkinPart.Star, "StarSkins/star.png");
            VerifySameWidth(SkinPart.DoubleStar, "StarSkins/star_double.png");

            var dxStar = dx.Find(SkinPart.Star, SkinVariant.Normal)!;
            var dxEx = dx.FindEx(SkinPart.Star, ExTint.Slide)!;
            var headWidth = dx.RingSpriteSize(SkinPart.Star, dxStar, .7).Width / dxStar.PixelSize.Width;
            var overlayWidth = dx.RingSpriteSize(SkinPart.Star, dxEx, .7).Width / dxEx.PixelSize.Width;
            TestAssert.Equal(headWidth, overlayWidth, "A DX star and its EX overlay must grow at the same scale.");

            void VerifySameWidth(SkinPart part, string file)
            {
                var standardSprite = standard.Find(part, SkinVariant.Normal)!;
                var dxSprite = dx.Find(part, SkinVariant.Normal)!;
                var standardInk = VisibleWidth("Standard", file);
                var dxInk = VisibleWidth("DX", file);
                foreach (var scale in new[] { .4, 1d, 1.5 })
                {
                    var expected = standard.RingSpriteSize(part, standardSprite, scale).Width / standardSprite.PixelSize.Width * standardInk;
                    var actual = dx.RingSpriteSize(part, dxSprite, scale).Width / dxSprite.PixelSize.Width * dxInk;
                    TestAssert.True(expected > 0 && Math.Abs(actual - expected) < .001,
                        $"DX {part} art must match its Standard width at scale {scale}. Expected {expected:F3}, got {actual:F3}.");
                }
            }

            static int VisibleWidth(string skin, string file)
            {
                using var source = AssetLoader.Open(new Uri($"avares://MajMusicView/Assets/Skins/{skin}/{file}"));
                using var bitmap = SKBitmap.Decode(source);
                var left = bitmap.Width;
                var right = -1;
                for (var y = 0; y < bitmap.Height; y++)
                {
                    for (var x = 0; x < bitmap.Width; x++)
                    {
                        if (bitmap.GetPixel(x, y).Alpha >= 100)
                        {
                            left = Math.Min(left, x);
                            right = Math.Max(right, x);
                        }
                    }
                }
                return right - left + 1;
            }
        }

        private static void VerifyShine(MajMusicPlayfield field, ChartPracticeOptions settings)
        {
            var baseColor = new SKColor(72, 90, 120);
            using var skin = ChartSkin.Load(file => file is "TapSkins/tap_break.png" or "HoldSkins/hold.png"
                ? MakeTexture(baseColor) : null);
            field.SetSkin(skin);

            field.SetChart(Chart("1h[1:1],"));
            var body = LanePixel(1, 3);
            AssertBrightness(1, body, baseColor);
            AssertBrightness(1 + 8d / 60, body, new SKColor(94, 117, 156));
            AssertBrightness(1 + 16d / 60, body, baseColor);

            // The HOLD material and the emitter start together when HoldDrop observes the head.
            var timer = new RingTestTimeProvider();
            var live = new MajMusicPlayfield(timer);
            live.Measure(new Size(Side, Side));
            live.Arrange(new Rect(0, 0, Side, Side));
            live.SetSkin(skin);
            live.SetChart(Chart("1h[1:1],"));
            live.SetPlaybackFrame(.99, settings, 1, 1);
            Capture(live);
            timer.Advance(.064);
            live.SetPlaybackFrame(1, settings, 1, 1);
            using (var actual = SKBitmap.Decode(Capture(live)))
            {
                field.SetFrame(1.064, settings);
                using var expected = SKBitmap.Decode(Capture(field));
                var x = (int)body.X;
                var y = (int)body.Y;
                TestAssert.True(actual.GetPixel(x, y) == expected.GetPixel(x, y) && actual.GetPixel(x, y) != baseColor,
                    "The held body starts on the exact head frame and uses the observed animation step.");
                live.SetPlaybackFrame(1, settings, 0, 1);
                timer.Advance(.05);
                using var paused = SKBitmap.Decode(Capture(live));
                TestAssert.True(paused.GetPixel(x, y) != actual.GetPixel(x, y),
                    "Pausing keeps the head on the ring while its material continues to pulse.");
            }
            live.SetSkin(null);

            field.SetChart(Chart("1b,"));
            var speed = PlayfieldPose.RingSpeed(settings.NoteSpeed);
            var birth = 1 - PlayfieldPose.MajViewAppearance.Travel / speed;
            var peak = birth + 24d / 60;
            AssertBrightness(peak, LanePixel(1, 4.8 + (peak - 1) * speed), new SKColor(94, 117, 156));
            field.SetSkin(null);

            void AssertBrightness(double time, SKPoint position, SKColor expected)
            {
                field.SetFrame(time, settings);
                using var frame = SKBitmap.Decode(Capture(field));
                var actual = frame.GetPixel((int)position.X, (int)position.Y);
                TestAssert.True(Math.Abs(actual.Red - expected.Red) <= 1 && Math.Abs(actual.Green - expected.Green) <= 1 &&
                    Math.Abs(actual.Blue - expected.Blue) <= 1 && actual.Alpha == expected.Alpha,
                    $"Shine at {time:F3}s must preserve alpha and apply the note material's RGB gain; expected {expected}, got {actual}.");
            }
        }

        private static void VerifyHoldPose(MajMusicPlayfield field, ChartPracticeOptions settings)
        {
            using var skin = ChartSkin.Load(file => file == "HoldSkins/hold_mine.png" ? MakeSlices() : null);
            field.SetSkin(skin);
            var chart = Chart("1hm[64:1],");
            field.SetChart(chart);
            var note = chart.Notes[0];
            var duration = note.EndTime - note.Time;
            foreach (var noteSpeed in new[] { 4d, 7d, 12d })
            {
                var speed = PlayfieldPose.RingSpeed(noteSpeed);
                var innerRingAge = (PlayfieldPose.MinimumRingDistance - 4.8) / speed;
                var growing = PlayfieldPose.MajViewAppearance.Hold(innerRingAge - .02, innerRingAge - .02 - duration, speed);
                var moving = PlayfieldPose.MajViewAppearance.Hold(innerRingAge + .002, innerRingAge + .002 - duration, speed);
                TestAssert.True(growing.Head == growing.Tail && growing.Scale < 1 && !growing.ShowsTail,
                    "Both ends grow together at the inner ring before a HOLD starts moving.");
                TestAssert.True(moving.Head > moving.Tail && moving.Tail == growing.Tail && moving.Scale == 1,
                    "The head advances along the lane while the tail waits at the inner ring.");

                var time = note.EndTime - .001;
                var pose = PlayfieldPose.MajViewAppearance.Hold(time - note.Time, time - note.EndTime, speed);
                TestAssert.True(pose.Head == 4.8 && pose.ShowsTail && Math.Abs(pose.TailMarker - pose.Tail + .0175) < 1e-12,
                    "The head stays at the judgment ring and the tail marker follows its own position.");

                field.SetFrame(time, settings with { NoteSpeed = noteSpeed });
                using var frame = SKBitmap.Decode(Capture(field));
                TestAssert.True(HasColor(frame, LanePixel(1, pose.Head + .7 - .45), 2, color => color == SKColors.Red)
                    && HasColor(frame, LanePixel(1, pose.Tail - .7 + .45), 2, color => color == SKColors.Blue),
                    "The head and tail of a nearly released HOLD retain their authored border height.");
            }
            field.SetSkin(null);

            static Stream MakeSlices()
            {
                using var bitmap = new SKBitmap(122, 200);
                using var canvas = new SKCanvas(bitmap);
                using var paint = new SKPaint();
                canvas.Clear(SKColors.Lime);
                paint.Color = SKColors.Red;
                canvas.DrawRect(0, 0, 122, 53, paint);
                paint.Color = SKColors.Blue;
                canvas.DrawRect(0, 147, 122, 53, paint);
                using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                return new MemoryStream(data.ToArray(), writable: false);
            }
        }

        private static Stream MakeGuideMark(SKColor color)
        {
            using var bitmap = new SKBitmap(32, 32);
            bitmap.Erase(SKColors.Transparent);
            bitmap.Erase(color, new SKRectI(14, 5, 18, 8));
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            return new MemoryStream(data.ToArray(), writable: false);
        }

        private static Stream MakeTexture(SKColor color, int width = 122, int height = 122)
        {
            using var bitmap = new SKBitmap(width, height);
            bitmap.Erase(color);
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            return new MemoryStream(data.ToArray(), writable: false);
        }


        private static MajMusicChart Chart(string notes) => MajMusicChart.Parse("&first=1\n&inote_5=(120){1}" + notes + "E", 5);

        private static void VerifyBatchedSlideSprites()
        {
            using var skin = ChartSkin.Load(file => file is "SlideSkins/slide.png" or "SlideSkins/slide_break.png" ? MakeArrow() : null)!;
            var track = new SlideRoutes.Track(
            [
                new SlideRoutes.Arrow(new Point(2.1, -1.1), new Size(1.3, 1.4), 0, 0),
                new SlideRoutes.Arrow(new Point(.2, .3), new Size(1.3, 1.4), Math.PI / 6, 0),
                new SlideRoutes.Arrow(new Point(-.27, .55), new Size(1.3, 1.4), -Math.PI / 4, 0, FlipX: true),
                new SlideRoutes.Arrow(new Point(-1.5, -1.3), new Size(1.3, 1.4), Math.PI / 2, 0)
            ], [], default, false);
            foreach (var (variant, gain) in new[] { (SkinVariant.Normal, 1d), (SkinVariant.Break, 1.24) })
            {
                var texture = skin.FindShineTexture(skin.Find(SkinPart.Slide, variant)!)!;
                var individual = new SlideSpriteSample(track, texture, gain, batched: false);
                var batched = new SlideSpriteSample(track, texture, gain, batched: true);
                individual.Arrange(new Rect(0, 0, Side, Side));
                batched.Arrange(new Rect(0, 0, Side, Side));
                TestAssert.True(Capture(individual).SequenceEqual(Capture(batched)),
                    $"A batched {variant} rail must retain the individual arrows' transforms, color, and overlapping opacity.");
            }

            static Stream MakeArrow()
            {
                using var bitmap = new SKBitmap(20, 30);
                bitmap.Erase(new SKColor(130, 54, 95, 188));
                bitmap.Erase(new SKColor(65, 110, 20, 160), new SKRectI(2, 5, 10, 24));
                using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                return new MemoryStream(data.ToArray(), writable: false);
            }
        }

        private sealed class SlideSpriteSample(SlideRoutes.Track track, SpriteShineTexture texture, double gain, bool batched) : Control
        {
            public override void Render(DrawingContext context)
            {
                var source = new Rect(texture.Bitmap.Size);
                using var projection = context.PushTransform(Matrix.CreateScale(Side / 10.8, Side / 10.8)
                    * Matrix.CreateTranslation(Side / 2d, Side / 2d));
                using var opacity = context.PushOpacity(.45);
                if (batched)
                {
                    context.Custom(SpriteShineDrawing.ForRail(texture, source, track, 1, 4, gain));
                    return;
                }

                foreach (ref readonly var arrow in track.Arrows.AsSpan(1))
                {
                    using var transform = context.PushTransform(arrow.Transform);
                    if (gain == 1)
                    {
                        context.DrawImage(texture.Bitmap, source, arrow.Destination);
                    }
                    else
                    {
                        context.Custom(new SpriteShineDrawing(texture, source, arrow.Destination, gain));
                    }
                }
            }
        }

        private static void VerifyBatchedHoldSlices()
        {
            using var skin = ChartSkin.Load(file => file == "HoldSkins/hold.png" ? MakeHold() : null)!;
            var texture = skin.FindShineTexture(skin.Find(SkinPart.Hold, SkinVariant.Normal)!)!;
            foreach (var (length, scale, opacity) in new[] { (1.2, .71, 1d), (4.1, 1d, .46) })
            {
                var width = 1.22 * scale;
                var slices = new SpriteSlices(new Rect(texture.Bitmap.Size),
                    new Rect(-width / 2, -length / 2, width, length), texture.Bitmap.Size.Height * .265, .53 * scale);
                var individual = new HoldSpriteSample(texture, slices, opacity, batched: false);
                var batched = new HoldSpriteSample(texture, slices, opacity, batched: true);
                individual.Arrange(new Rect(0, 0, Side, Side));
                batched.Arrange(new Rect(0, 0, Side, Side));
                TestAssert.True(Capture(individual).SequenceEqual(Capture(batched)),
                    $"Batched HOLD slices must match the individual cap and body sprites at length {length}, opacity {opacity}.");
            }

            static Stream MakeHold()
            {
                using var bitmap = new SKBitmap(26, 34);
                bitmap.Erase(new SKColor(160, 45, 95, 203));
                bitmap.Erase(new SKColor(120, 60, 190, 132), new SKRectI(2, 3, 24, 16));
                bitmap.Erase(new SKColor(56, 130, 230, 223), new SKRectI(4, 19, 16, 32));
                using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                return new MemoryStream(data.ToArray(), writable: false);
            }
        }

        private sealed class HoldSpriteSample(SpriteShineTexture texture, SpriteSlices slices, double opacity, bool batched) : Control
        {
            public override void Render(DrawingContext context)
            {
                using var projection = context.PushTransform(Matrix.CreateRotation(Math.PI / 7) * Matrix.CreateScale(31.42, 31.42)
                    * Matrix.CreateTranslation(Side / 2d + .33, Side / 2d - .27));
                using var fade = context.PushOpacity(opacity);
                if (batched)
                {
                    context.Custom(SpriteShineDrawing.ForSlices(texture, slices, 1));
                    return;
                }

                var first = slices.First;
                var middle = slices.Middle;
                var last = slices.Last;
                context.DrawImage(texture.Bitmap, first.Source, first.Destination);
                context.DrawImage(texture.Bitmap, middle.Source, middle.Destination);
                context.DrawImage(texture.Bitmap, last.Source, last.Destination);
            }
        }

        private static void VerifyRetainedJudgmentRing()
        {
            foreach (var (scale, opacity) in new[] { (38.2, 1d), (31.4, .46) })
            {
                var individual = new JudgmentRingSample(retained: false, scale, opacity);
                var batched = new JudgmentRingSample(retained: true, scale, opacity);
                individual.Arrange(new Rect(0, 0, Side, Side));
                batched.Arrange(new Rect(0, 0, Side, Side));
                TestAssert.True(Capture(individual).SequenceEqual(Capture(batched)),
                    $"The retained judgment ring must match the individual circles at scale {scale}, opacity {opacity}.");
            }
        }

        private sealed class JudgmentRingSample(bool retained, double scale, double opacity) : Control
        {
            public override void Render(DrawingContext context)
            {
                using var projection = context.PushTransform(Matrix.CreateScale(scale, scale)
                    * Matrix.CreateTranslation(Side / 2d + .45, Side / 2d - .21));
                using var fade = context.PushOpacity(opacity);
                if (retained)
                {
                    context.Custom(PlayfieldJudgmentRing.Instance);
                    return;
                }
                context.DrawEllipse(null, new Pen(Brushes.White, .06).ToImmutable(), default,
                    PlayfieldCoordinates.JudgmentRadius, PlayfieldCoordinates.JudgmentRadius);
                for (var lane = 1; lane <= 8; lane++)
                {
                    context.DrawEllipse(Brushes.White, null, PlayfieldCoordinates.AtRing(lane), .144, .144);
                }
            }
        }

        private static void VerifyFireworkRayCulling()
        {
            const double pixels = 1080;
            const double disc = PlayfieldCoordinates.DiscRadius;
            const int fullFade = 64;
            var firstStop = Math.Sqrt(.018 / .589);
            TestAssert.True(MajMusicPlayfield.FireworkRaysMayIntersectDisc(default, (disc + .01) / firstStop, fullFade, pixels),
                "The ray draw must cover antialiasing samples just beyond the disc's geometric edge.");
            TestAssert.True(!MajMusicPlayfield.FireworkRaysMayIntersectDisc(default, (disc + .03) / firstStop, fullFade, pixels),
                "An expanded center firework must skip ray bands once their first visible stop clears the disc.");
            TestAssert.True(MajMusicPlayfield.FireworkRaysMayIntersectDisc(new Point(0, 4.1), (disc + .03) / firstStop, fullFade, pixels),
                "An off-center touch firework still reaches the opposite side of the disc at the same scale.");
            TestAssert.True(!MajMusicPlayfield.FireworkRaysMayIntersectDisc(default, disc, 1, pixels),
                "A gradient below its transparent cutoff must skip the ray bands independently of size.");
        }

        private static byte[] Capture(Control field)
        {
            using var bitmap = new RenderTargetBitmap(new PixelSize(Side, Side));
            bitmap.Render(field);
            using var image = new MemoryStream();
            bitmap.Save(image, PngBitmapEncoderOptions.Default);
            return image.ToArray();
        }

        private static SKPoint LanePixel(int lane, double radius)
        {
            var angle = -3 * Math.PI / 8 + (lane - 1) * Math.PI / 4;
            var scale = Side / 10.8;
            return new SKPoint((float)(Side / 2 + Math.Cos(angle) * radius * scale),
                (float)(Side / 2 + Math.Sin(angle) * radius * scale));
        }

        private static bool HasPink(SKBitmap frame, SKPoint center, int radius) =>
            HasColor(frame, center, radius, static color => color.Red > 190 && color.Green < 150 && color.Blue > 120);

        private static bool HasCyan(SKBitmap frame, SKPoint center, int radius) =>
            HasColor(frame, center, radius, static color => color.Blue >= 230 && color.Green >= 170 && color.Red < 145);

        private static bool HasAmber(SKBitmap frame, SKPoint center, int radius) =>
            HasColor(frame, center, radius, static color => color.Red > 205 && color.Green > 170 && color.Blue < 150);

        private static bool HasLime(SKBitmap frame, SKPoint center) =>
            HasColor(frame, center, 5, static color => color.Green > 225 && color.Red < 60 && color.Blue < 80);

        private static bool HasColor(SKBitmap frame, SKPoint center, int radius, Func<SKColor, bool> predicate)
        {
            for (var y = Math.Max(0, (int)center.Y - radius); y < Math.Min(frame.Height, (int)center.Y + radius); y++)
            {
                for (var x = Math.Max(0, (int)center.X - radius); x < Math.Min(frame.Width, (int)center.X + radius); x++)
                {
                    if (predicate(frame.GetPixel(x, y)))
                    {
                        return true;
                    }
                }
            }
            return false;
        }
    }
}
