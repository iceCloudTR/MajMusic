#nullable enable

using Avalonia;
using Avalonia.Media;
using MajMusic.Core.Models;
using static MajMusicView.PlayfieldCoordinates;

namespace MajMusicView
{
    public sealed partial class MajMusicPlayfield
    {
        private const double TapRadius = .61;
        private const double StarRadius = .61;
        private static readonly NoteColors TapColors = new("#F85AAE", "#481B45");
        private static readonly NoteColors ChordColors = new("#FFDD6D", "#735929");
        private static readonly NoteColors BreakColors = new("#FF9C55", "#74342C");
        private static readonly NoteColors SlideColors = new("#69E6FF", "#184F6A");
        private static readonly NoteColors TouchColors = new("#7EE3CA", "#224959");
        private static readonly NoteColors MineColors = new("#BF98FF", "#46286F");
        private static readonly IPen NoteRim = new Pen(Brushes.White, .052).ToImmutable();
        private static readonly IPen StarRim = new Pen(Brushes.White, .14).ToImmutable();
        private static readonly IPen ChordArcPen = new Pen(ChordColors.Bright, .032).ToImmutable();
        private static readonly StreamGeometry StarGlyph = MakeStar();
        private static readonly StreamGeometry TouchPetal = MakePetal();
        private static readonly StreamGeometry RingGuide = MakeRingGuide();
        private static readonly StreamGeometry[] TouchHoldMasks = MakeTouchHoldMasks();
        private static readonly TouchFan[] TouchFans = MakeTouchFans(0, [1, 0, 1, 0]);
        private static readonly TouchFan[] TouchHoldFans = MakeTouchFans(Math.PI / 4, [1, -2, -2, -1]);
        private readonly List<RailBatch> _rails = new(12);
        private readonly List<TouchSprite> _touchSprites = new(48);

        private void DrawNote(DrawingContext context, int noteIndex, MajMusicNote note, PlayfieldSchedule.NoteStyle style)
        {
            var isSlide = note.Kind == MajMusicNoteKind.Slide;
            var isHold = note.Kind == MajMusicNoteKind.Hold;
            var hasHead = !isSlide || !note.Modifiers.HasFlag(MajMusicNoteModifier.NoHead);
            var isStar = IsStarHead(note);
            var colors = ColorFor(note.Modifiers, style.EachHead, isStar ? SlideColors : TapColors);
            var variant = ChartSkin.Variant(note.Modifiers, style.EachHead);
            var exTint = HeadExTint(note, style.EachHead, isSlide && isStar);
            var delta = _seconds - note.Time;
            var speed = _ringSpeed * PlayfieldSchedule.Speed(note);
            if (isHold)
            {
                var tailAge = _seconds - note.EndTime;
                if (tailAge <= 0)
                {
                    var hold = PlayfieldPose.Hold(delta, tailAge, speed);
                    if (hold.Scale > 0)
                    {
                        DrawHoldSegment(context, noteIndex, note, colors, hold, speed, variant, exTint);
                    }
                }
                return;
            }

            if (hasHead && delta <= 0)
            {
                var pose = PlayfieldPose.Ring(delta, speed);
                if (delta * speed >= -PlayfieldPose.RingTravel)
                {
                    var location = AtLane(note.Position, pose.Distance);
                    if (isStar)
                    {
                        var rotation = Angle(note.Position) + Math.PI / 2;
                        if (isSlide || note.Modifiers.HasFlag(MajMusicNoteModifier.RotatingStar))
                        {
                            var visibleTime = _liveFrame ? _noteFrames.VisibleSeconds(noteIndex)
                                : _scrubbing ? 0 : EffectAge(note.Time - PlayfieldPose.RingTravel / speed);
                            rotation = isSlide
                                ? PlayfieldPose.StarHeadRotation(visibleTime, note.SlideSegments[0].EndTime - note.SlideStart)
                                : PlayfieldPose.TapStarRotation(visibleTime);
                        }
                        var brightness = HeadBrightness(note, speed, .5);
                        var part = style.DoubleHead ? SkinPart.DoubleStar : SkinPart.Star;
                        DrawStar(context, colors, location, StarRadius * pose.Scale, rotation,
                            exTint, variant, part, brightness);
                    }
                    else
                    {
                        DrawTap(context, colors, location, TapRadius * pose.Scale, exTint,
                            variant, Angle(note.Position) + Math.PI / 2, HeadBrightness(note, speed, .5));
                    }
                }
            }
        }

