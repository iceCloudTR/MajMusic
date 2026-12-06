#nullable enable

using Avalonia;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;
using static MajMusicView.PlayfieldCoordinates;

namespace MajMusicView
{
    public sealed partial class MajMusicPlayfield
    {
        private FireworkHardware? _fireworkHardware;

        private bool TryDrawExpandedFirework(DrawingContext context, Point center, double radius, int fade, int phase)
        {
            if (!OperatingSystem.IsWindows())
            {
                return false;
            }
            // Batch only rays that extend substantially beyond the clip, where separate fills are costly.
            var farthestDiscPoint = DiscRadius + Math.Sqrt(center.X * center.X + center.Y * center.Y);
            return farthestDiscPoint < .54 * radius &&
                (_fireworkHardware ??= new FireworkHardware()).TrySubmit(context, fade, phase);
        }

        /// <summary>Submits expanded firework rays together on GPU-backed Windows drawing surfaces.</summary>
        private sealed class FireworkHardware
        {
            private enum Capability { Unknown, Unsupported, Hardware }

            private static readonly Lazy<RayMaterial?> Material = new(RayMaterial.Create);
            private int _capability;

            internal bool TrySubmit(DrawingContext context, int fade, int phase)
            {
                var capability = (Capability)Volatile.Read(ref _capability);
                if (capability == Capability.Unsupported)
                {
                    return false;
                }
                // The first draw still paints the original bands while the renderer checks its backend.
                var probe = capability == Capability.Unknown;
                context.Custom(new RayDraw(this, fade, phase, probe));
                return !probe;
            }

            private void Render(ImmediateDrawingContext context, int fade, int phase, bool probe)
            {
                if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature)
                {
                    Volatile.Write(ref _capability, (int)Capability.Unsupported);
                    return;
                }

                using var lease = feature.Lease();
                if (probe)
                {
                    var available = lease.GrContext is not null && Material.Value is not null;
                    Volatile.Write(ref _capability, (int)(available ? Capability.Hardware : Capability.Unsupported));
                    return;
                }

                var material = Material.Value!;
                if (lease.GrContext is not null && lease.CurrentOpacity == 1 &&
                    material.TryDrawUnion(lease.SkCanvas, fade, phase))
                {
                    return;
                }
                if (lease.GrContext is null || lease.CurrentOpacity == 1)
                {
                    Volatile.Write(ref _capability, (int)Capability.Unsupported);
                }
                // A software fallback or inherited opacity still uses the separate, original Skia fills.
                material.DrawBands(lease.SkCanvas, fade, phase, lease.CurrentOpacity);
            }

