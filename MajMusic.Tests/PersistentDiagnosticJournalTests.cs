#nullable enable

using MajMusic.Android.Diagnostics;

namespace MajMusic.Tests
{
    /// <summary>Exercises journal persistence across process-like reopenings and small segment rotations.</summary>
    internal static class PersistentDiagnosticJournalTests
    {
        public static async Task RunAsync()
        {
            var scratch = Directory.CreateTempSubdirectory("majmusic-diagnostics-");
            const int segmentBytes = 128;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                await using (var journal = new DiagnosticJournal(scratch.FullName, 4 * segmentBytes))
                {
                    for (var index = 0; index < 16; index++)
                    {
                        journal.Record($"Test.Event at index {index:00}");
                    }
                    var snapshot = await journal.SnapshotAsync(timeout.Token);
                    TestAssert.True(snapshot.Contains("index 15") && !snapshot.Contains("index 00"),
                        "A share flushes pending events and excludes segments already rotated out.");
                    var precedingIndex = snapshot.IndexOf("index 14", StringComparison.Ordinal);
                    TestAssert.True(precedingIndex >= 0 && precedingIndex < snapshot.IndexOf("index 15", StringComparison.Ordinal),
                        "The snapshot includes its newest retained events in write order.");
                    journal.Record("App.Stopped");
                }

                await using (var reopened = new DiagnosticJournal(scratch.FullName, 4 * segmentBytes))
                {
                    reopened.Record("App.Started");
                    var snapshot = await reopened.SnapshotAsync(timeout.Token);
                    var oldIndex = snapshot.IndexOf("App.Stopped", StringComparison.Ordinal);
                    var newIndex = snapshot.IndexOf("App.Started", StringComparison.Ordinal);
                    TestAssert.True(oldIndex >= 0 && oldIndex < newIndex,
                        "The next application session shares earlier events before the new session.");
                    TestAssert.True(scratch.GetFiles("*.log") is { Length: 4 } segments && segments.All(segment => segment.Length <= segmentBytes),
                        "The retained journal has four size-bounded segments.");
                }

                const int smallerLimit = 192;
                await using (var journal = new DiagnosticJournal(scratch.FullName, 4096))
                {
                    for (var index = 0; index < 10; index++)
                    {
                        journal.Record($"Resize 谱面第 {index:00} 条");
                    }
                    journal.SetMaximumBytes(smallerLimit);
                    var resized = await journal.SnapshotAsync(timeout.Token);
                    TestAssert.True(resized.Contains("谱面第 09 条") && !resized.Contains("谱面第 00 条")
                        && !resized.Contains('�'), "Shrinking retention must keep the newest complete UTF-8 log lines.");
                    TestAssert.True(scratch.GetFiles("*.log").Sum(file => file.Length) <= smallerLimit,
                        "Changing the limit must trim saved history even without a following event.");
                    journal.Record("After shrinking");
                    var snapshot = await journal.SnapshotAsync(timeout.Token);
                    TestAssert.True(snapshot.Contains("After shrinking")
                        && scratch.GetFiles("*.log").Sum(file => file.Length) <= smallerLimit,
                        "Subsequent writes must respect the new total byte limit.");
                }
                await using (var reopened = new DiagnosticJournal(scratch.FullName, smallerLimit))
                {
                    TestAssert.True((await reopened.SnapshotAsync(timeout.Token)).Contains("After shrinking"),
                        "The latest events remain available under the saved smaller limit.");
                }
            }
            finally
            {
                scratch.Delete(recursive: true);
            }
        }
    }
}