        private static bool IsStarHead(MajMusicNote note) => note.Modifiers.HasFlag(MajMusicNoteModifier.Star)
            || (note.Kind == MajMusicNoteKind.Slide && !note.Modifiers.HasFlag(MajMusicNoteModifier.TapHead));

        private static ExTint? HeadExTint(MajMusicNote note, bool each, bool slideStar)
        {
            if (!note.Modifiers.HasFlag(MajMusicNoteModifier.Ex))
            {
                return null;
            }
            // MINE replaces the base sprite, but keeps the EX tint already chosen for the head.
            if (each || (note.Modifiers.HasFlag(MajMusicNoteModifier.Break) && !note.Modifiers.HasFlag(MajMusicNoteModifier.Mine)))
            {
                return ExTint.Each;
            }
            return slideStar ? ExTint.Slide : ExTint.Tap;
        }

        private double HeadBrightness(MajMusicNote note, double speed, double phase) =>
            note.Modifiers.HasFlag(MajMusicNoteModifier.Break)
                ? PlayfieldShine.Break(EffectAge(note.Time - PlayfieldPose.RingTravel / speed), phase) : 1;

        private void DrawRingGuide(DrawingContext context, int noteIndex, MajMusicNote note, bool each)
        {
            if (note.Modifiers.HasFlag(MajMusicNoteModifier.NoHead)
                || (_seconds > note.Time && (note.Kind != MajMusicNoteKind.Hold || _seconds > note.EndTime)))
            {
                return;
            }
            var pose = PlayfieldPose.Ring(_seconds - note.Time, _ringSpeed * PlayfieldSchedule.Speed(note));
            var growing = pose.Scale is > .3 and < 1;
            var visible = _liveFrame ? _noteFrames.ShowsRingGuide(noteIndex, growing)
                : _scrubbing ? growing : pose.ShowsGuide;
            if (!visible)
            {
                return;
            }
            var lane = note.Position;
            var distance = pose.Distance;
            var variant = ChartSkin.Variant(note.Modifiers, each);
            if (variant is SkinVariant.Mine or SkinVariant.BreakMine)
            {
                variant = note.Kind == MajMusicNoteKind.Tap && each ? SkinVariant.Each : SkinVariant.Mine;
            }
            var star = IsStarHead(note);
            var size = DiscRadius * 2 * distance / JudgmentRadius;
            var angle = Angle(lane) + Math.PI / 2;
            var part = star && variant == SkinVariant.Normal ? SkinPart.SlideGuide : SkinPart.Guide;
            if (DrawSkinSprite(context, part, variant, default, size, size, angle))
            {
                return;
            }
            var colors = variant == SkinVariant.Each ? ChordColors : ColorFor(note.Modifiers, each, star ? SlideColors : TapColors);
            using var transform = context.PushTransform(Matrix.CreateScale(distance, distance) * Matrix.CreateRotation(Angle(lane)));
            context.DrawGeometry(null, colors.Guide, RingGuide);
        }