            private sealed class RayDraw(FireworkHardware renderer, int fade, int phase, bool probe) : ICustomDrawOperation
            {
                public Rect Bounds => new(-1, -1, 2, 2);
                public void Render(ImmediateDrawingContext context) => renderer.Render(context, fade, phase, probe);
                public bool HitTest(Point point) => false;
                public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);
                public void Dispose()
                {
                }
            }
        }

        internal sealed class RayMaterial : IDisposable
        {
            // The path supplies the original silhouette and antialiasing. The shader selects the
            // existing radial gradient for the nearest ray, whose sector is wider than the ray.
            private const string ShadeRays = """
                uniform shader c0;
                uniform shader c1;
                uniform shader c2;
                uniform shader c3;
                uniform shader c4;

                half4 main(float2 p) {
                    float ray = floor(atan(p.y, p.x) * 2.38732414638 + .5);
                    float band = mod(ray + 15, 5);
                    if (band < .5) return c0.eval(p);
                    if (band < 1.5) return c1.eval(p);
                    if (band < 2.5) return c2.eval(p);
                    if (band < 3.5) return c3.eval(p);
                    return c4.eval(p);
                }
                """;

            private readonly SKRuntimeEffect _effect;
            private readonly SKPath[] _bands;
            private readonly SKPath _rays = new() { FillType = SKPathFillType.EvenOdd };
            private readonly object _gate = new();
            private CachedPaint? _paint;
            private (int Fade, int Phase) _material;

            private RayMaterial(SKRuntimeEffect effect)
            {
                _effect = effect;
                _bands = MakeBands();
                foreach (var band in _bands)
                {
                    _rays.AddPath(band);
                }
            }

            internal static RayMaterial? Create() =>
                SKRuntimeEffect.CreateShader(ShadeRays, out _) is { } effect ? new RayMaterial(effect) : null;

            internal bool TryDrawUnion(SKCanvas canvas, int fade, int phase)
            {
                lock (_gate)
                {
                    // Only the most recent fade and palette phase need a retained shader.
                    if (_material != (fade, phase))
                    {
                        var paint = MakeMaterial(fade, phase);
                        if (paint is null)
                        {
                            return false;
                        }
                        _paint?.Dispose();
                        _paint = paint;
                        _material = (fade, phase);
                    }
                    canvas.DrawPath(_rays, _paint!.Paint);
                    return true;
                }
            }

            private CachedPaint? MakeMaterial(int fade, int phase)
            {
                var brushes = FireworkRayBrushes[fade];
                var colors = new SKShader[brushes.Length];
                var uniforms = new SKRuntimeEffectUniforms(_effect);
                var children = new SKRuntimeEffectChildren(_effect);
                for (var band = 0; band < colors.Length; band++)
                {
                    colors[band] = MakeGradient(brushes[(band + brushes.Length - phase) % brushes.Length]);
                    children.Add("c" + band, colors[band]);
                }
                var shader = _effect.ToShader(uniforms, children);
                if (shader is not null)
                {
                    return new CachedPaint(shader, colors, uniforms, children);
                }
                DisposeMaterial(colors, uniforms, children);
                return null;
            }

            private static void DisposeMaterial(SKShader[] colors, SKRuntimeEffectUniforms uniforms, SKRuntimeEffectChildren children)
            {
                children.Dispose();
                uniforms.Dispose();
                foreach (var color in colors)
                {
                    color.Dispose();
                }
            }

            private sealed class CachedPaint(SKShader shader, SKShader[] colors, SKRuntimeEffectUniforms uniforms,
                SKRuntimeEffectChildren children) : IDisposable
            {
                // Keep the child shaders and their bindings alive until the cached paint is replaced.
                internal SKPaint Paint { get; } = new() { Shader = shader, IsAntialias = true };

                public void Dispose()
                {
                    Paint.Dispose();
                    shader.Dispose();
                    DisposeMaterial(colors, uniforms, children);
                }
            }

            internal void DrawBands(SKCanvas canvas, int fade, int phase, double opacity)
            {
                var brushes = FireworkRayBrushes[fade];
                using var paint = new SKPaint { IsAntialias = true, Color = SKColors.White.WithAlpha((byte)(255 * opacity)) };
                for (var band = 0; band < _bands.Length; band++)
                {
                    using var gradient = MakeGradient(brushes[(band + _bands.Length - phase) % _bands.Length]);
                    paint.Shader = gradient;
                    canvas.DrawPath(_bands[band], paint);
                }
            }

            private static SKShader MakeGradient(IBrush source)
            {
                var gradient = (IRadialGradientBrush)source;
                var colors = gradient.GradientStops.Select(stop =>
                    new SKColor(stop.Color.R, stop.Color.G, stop.Color.B, stop.Color.A)).ToArray();
                var offsets = gradient.GradientStops.Select(stop => (float)stop.Offset).ToArray();
                return SKShader.CreateRadialGradient(default, 1, colors, offsets, SKShaderTileMode.Clamp);
            }

            private static SKPath[] MakeBands()
            {
                var bands = new SKPath[FireworkColors.Length];
                var profile = FireworkRayProfile;
                for (var band = 0; band < bands.Length; band++)
                {
                    var path = new SKPath { FillType = SKPathFillType.EvenOdd };
                    for (var ray = band; ray < FireworkRayCount; ray += bands.Length)
                    {
                        var angle = ray * Math.Tau / FireworkRayCount;
                        path.MoveTo(0, 0);
                        foreach (var (radius, width) in profile)
                        {
                            var p = Polar(angle - width * Math.PI / 180, radius);
                            path.LineTo((float)p.X, (float)p.Y);
                        }
                        var end = Polar(angle + profile[^1].Width * Math.PI / 180, 1);
                        path.ArcTo(1, 1, 0, SKPathArcSize.Small, SKPathDirection.Clockwise, (float)end.X, (float)end.Y);
                        for (var point = profile.Length - 2; point >= 0; point--)
                        {
                            var p = Polar(angle + profile[point].Width * Math.PI / 180, profile[point].Radius);
                            path.LineTo((float)p.X, (float)p.Y);
                        }
                        path.Close();
                    }
                    _ = path.Bounds;
                    bands[band] = path;
                }
                return bands;
            }

            public void Dispose()
            {
                _paint?.Dispose();
                _rays.Dispose();
                foreach (var band in _bands)
                {
                    band.Dispose();
                }
                _effect.Dispose();
            }
        }
    }
}
