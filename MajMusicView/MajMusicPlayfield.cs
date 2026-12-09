#nullable enable

using System.Diagnostics;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using MajMusic.Core.Models;
using static MajMusicView.PlayfieldCoordinates;

namespace MajMusicView
{
    /// <summary>Renders a Simai preview from its absolute clock on Avalonia's drawing surface.</summary>
    public sealed partial class MajMusicPlayfield : Control
    {
        private static readonly Rect DiscBounds = new(-DiscRadius, -DiscRadius, DiscRadius * 2, DiscRadius * 2);
        private static readonly RoundedRect DiscClip = new(DiscBounds, DiscRadius);
        private readonly SlideRoutes _routes = new();
        private readonly PlayfieldCombo _combo = new();
        private readonly List<int> _visible = new(128);
        private readonly PlayfieldEffectClock _effectClock = new();
        private readonly PlayfieldJudgmentClock _judgmentClock;
        private readonly PlayfieldNoteFrames _noteFrames;
        private readonly Action<TimeSpan> _advanceNoteAnimations;
        private bool _noteFramePending;
        private bool _animatePausedNotes = true;
        private bool _paused;
        private bool _scrubbing;
        private readonly long _visualClockStart = Stopwatch.GetTimestamp();
        private MajMusicChart? _chart;
        private PlayfieldSchedule? _schedule;
        private ChartPracticeOptions _options = new();
        private RoundedRect _aperture = DiscClip;
        private double _fraction = 1;
        private double _seconds;
        private double _ringSpeed = PlayfieldPose.RingSpeed(7);
        private PlayfieldPose.RingAppearance _ringAppearance = PlayfieldPose.MajViewAppearance;
        private IImage? _cover;
        private IImage? _video;
        private double _videoOpacity = 1;
        private bool _showCover = true;
        private bool _liveFrame;

        /// <summary>Creates a composed playfield under the native practice overlays.</summary>
        public MajMusicPlayfield() : this(TimeProvider.System)
        {
        }

        internal MajMusicPlayfield(TimeProvider timeProvider)
        {
            _judgmentClock = new PlayfieldJudgmentClock(timeProvider);
            _noteFrames = new PlayfieldNoteFrames(timeProvider);
            _advanceNoteAnimations = _ =>
            {
                _noteFramePending = false;
                if (_animatePausedNotes && _liveFrame && _paused && _noteFrames.HasAnimatedNotes && IsEffectivelyVisible)
                {
                    InvalidateVisual();
                }
            };
            IsHitTestVisible = false;
        }

        /// <summary>Prepares the Avalonia geometry used by the combo counter on the UI thread.</summary>
        public static void PrepareCounterGeometry() => PlayfieldCombo.Prepare();

        /// <summary>Builds the shared drawing resources on the UI thread before a playfield is shown.</summary>
        public static void PrepareRendering()
        {
            RuntimeHelpers.RunClassConstructor(typeof(MajMusicPlayfield).TypeHandle);
            RuntimeHelpers.RunClassConstructor(typeof(PlayfieldJudgmentRing).TypeHandle);
        }

        /// <summary>Updates the displayed chart and its visibility index.</summary>
        /// <param name="chart">The parsed difficulty or null while no difficulty is open.</param>
        public void SetChart(MajMusicChart? chart)
        {
            if (!ReferenceEquals(chart, _chart))
            {
                SetChart(chart, chart is not null ? new PlayfieldSchedule(chart) : null);
            }
        }

        internal void SetChart(MajMusicChart? chart, PlayfieldSchedule? schedule)
        {
            if (ReferenceEquals(chart, _chart))
            {
                return;
            }
            _chart = chart;
            _schedule = schedule;
            _effectClock.Reset();
            _judgmentClock.Reset();
            _noteFrames.Reset();
            if (chart is not null)
            {
                // The parser prepares scene data. The playfield owns the geometry used by the compositor.
                PlayfieldSlideJudgment.QueuePreparation();
                QueueFireworkFlashPreparation();
            }
            InvalidateVisual();
        }

        /// <summary>Projects the playfield at an exact media time.</summary>
        /// <param name="seconds">The current audio position in seconds.</param>
        /// <param name="options">The practice appearance and speed preferences.</param>
        public void SetFrame(double seconds, ChartPracticeOptions options)
        {
            SetStaticFrame(seconds, options, false);
        }

        /// <summary>Shows the target of a drag with rotating star heads at their fresh prefab pose.</summary>
        /// <param name="seconds">Requested chart time.</param>
        /// <param name="options">Current practice appearance and speed preferences.</param>
        public void SetScrubFrame(double seconds, ChartPracticeOptions options)
        {
            SetStaticFrame(seconds, options, true);
        }