        private void DrawHoldSegment(DrawingContext context, int noteIndex, MajMusicNote note, NoteColors colors,
            PlayfieldPose.HoldNote pose, double speed, SkinVariant variant, ExTint? exTint)
        {
            var rotation = Angle(note.Position);
            var held = _seconds >= note.Time;
            var brightness = held && !note.Modifiers.HasFlag(MajMusicNoteModifier.Mine)
                ? PlayfieldShine.Hold(HeldSeconds(noteIndex, note.Time)) : HeadBrightness(note, speed, 0);
            if (DrawSkinHold(context, variant, exTint, AtLane(note.Position, pose.Center), pose,
                rotation + Math.PI / 2, brightness))
            {
                if (pose.ShowsTail)
                {
                    DrawSkinSprite(context, SkinPart.HoldEnd, variant, AtLane(note.Position, pose.TailMarker),
                        .64, .64, rotation + Math.PI / 2);
                }
                return;
            }
            var tail = AtLane(note.Position, pose.Tail);
            var thickness = pose.Width / 2;
            var cap = pose.CapSpan * pose.Scale / 2;
            var span = pose.Head - pose.Tail;
            using var transform = context.PushTransform(Matrix.CreateRotation(rotation) * Matrix.CreateTranslation(tail.X, tail.Y));
            var bounds = new Rect(-cap, -thickness, pose.Length, pose.Width);
            context.DrawRectangle(held ? colors.Bright : colors.Deep, colors.Normal, bounds, thickness, thickness);
            context.DrawEllipse(held ? colors.Deep : colors.Bright, NoteRim, new Point(span, 0), thickness * .75, thickness * .75);
            if (exTint.HasValue)
            {
                context.DrawRectangle(null, NoteRim, bounds.Inflate(.055), thickness + .055, thickness + .055);
            }
        }

        private void DrawTap(DrawingContext context, NoteColors colors, Point position, double size, ExTint? exTint,
            SkinVariant variant, double rotation, double brightness)
        {
            if (DrawSkinSprite(context, SkinPart.Tap, variant, position, size * 2, size * 2, rotation, brightness: brightness))
            {
                if (exTint is { } tint)
                {
                    var effect = size * (1.28 / TapRadius);
                    DrawExSprite(context, SkinPart.Tap, tint, position, effect, effect, rotation);
                }
                return;
            }
            context.DrawEllipse(colors.Deep, NoteRim, position, size, size);
            context.DrawEllipse(null, colors.Normal, position, size * .84, size * .84);
            context.DrawEllipse(Brushes.White, null, position, size * .19, size * .19);
            if (exTint.HasValue)
            {
                context.DrawEllipse(null, colors.Normal, position, size + .075, size + .075);
            }
        }

        private void DrawStar(DrawingContext context, NoteColors colors, Point position, double size, double rotation, ExTint? exTint,
            SkinVariant variant, SkinPart part = SkinPart.Star, double brightness = 1)
        {
            if (size <= 0)
            {
                return;
            }
            var scale = size / StarRadius;
            var sprite = _skin?.Find(part, variant);
            if (sprite is null && part == SkinPart.DoubleStar)
            {
                part = SkinPart.Star;
                sprite = _skin?.Find(part, variant);
            }
            if (sprite is not null)
            {
                // Simple SpriteRenderer uses the sprite rect (including transparent padding) at 100 pixels/unit.
                var unitsPerPixel = scale / 100;
                DrawSprite(context, sprite, position, sprite.PixelSize.Width * unitsPerPixel, sprite.PixelSize.Height * unitsPerPixel,
                    rotation, false, brightness);
                if (exTint is { } tint && _skin?.FindEx(part, tint) is { } overlay)
                {
                    DrawSprite(context, overlay, position, overlay.PixelSize.Width * unitsPerPixel,
                        overlay.PixelSize.Height * unitsPerPixel, rotation, false);
                }
                return;
            }
            using var transform = context.PushTransform(Matrix.CreateScale(size, size)
                * Matrix.CreateRotation(rotation) * Matrix.CreateTranslation(position.X, position.Y));
            context.DrawGeometry(colors.Bright, StarRim, StarGlyph);
            using (context.PushTransform(Matrix.CreateScale(.62, .62)))
            {
                context.DrawGeometry(colors.Deep, exTint.HasValue ? StarRim : null, StarGlyph);
            }
        }

