#nullable enable

using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Threading.Channels;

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

    internal DiagnosticJournal(string? directory = null, int segmentBytes = 512 * 1024)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(segmentBytes);
        if (directory is not null)
        {
            _commands = Channel.CreateUnbounded<JournalCommand>(new UnboundedChannelOptions { SingleReader = true });
            _writer = Task.Run(() => WriteLoopAsync(directory, segmentBytes, _commands.Reader));
        }
    }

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

    internal void RecordFailure(string category, Exception exception)
    {
        var text = new StringBuilder(category).Append(": ").Append(exception.GetType().FullName)
            .Append(" (0x").Append(exception.HResult.ToString("X8")).Append(')');
        if (exception is HttpRequestException { StatusCode: { } status })
        {
            text.Append(" HTTP ").Append((int)status);
        }
        foreach (var frame in new StackTrace(exception, fNeedFileInfo: false).GetFrames().Take(8))
        {
            if (frame.GetMethod() is { } method)
            {
                text.AppendLine().Append("  at ").Append(method.DeclaringType?.FullName).Append('.').Append(method.Name);
            }
        }
        Record(text.ToString());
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

    private async Task WriteLoopAsync(string directory, int segmentBytes, ChannelReader<JournalCommand> commands)
    {
        FileStream? current = null;
        var currentBytes = 0L;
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
                        var history = await ReadHistoryAsync(directory).ConfigureAwait(false);
                        request.Completion.SetResult(writeFailed ? WithFallback(history) : history);
                        continue;
                    }

                    var bytes = Encoding.UTF8.GetBytes(((AppendEntry)command).Line + "\n");
                    if (current is null)
                    {
                        Directory.CreateDirectory(directory);
                        current = OpenCurrent(directory);
                        currentBytes = current.Length;
                    }
                    if (currentBytes > 0 && currentBytes + bytes.Length > segmentBytes)
                    {
                        await CloseCurrentAsync().ConfigureAwait(false);
                        Rotate(directory);
                        current = OpenCurrent(directory);
                        currentBytes = 0;
                    }
                    await current.WriteAsync(bytes).ConfigureAwait(false);
                    currentBytes += bytes.Length;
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
    private sealed record ReadSnapshot(TaskCompletionSource<string> Completion) : JournalCommand;
}
