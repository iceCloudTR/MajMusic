#nullable enable

using Avalonia;
using Avalonia.Media;
using SkiaSharp;

namespace MajMusic.Presentation.Views
{
    /// <summary>Blends idle and reaction geometry on a common floor, using one clock for both clips.</summary>
    internal sealed class XxlbPose(XxlbRig rig)
    {
        private const double EnterSeconds = .26;
        private const double ExitSeconds = .32;
        private const float CoordinateUnit = 1f / 64;
        private readonly SKPoint[] _points = new SKPoint[rig.UV.Length];
        private readonly SKColor[] _colors = new SKColor[rig.UV.Length];
        private int _action;
        private double _started;
        private double _released = double.PositiveInfinity;
        private float _releaseWeight;

        internal bool IsReacting(double now) => _action != 0 && now < _started + rig.Clips[_action].Duration && now < _released + ExitSeconds;

        internal void Play(int clip, double now)
        {
            _action = clip;
            _started = now;
            _released = double.PositiveInfinity;
        }

        internal void Release(double now)
        {
            if (double.IsPositiveInfinity(_released) && IsReacting(now))
            {
                _releaseWeight = NaturalWeight(now);
                _released = now;
            }
        }

        private float NaturalWeight(double now)
        {
            var elapsed = now - _started;
            return Ease(elapsed / EnterSeconds) * Ease((rig.Clips[_action].Duration - elapsed) / ExitSeconds);
        }

        internal void Clear() => _action = 0;

        private static float Ease(double t)
        {
            var x = (float)Math.Clamp(t, 0, 1);
            return x * x * (3 - 2 * x);
        }

        internal void Sample(double now, Vector gaze)
        {
            var idle = rig.Clips[0];
            var action = rig.Clips[_action];
            var elapsed = Math.Max(0, now - _started);
            var weight = IsReacting(now) ? NaturalWeight(now) : 0;
            if (now >= _released)
            {
                weight = Math.Min(weight, _releaseWeight * (1 - Ease((now - _released) / ExitSeconds)));
            }
            var (idleFrame, idleFraction) = idle.Sample(now % idle.Duration);
            var (actionFrame, actionFraction) = action.Sample(elapsed);
            var stride = _points.Length * 2;
            var idleOffset = idleFrame * stride;
            var actionOffset = actionFrame * stride;
            var xGaze = (float)(gaze.X * 4.4) * (1 - weight);
            var yGaze = (float)(gaze.Y * 3.2) * (1 - weight);
            var vertex = 0;
            for (var part = 0; part < rig.Parts.Length; part++)
            {
                var layer = rig.Parts[part];
                var idleAlpha = Opacity(idle, idleFrame, idleFraction, part);
                var opacityWeight = layer.Eye == XxlbRig.EyeRole.None ? weight : weight < .5f ? 0f : 1f;
                var alpha = opacityWeight <= 0 ? idleAlpha : float.Lerp(idleAlpha, Opacity(action, actionFrame, actionFraction, part), opacityWeight);
                var color = new SKColor(255, 255, 255, (byte)Math.Clamp(MathF.Round(alpha), 0, 255));
                var dx = layer.Eye == XxlbRig.EyeRole.Gaze ? xGaze : 0;
                var dy = layer.Eye == XxlbRig.EyeRole.Gaze ? yGaze : 0;
                var end = vertex + layer.VertexCount;
                for (; vertex < end; vertex++)
                {
                    var i = idleOffset + vertex * 2;
                    var x = Coordinate(idle.Coordinates, i, stride, idleFraction);
                    var y = Coordinate(idle.Coordinates, i + 1, stride, idleFraction);
                    if (weight > 0)
                    {
                        var j = actionOffset + vertex * 2;
                        x = float.Lerp(x, Coordinate(action.Coordinates, j, stride, actionFraction), weight);
                        y = float.Lerp(y, Coordinate(action.Coordinates, j + 1, stride, actionFraction), weight);
                    }
                    _points[vertex] = new SKPoint(x * CoordinateUnit + dx, y * CoordinateUnit + dy);
                    _colors[vertex] = color;
                }
            }
            if (weight is > 0 and < 1)
            {
                BlinkBetweenExpressions(weight);
            }
        }

