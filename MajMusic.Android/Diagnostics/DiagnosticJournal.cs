#nullable enable

using System.Text;
using System.Threading.Channels;
using MajMusic.Presentation.Diagnostics;

namespace MajMusic.Android.Diagnostics;

/// <summary>Serializes sanitized events into a private rolling journal and keeps a short crash excerpt.</summary>
internal sealed class DiagnosticJournal : IAsyncDisposable
{
    private const int Capacity = 80;
    private const int SegmentCount = 4;
    private readonly Lock _gate = new();
    private readonly Queue<string> _entries = new(Capacity);
    private readonly Channel<JournalCommand>? _commands;
    private readonly Task _writer = Task.CompletedTask;

    internal DiagnosticJournal(string? directory = null, int maximumBytes = 2 * 1024 * 1024)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumBytes, SegmentCount);
        if (directory is not null)
        {
            _commands = Channel.CreateUnbounded<JournalCommand>(new UnboundedChannelOptions { SingleReader = true });
            _writer = Task.Run(() => WriteLoopAsync(directory, maximumBytes, _commands.Reader));
        }
    }

    /// <summary>Checks whether a structured event is enabled at the selected detail level.</summary>
    /// <param name="level">The user's current log detail preference.</param>
    /// <param name="area">The event's subsystem.</param>
    /// <param name="result">The event's outcome.</param>
    /// <returns>Whether the event should be retained.</returns>
    internal static bool ShouldRecord(DiagnosticDetailLevel level, DiagnosticArea area, DiagnosticResult result) => level switch
    {
        DiagnosticDetailLevel.Errors => result == DiagnosticResult.Failed,
        DiagnosticDetailLevel.Verbose => true,
        _ => area != DiagnosticArea.Network || result != DiagnosticResult.Started
    };

    internal void Record(string entry)
    {
        lock (_gate)
        {
            if (_entries.Count == Capacity)
            {
                _entries.Dequeue();
            }
            var line = $"{DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss.fff}Z {entry}";
            _entries.Enqueue(line);
            _commands?.Writer.TryWrite(new AppendEntry(line));
        }
    }

    internal void RecordFailure(string category, Exception exception, bool includeStack = true)
    {
        Record(DiagnosticFailureFormatter.Format(category, exception, includeStack));
    }

    /// <summary>Applies a new byte limit in order with pending writes and snapshots.</summary>
    /// <param name="maximumBytes">The total size allowed across all retained segments.</param>
    internal void SetMaximumBytes(int maximumBytes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumBytes, SegmentCount);
        _commands?.Writer.TryWrite(new ChangeLimit(maximumBytes));
    }

    internal string Snapshot()
    {
        lock (_gate)
        {
            return string.Join(Environment.NewLine, _entries);
        }
    }

    internal Task<string> SnapshotAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var request = new ReadSnapshot(new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously));
        return _commands?.Writer.TryWrite(request) == true
            ? request.Completion.Task.WaitAsync(cancellationToken)
            : Task.FromResult(Snapshot());
    }

    private async Task WriteLoopAsync(string directory, int maximumBytes, ChannelReader<JournalCommand> commands)
    {
        FileStream? current = null;
        var currentBytes = 0L;
        var retainedBytes = 0L;
        var writeFailed = false;

        async Task CloseCurrentAsync()
        {
            var stream = current;
            current = null;
            if (stream is not null)
            {
                await stream.DisposeAsync().ConfigureAwait(false);
            }
        }

        try
        {
            await foreach (var command in commands.ReadAllAsync().ConfigureAwait(false))
            {
                try
                {
                    if (command is ReadSnapshot request)
                    {
                        await CloseCurrentAsync().ConfigureAwait(false);
                        await TrimHistoryAsync(directory, maximumBytes).ConfigureAwait(false);
                        var history = await ReadHistoryAsync(directory).ConfigureAwait(false);
                        request.Completion.SetResult(writeFailed ? WithFallback(history) : history);
                        continue;
                    }

                    if (command is ChangeLimit change)
                    {
                        maximumBytes = change.MaximumBytes;
                        await CloseCurrentAsync().ConfigureAwait(false);
                        await TrimHistoryAsync(directory, maximumBytes).ConfigureAwait(false);
                        continue;
                    }

                    var bytes = Encoding.UTF8.GetBytes(((AppendEntry)command).Line + "\n");
                    if (bytes.Length > maximumBytes)
                    {
                        continue;
                    }
                    if (current is null)
                    {
                        Directory.CreateDirectory(directory);
                        retainedBytes = await TrimHistoryAsync(directory, maximumBytes).ConfigureAwait(false);
                        current = OpenCurrent(directory);
                        currentBytes = current.Length;
                    }
                    if (currentBytes > 0 && currentBytes + bytes.Length > maximumBytes / SegmentCount)
                    {
                        await CloseCurrentAsync().ConfigureAwait(false);
                        Rotate(directory);
                        current = OpenCurrent(directory);
                        currentBytes = 0;
                        retainedBytes = GetHistorySize(directory);
                    }
                    if (retainedBytes + bytes.Length > maximumBytes)
                    {
                        retainedBytes = EvictArchivedSegments(directory, retainedBytes, maximumBytes - bytes.Length);
                    }
                    await current.WriteAsync(bytes).ConfigureAwait(false);
                    currentBytes += bytes.Length;
                    retainedBytes += bytes.Length;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    writeFailed = true;
                    try
                    {
                        await CloseCurrentAsync().ConfigureAwait(false);
                    }
                    catch (Exception closeFailure) when (closeFailure is IOException or UnauthorizedAccessException)
                    {
                        // The broken stream is no longer in use. A later event can reopen the journal.
                    }
                    if (command is ReadSnapshot request)
                    {
                        request.Completion.TrySetResult(WithFallback(string.Empty));
                    }
                }
            }
        }
        finally
        {
            await CloseCurrentAsync().ConfigureAwait(false);
        }
    }

    private string WithFallback(string history) =>
        history + "\nDiagnostic storage could not record every event. Recent session excerpt (UTC)\n" + Snapshot();

    private static FileStream OpenCurrent(string directory) =>
        new(SegmentPath(directory, 0), FileMode.Append, FileAccess.Write, FileShare.Read,
            bufferSize: 1, FileOptions.Asynchronous);

    private static void Rotate(string directory)
    {
        for (var segment = SegmentCount - 1; segment > 0; segment--)
        {
            var previous = SegmentPath(directory, segment - 1);
            if (File.Exists(previous))
            {
                File.Move(previous, SegmentPath(directory, segment), overwrite: true);
            }
        }
    }

    /// <summary>Removes oldest segments first, keeping a bounded tail when the newest segment alone is oversized.</summary>
    private static async Task<long> TrimHistoryAsync(string directory, int maximumBytes)
    {
        var retainedBytes = GetHistorySize(directory);
        if (retainedBytes <= maximumBytes)
        {
            return retainedBytes;
        }

        retainedBytes = EvictArchivedSegments(directory, retainedBytes, maximumBytes);
        if (retainedBytes <= maximumBytes)
        {
            return retainedBytes;
        }

        var path = SegmentPath(directory, 0);
        var tail = new byte[maximumBytes];
        await using (var source = File.OpenRead(path))
        {
            source.Seek(-maximumBytes, SeekOrigin.End);
            await source.ReadExactlyAsync(tail).ConfigureAwait(false);
        }
        var firstLineEnd = Array.IndexOf(tail, (byte)'\n');
        var kept = firstLineEnd < 0 ? ReadOnlyMemory<byte>.Empty : tail.AsMemory(firstLineEnd + 1);
        var temporary = path + ".resize";
        await File.WriteAllBytesAsync(temporary, kept).ConfigureAwait(false);
        File.Move(temporary, path, overwrite: true);
        return kept.Length;
    }

    /// <summary>Clears the oldest archived segments until there is room for the pending write.</summary>
    private static long EvictArchivedSegments(string directory, long retainedBytes, int maximumBytes)
    {
        for (var segment = SegmentCount - 1; segment > 0 && retainedBytes > maximumBytes; segment--)
        {
            var file = new FileInfo(SegmentPath(directory, segment));
            if (file.Exists)
            {
                retainedBytes -= file.Length;
                file.Delete();
            }
        }
        return retainedBytes;
    }

    /// <summary>Reads the current size of the fixed set of journal segments.</summary>
    private static long GetHistorySize(string directory)
    {
        var bytes = 0L;
        for (var segment = 0; segment < SegmentCount; segment++)
        {
            var file = new FileInfo(SegmentPath(directory, segment));
            if (file.Exists)
            {
                bytes += file.Length;
            }
        }
        return bytes;
    }

    private static async Task<string> ReadHistoryAsync(string directory)
    {
        var text = new StringBuilder();
        for (var segment = SegmentCount - 1; segment >= 0; segment--)
        {
            var path = SegmentPath(directory, segment);
            if (File.Exists(path))
            {
                text.Append(await File.ReadAllTextAsync(path).ConfigureAwait(false));
            }
        }
        return text.ToString();
    }

    private static string SegmentPath(string directory, int segment) => Path.Combine(directory, $"events-{segment}.log");

    public ValueTask DisposeAsync()
    {
        _commands?.Writer.TryComplete();
        return new ValueTask(_writer);
    }

    private abstract record JournalCommand;
    private sealed record AppendEntry(string Line) : JournalCommand;
    private sealed record ChangeLimit(int MaximumBytes) : JournalCommand;
    private sealed record ReadSnapshot(TaskCompletionSource<string> Completion) : JournalCommand;
}
