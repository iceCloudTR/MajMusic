#nullable enable

using MajMusic.Core.Models;

namespace MajMusicView
{
    /// <summary>Culls notes against the current draw window even when a long note began earlier.</summary>
    internal sealed class PlayfieldSchedule
    {
        private const int BlockSize = 24;
        private readonly SpanBounds[] _bounds;
        private readonly int _firstBlock;
        private readonly double[] _comboTimes;
        private readonly NoteWindow[] _windows;
        private readonly Pair?[] _ringPairs;
        private readonly NoteStyle[] _styles;

        internal PlayfieldSchedule(MajMusicChart chart)
        {
            Notes = chart.Notes;
            _comboTimes = new double[chart.Judgements.Count];
            for (var i = 0; i < _comboTimes.Length; i++)
            {
                var judgement = chart.Judgements[i];
                _comboTimes[i] = judgement.Time +
                    (judgement.Note.Kind == MajMusicNoteKind.Touch ? PlayfieldPose.TouchConfirmation : 0);
            }
            Array.Sort(_comboTimes);
            _ringPairs = new Pair?[Notes.Count];
            _styles = new NoteStyle[Notes.Count];
            _windows = new NoteWindow[Notes.Count];
            _firstBlock = 1;
            while (_firstBlock * BlockSize < Notes.Count)
            {
                _firstBlock *= 2;
            }
            _bounds = new SpanBounds[_firstBlock * 2];
            for (var block = 0; block < _firstBlock; block++)
            {
                var bounds = SpanBounds.Empty;
                var end = Math.Min((block + 1) * BlockSize, Notes.Count);
                for (var i = block * BlockSize; i < end; i++)
                {
                    var window = NoteWindow.For(Notes[i]);
                    _windows[i] = window;
                    bounds = SpanBounds.Combine(bounds, SpanBounds.For(window));
                }
                _bounds[_firstBlock + block] = bounds;
            }
            for (var block = _firstBlock - 1; block > 0; block--)
            {
                _bounds[block] = SpanBounds.Combine(_bounds[block * 2], _bounds[block * 2 + 1]);
            }
            var slideLayer = 0;
            for (var index = 0; index < Notes.Count;)
            {
                var timingGroup = Notes[index].TimingGroup;
                var groupEnd = index + 1;
                while (groupEnd < Notes.Count && Notes[groupEnd].TimingGroup == timingGroup)
                {
                    groupEnd++;
                }
                ReadGroup(index, groupEnd, ref slideLayer);
                index = groupEnd;
            }
        }

        internal IReadOnlyList<MajMusicNote> Notes { get; }

        internal NoteStyle Style(int index) => _styles[index];

        internal Pair? RingPair(int index) => _ringPairs[index];

        internal int Combo(double time)
        {
            var first = 0;
            var end = _comboTimes.Length;
            while (first < end)
            {
                var index = first + (end - first) / 2;
                if (_comboTimes[index] >= time)
                {
                    end = index;
                }
                else
                {
                    first = index + 1;
                }
            }
            return first;
        }

        internal void Collect(double time, double ringSpeed, double touchSpeed, double playbackRate, List<int> visible)
        {
            visible.Clear();
            Traverse(1, time, PlayfieldPose.RingTravel / ringSpeed, PlayfieldPose.TouchLead(touchSpeed), playbackRate, visible);
        }

        private void Traverse(int index, double time, double ringLead, double touchLead, double playbackRate, List<int> visible)
        {
            var bounds = _bounds[index];
            if (bounds.End < time
                || bounds.Start > time + Math.Max(bounds.RingLead * ringLead, bounds.TouchLead * touchLead))
            {
                return;
            }
            if (index < _firstBlock)
            {
                Traverse(index * 2, time, ringLead, touchLead, playbackRate, visible);
                Traverse(index * 2 + 1, time, ringLead, touchLead, playbackRate, visible);
                return;
            }
            var start = (index - _firstBlock) * BlockSize;
            var end = Math.Min(start + BlockSize, Notes.Count);
            for (var i = start; i < end; i++)
            {
                ref readonly var window = ref _windows[i];
                var lead = (window.Touch ? touchLead : ringLead) * window.LeadFactor;
                if (window.Start <= time + lead && window.EndAt(playbackRate) >= time)
                {
                    visible.Add(i);
                }
            }
        }

