#nullable enable

using System.Numerics;
using MajMusic.Core.Models;

namespace MajMusicView
{
    internal static class NativeChartEffects
    {
        internal readonly record struct Cue(double Seconds, ChartPracticeEffect Effect, bool Stop = false);

        internal static Cue[] Build(MajMusicChart chart)
        {
            var events = new List<Cue>(chart.Notes.Count * 2);
            foreach (var note in chart.Notes)
            {
                var mine = Has(note, MajMusicNoteModifier.Mine);
                var brk = Has(note, MajMusicNoteModifier.Break);
                var ex = Has(note, MajMusicNoteModifier.Ex);
                var firework = Has(note, MajMusicNoteModifier.Firework);
                if (note.Kind == MajMusicNoteKind.Slide)
                {
                    if (!Has(note, MajMusicNoteModifier.NoHead))
                    {
                        // MajView skips the answer beat for a mine star, but still plays its head judgement.
                        AddHead(events, note.Time, brk, ex, answer: !mine);
                    }
                    if (!Has(note, MajMusicNoteModifier.SlideMine))
                    {
                        events.Add(new(note.SlideStart, ChartPracticeEffect.Slide));
                        if (Has(note, MajMusicNoteModifier.SlideBreak))
                        {
                            events.Add(new(note.EndTime, ChartPracticeEffect.Break));
                        }
                    }
                }
                else if (!mine)
                {
                    if (note.Kind is MajMusicNoteKind.Touch or MajMusicNoteKind.TouchHold)
                    {
                        events.Add(new(note.Time, ChartPracticeEffect.Answer));
                        events.Add(new(note.Time, ChartPracticeEffect.Touch));
                        if (note.Kind == MajMusicNoteKind.TouchHold)
                        {
                            events.Add(new(note.Time, ChartPracticeEffect.HoldRiser));
                            events.Add(new(note.EndTime, ChartPracticeEffect.Answer));
                            events.Add(new(note.EndTime, ChartPracticeEffect.HoldRiser, Stop: true));
                        }
                        if (firework)
                        {
                            events.Add(new(note.EndTime, ChartPracticeEffect.Hanabi));
                        }
                    }
                    else
                    {
                        AddHead(events, note.Time, brk, ex);
                        if (note.Kind == MajMusicNoteKind.Hold && note.EndTime > note.Time)
                        {
                            events.Add(new(note.EndTime, ChartPracticeEffect.Answer));
                            if (!brk && !ex)
                            {
                                events.Add(new(note.EndTime, ChartPracticeEffect.Judge));
                            }
                        }
                    }
                }
            }
            events.Sort(static (a, b) => a.Seconds.CompareTo(b.Seconds));
            var count = 0;
            for (var i = 0; i < events.Count;)
            {
                var anchor = events[i].Seconds;
                uint channels = 0;
                do
                {
                    var cue = events[i++];
                    // Starts precede stops when a touch hold begins at an existing tail.
                    var channel = (int)cue.Effect + (cue.Stop ? 16 : 0);
                    channels |= 1u << channel;
                }
                while (i < events.Count && events[i].Seconds - anchor < .001);

                while (channels != 0)
                {
                    var channel = BitOperations.TrailingZeroCount(channels);
                    events[count++] = new Cue(anchor, (ChartPracticeEffect)(channel % 16), Stop: channel >= 16);
                    channels &= channels - 1;
                }
            }
            events.RemoveRange(count, events.Count - count);
            return events.ToArray();
        }

        internal static int Locate(Cue[] cues, double seconds)
        {
            var low = 0;
            var high = cues.Length;
            while (low < high)
            {
                var middle = low + (high - low) / 2;
                if (cues[middle].Seconds < seconds)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }
            return low;
        }

        private static bool Has(MajMusicNote note, MajMusicNoteModifier modifier) => (note.Modifiers & modifier) != 0;

        /// <summary>Dispatches one due judgement instant so successive attacks can reach the native mixer.</summary>
        /// <param name="cues">The chronological cue array, with simultaneous voices already coalesced.</param>
        /// <param name="next">The next unconsumed cue.</param>
        /// <param name="playhead">The current chart time, including its judgement offset.</param>
        /// <param name="rate">The soundtrack rate used to convert the maximum wall-clock delay into chart time.</param>
        /// <param name="intent">The current practice options and gain.</param>
        /// <param name="media">The native sound effect transport.</param>
        /// <returns>The next unconsumed cue after this tick.</returns>
        internal static int PlayNextDue(Cue[] cues, int next, double playhead, double rate, ChartIntent intent, INativeChartMedia media)
        {
            var oldestAttack = playhead - .1 * rate;
            while (next < cues.Length && cues[next].Seconds < oldestAttack)
            {
                var stale = cues[next++];
                if (stale.Stop)
                {
                    media.StopEffect(stale.Effect);
                }
            }
            if (next == cues.Length || cues[next].Seconds > playhead)
            {
                return next;
            }

            var time = cues[next].Seconds;
            do
            {
                var cue = cues[next++];
                if (cue.Stop)
                {
                    media.StopEffect(cue.Effect);
                }
                else
                {
                    var gain = intent.Gain * intent.Options.Effects * ChartEffectAudio.ChannelGain(cue.Effect, intent.Options);
                    if (gain > 0)
                    {
                        media.PlayEffect(cue.Effect, gain);
                    }
                }
            }
            while (next < cues.Length && cues[next].Seconds == time);

            return next;
        }

        private static void AddHead(List<Cue> cues, double time, bool brk, bool ex, bool answer = true)
        {
            if (answer)
            {
                cues.Add(new(time, ChartPracticeEffect.Answer));
            }
            if (brk)
            {
                cues.Add(new(time, ChartPracticeEffect.Break));
                cues.Add(new(time, ChartPracticeEffect.JudgeBreak));
            }
            if (ex)
            {
                cues.Add(new(time, ChartPracticeEffect.Ex));
            }
            if (!brk && !ex)
            {
                cues.Add(new(time, ChartPracticeEffect.Judge));
            }
        }
    }
}
