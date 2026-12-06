#nullable enable

using System.Collections.Concurrent;
using System.Buffers.Binary;
using Avalonia.Media;
using MajMusic.Core.Models;
using MajMusicView;

namespace MajMusic.Tests
{
    /// <summary>Checks native media reuse, first-frame ordering and clock bounds.</summary>
    internal static class NativeChartSessionTests
    {
        public static async Task RunAsync()
        {
            CheckEffectTiming();
            CheckSteppedEffectDispatch();
            CheckRecordedEffects();
            await CheckReusableInitialVisualAsync();
            await CheckCueClockAsync();
            await CheckIndependentVisualClockAsync();
            await CheckDenseCueClockAsync();
            await CheckChangingHitOffsetAsync();
            await CheckSuspendedClockAsync();
            await CheckUnavailableWaveformAsync();
            await CheckDeferredVideoReversalAsync();
            const string source = "&title=Native\n&first=0.25\n&lv_4=8\n&lv_5=12\n&inote_4=(120){4}1,2,E\n&inote_5=(120){4}2h[4:1],3-5[8:1],A1,E\n";
            var media = new TestMedia();
            var assets = new ChartPreviewAssets(source, "song.mp3", null, null, [new(4, "8"), new(5, "12")]);
            await using var session = new MajMusicPreviewSession(assets, () => media,
                (_, _) => throw new InvalidOperationException("This fixture does not load a cover."));
            session.UseSource(SimaiSourceDocument.Parse(source));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var frames = new ConcurrentQueue<ChartFrame>();
            session.FrameReceived += frames.Enqueue;
            var intent = new ChartIntent(1, 1, 1, 0, false, new ChartPracticeOptions(), 1, false, Difficulty: 4);
            session.SetIntent(intent);
            await WaitAsync(() => session.Chart?.Notes.Count == 2 && media.OpenCount == 1, timeout.Token);
            var expert = session.Chart;
            TestAssert.True(!media.Prepared, "Native notes must be ready while soundtrack preparation is still pending.");
            media.AllowOpen.TrySetResult();
            await WaitAsync(() => frames.Any(frame => frame is { Generation: 1, Revision: 1, Notes: not null }), timeout.Token);
            TestAssert.Equal(0d, media.Position, "The first chart starts at the supplied paused position.");

            session.SetIntent(intent with { Generation = 2, Revision = 2, SeekRevision = 2, Difficulty = 5, Position = .75 });
            await WaitAsync(() => frames.Any(frame => frame is { Generation: 2, Revision: 2, Notes: not null }), timeout.Token);
            TestAssert.True(session.Chart?.Notes is [{ Kind: MajMusicNoteKind.Hold }, { Kind: MajMusicNoteKind.Slide }, { Kind: MajMusicNoteKind.Touch }]
                && media.OpenCount == 1 && media.Position == .75,
                "Difficulty changes reuse the same prepared audio, and retain exact paused positions.");
            var master = session.Chart;

            var draft = assets with { ChartText = source.Replace("2h[4:1],3-5[8:1],A1", "8,,", StringComparison.Ordinal) };
            TestAssert.True(session.TryStageChartDraft(draft, 7), "The current session accepts in-memory charts using its own media.");
            session.SetIntent(intent with
            {
                Generation = 3, Revision = 3, SeekRevision = 3, Difficulty = 5, DraftRevision = 7, Position = .25,
                Options = intent.Options with { Speed = .1 }, Playing = true, FocusEnd = 2, NeedWaveform = true
            });
            await WaitAsync(() => frames.Any(frame => frame is { Generation: 3, Revision: 3, Playing: true, Waveform.Length: 128 }), timeout.Token);
            TestAssert.True(session.Chart?.Notes is [{ Position: 8 }] && media.OpenCount == 1 && media.Options?.Speed == .1,
                "Focus or edited charts reuse the media and send the original practice speed and waveform.");
            await WaitAsync(() => media.Effects.Contains(ChartPracticeEffect.Judge), timeout.Token);
            media.SetPosition(2.01);
            await WaitAsync(() => frames.Any(frame => frame is { Generation: 3, Position: 2, Playing: false }), timeout.Token);
            TestAssert.Equal(2d, media.Position, "Focus pauses and parks the audio transport exactly at its end.");

            session.SetIntent(intent with { Generation = 4, Revision = 4, SeekRevision = 4, Difficulty = 5, NeedWaveform = true });
            TestAssert.True(ReferenceEquals(master, session.Chart) && session.SourceDocument?.Text == source,
                "Returning from a draft immediately restores the previously prepared original difficulty.");
            await WaitAsync(() => frames.Any(frame => frame.Generation == 4 && ReferenceEquals(frame.Waveform, media.Waveform)),
                timeout.Token);

            session.SetIntent(intent with { Generation = 5, Revision = 5, SeekRevision = 5 });
            TestAssert.True(ReferenceEquals(expert, session.Chart) && media.OpenCount == 1,
                "Returning to a visited difficulty immediately reuses its parsed chart and audio.");
            await WaitAsync(() => frames.Any(frame => frame is { Generation: 5, Notes: not null }), timeout.Token);

            session.SetIntent(intent with { Generation = 5, Revision = 6, SeekRevision = 6, Position = media.Duration, Playing = true });
            await WaitAsync(() => frames.Any(frame => frame is { Revision: 6, Playing: false } && frame.Position == media.Duration),
                timeout.Token);
            TestAssert.Equal(1, media.PlayCount, "Scrubbing to the right edge must not start the decoder at EOF.");

            session.SetIntent(intent with { Generation = 5, Revision = 7, SeekRevision = 7, Position = 1, Playing = true });
            await WaitAsync(() => frames.Any(frame => frame is { Revision: 7, Position: 1, Playing: true }), timeout.Token);

            const double judgement = 1.23456789;
            media.QuantizeSeeks = true;
            session.SetIntent(intent with { Generation = 5, Revision = 8, SeekRevision = 8, Position = judgement });
            await WaitAsync(() => frames.Any(frame => frame is { Revision: 8, Playing: false } && frame.Position == judgement), timeout.Token);
            TestAssert.True(media.Position < judgement, "The fixture must reproduce a decoder parked just before the chosen note.");
            session.SetIntent(intent with { Generation = 5, Revision = 9, SeekRevision = 8, Position = judgement, Gain = .5 });
            await WaitAsync(() => frames.Any(frame => frame.Revision == 9 && frame.Position == judgement), timeout.Token);
        }