        private void DrawSlideTracks(DrawingContext context, PlayfieldSchedule schedule)
        {
            _rails.Clear();
            foreach (var index in _visible)
            {
                var note = schedule.Notes[index];
                if (note.Kind == MajMusicNoteKind.Slide)
                {
                    QueueSlideTrack(note, schedule.Style(index));
                }
            }
            foreach (var batch in _rails)
            {
                var track = batch.Track;
                var sharedSprite = track.IsWifi ? null : _skin?.Find(SkinPart.Slide, batch.Variant);
                var sharedSource = sharedSprite is null ? default : new Rect(sharedSprite.Size);
                using var fade = context.PushOpacity(batch.Opacity);
                for (var arrow = batch.First; arrow < batch.End; arrow++)
                {
                    var sprite = track.IsWifi ? _skin?.Find(SkinPart.Wifi, batch.Variant, arrow) : sharedSprite;
                    if (sprite is null)
                    {
                        context.DrawGeometry(batch.Colors.Bright, null, track.FallbackArrow(arrow));
                        continue;
                    }
                    ref readonly var bar = ref track.Arrows[arrow];
                    using var transform = context.PushTransform(bar.Transform);
                    DrawSkinImage(context, sprite, track.IsWifi ? new Rect(sprite.Size) : sharedSource, bar.Destination, batch.Brightness);
                }
            }
        }

        private void QueueSlideTrack(MajMusicNote note, PlayfieldSchedule.NoteStyle style)
        {
            var speed = _ringSpeed * PlayfieldSchedule.Speed(note);
            var reveal = PlayfieldPose.SlideBarOpacity(_seconds - note.Time, speed);
            if (reveal <= 0)
            {
                return;
            }
            var (colors, variant) = SlideAppearance(note, style.EachTrack);
            var baseLayer = style.SlideLayer;
            for (var index = note.SlideSegments.Count - 1; index >= 0; index--)
            {
                var segment = note.SlideSegments[index];
                var layer = baseLayer;
                baseLayer += PlayfieldSchedule.SlideLayerStep(segment);
                if (_seconds > segment.EndTime)
                {
                    continue;
                }
                var track = _routes.Get(segment);
                var firstVisible = track.FirstVisibleArrow(SlideProgress(segment));
                var brightness = note.Modifiers.HasFlag(MajMusicNoteModifier.SlideBreak)
                    ? PlayfieldShine.Break(EffectAge(note.Time), track.IsWifi ? 0 : .9) : 1;
                foreach (var run in track.DrawRuns)
                {
                    var first = Math.Max(firstVisible, run.First);
                    if (first >= run.End)
                    {
                        continue;
                    }
                    var order = layer + run.Layer;
                    var insert = _rails.Count;
                    // Most runs append directly. One authored p/q marker can overlap the next slide's layer.
                    while (insert > 0 && _rails[insert - 1].Layer > order)
                    {
                        insert--;
                    }
                    _rails.Insert(insert, new RailBatch(track, first, run.End, order, colors, variant, reveal, brightness));
                }
            }
        }

        private readonly record struct RailBatch(SlideRoutes.Track Track, int First, int End, int Layer,
            NoteColors Colors, SkinVariant Variant, double Opacity, double Brightness);

        private void DrawSlideStars(DrawingContext context, int noteIndex, MajMusicNote note, bool each)
        {
            var headAge = _seconds - note.Time;
            if (headAge <= 0 || _seconds > note.EndTime)
            {
                return;
            }
            var (colors, variant) = SlideAppearance(note, each);
            for (var index = 0; index < note.SlideSegments.Count; index++)
            {
                var segment = note.SlideSegments[index];
                if (_seconds > segment.EndTime)
                {
                    continue;
                }
                var moving = _seconds >= segment.StartTime;
                if (!moving && (index != 0 || note.Modifiers.HasFlag(MajMusicNoteModifier.SuppressStarFadeIn)))
                {
                    return;
                }
                var opacity = moving ? 1 : PlayfieldPose.WaitingStarOpacity(headAge, segment.StartTime - note.Time);
                var routeProgress = SlideProgress(segment);
                var track = _routes.Get(segment);
                foreach (var route in track.Routes)
                {
                    using var fade = context.PushOpacity(opacity);
                    var (point, angle) = route.Pose(routeProgress);
                    if (_liveFrame && !track.IsWifi && route.CustomPath is null)
                    {
                        var hasNextRotation = routeProgress * track.Arrows.Length < track.Arrows.Length - 1;
                        angle = _noteFrames.GuideRotation(noteIndex, index, angle, hasNextRotation);
                    }
                    DrawStar(context, colors, point, StarRadius * (.5 + opacity), angle, null, variant);
                }
                return;
            }
        }

