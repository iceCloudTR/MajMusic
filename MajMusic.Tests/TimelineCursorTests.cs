#nullable enable

using MajMusic.Presentation.ViewModels;

namespace MajMusic.Tests
{
    /// <summary>Verifies sub-frame precision independently of the test machine's display refresh rate.</summary>
    internal static class TimelineCursorTests
    {
        internal static Task RunAsync()
        {
            foreach (var fps in new[] { 60, 90, 120, 144 })
            {
                foreach (var rate in new[] { 0.1, 0.75, 1, 1.1, 2 })
                {
                    CheckEachFrame(fps, rate);
                }
            }
            CheckReconciliation();
            return Task.CompletedTask;
        }

        private static void CheckEachFrame(int fps, double rate)
        {
            var timer = new ManualClock();
            var cursor = new PlaybackTimelineCursor(_ => throw new InvalidOperationException("A presentation frame issued a seek."), timer);
            cursor.Sample(10, 120, rate, true);
            for (var i = 1; i <= fps * 2; i++)
            {
                var time = (double)i / fps;
                timer.Set(time);
                if (i % (fps / 4) == 0)
                {
                    cursor.Sample(10 + time * rate, 120, rate, false);
                }
                cursor.AdvanceFrame();
                TestAssert.True(Math.Abs(cursor.Seconds - (10 + time * rate)) < 0.000001,
                    $"Each {fps} Hz frame must use elapsed clock time at {rate}x between sparse audio samples.");
            }
        }

        private static void CheckReconciliation()
        {
            var timer = new ManualClock();
            var cursor = new PlaybackTimelineCursor(_ => throw new InvalidOperationException(), timer);
            cursor.Sample(2, 100, 1, true);
            timer.Set(0.25);
            cursor.AdvanceFrame();
            var before = cursor.Seconds;
            cursor.Sample(2.20, 100, 1, false);
            TestAssert.Equal(before, cursor.Seconds, "A late sample must not step backward.");
            timer.Set(0.26);
            cursor.AdvanceFrame();
            TestAssert.True(cursor.Seconds > before && cursor.Seconds < before + 0.01, "Small clock errors are corrected while still moving forward.");
            timer.Set(4);
            cursor.AdvanceFrame();
            before = cursor.Seconds;
            cursor.Sample(2.20, 100, 1, false);
            TestAssert.True(!cursor.NeedsFrame && before < 3, "Repeated reports cannot indefinitely project a stalled track.");
            cursor.Sample(0.02, 0.1, 1, true);
            TestAssert.Equal(0.02, cursor.Seconds, "A new owner or seek jumps directly to its target.");
            timer.Set(4.2);
            cursor.AdvanceFrame();
            TestAssert.True(cursor.Seconds == 0.1 && !cursor.NeedsFrame, "Even a subsecond song must stop at its real end.");
            cursor.Sample(45, 100, 0, false);
            timer.Set(5);
            cursor.AdvanceFrame();
            TestAssert.True(cursor.Seconds == 45 && !cursor.NeedsFrame, "Pauses, loading and held gestures own a fixed cursor.");
        }

        private sealed class ManualClock : TimeProvider
        {
            private long _timestamp;
            public override long TimestampFrequency => TimeSpan.TicksPerSecond;
            public override long GetTimestamp() => _timestamp;
            internal void Set(double seconds) => _timestamp = (long)Math.Round(seconds * TimestampFrequency);
        }
    }
}
