#nullable enable

using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using MajMusic.Core.Models;
using static MajMusicView.PlayfieldCoordinates;

namespace MajMusicView
{
    public sealed partial class MajMusicPlayfield
    {
        private static readonly IBrush AmberFlash = Solid("#FFF5A1");
        private static readonly IBrush WarmFlash = Solid("#FFD553");
        private static readonly IPen FlashEdge = new Pen(AmberFlash, .083).ToImmutable();
        private static readonly StreamGeometry FlashSpark = EffectPolygon(4, true);

        private void DrawTouchSparks(DrawingContext context, PlayfieldSchedule schedule)
        {
            foreach (var index in _visible)
            {
                var note = schedule.Notes[index];
                if (note.Kind != MajMusicNoteKind.Touch || note.Modifiers.HasFlag(MajMusicNoteModifier.Mine))
                {
                    continue;
                }
                var age = ClipAge(PlayfieldEffects.TouchHitTime(note));
                if (age > 0 && age < PlayfieldEffects.TouchDuration)
                {
                    DrawTouchSparks(context, AtTouch(note.Area, note.Position), age);
                }
            }
        }

        // Unity enables these Animators in Update, before advancing them by the frame's delta.
        private double ClipAge(double activationTime)
        {
            var elapsed = EffectAge(activationTime);
            return _liveFrame ? _judgmentClock.ClipAge(activationTime, elapsed) : elapsed;
        }

        private void DrawEffects(DrawingContext context, PlayfieldSchedule schedule)
        {
            Span<RingImpact?> impacts = stackalloc RingImpact?[8];
            impacts.Clear();
            foreach (var index in _visible)
            {
                var note = schedule.Notes[index];
                var mine = note.Modifiers.HasFlag(MajMusicNoteModifier.Mine);
                var isBreak = note.Modifiers.HasFlag(MajMusicNoteModifier.Break);
                if (PlayfieldSchedule.IsTouch(note.Kind))
                {
                    if (!mine && note.Kind == MajMusicNoteKind.Touch)
                    {
                        var age = ClipAge(PlayfieldEffects.TouchHitTime(note));
                        if (age > 0 && age < PlayfieldEffects.TouchDuration)
                        {
                            DrawTouchImpact(context, AtTouch(note.Area, note.Position), age);
                        }
                    }
                    continue;
                }
                if (mine || note.Modifiers.HasFlag(MajMusicNoteModifier.NoHead))
                {
                    continue;
                }
                var hitTime = note.Kind == MajMusicNoteKind.Hold ? note.EndTime : note.Time;
                var ageAtHit = EffectAge(hitTime);
                if (ageAtHit <= 0 || ageAtHit >= PlayfieldEffects.RingImpactDuration)
                {
                    continue;
                }
                ref var lane = ref impacts[note.Position - 1];
                // A simultaneous BREAK and TAP on one lane leave the BREAK trigger active.
                if (lane is not { } previous || hitTime > previous.HitTime || (hitTime == previous.HitTime && isBreak))
                {
                    lane = new RingImpact(hitTime, ageAtHit, isBreak);
                }
            }
            // TOUCH HOLD releases share the ring burst layer above an ordinary TOUCH pulse.
            foreach (var index in _visible)
            {
                var note = schedule.Notes[index];
                if (note.Kind == MajMusicNoteKind.TouchHold && !note.Modifiers.HasFlag(MajMusicNoteModifier.Mine))
                {
                    var age = EffectAge(note.EndTime);
                    if (age > 0 && age < PlayfieldEffects.RingImpactDuration)
                    {
                        DrawTapImpact(context, AtTouch(note.Area, note.Position), age);
                    }
                }
            }
            for (var lane = 1; lane <= impacts.Length; lane++)
            {
                ref var impact = ref impacts[lane - 1];
                if (_liveFrame)
                {
                    impact = _judgmentClock.Resolve(lane, impact);
                }
                if (impact is { } active)
                {
                    DrawRingImpact(context, lane, active);
                }
            }
            // Leave at least two physical pixels between the painted trail and the crop edge.
            var pixelDiameter = Math.Min(Bounds.Width, Bounds.Height) * ((VisualRoot as TopLevel)?.RenderScaling ?? 1);
            for (var lane = 1; lane <= impacts.Length; lane++)
            {
                if (impacts[lane - 1] is { } active)
                {
                    DrawRingJudgmentTrail(context, lane, active, pixelDiameter >= 180);
                }
            }
        }

        private double HeldSeconds(int noteIndex, double start)
        {
            var sampled = EffectAge(start);
            return _liveFrame ? _noteFrames.VisibleSeconds(noteIndex, sampled) : sampled;
        }

