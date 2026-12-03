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
    }
}
