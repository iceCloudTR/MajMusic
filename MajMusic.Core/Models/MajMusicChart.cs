#nullable enable

namespace MajMusic.Core.Models
{
    /// <summary>Identifies the source form of a native preview note.</summary>
    public enum MajMusicNoteKind
    {
        /// <summary>A strike on the outside judgement ring.</summary>
        Tap,
        /// <summary>A hold on the outside judgement ring.</summary>
        Hold,
        /// <summary>A travelling star and its track.</summary>
        Slide,
        /// <summary>A strike on an interior sensor.</summary>
        Touch,
        /// <summary>A hold on an interior sensor.</summary>
        TouchHold
    }

    /// <summary>Records the visual and judgement markings attached to a source note.</summary>
    [Flags]
    public enum MajMusicNoteModifier
    {
        /// <summary>A standard note.</summary>
        None = 0,
        /// <summary>A BREAK strike or hold.</summary>
        Break = 1 << 0,
        /// <summary>An EX strike, hold or path.</summary>
        Ex = 1 << 1,
        /// <summary>A mine at the strike position.</summary>
        Mine = 1 << 2,
        /// <summary>A touch with fireworks.</summary>
        Firework = 1 << 3,
        /// <summary>A TAP drawn as a star.</summary>
        Star = 1 << 4,
        /// <summary>A star rotating independently of a path.</summary>
        RotatingStar = 1 << 5,
        /// <summary>A path sharing a head or using an omitted head.</summary>
        NoHead = 1 << 6,
        /// <summary>A BREAK slide tail.</summary>
        SlideBreak = 1 << 7,
        /// <summary>A mine on the slide path.</summary>
        SlideMine = 1 << 8,
        /// <summary>A slide that uses a normal TAP for its head.</summary>
        TapHead = 1 << 9,
        /// <summary>A moving star that appears only when it starts traversing the path.</summary>
        SuppressStarFadeIn = 1 << 10,
        /// <summary>The visible star at the head of multiple slide paths.</summary>
        DoubleStar = 1 << 11
    }

    /// <summary>Defines one timed segment in a slide chain.</summary>
    /// <param name="Shape">The Simai route symbol, including repeated symbols such as pp.</param>
    /// <param name="StartPosition">The starting outer sensor from 1 to 8.</param>
    /// <param name="PivotPosition">The intermediate sensor for a V turn, or zero for other routes.</param>
    /// <param name="EndPosition">The ending outer sensor from 1 to 8.</param>
    /// <param name="StartTime">When the star starts traversing this segment, in seconds.</param>
    /// <param name="EndTime">When the star reaches its ending sensor, in seconds.</param>
    /// <param name="CustomPath">The parsed geometry of a custom Slide Code segment, if present.</param>
    /// <param name="Continues">Whether this segment is followed by another path in the same chain.</param>
    public readonly record struct MajMusicSlideSegment(string Shape, int StartPosition, int PivotPosition, int EndPosition,
        double StartTime, double EndTime, MajMusicSlidePath? CustomPath = null, bool Continues = false);

    /// <summary>Describes one independently drawn note from the active difficulty.</summary>
    /// <param name="Kind">The note's source form.</param>
    /// <param name="Time">The head or instantaneous judgement, relative to the audio clock.</param>
    /// <param name="EndTime">The final judgement, including any hold or path tail.</param>
    /// <param name="SlideStart">The time at which the slide moves, or the head time for a stationary note.</param>
    /// <param name="Position">The one-based sensor index. Center touches use the renderer's position 8.</param>
    /// <param name="Area">The touch sensor group, or zero for an outer note.</param>
    /// <param name="Speed">The source high-speed multiplier active at the head.</param>
    /// <param name="Modifiers">Appearance and judgement flags.</param>
    /// <param name="SlideSegments">The scheduled route segments, empty for stationary notes.</param>
    /// <param name="Bpm">The tempo at the head before any local duration overrides.</param>
    /// <param name="TimingGroup">The source timing point used to distinguish chords from overlapping beats.</param>
    public sealed record MajMusicNote(MajMusicNoteKind Kind, double Time, double EndTime, double SlideStart,
        int Position, char Area, double Speed, MajMusicNoteModifier Modifiers, IReadOnlyList<MajMusicSlideSegment> SlideSegments,
        double Bpm = 0, int TimingGroup = 0);

    /// <summary>Matches the six existing MajView analysis lane indices.</summary>
    public enum MajMusicJudgementKind
    {
        /// <summary>An outer strike or slide head.</summary>
        Tap,
        /// <summary>A hold tail.</summary>
        Hold,
        /// <summary>A slide tail.</summary>
        Slide,
        /// <summary>An EX judgement.</summary>
        Ex,
        /// <summary>A touch judgement.</summary>
        Touch,
        /// <summary>A BREAK judgement.</summary>
        Break
    }

    /// <summary>Records a timed judgement for the analysis lanes and audiovisual cues.</summary>
    /// <param name="Time">The judgement in audio seconds.</param>
    /// <param name="Note">The source note supplying this judgement.</param>
    /// <param name="Kind">The analysis lane.</param>
    /// <param name="IsHead">Whether the event is at the head instead of a separate tail.</param>
    public readonly record struct MajMusicJudgement(double Time, MajMusicNote Note, MajMusicJudgementKind Kind, bool IsHead);

