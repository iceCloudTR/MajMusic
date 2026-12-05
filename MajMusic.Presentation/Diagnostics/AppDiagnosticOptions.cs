#nullable enable

namespace MajMusic.Presentation.Diagnostics
{
    /// <summary>Specifies how much detail is kept in the diagnostic journal.</summary>
    public enum DiagnosticDetailLevel
    {
        /// <summary>Records errors and crash information.</summary>
        Errors = 0,
        /// <summary>Records application activity and network request outcomes.</summary>
        Standard = 1,
        /// <summary>Also records request starts and more detailed failure context.</summary>
        Verbose = 2
    }

    /// <summary>Stores the diagnostic detail and local retention preferences.</summary>
    /// <param name="DetailLevel">The selected level of detail.</param>
    /// <param name="MaximumSizeMiB">The cap for retained local logs in mebibytes.</param>
    public readonly record struct AppDiagnosticOptions(DiagnosticDetailLevel DetailLevel, int MaximumSizeMiB)
    {
        /// <summary>Gets the settings used before the user makes a selection.</summary>
        public static AppDiagnosticOptions Default => new(DiagnosticDetailLevel.Standard, 2);

        /// <summary>Gets the supported local journal caps in mebibytes.</summary>
        public static IReadOnlyList<int> SupportedSizesMiB { get; } = Array.AsReadOnly<int>([1, 2, 5, 10, 20]);

        /// <summary>Replaces unrecognized settings with their default values.</summary>
        /// <returns>The supported detail level and cap.</returns>
        public AppDiagnosticOptions Normalize() => new(
            Enum.IsDefined(DetailLevel) ? DetailLevel : Default.DetailLevel,
            SupportedSizesMiB.Contains(MaximumSizeMiB) ? MaximumSizeMiB : Default.MaximumSizeMiB);
    }
}
