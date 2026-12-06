#nullable enable

using MajMusic.Android.Audio;

namespace MajMusic.Tests
{
    /// <summary>Checks seek ownership independently of the Android callback looper.</summary>
    internal static class AndroidMediaSeekTests
    {
        /// <summary>Exercises late callbacks, player replacement, dispatch failure and native errors.</summary>
        public static async Task RunAsync()
        {
            CheckChartClock();
            var seek = new MediaPlayerSeek();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            using var cancel = new CancellationTokenSource();
            var stale = seek.RunAsync(() => Task.CompletedTask, cancel.Token);
            cancel.Cancel();
            await TestAssert.ThrowsAsync<OperationCanceledException>(() => stale);

            var issued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var next = seek.RunAsync(() =>
            {
                issued.SetResult();
                return Task.CompletedTask;
            }, timeout.Token);
            TestAssert.True(!issued.Task.IsCompleted, "The new position waits for the old callback before calling SeekTo.");
            seek.Complete(true);
            await issued.Task.WaitAsync(timeout.Token);
            TestAssert.True(!next.IsCompleted, "A canceled rewind's callback cannot complete the new position.");
            seek.Complete(true);
            await next.WaitAsync(timeout.Token);

            using var abandon = new CancellationTokenSource();
            var abandoned = seek.RunAsync(() => Task.CompletedTask, abandon.Token);
            abandon.Cancel();
            await TestAssert.ThrowsAsync<OperationCanceledException>(() => abandoned);
            using var queued = new CancellationTokenSource();
            var waiting = seek.RunAsync(() => throw new InvalidOperationException("A canceled queued seek must not start."), queued.Token);
            queued.Cancel();
            await TestAssert.ThrowsAsync<OperationCanceledException>(() => waiting);
            seek.Reset();

            var afterRelease = seek.RunAsync(() => Task.CompletedTask, timeout.Token);
            seek.Complete(false);
            await TestAssert.ThrowsAsync<IOException>(() => afterRelease);
            await TestAssert.ThrowsAsync<InvalidOperationException>(() =>
                seek.RunAsync(() => throw new InvalidOperationException("Native seek rejected."), timeout.Token));
            var final = seek.RunAsync(() => Task.CompletedTask, timeout.Token);
            seek.Reset();
            await TestAssert.ThrowsAsync<OperationCanceledException>(() => final);
        }

        /// <summary>Tests decoder stalls, anchored rate changes and seeks without a native Android device.</summary>
        private static void CheckChartClock()
        {
            var time = new ManualTime();
            var clock = new AndroidChartClock(time);
            clock.Reset(4);
            time.Timestamp += 40;
            clock.Observe(4, 2, 0);
            time.Timestamp += 40;
            TestAssert.Equal((4d, 0d), clock.Read(), "A requested play rate must not advance a motionless decoder.");

            clock.Observe(4.5, .5, .01);
            time.Timestamp += 10;
            TestAssert.Equal((4.51d, .5d), clock.Read(), "A native anchor's age and actual rate determine interpolation.");
            time.Timestamp += 40;
            clock.Observe(4.5, .5, 0);
            time.Timestamp += 10;
            TestAssert.Equal((4.535d, .5d), clock.Read(), "One duplicate timestamp must not rewind an already advancing clock.");
            time.Timestamp += 200;
            clock.Observe(4.5, .5, 0);
            TestAssert.Equal((4.54d, 0d), clock.Read(), "Stale clock samples stop advancing over a delayed decoder poll.");

            clock.Observe(4.6, 0, 0);
            time.Timestamp += 40;
            TestAssert.Equal((4.6d, 0d), clock.Read(), "A native zero rate parks the current soundtrack time.");
            clock.Reset(22);
            time.Timestamp += 40;
            TestAssert.Equal((22d, 0d), clock.Read(), "Seeking discards the earlier clock anchor and any accumulated rate.");
        }

        /// <summary>Supplies predictable monotonic timestamps in milliseconds.</summary>
        private sealed class ManualTime : TimeProvider
        {
            internal long Timestamp { get; set; }
            public override long TimestampFrequency => 1000;
            public override long GetTimestamp() => Timestamp;
        }
    }
}