        // These mutually exclusive drawings represent different eyelids. Switch them during a blink,
        // on the line through both eyes of the moving face, so crossfading never produces two sets of eyes.
        private void BlinkBetweenExpressions(float weight)
        {
            var first = EyeCenter(rig.GazeParts[0]);
            var second = EyeCenter(rig.GazeParts[1]);
            var slope = (second.Y - first.Y) / (second.X - first.X);
            var opening = .13f + .87f * Ease(Math.Abs(2 * weight - 1));
            foreach (var part in rig.EyeParts)
            {
                var end = part.FirstVertex + part.VertexCount;
                for (var i = part.FirstVertex; i < end; i++)
                {
                    ref var p = ref _points[i];
                    var lid = first.Y + (p.X - first.X) * slope;
                    p.Y = float.Lerp(lid, p.Y, opening);
                }
            }
        }

        private SKPoint EyeCenter(XxlbRig.Part eye)
        {
            var sum = default(SKPoint);
            foreach (var point in _points.AsSpan(eye.FirstVertex, eye.VertexCount))
            {
                sum += point;
            }
            return new SKPoint(sum.X / eye.VertexCount, sum.Y / eye.VertexCount);
        }

        private float Opacity(XxlbRig.Clip clip, int frame, float t, int part)
        {
            var index = frame * rig.Parts.Length + part;
            return float.Lerp(clip.Opacities[index], clip.Opacities[index + rig.Parts.Length], t);
        }

        private static float Coordinate(short[] values, int i, int stride, float t) => float.Lerp(values[i], values[i + stride], t);

        internal void Draw(DrawingContext context, Rect destination)
        {
            // Avalonia can render on a different thread after the next UI tick or even after detachment.
            var mesh = SKVertices.CreateCopy(SKVertexMode.Triangles, _points, rig.UV, _colors, rig.Indices);
            context.Custom(new XxlbMeshDrawing(destination, rig.Bounds, mesh, rig.Paint.Clone()));
        }

        internal bool Contains(Point p)
        {
            if (!rig.Bounds.Contains(p))
            {
                return false;
            }
            // Walk from the foreground towards the body. Ignore transparent texture pixels within a triangle.
            var x = (float)p.X;
            var y = (float)p.Y;
            for (var i = rig.Indices.Length - 3; i >= 0; i -= 3)
            {
                var ia = rig.Indices[i];
                if (_colors[ia].Alpha < 72)
                {
                    continue;
                }
                var ib = rig.Indices[i + 1];
                var ic = rig.Indices[i + 2];
                var a = _points[ia];
                var b = _points[ib];
                var c = _points[ic];
                if (x < MathF.Min(a.X, MathF.Min(b.X, c.X)) || x > MathF.Max(a.X, MathF.Max(b.X, c.X)) ||
                    y < MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) || y > MathF.Max(a.Y, MathF.Max(b.Y, c.Y)))
                {
                    continue;
                }
                var ab = b - a;
                var ac = c - a;
                var area = ab.X * ac.Y - ab.Y * ac.X;
                if (MathF.Abs(area) < .0001f)
                {
                    continue;
                }
                var u = ((x - a.X) * ac.Y - (y - a.Y) * ac.X) / area;
                var v = (ab.X * (y - a.Y) - ab.Y * (x - a.X)) / area;
                if (u < 0 || v < 0 || u + v > 1)
                {
                    continue;
                }
                var uv = rig.UV[ia];
                var tx = (int)(uv.X + u * (rig.UV[ib].X - uv.X) + v * (rig.UV[ic].X - uv.X));
                var ty = (int)(uv.Y + u * (rig.UV[ib].Y - uv.Y) + v * (rig.UV[ic].Y - uv.Y));
                if (rig.Texture.GetPixel(tx, ty).Alpha * _colors[ia].Alpha >= 72 * 255)
                {
                    return true;
                }
            }
            return false;
        }
    }
}