        private void DrawActiveHoldAura(DrawingContext context, int noteIndex, MajMusicNote note)
        {
            var touchHold = note.Kind == MajMusicNoteKind.TouchHold;
            if (_seconds > note.EndTime || (!touchHold && note.Modifiers.HasFlag(MajMusicNoteModifier.Mine)))
            {
                return;
            }
            // Touch holds start emitting when the four fans converge, including mine touch holds.
            var start = touchHold
                ? note.Time + PlayfieldPose.TouchConvergence(_options.TouchSpeed * PlayfieldSchedule.Speed(note))
                : note.Time;
            if (_seconds >= start)
            {
                var point = touchHold ? AtTouch(note.Area, note.Position) : AtRing(note.Position);
                var elapsed = HeldSeconds(noteIndex, start);
                if (!_liveFrame && !touchHold)
                {
                    elapsed += HoldParticleFrameAdvance;
                }
                DrawHoldAura(context, point, elapsed);
            }
        }

        private void DrawFireworks(DrawingContext context, PlayfieldSchedule schedule)
        {
            var fireworkTime = double.NegativeInfinity;
            var fireworkPoint = default(Point);
            foreach (var index in _visible)
            {
                var note = schedule.Notes[index];
                if (!note.Modifiers.HasFlag(MajMusicNoteModifier.Firework) || !PlayfieldSchedule.IsTouch(note.Kind))
                {
                    continue;
                }
                var hitTime = PlayfieldEffects.TouchHitTime(note);
                var age = EffectAge(hitTime);
                if (age > 0 && age < PlayfieldEffects.FireworkDuration && hitTime >= fireworkTime)
                {
                    fireworkTime = hitTime;
                    fireworkPoint = AtTouch(note.Area, note.Position);
                }
            }
            if (double.IsFinite(fireworkTime))
            {
                var visualTime = _liveFrame ? Stopwatch.GetElapsedTime(_visualClockStart).TotalSeconds : _seconds;
                var pixelDiameter = Math.Min(Bounds.Width, Bounds.Height) * ((VisualRoot as TopLevel)?.RenderScaling ?? 1);
                DrawFirework(context, fireworkPoint, EffectAge(fireworkTime), visualTime, pixelDiameter);
            }
        }

        private void DrawSlideResult(DrawingContext context, MajMusicNote note)
        {
            if (_seconds <= note.EndTime)
            {
                return;
            }
            var age = ClipAge(note.EndTime);
            if (age <= 0 || age >= PlayfieldEffects.SlideDuration)
            {
                return;
            }
            var opacity = Ease(age * 30) * FadeOut(age, .25, PlayfieldEffects.SlideDuration);
            var segment = note.SlideSegments[^1];
            var track = _routes.Get(segment);
            if (track.ResultPose is not { } pose)
            {
                using var fade = context.PushOpacity(opacity);
                DrawFlashShape(context, FlashSpark, track.Judgment, .51, 0, WarmFlash, FlashEdge);
                return;
            }
            PlayfieldSlideJudgment.Draw(context, pose, opacity, opacity >= 1 && CanReuseOpaqueRibbon());
        }

        private bool CanReuseOpaqueRibbon()
        {
            if (!OperatingSystem.IsAndroid() || !_liveFrame || _paused || _fraction != 1)
            {
                return false;
            }

            // Flattened artwork can blend differently from separate vectors during a drawer fade.
            for (Visual? visual = this; visual is not null; visual = visual.GetVisualParent())
            {
                if (visual.Opacity < 1)
                {
                    return false;
                }
            }
            return true;
        }

        private static void DrawFlashShape(DrawingContext context, StreamGeometry geometry, Point origin, double size,
            double angle, IBrush? fill, IPen? outline)
        {
            using var transform = context.PushTransform(Matrix.CreateScale(size, size)
                * Matrix.CreateRotation(angle) * Matrix.CreateTranslation(origin.X, origin.Y));
            context.DrawGeometry(fill, outline, geometry);
        }

        private static Vector Direction(double radians) => new(Math.Cos(radians), Math.Sin(radians));

        private double EffectAge(double eventTime) => _effectClock.AgeAt(_seconds, eventTime, _options.Speed);

        private static double Ease(double fraction)
        {
            var position = Math.Clamp(fraction, 0, 1);
            return position * position * (3 - 2 * position);
        }

        private static double FadeOut(double elapsed, double from, double to) => 1 - Ease((elapsed - from) / (to - from));

        private static IBrush Solid(string value) => new SolidColorBrush(Color.Parse(value)).ToImmutable();

        private static StreamGeometry EffectPolygon(int points, bool star)
        {
            var shape = new StreamGeometry();
            using var path = shape.Open();
            var count = star ? points * 2 : points;
            path.BeginFigure(Polar(-Math.PI / 2, 1), true);
            for (var index = 1; index < count; index++)
            {
                var distance = star && index % 2 != 0 ? .31 : 1;
                path.LineTo(Polar(-Math.PI / 2 + index * Math.Tau / count, distance));
            }
            path.EndFigure(true);
            return shape;
        }

    }
}
