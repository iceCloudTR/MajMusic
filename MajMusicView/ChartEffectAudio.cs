#nullable enable

using MajMusic.Core.Models;

namespace MajMusicView
{
    /// <summary>Supplies MajView's recorded feedback sounds to the native platform outputs.</summary>
    public static class ChartEffectAudio
    {
        /// <summary>The sample rate of the bundled mono, 16-bit PCM waves.</summary>
        public const int SampleRate = 32_000;

        private const int WaveHeaderSize = 44;
        private static readonly IReadOnlyDictionary<ChartPracticeEffect, Lazy<byte[]>> Pcm =
            Enum.GetValues<ChartPracticeEffect>().ToDictionary(effect => effect, effect => new Lazy<byte[]>(() => ReadPcm(effect)));

        /// <summary>Opens an independent stream over the embedded WAV for a feedback channel.</summary>
        public static Stream OpenWave(ChartPracticeEffect effect)
        {
            var clip = effect switch
            {
                ChartPracticeEffect.Answer => "answer",
                ChartPracticeEffect.Judge => "judge",
                ChartPracticeEffect.JudgeBreak => "judge_break",
                ChartPracticeEffect.Break => "break",
                ChartPracticeEffect.Ex => "judge_ex",
                ChartPracticeEffect.Slide => "slide",
                ChartPracticeEffect.Touch => "touch",
                ChartPracticeEffect.HoldRiser => "touchHold_riser",
                ChartPracticeEffect.Hanabi => "hanabi",
                ChartPracticeEffect.Clock or ChartPracticeEffect.Others => "clock",
                ChartPracticeEffect.TrackStart => "track_start",
                ChartPracticeEffect.AllPerfect => "all_perfect",
                _ => throw new ArgumentOutOfRangeException(nameof(effect))
            };
            var resource = $"MajMusicView.Audio.{clip}.wav";
            return typeof(ChartEffectAudio).Assembly.GetManifestResourceStream(resource)
                ?? throw new InvalidDataException($"Missing embedded chart sound: {resource}");
        }

        /// <summary>Gets shared headerless sample data for outputs that mix PCM directly.</summary>
        public static ReadOnlyMemory<byte> GetPcm(ChartPracticeEffect effect) => Pcm[effect].Value;

        /// <summary>Gets the saved level of the practice sound's mixer channel.</summary>
        /// <param name="effect">The effect routed through the mixer.</param>
        /// <param name="options">The current practice sound levels.</param>
        /// <returns>The channel gain, before the master and effects levels.</returns>
        public static double ChannelGain(ChartPracticeEffect effect, ChartPracticeOptions options) => effect switch
        {
            ChartPracticeEffect.Answer => options.AnswerVolume,
            ChartPracticeEffect.Judge => options.JudgeVolume,
            ChartPracticeEffect.Slide => options.SlideVolume,
            ChartPracticeEffect.Break or ChartPracticeEffect.JudgeBreak => options.BreakVolume,
            ChartPracticeEffect.Ex or ChartPracticeEffect.HoldRiser => options.ExVolume,
            ChartPracticeEffect.Touch => options.TouchVolume,
            ChartPracticeEffect.Hanabi => options.HanabiVolume,
            _ => options.OthersVolume
        };

        private static byte[] ReadPcm(ChartPracticeEffect effect)
        {
            using var wave = OpenWave(effect);
            wave.Position = WaveHeaderSize;
            var samples = new byte[checked((int)(wave.Length - wave.Position))];
            wave.ReadExactly(samples);
            return samples;
        }
    }
}