        private static async Task CheckReusableInitialVisualAsync()
        {
            const string source = "&first=0.25\n&inote_4=(120){4}1,E\n&inote_5=(120){4}2,3,E";
            var assets = new ChartPreviewAssets(source, "music", null, null, [new(4, "8"), new(5, "12")]);
            static MajMusicPreviewSession Preview(ChartPreviewAssets assets) => new(assets,
                () => throw new InvalidOperationException("Preparing a visual must not create a media backend."),
                (_, _) => throw new InvalidOperationException("Preparing a visual must not read media."));

            MajMusicPreviewSession.PreparedVisual visual;
            await using (var original = Preview(assets))
            {
                visual = original.PrepareInitialVisual(default, prepareBackground: false)
                    ?? throw new InvalidOperationException("The original visual must prepare before playback.");
            }
            await using var reopened = Preview(assets);
            TestAssert.True(ReferenceEquals(reopened.PrepareInitialVisual(default, prepareBackground: false, visual), visual)
                && ReferenceEquals(reopened.Chart, visual.Scene.Chart) && ReferenceEquals(reopened.SourceDocument, visual.Source),
                "A new transport can use the same source, score, culling index and effect cues after the original transport has closed.");

            await using var edited = Preview(assets with { ChartText = source.Replace("0.25", "1.25", StringComparison.Ordinal) });
            var adjusted = edited.PrepareInitialVisual(default, prepareBackground: false, visual)!;
            TestAssert.True(adjusted.Scene.Chart.Notes[0].Time == 1.25 && !ReferenceEquals(adjusted.Scene.Cues, visual.Scene.Cues),
                "Editing a timing field must replace the chart and its cue schedule even when all the notes are unchanged.");

            await using var lower = Preview(assets with { Difficulties = [new(4, "8")] });
            var easier = lower.PrepareInitialVisual(default, prepareBackground: false, visual)!;
            TestAssert.True(easier.Scene.Chart.Notes.Count == 1 && !ReferenceEquals(easier.Scene.Schedule, visual.Scene.Schedule),
                "A change to the highest available difficulty must rebuild its drawing indexes.");
        }

