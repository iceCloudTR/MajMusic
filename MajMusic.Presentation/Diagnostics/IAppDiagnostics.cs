#nullable enable

namespace MajMusic.Presentation.Diagnostics
{
    /// <summary>Connects settings to the host's diagnostic log and sharing mechanism.</summary>
    public interface IAppDiagnostics
    {
        /// <summary>Gets the host's current diagnostic settings.</summary>
        AppDiagnosticOptions Options { get; }

        /// <summary>Applies and persists the diagnostic settings on the current host.</summary>
        /// <param name="options">The requested detail level and retained journal size.</param>
        void Configure(AppDiagnosticOptions options);

        /// <summary>Records an observed application failure.</summary>
        /// <param name="exception">The failure whose type and origin can help reproduce the issue.</param>
        void RecordFailure(Exception exception);

        /// <summary>Records an event containing only fixed names and nonidentifying numeric metadata.</summary>
        /// <param name="area">The source subsystem.</param>
        /// <param name="action">The predefined operation.</param>
        /// <param name="result">The observed operation state.</param>
        /// <param name="statusCode">The HTTP status, if available.</param>
        /// <param name="elapsedMilliseconds">The elapsed time, if measured.</param>
        /// <param name="value">An operation-specific count, enum value or flag.</param>
        void RecordEvent(DiagnosticArea area, DiagnosticAction action, DiagnosticResult result,
            int? statusCode = null, long? elapsedMilliseconds = null, int? value = null);

        /// <summary>Opens the host's share chooser for a snapshot of the current diagnostic log.</summary>
        /// <param name="cancellationToken">Cancels sharing when the view closes.</param>
        Task ShareAsync(CancellationToken cancellationToken);
    }
}
