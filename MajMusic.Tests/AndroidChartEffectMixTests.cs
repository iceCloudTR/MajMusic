#nullable enable

using MajMusic.Android.Preview;
using MajMusic.Core.Models;
using MajMusicView;

namespace MajMusic.Tests
{
    internal static class AndroidChartEffectMixTests
    {
        internal static Task RunAsync()
        {
            var options = new ChartPracticeOptions();
            var levels = AndroidChartEffectMix.GetLevels(options, 1);
            var muted = AndroidChartEffectMix.GetLevels(options with { BgmVolume = .75, Effects = 0 }, 1);
            TestAssert.True(muted.MusicVolume == 75 && muted.EffectCeiling == 0,
                "Muting chart effects must restore the exact requested soundtrack level.");
            var silentChannels = options with { AnswerVolume = 0, JudgeVolume = 0, SlideVolume = 0, BreakVolume = 0,
                ExVolume = 0, TouchVolume = 0, HanabiVolume = 0, OthersVolume = 0 };
            TestAssert.True(AndroidChartEffectMix.GetLevels(silentChannels, 1) == new AndroidChartEffectMix.Levels(100, 0),
                "A mix with all individual cue channels muted must not reserve soundtrack headroom.");
            TestAssert.True(levels.MusicVolume / 100f + levels.EffectCeiling < 1 && levels.EffectCeiling > .2f,
                "The Android stems must have combined headroom and an audible cue stream.");

            foreach (var rate in new[] { 44_100, 48_000 })
            {
                VerifyPeakAndQuantum(options, levels, rate);
                VerifyRetrigger(options, levels, rate);
            }
            return Task.CompletedTask;
        }

        private static void VerifyPeakAndQuantum(ChartPracticeOptions options, AndroidChartEffectMix.Levels levels, int rate)
        {
            var normal = Prepare(options, levels, rate);
            var partitioned = Prepare(options, levels, rate);
            foreach (var effect in Enum.GetValues<ChartPracticeEffect>())
            {
                normal.Play(effect, .9);
                partitioned.Play(effect, .9);
            }

            var expected = new short[768];
            var actual = new short[768];
            normal.Render(expected);
            foreach (var offset in new[] { 0, 192, 384, 576 })
            {
                partitioned.Render(actual.AsSpan(offset, 192));
            }

            TestAssert.True(actual.SequenceEqual(expected), "Mixing must continue smoothly across AudioTrack write boundaries.");
            var peak = actual.Max(sample => Math.Abs((int)sample)) / (float)short.MaxValue;
            TestAssert.True(peak <= levels.EffectCeiling && peak > .1f, "Dense cue peaks must remain audible and under the allocated ceiling.");
        }

        private static void VerifyRetrigger(ChartPracticeOptions options, AndroidChartEffectMix.Levels levels, int rate)
        {
            const ChartPracticeEffect effect = ChartPracticeEffect.Judge;
            var uninterrupted = Prepare(options, levels, rate);
            var retriggered = Prepare(options, levels, rate);
            var newVoice = Prepare(options, levels, rate);
            uninterrupted.Play(effect, .6);
            retriggered.Play(effect, .6);
            var elapsed = new short[768];
            for (var index = 0; index < 3; index++)
            {
                uninterrupted.Render(elapsed);
                retriggered.Render(elapsed);
            }

            newVoice.Play(effect, .6);
            retriggered.Play(effect, .6);
            var next = new short[192];
            var replacement = new short[192];
            var continuing = new short[192];
            uninterrupted.Render(continuing);
            retriggered.Render(next);
            newVoice.Render(replacement);
            TestAssert.True(Math.Abs(next[0] - continuing[0]) < 192,
                "Retriggering a sounding judgement must preserve the old waveform at the boundary.");
            TestAssert.True(next.AsSpan(rate / 500).SequenceEqual(replacement.AsSpan(rate / 500)),
                "The old judgement must finish its 2ms release so it cannot mask the new cue.");

            retriggered.Stop(effect);
            retriggered.Render(next);
            TestAssert.True(next.AsSpan(rate / 500).IndexOfAnyExcept((short)0) < 0,
                "Stopping a cue must finish the release without leaving stale voices active.");
            retriggered.Clear();
            retriggered.Render(next);
            TestAssert.True(next.AsSpan().IndexOfAnyExcept((short)0) < 0,
                "A seek or pause must clear the pending voices.");
        }

        private static AndroidChartEffectMix Prepare(ChartPracticeOptions options, AndroidChartEffectMix.Levels levels, int rate)
        {
            var mix = new AndroidChartEffectMix(rate);
            mix.ApplyMix(options, 1, levels.EffectCeiling);
            return mix;
        }
    }
}
