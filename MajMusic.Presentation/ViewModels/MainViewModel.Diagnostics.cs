#nullable enable

using System.Diagnostics;
using MajMusic.Presentation.Commands;
using MajMusic.Presentation.Diagnostics;

namespace MajMusic.Presentation.ViewModels
{
    public sealed partial class MainViewModel
    {
        /// <summary>Gets the supported levels of diagnostic detail.</summary>
        public IReadOnlyList<DiagnosticDetailLevel> DiagnosticDetailLevels { get; } =
            Array.AsReadOnly(Enum.GetValues<DiagnosticDetailLevel>());

        /// <summary>Gets the supported caps for the retained journal.</summary>
        public IReadOnlyList<int> DiagnosticSizeLimits => AppDiagnosticOptions.SupportedSizesMiB;

        /// <summary>Gets or sets the diagnostic service provided by the host.</summary>
        public IAppDiagnostics? Diagnostics { private get; init; }

        /// <summary>Gets whether the current host can share a log.</summary>
        public bool CanShareDiagnostics => Diagnostics is not null;

        /// <summary>Gets the action that opens the system log share chooser.</summary>
        public AsyncCommand ShareDiagnosticsCommand { get; private set; } = null!;

        /// <summary>Gets or selects the diagnostic detail level, applying valid edits immediately.</summary>
        public DiagnosticDetailLevel? SelectedDiagnosticDetailLevel
        {
            get => Diagnostics?.Options.DetailLevel ?? AppDiagnosticOptions.Default.DetailLevel;
            set
            {
                if (Diagnostics is { } diagnostics && value is { } level)
                {
                    ApplyDiagnosticOptions(diagnostics, diagnostics.Options with { DetailLevel = level }, nameof(SelectedDiagnosticDetailLevel));
                }
            }
        }

        /// <summary>Gets or selects the size cap for retained diagnostics.</summary>
        public int? SelectedDiagnosticSizeLimit
        {
            get => Diagnostics?.Options.MaximumSizeMiB ?? AppDiagnosticOptions.Default.MaximumSizeMiB;
            set
            {
                if (Diagnostics is { } diagnostics && value is { } limit)
                {
                    ApplyDiagnosticOptions(diagnostics, diagnostics.Options with { MaximumSizeMiB = limit }, nameof(SelectedDiagnosticSizeLimit));
                }
            }
        }

        /// <summary>Commits a diagnostic setting change as long as the view model remains active.</summary>
        /// <param name="diagnostics">The host that owns diagnostic persistence.</param>
        /// <param name="options">The proposed settings.</param>
        /// <param name="propertyName">The affected selection property.</param>
        private void ApplyDiagnosticOptions(IAppDiagnostics diagnostics, AppDiagnosticOptions options, string propertyName)
        {
            options = options.Normalize();
            if (!Volatile.Read(ref _isDisposing) && options != diagnostics.Options)
            {
                diagnostics.Configure(options);
                OnPropertyChanged(propertyName);
            }
        }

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
