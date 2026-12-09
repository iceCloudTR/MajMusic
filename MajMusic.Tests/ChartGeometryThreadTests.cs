#nullable enable

using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using MajMusicView;

namespace MajMusic.Tests
{
    /// <summary>Checks the compositor's ownership of preview geometry after a worker requests warmup.</summary>
    internal static class ChartGeometryThreadTests
    {
        /// <summary>Warms slide judgment artwork from a worker and renders all three ribbon types in a composed window.</summary>
        /// <returns>A task that completes when each ribbon has been drawn.</returns>
        internal static async Task RunAsync()
        {
            await using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestApplication));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await session.Dispatch<bool>(async () =>
            {
                var artwork = typeof(PlayfieldSlideJudgment).GetField("Art", BindingFlags.Static | BindingFlags.NonPublic)!
                    .GetValue(null)!;
                var isReady = artwork.GetType().GetProperty(nameof(Lazy<int>.IsValueCreated))!;
                TestAssert.Equal(false, (bool)isReady.GetValue(artwork)!, "The isolated process must start with a cold artwork cache.");
                await Task.Run(PlayfieldSlideJudgment.QueuePreparation, timeout.Token);
                // Draw itself can fill the cache, so wait for warmup first to expose ownership errors.
                while (!(bool)isReady.GetValue(artwork)!)
                {
                    await Task.Delay(5, timeout.Token);
                }

                var window = new Window { Width = 320, Height = 300, Content = new JudgmentRibbons() };
                try
                {
                    window.Show();
                    using var frame = HeadlessFrames.Capture(window);
                    for (var row = 0; row < 3; row++)
                    {
                        var coloredPixels = 0;
                        for (var y = row * 100; y < (row + 1) * 100; y++)
                        {
                            for (var x = 100; x < 220; x++)
                            {
                                var pixel = frame.GetPixel(x, y);
                                if (pixel.Red > 150 && pixel.Green is > 40 and < 210 && pixel.Blue < 100)
                                {
                                    coloredPixels++;
                                }
                            }
                        }
                        TestAssert.True(coloredPixels > 10, $"Slide judgment row {row + 1} must reach the compositor.");
                    }
                }
                finally
                {
                    window.Close();
                }
                return true;
            }, timeout.Token);
        }

        /// <summary>Draws the same opaque vector paths the playfield submits to Avalonia.</summary>
        private sealed class JudgmentRibbons : Control
        {
            /// <inheritdoc />
            public override void Render(DrawingContext context)
            {
                context.FillRectangle(Brushes.Black, Bounds);
                using var transform = context.PushTransform(Matrix.CreateScale(32, 32));
                PlayfieldSlideJudgment.Draw(context, new SlideResultPose(new Point(5, 50d / 32), 0, SlideResultKind.Straight, true), 1, false);
                PlayfieldSlideJudgment.Draw(context, new SlideResultPose(new Point(5, 150d / 32), 0, SlideResultKind.Arc, true), 1, false);
                PlayfieldSlideJudgment.Draw(context, new SlideResultPose(new Point(5, 250d / 32), 0, SlideResultKind.Wifi, false), 1, false);
            }
        }
    }
}