        private double SlideProgress(MajMusicSlideSegment segment) =>
            Math.Clamp((_seconds - segment.StartTime) / Math.Max(.001, segment.EndTime - segment.StartTime), 0, 1);

        private static (NoteColors Colors, SkinVariant Variant) SlideAppearance(MajMusicNote note, bool each)
        {
            var flags = (note.Modifiers.HasFlag(MajMusicNoteModifier.SlideMine) ? MajMusicNoteModifier.Mine : 0)
                | (note.Modifiers.HasFlag(MajMusicNoteModifier.SlideBreak) ? MajMusicNoteModifier.Break : 0);
            return (ColorFor(flags, each, SlideColors), ChartSkin.Variant(flags, each));
        }

        private void DrawConnection(DrawingContext context, MajMusicNote note, PlayfieldSchedule.Pair pair)
        {
            var delta = _seconds - note.Time;
            var pose = PlayfieldPose.Ring(delta, _ringSpeed * PlayfieldSchedule.Speed(note));
            if (delta > 0 || !pose.ShowsGuide || Connection(pair.First, pair.Second) is not { } geometry)
            {
                return;
            }
            var scale = pose.Distance / JudgmentRadius;
            var clockwiseDistance = (pair.Second - pair.First + 8) % 8;
            var start = clockwiseDistance < 4 ? pair.First : pair.Second;
            var length = Math.Min(clockwiseDistance, 8 - clockwiseDistance);
            var diameter = 9.8 * scale;
            if (DrawSkinSprite(context, SkinPart.EachLine, SkinVariant.Normal, default, diameter, diameter,
                (start - 1) * LaneAngle, index: length - 1))
            {
                return;
            }
            using var transform = context.PushTransform(Matrix.CreateScale(scale, scale));
            context.DrawGeometry(null, ChordArcPen, geometry);
        }

        private static int TouchSlot(MajMusicNote note) => note.Area switch
        {
            'A' => note.Position,
            'B' => note.Position + 8,
            'D' => note.Position + 16,
            'E' => note.Position + 24,
            _ => 0
        };

        private void DrawTouches(DrawingContext context, PlayfieldSchedule schedule)
        {
            _touchSprites.Clear();
            Span<int> slotCounts = stackalloc int[33];
            slotCounts.Clear();
            foreach (var index in _visible)
            {
                var note = schedule.Notes[index];
                if (PlayfieldSchedule.IsTouch(note.Kind) && _seconds <= PlayfieldEffects.TouchHitTime(note))
                {
                    QueueTouch(note, schedule.Style(index).EachHead, slotCounts);
                }
            }

            // The original sprites are sorted across every visible touch note by their prefab order.
            _touchSprites.Sort(static (left, right) =>
            {
                var order = left.SortingOrder.CompareTo(right.SortingOrder);
                return order == 0 ? left.Sequence.CompareTo(right.Sequence) : order;
            });
            foreach (var sprite in _touchSprites)
            {
                using var fade = context.PushOpacity(sprite.Opacity);
                switch (sprite.Part)
                {
                    case SkinPart.TouchHoldBorder:
                        DrawTouchHoldBorder(context, sprite.Colors, sprite.Variant, sprite.Center, sprite.Progress);
                        break;
                    case SkinPart.TouchBorder:
                        DrawSkinSprite(context, sprite.Part, sprite.Variant, sprite.Center, 2.28, 2.28, index: sprite.Index);
                        break;
                    case SkinPart.TouchPoint:
                        if (!DrawSkinSprite(context, sprite.Part, sprite.Variant, sprite.Center, .32, .32))
                        {
                            context.DrawEllipse(sprite.Colors.Bright, null, sprite.Center, .16, .16);
                        }
                        break;
                    case SkinPart.TouchJust:
                        DrawSkinSprite(context, sprite.Part, sprite.Variant, sprite.Center, 1.28, 1.28);
                        break;
                    case SkinPart.Touch:
                    case SkinPart.TouchHold:
                        if (!DrawSkinSprite(context, sprite.Part, sprite.Variant, sprite.Center, 1.12, .82,
                            sprite.Angle - Math.PI / 2, index: sprite.Index))
                        {
                            using var transform = context.PushTransform(Matrix.CreateRotation(sprite.Angle)
                                * Matrix.CreateTranslation(sprite.Center.X, sprite.Center.Y));
                            context.DrawGeometry(sprite.Colors.Bright, null, TouchPetal);
                        }
                        break;
                }
            }
        }