        private void SetStaticFrame(double seconds, ChartPracticeOptions options, bool scrubbing)
        {
            var switchedClock = _liveFrame || _scrubbing != scrubbing;
            _liveFrame = false;
            _scrubbing = scrubbing;
            if (switchedClock)
            {
                _judgmentClock.Reset();
                _noteFrames.Reset();
            }
            ApplyFrame(seconds, options, _effectClock.Reset() || switchedClock);
        }

        /// <summary>Projects a live transport frame and preserves active animation phases across confirmed tempo changes.</summary>
        /// <param name="seconds">The displayed source audio position in seconds.</param>
        /// <param name="options">The practice appearance and speed preferences.</param>
        /// <param name="confirmedRate">The rate acknowledged by the media session, or zero while paused.</param>
        /// <param name="seekRevision">The current seek identity, which resets animation timing history when changed.</param>
        public void SetPlaybackFrame(double seconds, ChartPracticeOptions options, double confirmedRate, int seekRevision)
        {
            var switchedClock = !_liveFrame;
            _liveFrame = true;
            _scrubbing = false;
            var paused = confirmedRate <= 0;
            var transportChanged = _paused != paused;
            _paused = paused;
            if (seconds < _seconds - .1)
            {
                _noteFrames.Reset();
            }
            var starsRestarted = _noteFrames.SetPlayback(seekRevision, !paused);
            _judgmentClock.SetPlayback(seconds, !paused, seekRevision);
            ApplyFrame(seconds, options, _effectClock.Sample(seconds, confirmedRate, seekRevision) || switchedClock || transportChanged || starsRestarted);
        }

        private void ApplyFrame(double seconds, ChartPracticeOptions options, bool effectClockChanged)
        {
            if (_seconds != seconds || _options != options || effectClockChanged)
            {
                _seconds = seconds;
                if (_options.NoteSpeed != options.NoteSpeed)
                {
                    _ringSpeed = PlayfieldPose.RingSpeed(options.NoteSpeed);
                }
                if (_options.Skin != options.Skin)
                {
                    _ringAppearance = options.Skin == ChartSkinPreset.Dx
                        ? PlayfieldPose.PlayAppearance : PlayfieldPose.MajViewAppearance;
                }
                _options = options;
                InvalidateVisual();
            }
        }

        /// <summary>Fits the practice transition clip around the unchanged playfield.</summary>
        /// <param name="fraction">The visible fraction of the full disc diameter.</param>
        public void SetAperture(double fraction)
        {
            var next = Math.Clamp(fraction, 0, 1);
            if (_fraction != next)
            {
                _fraction = next;
                var radius = DiscRadius * next;
                _aperture = next == 1 ? DiscClip : new RoundedRect(new Rect(-radius, -radius, radius * 2, radius * 2), radius);
                InvalidateVisual();
            }
        }

        /// <summary>Sets the caller-owned artwork for the background.</summary>
        /// <param name="cover">Artwork used beneath the notes when the preview has no live PV.</param>
        public void SetCover(IImage? cover)
        {
            if (!ReferenceEquals(_cover, cover))
            {
                _cover = cover;
                InvalidateVisual();
            }
        }

        /// <summary>Sets the caller-owned current PV frame.</summary>
        /// <param name="frame">The decoded frame or null to display the cover.</param>
        public void SetVideoFrame(IImage? frame)
        {
            // The decoder updates the existing bitmap in place for each frame.
            var changed = !ReferenceEquals(_video, frame);
            _video = frame;
            if ((changed && _showCover) || (_videoOpacity > 0 && (changed || frame is not null)))
            {
                InvalidateVisual();
            }
        }

        /// <summary>Controls the background separately from the notes while the mobile drawer moves.</summary>
        public void SetBackgroundVisibility(double videoOpacity, bool showCover)
        {
            if (_videoOpacity == videoOpacity && _showCover == showCover)
            {
                return;
            }
            var changed = (_video is not null && _videoOpacity != videoOpacity)
                || (_video is null && _cover is not null && _showCover != showCover);
            _videoOpacity = videoOpacity;
            _showCover = showCover;
            if (changed)
            {
                InvalidateVisual();
            }
        }

        /// <summary>Stops standalone note redraws while a mobile drawer is moving.</summary>
        public void EnablePausedNoteFrames(bool enabled)
        {
            if (_animatePausedNotes != enabled)
            {
                _animatePausedNotes = enabled;
                if (enabled && _paused && _noteFrames.HasAnimatedNotes)
                {
                    InvalidateVisual();
                }
            }
        }

