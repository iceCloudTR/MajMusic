#nullable enable

using System.Diagnostics;
using MajMusic.Presentation.Commands;
using MajMusic.Presentation.Diagnostics;

namespace MajMusic.Presentation.ViewModels
{
    public sealed partial class MainViewModel
    {
        /// <summary>Gets or sets the diagnostic service provided by the host.</summary>
        public IAppDiagnostics? Diagnostics { private get; init; }

        /// <summary>Gets whether the current host can share a log.</summary>
        public bool CanShareDiagnostics => Diagnostics is not null;

        /// <summary>Gets the action that opens the system log share chooser.</summary>
        public AsyncCommand ShareDiagnosticsCommand { get; private set; } = null!;

        private void InitializeDiagnostics()
        {
            ShareDiagnosticsCommand = new AsyncCommand(
                () => RunTrackedAsync(() => TraceOperationAsync(DiagnosticArea.Application, DiagnosticAction.ShareLog,
                    () => Diagnostics!.ShareAsync(_lifetime.Token))),
                exception =>
                {
                    Diagnostics?.RecordFailure(exception);
                    Status = "无法分享诊断日志";
                },
                () => CanShareDiagnostics && !Volatile.Read(ref _isDisposing));
        }

        internal void RecordDiagnostic(DiagnosticArea area, DiagnosticAction action, DiagnosticResult result,
            int? statusCode = null, long? elapsedMilliseconds = null, int? value = null) =>
            Diagnostics?.RecordEvent(area, action, result, statusCode, elapsedMilliseconds, value);

        private AsyncCommand CreateDiagnosticCommand(DiagnosticArea area, DiagnosticAction action,
            Func<Task> work, Func<bool>? available = null) =>
            CreateCommand(() => TraceOperationAsync(area, action, work), available);

        internal Task TraceOperationAsync(DiagnosticArea area, DiagnosticAction action, Func<Task> work) =>
            Diagnostics is null ? work() : TraceOperationAsync(area, action, async () =>
            {
                await work();
                return true;
            });

        private async Task<T> TraceOperationAsync<T>(DiagnosticArea area, DiagnosticAction action, Func<Task<T>> work,
            Func<T, int?>? value = null)
        {
            if (Diagnostics is not { } diagnostics)
            {
                return await work();
            }
            var started = Stopwatch.GetTimestamp();
            diagnostics.RecordEvent(area, action, DiagnosticResult.Started);
            try
            {
                var result = await work();
                diagnostics.RecordEvent(area, action, DiagnosticResult.Succeeded,
                    elapsedMilliseconds: (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds, value: value?.Invoke(result));
                return result;
            }
            catch (OperationCanceledException)
            {
                diagnostics.RecordEvent(area, action, DiagnosticResult.Canceled,
                    elapsedMilliseconds: (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                throw;
            }
            catch (Exception exception)
            {
                diagnostics.RecordEvent(area, action, DiagnosticResult.Failed,
                    statusCode: exception is HttpRequestException { StatusCode: { } status } ? (int)status : null,
                    elapsedMilliseconds: (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                throw;
            }
        }
    }
}
