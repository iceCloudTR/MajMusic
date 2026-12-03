#nullable enable

using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using MajMusic.Presentation.Views;
using SkiaSharp;

namespace MajMusic.Tests
{
    /// <summary>Checks visible size, the two motion boundaries and interpolation using the installed artwork and renderer.</summary>
    internal static class XxlbMotionTests
    {
        private const int CanvasSide = 184;
        private static readonly Rect Viewport = new(12, 12, 160, 160);

        private sealed class PoseView(XxlbPose pose) : Control
        {
            public override void Render(DrawingContext context) => pose.Draw(context, Viewport);
        }

        public static async Task RunAsync()
        {
            await using var ui = HeadlessUnitTestSession.StartNew(typeof(HeadlessFullMotionTestApplication));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            await ui.Dispatch(() =>
            {
                using var rig = XxlbRig.Load(timeout.Token);
                var idle = new XxlbPose(rig);
                var active = new XxlbPose(rig);
                var idleView = View(idle);
                var activeView = View(active);
                const double start = 1.35;
                var gaze = new Vector(.74, -.42);
                byte[] Idle(double time) => Image(idle, idleView, time, gaze);
                byte[] Active(double time) => Image(active, activeView, time, gaze);
                var feet = Feet(Idle(start));
                TestAssert.True(feet.Width is >= 19 and <= 23, "The output must retain the List model's original reference scale.");
                foreach (var reaction in XxlbArtwork.Reactions)
                {
                    active.Play(reaction.Clip, start);
                    var duration = rig.Clips[reaction.Clip].Duration;
                    TestAssert.True(Active(start).SequenceEqual(Idle(start)), "A poke must start on the exact idle pose and gaze already on screen.");
                    TestAssert.True(!Active(start + .13).SequenceEqual(Idle(start + .13)), "The reaction must already be entering half-way through the blend.");
                    foreach (var progress in new[] { .13, .34, .52, .73, .88 })
                    {
                        var time = start + duration * progress;
                        var body = Feet(Active(time));
                        TestAssert.True(Math.Abs(body.Bottom - feet.Bottom) <= 1 && Math.Abs(body.Width - feet.Width) <= 2,
                            $"Clip {reaction.Clip} must keep the idle floor and shoe span at {progress:P0}: idle {feet}, sampled {body}.");
                    }
                    TestAssert.True(!Active(start + duration - .16).SequenceEqual(Idle(start + duration - .16)), "The exit must retain some reaction pose during its blend.");
                    TestAssert.True(Active(start + duration).SequenceEqual(Idle(start + duration)), "A completed reaction must reach the live idle pose without a cut.");
                    TestAssert.True(!active.IsReacting(start + duration), "A completed motion must release its input gate.");

                    active.Play(reaction.Clip, start);
                    var beforeDismiss = Active(start + .10);
                    active.Release(start + .10);
                    TestAssert.True(beforeDismiss.SequenceEqual(Active(start + .10)), "Dismissing mid-entry must start from the current mixed pose.");
                    TestAssert.True(Idle(start + .43).SequenceEqual(Active(start + .43)), "Dismissal must ease back to the uninterrupted idle clock.");
                }
                // A higher-frequency timer over ten stale images would produce at most a handful of distinct frames here.
                for (var clip = 0; clip < rig.Clips.Length; clip++)
                {
                    active.Clear();
                    if (clip > 0)
                    {
                        active.Play(clip, start);
                    }
                    var unique = new HashSet<string>();
                    for (var i = 0; i < 40; i++)
                    {
                        unique.Add(Convert.ToHexString(SHA256.HashData(Active(start + .45 + i / 120d))));
                    }
                    TestAssert.True(unique.Count >= 37, $"Clip {clip} should yield distinct subframes at 120 Hz; got {unique.Count}/40.");
                }
                var loop = rig.Clips[0];
                var stride = rig.UV.Length * 2;
                TestAssert.True(loop.Coordinates.AsSpan(0, stride).SequenceEqual(loop.Coordinates.AsSpan((loop.Samples - 1) * stride))
                    && loop.Opacities.AsSpan(0, rig.Parts.Length).SequenceEqual(loop.Opacities.AsSpan((loop.Samples - 1) * rig.Parts.Length)),
                    "The last authored idle key must meet the first in both position and opacity.");
                return true;
            }, timeout.Token);
        }

        private static PoseView View(XxlbPose pose)
        {
            var view = new PoseView(pose);
            view.Measure(new Size(CanvasSide, CanvasSide));
            view.Arrange(new Rect(0, 0, CanvasSide, CanvasSide));
            return view;
        }

        private static byte[] Image(XxlbPose pose, Control view, double time, Vector gaze)
        {
            pose.Sample(time, gaze);
            using var bitmap = new RenderTargetBitmap(new PixelSize(CanvasSide, CanvasSide));
            bitmap.Render(view);
            using var data = new MemoryStream();
            bitmap.Save(data, PngBitmapEncoderOptions.Default);
            return data.ToArray();
        }

        private static (int Bottom, int Width) Feet(byte[] image)
        {
            using var bitmap = SKBitmap.Decode(image);
            var bottom = -1;
            var min = bitmap.Width;
            var max = -1;
            for (var y = bitmap.Height - 1; y >= 0 && (bottom < 0 || bottom - y <= 6); y--)
            {
                for (var x = 0; x < bitmap.Width; x++)
                {
                    if (bitmap.GetPixel(x, y).Alpha > 140)
                    {
                        bottom = Math.Max(bottom, y);
                        min = Math.Min(min, x);
                        max = Math.Max(max, x);
                    }
                }
            }
            return (bottom, max - min + 1);
        }
    }
}