        private static async Task CheckUnavailableWaveformAsync()
        {
            var analysis = new TaskCompletionSource<int[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var media = new TestMedia { AnalyzeWaveform = analysis };
            media.AllowOpen.SetResult();
            var assets = new ChartPreviewAssets("&inote_5=(120){4}1,2,E", "music", null, null, [new(5, "12")]);
            await using var session = new MajMusicPreviewSession(assets, () => media, (_, _) => throw new NotSupportedException());
            var frames = new ConcurrentQueue<ChartFrame>();
            session.FrameReceived += frames.Enqueue;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var intent = new ChartIntent(1, 1, 1, 0, false, new ChartPracticeOptions(), 1, true, Difficulty: 5);
            session.SetIntent(intent);
            await media.AnalysisStarted.Task.WaitAsync(timeout.Token);
            session.SetIntent(intent with { Revision = 2, SeekRevision = 2, Position = 3 });
            await WaitAsync(() => frames.Any(frame => frame is { Revision: 2, Position: 3 }), timeout.Token);
            analysis.SetResult(null);
            var received = frames.Count;
            await Task.Delay(350, timeout.Token);
            TestAssert.Equal(received, frames.Count, "An unavailable waveform must let the paused transport sleep.");
            TestAssert.Equal(1, media.AnalysisCount, "An optional waveform is decoded once per soundtrack.");
        }

        private static async Task CheckDeferredVideoReversalAsync()
        {
            var media = new TestMedia();
            media.AllowOpen.SetResult();
            var assets = new ChartPreviewAssets("&inote_5=(120){4}1,E", "music", null, null, [new(5, "10")]);
            await using var session = new MajMusicPreviewSession(assets, () => media, (_, _) => throw new NotSupportedException());
            var firstRequest = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var initialSeek = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var requestCount = 0;
            session.DeferVideo(async token =>
            {
                if (Interlocked.Increment(ref requestCount) == 1)
                {
                    firstRequest.TrySetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                }
                return "background.mp4";
            });
            session.FrameReceived += _ => initialSeek.TrySetResult();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            session.SetIntent(new ChartIntent(1, 1, 1, 0, false, new(), 1, false, Difficulty: 5));
            await initialSeek.Task.WaitAsync(timeout.Token);
            TestAssert.Equal(0, Volatile.Read(ref requestCount), "A prepared score and soundtrack must not open the PV.");

            session.SetVideoAllowed(true);
            await firstRequest.Task.WaitAsync(timeout.Token);
            session.SetVideoAllowed(false);
            session.SetVideoAllowed(true);
            await WaitAsync(() => media.VideoStarts == 1, timeout.Token);
            session.SetVideoAllowed(false);
            session.SetVideoAllowed(true);
            TestAssert.True(media.OpenCount == 1 && media.VideoStarts == 1 && Volatile.Read(ref requestCount) == 2,
                "A rapid reversal must cancel the stale resolution and reuse the one video and soundtrack after loading.");
        }

        private static void CheckEffectTiming()
        {
            var chart = MajMusicChart.Parse("&first=0.25\n&inote_5=(120){4}1/2,Chf[4:1],3-5[4:1],E", 5);
            var cues = NativeChartEffects.Build(chart);
            TestAssert.Equal(1, cues.Count(cue => cue.Seconds == .25 && cue.Effect == ChartPracticeEffect.Answer),
                "Simultaneous taps produce one Answer cue.");
            TestAssert.True(cues.Contains(new NativeChartEffects.Cue(.75, ChartPracticeEffect.HoldRiser))
                && cues.Contains(new NativeChartEffects.Cue(1.25, ChartPracticeEffect.HoldRiser, Stop: true))
                && cues.Contains(new NativeChartEffects.Cue(1.25, ChartPracticeEffect.Hanabi)),
                "A firework TOUCH HOLD starts its riser at the head and stops it at the tail.");
            TestAssert.Equal(.4, ChartEffectAudio.ChannelGain(ChartPracticeEffect.HoldRiser,
                new ChartPracticeOptions(SlideVolume: 0, ExVolume: .4)), "Touch hold risers use the EX channel.");
            TestAssert.True(cues.Contains(new NativeChartEffects.Cue(1.75, ChartPracticeEffect.Slide)),
                "A SLIDE sounds when its star starts moving.");

            var hold = MajMusicChart.Parse("&first=0.25\n&inote_5=(120){4}2h[4:1],E", 5);
            var holdCues = NativeChartEffects.Build(hold);
            TestAssert.True(holdCues.Contains(new(.25, ChartPracticeEffect.Judge)) &&
                holdCues.Contains(new(.75, ChartPracticeEffect.Judge)),
                "Both ends of an ordinary HOLD trigger the regular hit sample.");

            var accents = NativeChartEffects.Build(MajMusicChart.Parse(
                "&inote_5=(120){4}1bx,2?-5b[4:1],3m-6[4:1],E", 5));
            TestAssert.True(accents.Contains(new(0, ChartPracticeEffect.Break)) && accents.Contains(new(0, ChartPracticeEffect.JudgeBreak))
                && accents.Contains(new(0, ChartPracticeEffect.Ex)) && !accents.Contains(new(0, ChartPracticeEffect.Judge)),
                "MajView layers the break and EX samples at a break-EX head.");
            TestAssert.True(!accents.Any(cue => cue.Seconds == .5)
                && accents.Contains(new(1, ChartPracticeEffect.Judge)) && !accents.Contains(new(1, ChartPracticeEffect.Answer))
                && accents.Contains(new(1.5, ChartPracticeEffect.Break)),
                "A headless break slide sounds at its travel and tail. A mine star has a judgement but no answer beat.");
        }

        private static async Task CheckCueClockAsync()
        {
            var media = new TestMedia();
            media.AllowOpen.SetResult();
            var assets = new ChartPreviewAssets("&first=0.1\n&inote_5=(120){8}C,1/2,3,E", "music", null, null, [new(5, "10")]);
            await using var session = new MajMusicPreviewSession(assets, () => media, (_, _) => throw new NotSupportedException());
            var frames = new ConcurrentQueue<ChartFrame>();
            session.FrameReceived += frames.Enqueue;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var intent = new ChartIntent(1, 1, 1, 0, true, new(), 1, false, Difficulty: 5);
            session.SetIntent(intent);
            await WaitAsync(() => frames.Any(frame => frame.Playing), timeout.Token);

            media.SetPosition(.25);
            await WaitAsync(() => frames.Any(frame => frame.Position == .25), timeout.Token);
            TestAssert.Equal(0, media.Effects.Count, "A stalled decoder must not send the last expired answer or touch out of time.");

            media.SetPosition(.39);
            await WaitAsync(() => session.TryGetLivePosition(1, out var seconds, out _) && seconds >= .39, timeout.Token);
            TestAssert.True(media.Effects.Count == 2 && media.Effects.Contains(ChartPracticeEffect.Answer)
                && media.Effects.Contains(ChartPracticeEffect.Judge),
                "The audio sample advancing the playfield must deliver the fresh chord once.");
            TestAssert.True(session.TryGetLivePosition(1, out var live, out _) && live <= .39 + .010001,
                "Projection cannot move the playfield more than one cue tick ahead of the sampled audio.");
            media.SetPosition(.28);
            await WaitAsync(() => frames.Any(frame => frame.Position == .28), timeout.Token);
            media.SetPosition(.56);
            await WaitAsync(() => frames.Any(frame => frame.Position == .56), timeout.Token);
            TestAssert.Equal(2, media.Effects.Count, "Correcting the decoder clock must not replay an already heard chord.");
            session.SetIntent(intent with { Revision = 2, SeekRevision = 2, Position = .34, Playing = false });
            TestAssert.True(!session.TryGetLivePosition(1, out _, out _), "Submitting a paused seek invalidates the old live frame immediately.");
            await WaitAsync(() => frames.Any(frame => frame is { Revision: 2, Playing: false }), timeout.Token);
            TestAssert.True(!session.TryGetLivePosition(2, out _, out _), "A paused seek uses the exact requested position rather than a live estimate.");
            TestAssert.Equal(2, media.Effects.Count, "A paused seek must not produce hits.");
            session.SetIntent(intent with { Revision = 3, SeekRevision = 2, Position = .34 });
            await WaitAsync(() => frames.Any(frame => frame is { Revision: 3, Playing: true }), timeout.Token);
            media.SetPosition(.36);
            await WaitAsync(() => media.Effects.Count >= 4, timeout.Token);
            TestAssert.Equal(4, media.Effects.Count, "Playing again after a deliberate rewind must replay the chord.");
        }

        /// <summary>Checks independently advancing frame time without changing cue dispatch or transport validation.</summary>
        private static async Task CheckIndependentVisualClockAsync()
        {
            var media = new TestMedia();
            media.AllowOpen.TrySetResult();
            var assets = new ChartPreviewAssets("&first=0.5\n&inote_5=(120){4}1,E", "music", null, null, [new(5, "10")]);
            await using var session = new MajMusicPreviewSession(assets, () => media, (_, _) => throw new NotSupportedException());
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var intent = new ChartIntent(1, 1, 1, .25, true, new(), 1, false, FocusEnd: .65, Difficulty: 5);
            session.SetIntent(intent);
            await WaitAsync(() => session.TryGetLivePosition(1, out _, out var speed) && speed == 1, timeout.Token);

            media.VisualClock = () => (.56, 1);
            TestAssert.True(session.TryGetLivePosition(1, out var time, out var rate) && time == .56 && rate == 1 && media.Effects.IsEmpty,
                "The platform clock advances visible notes even when the cue worker still sees its earlier position.");
            media.VisualClock = () => (.58, 0);
            TestAssert.True(session.TryGetLivePosition(1, out time, out rate) && time == .58 && rate == 0,
                "The latest parked position also stays authoritative when its rate is zero.");
            media.VisualClock = () => (.7, 1);
            TestAssert.True(session.TryGetLivePosition(1, out time, out _) && time == .65,
                "The playfield cannot advance beyond the current practice range.");

            media.SetPosition(.51);
            await WaitAsync(() => media.Effects.Count == 2, timeout.Token);
            session.SetIntent(intent with { Generation = 2, Revision = 2, SeekRevision = 2, Position = .34, Playing = false });
            TestAssert.True(!session.TryGetLivePosition(1, out _, out _) && !session.TryGetLivePosition(2, out _, out _),
                "A new paused seek cannot reuse the active visual sample from another arrangement.");
        }

        private static void CheckSteppedEffectDispatch()
        {
            var media = new TestMedia();
            NativeChartEffects.Cue[] cues =
            [
                new(.01, ChartPracticeEffect.Touch),
                new(.025, ChartPracticeEffect.HoldRiser, Stop: true),
                new(.055, ChartPracticeEffect.Answer),
                new(.055, ChartPracticeEffect.Judge),
                new(.075, ChartPracticeEffect.Answer),
                new(.075, ChartPracticeEffect.Judge),
                new(.12, ChartPracticeEffect.Answer)
            ];
            var intent = new ChartIntent(1, 1, 1, 0, true, new(Speed: 2), 1, false, Difficulty: 5);
            var next = NativeChartEffects.PlayNextDue(cues, 0, .08, .5, intent, media);
            TestAssert.Equal(4, next, "One clock tick dispatches only the first fresh judgement instant.");
            TestAssert.True(media.Effects.SequenceEqual([ChartPracticeEffect.Answer, ChartPracticeEffect.Judge])
                && media.StoppedEffects.SequenceEqual([ChartPracticeEffect.HoldRiser]),
                "Stale attacks use the actual clock rate, while an expired hold stop and both fresh chord layers are preserved.");

            next = NativeChartEffects.PlayNextDue(cues, next, .08, .5, intent, media);
            TestAssert.Equal(6, next, "The next tick plays the second judgement even if the native clock reports the same sample.");
            TestAssert.True(media.Effects.SequenceEqual([ChartPracticeEffect.Answer, ChartPracticeEffect.Judge,
                ChartPracticeEffect.Answer, ChartPracticeEffect.Judge]), "Distinct judgements retrigger each layer in timestamp order.");
            TestAssert.Equal(next, NativeChartEffects.PlayNextDue(cues, next, .08, .5, intent, media),
                "An unchanged clock neither replays attacks nor dispatches a future judgement.");
        }

        private static async Task CheckDenseCueClockAsync()
        {
            var media = new TestMedia { ClockRate = 0 };
            media.AllowOpen.SetResult();
            var assets = new ChartPreviewAssets("&first=0.05\n&inote_5=(240){64}1/2,3,4,E", "music", null, null, [new(5, "10")]);
            await using var session = new MajMusicPreviewSession(assets, () => media, (_, _) => throw new NotSupportedException());
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            session.SetIntent(new ChartIntent(1, 1, 1, 0, true, new(), 1, false, Difficulty: 5));
            await WaitAsync(() => session.TryGetLivePosition(1, out _, out _), timeout.Token);

            media.SetPosition(.085);
            media.ClockRate = .5;
            await WaitAsync(() => media.Effects.Count == 6, timeout.Token);
            TestAssert.True(media.Effects.SequenceEqual([ChartPracticeEffect.Answer, ChartPracticeEffect.Judge,
                ChartPracticeEffect.Answer, ChartPracticeEffect.Judge, ChartPracticeEffect.Answer, ChartPracticeEffect.Judge]),
                "One advancing audio sample crossing three dense judgements must still play all three, with the chord coalesced.");
        }

        private static async Task CheckChangingHitOffsetAsync()
        {
            var media = new TestMedia();
            media.AllowOpen.SetResult();
            var assets = new ChartPreviewAssets("&first=0.5\n&inote_5=(120){4}1,2,E", "music", null, null, [new(5, "10")]);
            await using var session = new MajMusicPreviewSession(assets, () => media, (_, _) => throw new NotSupportedException());
            var frames = new ConcurrentQueue<ChartFrame>();
            session.FrameReceived += frames.Enqueue;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var intent = new ChartIntent(1, 1, 1, 0, true, new(OffsetMs: 100), 1, false, Difficulty: 5);
            session.SetIntent(intent);
            await WaitAsync(() => frames.Any(frame => frame is { Revision: 1, Playing: true }), timeout.Token);

            media.SetPosition(.415);
            await WaitAsync(() => media.Effects.Count == 2, timeout.Token);
            var laterHits = intent with { Revision = 2, Options = intent.Options with { OffsetMs = -100 } };
            session.SetIntent(laterHits);
            await WaitAsync(() => frames.Any(frame => frame.Revision == 2), timeout.Token);
            media.SetPosition(.62);
            await WaitAsync(() => frames.Any(frame => frame is { Revision: 2, Position: .62 }), timeout.Token);
            TestAssert.Equal(2, media.Effects.Count, "Decreasing the live offset cannot replay the previously sounded TAP.");

            session.SetIntent(laterHits with { Revision = 3, SeekRevision = 2, Position = .59 });
            await WaitAsync(() => frames.Any(frame => frame is { Revision: 3, Position: .59 }), timeout.Token);
            media.SetPosition(.62);
            await WaitAsync(() => media.Effects.Count == 4, timeout.Token);
            TestAssert.Equal(4, media.Effects.Count, "An explicit rewind can replay the TAP at its newly configured offset.");
        }

        private static void CheckRecordedEffects()
        {
            foreach (var effect in Enum.GetValues<ChartPracticeEffect>())
            {
                using var wave = ChartEffectAudio.OpenWave(effect);
                var data = new byte[checked((int)wave.Length)];
                wave.ReadExactly(data);
                var samples = ChartEffectAudio.GetPcm(effect).Span;
                TestAssert.True(data.AsSpan(0, 4).SequenceEqual("RIFF"u8) && data.AsSpan(8, 8).SequenceEqual("WAVEfmt "u8)
                    && BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(20)) == 1
                    && BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(22)) == 1
                    && BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(24)) == ChartEffectAudio.SampleRate
                    && BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(34)) == 16
                    && data.AsSpan(36, 4).SequenceEqual("data"u8)
                    && BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(40)) == samples.Length
                    && samples.Length is > 0 and <= 1024 * 1024 && data.AsSpan(44).SequenceEqual(samples),
                    $"{effect} must supply the same 16-bit mono clip to the desktop mixer and Android SoundPool.");
            }
            // Pin the two layers of a plain TAP to the converted MajView recordings.
            using var answer = ChartEffectAudio.OpenWave(ChartPracticeEffect.Answer);
            using var judge = ChartEffectAudio.OpenWave(ChartPracticeEffect.Judge);
            TestAssert.Equal("3542B1928D1F056BAAF6F1C048D14DCC323FABD018CB7926DC615551FE055079",
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(answer)), "MajView answer sample");
            TestAssert.Equal("0A6094108808F5F1738C31176DF0A91BB7A66809ACB30A440B1CD94BD6F0AD07",
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(judge)), "MajView judgement sample");
        }

        /// <summary>Checks that an Android-style zero rate parks both visuals and cues at a live seek.</summary>
        private static async Task CheckSuspendedClockAsync()
        {
            var media = new TestMedia { ClockRate = 0 };
            media.AllowOpen.SetResult();
            var assets = new ChartPreviewAssets("&first=0.25\n&inote_5=(120){4}1,2,E", "music", null, null, [new(5, "10")]);
            await using var session = new MajMusicPreviewSession(assets, () => media, (_, _) => throw new NotSupportedException());
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            session.SetIntent(new ChartIntent(1, 1, 1, .25, true, new(Speed: 2), 1, false, Difficulty: 5));

            await WaitAsync(() => session.TryGetLivePosition(1, out _, out _), timeout.Token);
            await Task.Delay(30, timeout.Token);
            TestAssert.True(session.TryGetLivePosition(1, out var parked, out var parkedRate) && parked == .25 && parkedRate == 0 && media.Effects.IsEmpty,
                "A started transport with a suspended native clock must not lead the music or emit its first hit.");

            media.SetPosition(.255);
            media.ClockRate = .5;
            await WaitAsync(() => media.Effects.Count == 2 && session.TryGetLivePosition(1, out _, out var rate) && rate == .5, timeout.Token);
            TestAssert.True(session.TryGetLivePosition(1, out var live, out var liveRate) && live >= .255 && live <= .260001 && liveRate == .5,
                "Rendering and judgement must use the actual decoder rate after a delayed start.");
        }

        private static async Task WaitAsync(Func<bool> condition, CancellationToken cancellationToken)
        {
            while (!condition())
            {
                await Task.Delay(5, cancellationToken);
            }
        }

        internal sealed class TestMedia : INativeChartMedia
        {
            private int _openCount, _videoStarts;
            private double _position;
            private double _clockRate = double.NaN;
            private volatile bool _playing;
            private volatile bool _videoActive;
            public TaskCompletionSource AllowOpen { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public int OpenCount => Volatile.Read(ref _openCount);
            public int VideoStarts => Volatile.Read(ref _videoStarts);
            public bool VideoActive => _videoActive;
            public bool Prepared { get; private set; }
            public bool QuantizeSeeks { get; set; }
            public int PlayCount { get; private set; }
            public ChartPracticeOptions? Options { get; private set; }
            public ConcurrentQueue<ChartPracticeEffect> Effects { get; } = new();
            public ConcurrentQueue<ChartPracticeEffect> StoppedEffects { get; } = new();
            public double Duration => 8;
            public double Position => Volatile.Read(ref _position);
            public double ClockRate { get => Volatile.Read(ref _clockRate); set => Volatile.Write(ref _clockRate, value); }
            public (double Position, double Rate) ReadClock(double requestedRate) =>
                (Position, Playing ? double.IsNaN(ClockRate) ? requestedRate : ClockRate : 0);
            public Func<(double Position, double Rate)>? VisualClock { get; set; }
            public (double Position, double Rate)? ReadVisualClock() => VisualClock?.Invoke();
            public bool Playing => _playing;
            public IImage? VideoFrame { get; private set; }
            public int[] Waveform { get; } = Enumerable.Range(0, ChartNoteTimeline.BinCount).ToArray();
            public TaskCompletionSource<int[]?>? AnalyzeWaveform { get; init; }
            public TaskCompletionSource AnalysisStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public int AnalysisCount { get; private set; }

            public Task<int[]?> ReadWaveformAsync(CancellationToken cancellationToken)
            {
                AnalysisCount++;
                AnalysisStarted.TrySetResult();
                return AnalyzeWaveform?.Task.WaitAsync(cancellationToken) ?? Task.FromResult<int[]?>(Waveform);
            }

            public event EventHandler? VideoUnavailable;
            public event EventHandler? VideoFrameChanged;

            public void ReportVideoUnavailable() => VideoUnavailable?.Invoke(this, EventArgs.Empty);

            public void PresentVideoFrame(IImage image)
            {
                VideoFrame = image;
                VideoFrameChanged?.Invoke(this, EventArgs.Empty);
            }

            public void StartVideo(string path) => Interlocked.Increment(ref _videoStarts);

            public void SetVideoActive(bool active) => _videoActive = active;

            public async Task OpenAsync(ChartPreviewAssets assets, CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref _openCount);
                await AllowOpen.Task.WaitAsync(cancellationToken);
                Prepared = true;
            }

            public Task SeekAsync(double seconds, CancellationToken cancellationToken)
            {
                SetPosition(QuantizeSeeks ? Math.Floor(seconds * 1000) / 1000 : seconds);
                return Task.CompletedTask;
            }

            public void SetPosition(double seconds) => Volatile.Write(ref _position, seconds);

            public Task SetPlayingAsync(bool playing, CancellationToken cancellationToken)
            {
                if (playing)
                {
                    PlayCount++;
                }
                _playing = playing;
                return Task.CompletedTask;
            }

            public Task ConfigureAsync(ChartPracticeOptions options, double gain, CancellationToken cancellationToken)
            {
                Options = options;
                return Task.CompletedTask;
            }

            public void PlayEffect(ChartPracticeEffect effect, double gain) => Effects.Enqueue(effect);
            public void StopEffect(ChartPracticeEffect effect) => StoppedEffects.Enqueue(effect);

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
