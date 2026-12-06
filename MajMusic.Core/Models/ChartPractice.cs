#nullable enable

namespace MajMusic.Core.Models
{
    /// <summary>Identifies one of the two skins bundled with MajMusicView.</summary>
    public enum ChartSkinPreset
    {
        /// <summary>The Standard appearance.</summary>
        Standard,
        /// <summary>The DX appearance.</summary>
        Dx
    }

    /// <summary>Locally saved renderer settings, independent of song, difficulty and browser origin.</summary>
    public sealed record ChartPracticeOptions(double NoteSpeed = 7, double TouchSpeed = 7, double Shade = 0.6,
        double OffsetMs = 0, double Effects = 0.6, double Speed = 1, double BgmVolume = 1,
        double AnswerVolume = 1, double JudgeVolume = 1, double SlideVolume = 1, double BreakVolume = 1,
        double ExVolume = 1, double TouchVolume = 1, double HanabiVolume = 1, double OthersVolume = 1,
        bool ShowCombo = true)
    {
        /// <summary>Gets the selected built-in native skin.</summary>
        public ChartSkinPreset Skin { get; init; }

        /// <summary>Clamps stored values to the ranges supported by the renderer, replacing non-finite values with defaults.</summary>
        public ChartPracticeOptions Normalize() => new(Limit(NoteSpeed, 0.1, 20, 7), Limit(TouchSpeed, 0.1, 20, 7),
            Limit(Shade, 0, 1, 0.6), Limit(OffsetMs, -500, 500, 0), Limit(Effects, 0, 1, 0.6), Limit(Speed, 0.1, 2, 1),
            Limit(BgmVolume, 0, 1, 1), Limit(AnswerVolume, 0, 1, 1), Limit(JudgeVolume, 0, 1, 1),
            Limit(SlideVolume, 0, 1, 1), Limit(BreakVolume, 0, 1, 1), Limit(ExVolume, 0, 1, 1),
            Limit(TouchVolume, 0, 1, 1), Limit(HanabiVolume, 0, 1, 1), Limit(OthersVolume, 0, 1, 1), ShowCombo)
        {
            Skin = Skin == ChartSkinPreset.Dx ? ChartSkinPreset.Dx : ChartSkinPreset.Standard
        };

        private static double Limit(double value, double min, double max, double fallback) =>
            double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
    }

    /// <summary>Latest absolute native intent. Seek revisions only advance on an explicit seek or document mount.</summary>
    public sealed record ChartIntent(int Generation, int Revision, int SeekRevision, double Position, bool Playing,
        ChartPracticeOptions Options, double Gain, bool NeedWaveform, bool? LightTheme = null, double? FocusEnd = null,
        int Difficulty = 0, int DraftRevision = 0);

    /// <summary>Acknowledged renderer clock and optional one-time analysis of the current document.</summary>
    public sealed record ChartFrame(int Generation, int Revision, double Position, double Duration, bool Playing,
        ChartNoteTimeline? Notes = null, int[]? Waveform = null, bool Failed = false, double? ClockRate = null);
}