        private void QueueTouch(MajMusicNote note, bool each, Span<int> slotCounts)
        {
            var time = _seconds - note.Time;
            var point = AtTouch(note.Area, note.Position);
            var colors = ColorFor(note.Modifiers, each, TouchColors);
            var variant = ChartSkin.Variant(note.Modifiers, each);
            var touchHold = note.Kind == MajMusicNoteKind.TouchHold;
            var fanVariant = touchHold && variant == SkinVariant.BreakMine ? SkinVariant.Mine : variant;
            var pose = PlayfieldPose.Touch(time, _options.TouchSpeed * PlayfieldSchedule.Speed(note));
            if (pose.Opacity <= 0)
            {
                return;
            }

            if (touchHold && time > 0)
            {
                Queue(SkinPart.TouchHoldBorder, fanVariant, note.Area + note.Position - 100,
                    progress: time / Math.Max(.001, note.EndTime - note.Time));
            }
            var touchLayer = !touchHold && _skin is not null ? slotCounts[TouchSlot(note)]++ : 0;
            if (touchLayer is 1 or 2)
            {
                Queue(SkinPart.TouchBorder, variant, 0, index: touchLayer - 1);
            }
            var fans = touchHold ? TouchHoldFans : TouchFans;
            for (var i = 0; i < fans.Length; i++)
            {
                var fan = fans[i];
                Queue(touchHold ? SkinPart.TouchHold : SkinPart.Touch, fanVariant, fan.SortingOrder,
                    index: touchHold ? i : 0, center: point + fan.Direction * pose.Radius, angle: fan.Angle);
            }
            if (variant != SkinVariant.Mine)
            {
                Queue(SkinPart.TouchPoint, variant, 5);
            }
            if (!touchHold && time > 0)
            {
                Queue(SkinPart.TouchJust, variant, 8);
            }

            void Queue(SkinPart part, SkinVariant spriteVariant, int order, int index = 0, Point? center = null,
                double angle = 0, double progress = 0) =>
                _touchSprites.Add(new TouchSprite(part, spriteVariant, colors, center ?? point, pose.Opacity, order,
                    _touchSprites.Count, index, angle, progress));
        }

        private readonly record struct TouchSprite(SkinPart Part, SkinVariant Variant, NoteColors Colors,
            Point Center, double Opacity, int SortingOrder, int Sequence, int Index, double Angle, double Progress);

        private static TouchFan[] MakeTouchFans(double rotation, ReadOnlySpan<int> sortingOrders)
        {
            var fans = new TouchFan[sortingOrders.Length];
            for (var index = 0; index < fans.Length; index++)
            {
                var angle = -Math.PI / 2 + index * Math.PI / 2 + rotation;
                fans[index] = new TouchFan(new Vector(Math.Cos(angle), Math.Sin(angle)), angle, sortingOrders[index]);
            }
            return fans;
        }