    /// <summary>Contains the immutable native preview schedule for one Simai difficulty.</summary>
    public sealed class MajMusicChart
    {
        private MajMusicChart(MajMusicNote[] notes, MajMusicJudgement[] judgements)
        {
            Notes = Array.AsReadOnly(notes);
            Judgements = Array.AsReadOnly(judgements);
        }

        /// <summary>Gets individual notes in increasing head time.</summary>
        public IReadOnlyList<MajMusicNote> Notes { get; }

        /// <summary>Gets the analysis events in increasing judgement time.</summary>
        public IReadOnlyList<MajMusicJudgement> Judgements { get; }

        /// <summary>Parses the source and constructs one native schedule.</summary>
        /// <param name="text">The complete maidata text.</param>
        /// <param name="difficulty">The one-based inote slot.</param>
        /// <param name="cancellationToken">Cancels a superseded load.</param>
        /// <returns>The selected difficulty's schedule.</returns>
        /// <exception cref="InvalidDataException">The difficulty or its timing is missing or invalid.</exception>
        /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
        public static MajMusicChart Parse(string text, int difficulty, CancellationToken cancellationToken = default)
        {
            return Create(SimaiSourceDocument.Parse(text, cancellationToken), difficulty, cancellationToken);
        }

        /// <summary>Builds the schedule from an already indexed source document.</summary>
        /// <param name="document">The indexed maidata text.</param>
        /// <param name="difficulty">The one-based inote slot.</param>
        /// <param name="cancellationToken">Cancels a superseded load.</param>
        /// <returns>The selected difficulty's schedule.</returns>
        /// <exception cref="ArgumentNullException">The source document is null.</exception>
        /// <exception cref="InvalidDataException">The difficulty or its timing is missing or invalid.</exception>
        /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
        public static MajMusicChart Create(SimaiSourceDocument document, int difficulty, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(document);
            cancellationToken.ThrowIfCancellationRequested();
            var notes = new List<MajMusicNote>();
            var timingGroup = 0;
            foreach (var group in document.GetRenderGroups(difficulty, cancellationToken))
            {
                MajMusicNoteParser.AddGroup(notes, group.Text.Span, group.Seconds, group.Bpm, group.Speed, timingGroup++, cancellationToken);
            }
            var judgements = new List<MajMusicJudgement>(notes.Count);
            foreach (var note in notes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                AddJudgements(note, judgements);
            }
            return new MajMusicChart(notes.ToArray(), judgements.OrderBy(item => item.Time).ToArray());
        }

        /// <summary>Projects the schedule onto the player's six note-density and count lanes.</summary>
        /// <param name="duration">The media's duration in seconds.</param>
        /// <returns>The chart analysis, or null if the duration or judgement count exceeds the analysis limits.</returns>
        public ChartNoteTimeline? CreateTimeline(double duration)
        {
            var lanes = new List<int>[ChartNoteTimeline.TypeCount];
            for (var index = 0; index < lanes.Length; index++)
            {
                lanes[index] = [];
            }
            foreach (var item in Judgements)
            {
                lanes[(int)item.Kind].Add((int)Math.Clamp(Math.Round(item.Time * 1000), 0, int.MaxValue));
            }
            return ChartNoteTimeline.Create(lanes.Select(lane => lane.ToArray()).ToArray(), duration);
        }

        private static void AddJudgements(MajMusicNote note, List<MajMusicJudgement> judgements)
        {
            var modifiers = note.Modifiers;
            var isEx = (modifiers & MajMusicNoteModifier.Ex) != 0;
            var isBreak = (modifiers & MajMusicNoteModifier.Break) != 0;
            if (note.Kind == MajMusicNoteKind.Slide)
            {
                if ((modifiers & MajMusicNoteModifier.NoHead) == 0)
                {
                    judgements.Add(new(note.Time, note,
                        isEx ? MajMusicJudgementKind.Ex : isBreak ? MajMusicJudgementKind.Break : MajMusicJudgementKind.Tap, true));
                }
                var tailBreak = (modifiers & MajMusicNoteModifier.SlideBreak) != 0;
                judgements.Add(new(note.EndTime, note,
                    isEx ? MajMusicJudgementKind.Ex : tailBreak ? MajMusicJudgementKind.Break : MajMusicJudgementKind.Slide, false));
                return;
            }

            var isHold = note.Kind is MajMusicNoteKind.Hold or MajMusicNoteKind.TouchHold;
            var kind = isEx ? MajMusicJudgementKind.Ex
                : isBreak ? MajMusicJudgementKind.Break
                : isHold ? MajMusicJudgementKind.Hold
                : note.Kind == MajMusicNoteKind.Touch ? MajMusicJudgementKind.Touch
                : MajMusicJudgementKind.Tap;
            judgements.Add(new(note.EndTime, note, kind, !isHold));
        }
    }
}