        /// <inheritdoc />
        public override void Render(DrawingContext context)
        {
            var scale = Math.Min(Bounds.Width, Bounds.Height) / DiscBounds.Width;
            if (scale <= 0 || _fraction <= 0)
            {
                return;
            }
            using var transform = context.PushTransform(Matrix.CreateScale(scale, scale)
                * Matrix.CreateTranslation(Bounds.Width / 2, Bounds.Height / 2));
            // A round rectangle with half-width radii is a circle and lets Skia use its oval clip.
            using var clip = context.PushClip(_aperture);
            DrawBackground(context);
            if (_schedule is not { } schedule)
            {
                DrawJudgmentRing(context);
                return;
            }

            // The combo is on the reference background layer, beneath the notes and particles.
            if (_options.ShowCombo)
            {
                _combo.Draw(context, schedule.Combo(_seconds));
            }
            schedule.Collect(_seconds, _ringAppearance.Travel / _ringSpeed, _options.TouchSpeed,
                _effectClock.CullRate(_seconds, _options.Speed), _visible);
            if (_liveFrame)
            {
                _judgmentClock.BeginFrame(_seconds);
                _noteFrames.BeginFrame();
            }
            DrawTouchSparks(context, schedule);
            DrawJudgmentRing(context);
            DrawFireworks(context, schedule);
            DrawChart(context, schedule);
            if (_liveFrame)
            {
                _judgmentClock.EndFrame();
            }
            // Rotating stars and held-note effects continue to animate while the transport is paused.
            if (_animatePausedNotes && _liveFrame && _paused && _noteFrames.HasAnimatedNotes && !_noteFramePending && IsEffectivelyVisible
                && TopLevel.GetTopLevel(this) is { } host)
            {
                _noteFramePending = true;
                host.RequestAnimationFrame(_advanceNoteAnimations);
            }
        }

        private void DrawBackground(DrawingContext context)
        {
            context.DrawRectangle(Brushes.Black, null, DiscBounds);
            var artwork = _video ?? (_showCover ? _cover : null);
            var opacityValue = (1 - _options.Shade) * (_video is not null ? _videoOpacity : 1);
            if (artwork is null || opacityValue <= 0 || artwork.Size.Width <= 0 || artwork.Size.Height <= 0)
            {
                return;
            }
            // MajView fixes the background width and derives the height from the source aspect ratio.
            var scale = DiscBounds.Width / artwork.Size.Width;
            var width = scale * artwork.Size.Width;
            var height = scale * artwork.Size.Height;
            using var opacity = context.PushOpacity(opacityValue);
            context.DrawImage(artwork, new Rect(-width / 2, -height / 2, width, height));
        }

        private static void DrawJudgmentRing(DrawingContext context)
        {
            context.Custom(PlayfieldJudgmentRing.Instance);
        }

        private void DrawChart(DrawingContext context, PlayfieldSchedule schedule)
        {
            foreach (var index in _visible)
            {
                var note = schedule.Notes[index];
                if (!PlayfieldSchedule.IsTouch(note.Kind))
                {
                    DrawRingGuide(context, index, note, schedule.Style(index).EachHead);
                }
                if (schedule.RingPair(index) is { } pair)
                {
                    DrawConnection(context, note, pair);
                }
            }
            DrawSlideTracks(context, schedule);
            // Completion ribbons share the slide layer. Moving notes and stars pass in front.
            foreach (var index in _visible)
            {
                var note = schedule.Notes[index];
                if (note.Kind == MajMusicNoteKind.Slide && !note.Modifiers.HasFlag(MajMusicNoteModifier.SlideMine))
                {
                    DrawSlideResult(context, note);
                }
            }
            for (var i = _visible.Count - 1; i >= 0; i--)
            {
                var index = _visible[i];
                var note = schedule.Notes[index];
                if (!PlayfieldSchedule.IsTouch(note.Kind))
                {
                    DrawNote(context, index, note, schedule.Style(index));
                }
            }
            foreach (var index in _visible)
            {
                var note = schedule.Notes[index];
                if (note.Kind == MajMusicNoteKind.Slide)
                {
                    DrawSlideStars(context, index, note, schedule.Style(index).EachTrack);
                }
            }
            DrawTouches(context, schedule);
            foreach (var index in _visible)
            {
                var note = schedule.Notes[index];
                if (note.Kind is MajMusicNoteKind.Hold or MajMusicNoteKind.TouchHold)
                {
                    DrawActiveHoldAura(context, index, note);
                }
            }
            DrawEffects(context, schedule);
        }
    }
}