        private void ReadGroup(int start, int end, ref int slideLayer)
        {
            var slideCount = 0;
            var chordHeads = 0;
            Span<int> slideStarts = stackalloc int[8];
            slideStarts.Clear();
            var firstRing = -1;
            var secondLane = 0;
            for (var i = start; i < end; i++)
            {
                var note = Notes[i];
                if (note.Kind == MajMusicNoteKind.Slide)
                {
                    slideStarts[note.Position - 1]++;
                    if (!note.Modifiers.HasFlag(MajMusicNoteModifier.SlideMine))
                    {
                        slideCount++;
                    }
                }
                if ((note.Modifiers & (MajMusicNoteModifier.Mine | MajMusicNoteModifier.NoHead)) == 0)
                {
                    chordHeads++;
                    if (!IsTouch(note.Kind))
                    {
                        if (firstRing < 0)
                        {
                            firstRing = i;
                        }
                        else if (secondLane == 0)
                        {
                            secondLane = note.Position;
                        }
                    }
                }
            }
            for (var i = start; i < end; i++)
            {
                var note = Notes[i];
                var slide = note.Kind == MajMusicNoteKind.Slide;
                var sharedHeads = slideStarts[note.Position - 1];
                var starHead = slide && (!note.Modifiers.HasFlag(MajMusicNoteModifier.TapHead)
                    || note.Modifiers.HasFlag(MajMusicNoteModifier.Star));
                // Only a chord consisting entirely of same-lane slide heads drops the EACH star skin.
                var eachHead = slide
                    ? end - start > 1 && (!starHead || sharedHeads != end - start)
                    : chordHeads > 1;
                _styles[i] = new NoteStyle(eachHead, starHead && sharedHeads > 1, slide && slideCount > 1, slideLayer);
                for (var part = 0; part < note.SlideSegments.Count; part++)
                {
                    slideLayer += SlideLayerStep(note.SlideSegments[part]);
                }
            }
            if (firstRing >= 0 && secondLane != 0 && Notes[firstRing].Position != secondLane)
            {
                _ringPairs[firstRing] = new Pair(Notes[firstRing].Position, secondLane);
            }
        }

        internal static bool IsTouch(MajMusicNoteKind kind) => kind is MajMusicNoteKind.Touch or MajMusicNoteKind.TouchHold;

        internal static double Speed(MajMusicNote note) => note.Speed > 0 && double.IsFinite(note.Speed) ? note.Speed : 1;

        internal readonly record struct Pair(int First, int Second);

        // SimaiDataLoader reserves five sorting orders for Wi-Fi and six for each ordinary slide segment.
        internal static int SlideLayerStep(MajMusicSlideSegment segment) => segment.Shape == "w" ? 5 : 6;

        internal readonly record struct NoteStyle(bool EachHead, bool DoubleHead, bool EachTrack, int SlideLayer);

        // Prepare the spawn and expiry inputs once, like the source player's note loading pass.
        private readonly record struct NoteWindow(double Start, double End, double FadeDuration, double LeadFactor, bool Touch,
            bool TailBeforeHead = false)
        {
            internal double EndAt(double playbackRate)
            {
                var tail = End + FadeDuration * playbackRate;
                return TailBeforeHead ? Math.Max(tail, Start + PlayfieldEffects.RingImpactDuration * playbackRate) : tail;
            }

            internal static NoteWindow For(MajMusicNote note)
            {
                var speed = Speed(note);
                if (IsTouch(note.Kind))
                {
                    var fade = note.Modifiers.HasFlag(MajMusicNoteModifier.Firework)
                        ? PlayfieldEffects.FireworkDuration : PlayfieldEffects.TouchImpactDuration(note);
                    return new NoteWindow(note.Time, PlayfieldEffects.TouchHitTime(note), fade,
                        Math.Pow(speed, PlayfieldPose.TouchSpeedExponent), true);
                }
                var slide = note.Kind == MajMusicNoteKind.Slide;
                return new NoteWindow(note.Time, note.EndTime,
                    slide ? PlayfieldEffects.SlideDuration : PlayfieldEffects.RingImpactDuration,
                    1 / speed, false, slide && note.EndTime < note.Time);
            }
        }

        private readonly record struct SpanBounds(double Start, double End, double RingLead, double TouchLead)
        {
            internal static SpanBounds Empty => new(double.PositiveInfinity, double.NegativeInfinity, 0, 0);

            internal static SpanBounds For(NoteWindow window)
            {
                // Internal nodes use the latest possible effect end at the maximum practice rate.
                var end = window.EndAt(2);
                return window.Touch
                    ? new SpanBounds(window.Start, end, 0, window.LeadFactor)
                    : new SpanBounds(window.Start, end, window.LeadFactor, 0);
            }

            internal static SpanBounds Combine(SpanBounds first, SpanBounds second) =>
                new(Math.Min(first.Start, second.Start), Math.Max(first.End, second.End),
                    Math.Max(first.RingLead, second.RingLead), Math.Max(first.TouchLead, second.TouchLead));
        }
    }
}