        private readonly record struct TouchFan(Vector Direction, double Angle, int SortingOrder);

        private void DrawTouchHoldBorder(DrawingContext context, NoteColors colors, SkinVariant variant, Point point, double progress)
        {
            var step = (int)Math.Round(Math.Clamp(progress, 0, 1) * (TouchHoldMasks.Length - 1));
            if (step == 0)
            {
                return;
            }
            using var translation = context.PushTransform(Matrix.CreateTranslation(point.X, point.Y));
            using var mask = context.PushGeometryClip(TouchHoldMasks[step]);
            if (!DrawSkinSprite(context, SkinPart.TouchHoldBorder, variant, default, 2.11, 2.10))
            {
                context.DrawEllipse(null, colors.Normal, default, 1.02, 1.02);
            }
        }

        private static StreamGeometry[] MakeTouchHoldMasks()
        {
            const int steps = 232;
            const double extent = 1.6;
            var masks = new StreamGeometry[steps + 1];
            for (var i = 0; i < steps; i++)
            {
                var sweep = PlayfieldPose.TouchHoldSweep((double)i / steps);
                var geometry = new StreamGeometry();
                using var path = geometry.Open();
                path.BeginFigure(default, true);
                path.LineTo(new Point(0, -extent));
                path.ArcTo(Polar(sweep - Math.PI / 2, extent), new Size(extent, extent), 0, sweep > Math.PI, SweepDirection.Clockwise);
                path.EndFigure(true);
                masks[i] = geometry;
            }
            var full = new StreamGeometry();
            using (var path = full.Open())
            {
                path.BeginFigure(new Point(-extent, -extent), true);
                path.LineTo(new Point(extent, -extent));
                path.LineTo(new Point(extent, extent));
                path.LineTo(new Point(-extent, extent));
                path.EndFigure(true);
            }
            masks[^1] = full;
            return masks;
        }

        private static StreamGeometry MakeRingGuide()
        {
            const double halfSweep = Math.PI * .23;
            var geometry = new StreamGeometry();
            using var path = geometry.Open();
            path.BeginFigure(Polar(-halfSweep, 1), false);
            path.ArcTo(Polar(halfSweep, 1), new Size(1, 1), 0, false, SweepDirection.Clockwise);
            path.EndFigure(false);
            return geometry;
        }


        private static NoteColors ColorFor(MajMusicNoteModifier flags, bool each, NoteColors fallback) =>
            flags.HasFlag(MajMusicNoteModifier.Mine) ? MineColors
            : flags.HasFlag(MajMusicNoteModifier.Break) ? BreakColors : each ? ChordColors : fallback;

        private static StreamGeometry MakeStar()
        {
            var geometry = new StreamGeometry();
            using var path = geometry.Open();
            path.BeginFigure(Polar(-Math.PI / 2, 1), true);
            for (var corner = 1; corner < 10; corner++)
            {
                path.LineTo(Polar(-Math.PI / 2 + corner * Math.PI / 5, (corner & 1) == 0 ? 1 : .48));
            }
            path.EndFigure(true);
            return geometry;
        }

        private static StreamGeometry MakePetal()
        {
            var geometry = new StreamGeometry();
            using var path = geometry.Open();
            path.BeginFigure(new Point(-.09, 0), true);
            path.LineTo(new Point(.14, -.09));
            path.LineTo(new Point(.14, .09));
            path.EndFigure(true);
            return geometry;
        }

        private sealed class NoteColors(string bright, string deep)
        {
            internal readonly IBrush Bright = Brush(bright);
            internal readonly IBrush Deep = Brush(deep);
            internal readonly IPen Normal = new Pen(Brush(bright), .075).ToImmutable();
            internal readonly IPen Guide = new Pen(new SolidColorBrush(Color.Parse(bright), .35).ToImmutable(), .009).ToImmutable();

            private static IBrush Brush(string color) => new SolidColorBrush(Color.Parse(color)).ToImmutable();
        }
    }
}
