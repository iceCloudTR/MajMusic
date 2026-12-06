#nullable enable

using System.Runtime.InteropServices;
using MajMusic.Core.Models;
using MajMusicView;

namespace MajMusic.Android.Preview
{
    /// <summary>Mixes the chart's independent cue channels before handing a single stream to Android.</summary>
    internal sealed class AndroidChartEffectMix
    {
        private const double DeviceHeadroom = .015;
        private const double MaximumEffectHeadroom = .42;
        private static readonly ChartPracticeEffect[] Channels = Enum.GetValues<ChartPracticeEffect>();
        private readonly Slot[] _slots = new Slot[Channels.Length];
        private readonly short[][] _clips;
        private readonly int _fadeFrames;
        private float _ceiling;

        internal AndroidChartEffectMix(int sampleRate)
        {
            _fadeFrames = Math.Max(1, sampleRate / 500);
            _clips = Channels.Select(effect =>
                Resample(MemoryMarshal.Cast<byte, short>(ChartEffectAudio.GetPcm(effect).Span), sampleRate)).ToArray();
        }

        internal readonly record struct Levels(int MusicVolume, float EffectCeiling);

        /// <summary>Reserves headroom before Android sums the music and the cue stream.</summary>
        internal static Levels GetLevels(ChartPracticeOptions options, double gain)
        {
            var musicGain = Math.Clamp(gain * options.BgmVolume, 0, 1);
            var channelGain = 0d;
            foreach (var effect in Channels)
            {
                channelGain = Math.Max(channelGain, ChartEffectAudio.ChannelGain(effect, options));
            }
            var effectsGain = Math.Clamp(gain * options.Effects * channelGain, 0, 1);
            if (effectsGain == 0)
            {
                return new Levels((int)Math.Round(musicGain * 100), 0);
            }

            var musicMaximum = 1 - DeviceHeadroom - effectsGain * MaximumEffectHeadroom;
            var musicVolume = (int)Math.Floor(100 * Math.Min(musicGain, musicMaximum));
            return new Levels(musicVolume, (float)(1 - DeviceHeadroom - musicVolume / 100d));
        }

        internal void ApplyMix(ChartPracticeOptions options, double gain, float ceiling)
        {
            _ceiling = ceiling;
            for (var index = 0; index < _slots.Length; index++)
            {
                ref var slot = ref _slots[index];
                if (slot.Current.Clip is not null)
                {
                    var channel = ChartEffectAudio.ChannelGain((ChartPracticeEffect)index, options);
                    slot.Current.Gain = (float)Math.Clamp(gain * options.Effects * channel, 0, 1);
                }
            }
        }

        internal void Play(ChartPracticeEffect effect, double gain)
        {
            Stop(effect);
            ref var slot = ref _slots[(int)effect];
            slot.Current = new Voice(_clips[(int)effect], (float)Math.Clamp(gain, 0, 1));
        }

        internal void Stop(ChartPracticeEffect effect)
        {
            ref var slot = ref _slots[(int)effect];
            if (slot.Current.Clip is not null && slot.Current.Position > 0)
            {
                slot.Tail = slot.Current;
                slot.ReleaseRemaining = _fadeFrames;
            }
            slot.Current = default;
        }

        internal void Clear() => Array.Clear(_slots);

        internal void Render(Span<short> output)
        {
            Span<float> mixed = stackalloc float[output.Length];
            mixed.Clear();
            foreach (ref var slot in _slots.AsSpan())
            {
                Mix(mixed, ref slot.Current);
                Mix(mixed, ref slot.Tail, ref slot.ReleaseRemaining);
            }

            for (var index = 0; index < output.Length; index++)
            {
                output[index] = (short)MathF.Round(Limit(mixed[index], _ceiling) * short.MaxValue);
            }
        }

        private void Mix(Span<float> output, ref Voice voice)
        {
            var releaseRemaining = 0;
            Mix(output, ref voice, ref releaseRemaining);
        }

        private void Mix(Span<float> output, ref Voice voice, ref int releaseRemaining)
        {
            if (voice.Clip is not { } clip)
            {
                return;
            }

            var releasing = releaseRemaining > 0;
            var count = Math.Min(output.Length, clip.Length - voice.Position);
            if (releasing)
            {
                count = Math.Min(count, releaseRemaining);
            }

            var gain = voice.Gain / 32768f;
            for (var index = 0; index < count; index++)
            {
                var position = voice.Position + index;
                var edge = Math.Min(Math.Min(position, clip.Length - 1 - position), _fadeFrames);
                if (releasing)
                {
                    edge = Math.Min(edge, releaseRemaining - index - 1);
                }
                output[index] += clip[position] * gain * (edge / (float)_fadeFrames);
            }

            voice.Position += count;
            if (releasing)
            {
                releaseRemaining -= count;
            }
            if (voice.Position == clip.Length || releasing && releaseRemaining == 0)
            {
                voice = default;
            }
        }

        private static float Limit(float sample, float ceiling)
        {
            if (ceiling == 0)
            {
                return 0;
            }
            var knee = ceiling * .75f;
            var magnitude = MathF.Abs(sample);
            if (magnitude <= knee)
            {
                return sample;
            }

            // A continuous soft knee keeps transients audible and avoids changing gain at buffer boundaries.
            var range = ceiling - knee;
            var excess = magnitude - knee;
            return MathF.CopySign(knee + range * excess / (range + excess), sample);
        }

        private static short[] Resample(ReadOnlySpan<short> samples, int sampleRate)
        {
            var ratio = (double)ChartEffectAudio.SampleRate / sampleRate;
            var clip = new short[(int)Math.Ceiling(samples.Length / ratio)];
            for (var index = 0; index < clip.Length; index++)
            {
                var position = index * ratio;
                var source = (int)position;
                var next = source + 1 < samples.Length ? samples[source + 1] : 0;
                clip[index] = (short)Math.Round(samples[source] + (next - samples[source]) * (position - source));
            }
            return clip;
        }

        private struct Slot
        {
            internal Voice Current;
            internal Voice Tail;
            internal int ReleaseRemaining;
        }

        private struct Voice(short[] clip, float gain)
        {
            internal readonly short[]? Clip = clip;
            internal float Gain = gain;
            internal int Position;
        }
    }
}
