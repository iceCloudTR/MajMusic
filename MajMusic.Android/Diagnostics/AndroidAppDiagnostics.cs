#nullable enable

using System.Globalization;
using MajMusic.Android.Storage;
using MajMusic.Presentation.Diagnostics;
using global::Android.Content;
using global::Android.OS;
using global::Android.Runtime;

namespace MajMusic.Android.Diagnostics;

/// <summary>Collects sanitized events and crash records in application-private storage.</summary>
internal sealed class AndroidAppDiagnostics : IAppDiagnostics
{
    private const int BytesPerMiB = 1024 * 1024;
    private const string DetailKey = "detail";
    private const string SizeKey = "maximumSizeMiB";
    private readonly Context _context;
    private readonly ISharedPreferences? _preferences;
    private readonly Lock _optionsGate = new();
    private readonly DiagnosticJournal _journal;
    private readonly string? _crashPath;
    private readonly string _device;
    private AppDiagnosticOptions _options;

    internal AndroidAppDiagnostics(Context context)
    {
        _context = context;
        _preferences = context.GetSharedPreferences("MajMusic.Diagnostics", FileCreationMode.Private);
        var defaults = AppDiagnosticOptions.Default;
        _options = new AppDiagnosticOptions(
            (DiagnosticDetailLevel)(_preferences?.GetInt(DetailKey, (int)defaults.DetailLevel) ?? (int)defaults.DetailLevel),
            _preferences?.GetInt(SizeKey, defaults.MaximumSizeMiB) ?? defaults.MaximumSizeMiB).Normalize();
        using var directory = context.FilesDir;
        var filesPath = directory?.AbsolutePath;
        _crashPath = filesPath is not null ? Path.Combine(filesPath, "last-crash.log") : null;
        _journal = new(filesPath is not null ? Path.Combine(filesPath, "Diagnostics") : null,
            _options.MaximumSizeMiB * BytesPerMiB);
        _device = $"MajMusic {typeof(AndroidAppDiagnostics).Assembly.GetName().Version} | Avalonia {typeof(Avalonia.Application).Assembly.GetName().Version}\n"
            + $"Android {Build.VERSION.Release} (API {(int)Build.VERSION.SdkInt}) | {Build.Manufacturer} {Build.Model}\n"
            + $"ABI {string.Join(", ", Build.SupportedAbis ?? [])} | locale {CultureInfo.CurrentUICulture.Name}";
        _journal.Record($"Session started\n{_device}");
        AndroidEnvironment.UnhandledExceptionRaiser += OnAndroidException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
    }

    /// <inheritdoc />
    public AppDiagnosticOptions Options
    {
        get
        {
            lock (_optionsGate)
            {
                return _options;
            }
        }
    }

    /// <inheritdoc />
    public void Configure(AppDiagnosticOptions options)
    {
        options = options.Normalize();
        lock (_optionsGate)
        {
            if (options == _options)
            {
                return;
            }

            using var edit = _preferences?.Edit();
            edit?.PutInt(DetailKey, (int)options.DetailLevel);
            edit?.PutInt(SizeKey, options.MaximumSizeMiB);
            edit?.Apply();
            if (options.MaximumSizeMiB != _options.MaximumSizeMiB)
            {
                _journal.SetMaximumBytes(options.MaximumSizeMiB * BytesPerMiB);
            }
            _options = options;
            _journal.Record(FormattableString.Invariant(
                $"Diagnostics configured detail={options.DetailLevel} maximumSizeMiB={options.MaximumSizeMiB}"));
        }
    }

    public void RecordFailure(Exception exception) => _journal.RecordFailure("Application error", exception,
        includeStack: Options.DetailLevel == DiagnosticDetailLevel.Verbose);

    public void RecordEvent(DiagnosticArea area, DiagnosticAction action, DiagnosticResult result, int? statusCode = null,
        long? elapsedMilliseconds = null, int? value = null)
    {
        if (!DiagnosticJournal.ShouldRecord(Options.DetailLevel, area, result))
        {
            return;
        }
        var fields = FormattableString.Invariant($"{area}.{action} {result}");
        if (statusCode is { } code)
        {
            fields += FormattableString.Invariant($" status={code}");
        }
        if (elapsedMilliseconds is { } duration)
        {
            fields += FormattableString.Invariant($" elapsedMs={duration}");
        }
        if (value is { } number)
        {
            fields += FormattableString.Invariant($" value={number}");
        }
        _journal.Record(fields);
    }

    public async Task ShareAsync(CancellationToken cancellationToken)
    {
        // Collect actual glyphs on the Avalonia UI thread where the font manager is initialized.
        string fonts;
        try
        {
            fonts = AndroidTypography.DescribeCoverage();
            _journal.Record($"Font coverage\n{fonts}");
        }
        catch (Exception exception)
        {
            _journal.RecordFailure("Font probe", exception);
            fonts = "Font probe failed.";
        }
        var history = _journal.SnapshotAsync(cancellationToken);
        var previousCrash = await Task.Run(ReadLastCrash, cancellationToken);
        var options = Options;
        var text = $"{_device}\nLog detail {options.DetailLevel} | history limit {options.MaximumSizeMiB} MiB\n\n"
            + $"Font coverage\n{fonts}\n\nRecent history (UTC)\n{await history}";
        if (!string.IsNullOrEmpty(previousCrash))
        {
            text += $"\n\nLast crash (UTC)\n{previousCrash}";
        }
        await AndroidDiagnosticShare.ShareAsync(_context, text + "\n", cancellationToken);
    }

    private void OnAndroidException(object? sender, RaiseThrowableEventArgs args)
    {
        if (args.Exception is { } exception)
        {
            RecordCrash("Android runtime exception", exception);
        }
    }

    private void OnUnhandledException(object sender, UnhandledExceptionEventArgs args)
    {
        if (args.ExceptionObject is Exception exception)
        {
            RecordCrash("Unhandled exception", exception);
        }
    }

    private void RecordCrash(string category, Exception exception)
    {
        _journal.RecordFailure(category, exception);
        if (_crashPath is null)
        {
            return;
        }
        try
        {
            File.WriteAllText(_crashPath, $"{_device}\n{_journal.Snapshot()}");
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // A log write failure must not replace the original crash.
        }
    }

    private string? ReadLastCrash()
    {
        if (_crashPath is null || !File.Exists(_crashPath))
        {
            return null;
        }
        try
        {
            return File.ReadAllText(_crashPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _journal.RecordFailure("Read last crash", exception);
            return null;
        }
    }
}
