#nullable enable

using MajMusic.Core.Abstractions;
using MajMusic.Core.Models;
using MajMusic.Presentation.Diagnostics;

namespace MajMusic.Presentation.ViewModels
{
    /// <summary>Projects immediate visual preferences and coalesces their narrow local writes.</summary>
    public sealed partial class MainViewModel
    {
        private readonly object _appearanceGate = new();
        private AppearancePreference _themePreference = AppearancePreference.Dark;
        private SurfaceStyle _materialPreference = AppSettings.DefaultMaterial;
        private AppearancePreference? _queuedTheme;
        private SurfaceStyle? _queuedMaterial;
        private bool _appearanceInitialized;
        private bool _appearanceWorkerRunning;
        private long _appearanceWorkerId;
        private Task _appearanceSettingsUpdate = Task.CompletedTask;

        /// <summary>Gets the theme choices displayed by both platform presentations.</summary>
        public IReadOnlyList<AppearanceOption> AppearanceOptions { get; } =
        [
            new(AppearancePreference.Dark, "深色"),
            new(AppearancePreference.Light, "浅色"),
            new(AppearancePreference.System, "跟随系统")
        ];

        /// <summary>Gets or sets the immediate light, dark or system preference.</summary>
        public AppearancePreference ThemePreference
        {
            get => _themePreference;
            set
            {
                if (Volatile.Read(ref _isDisposing) || _themePreference == value)
                {
                    return;
                }
                if (!Enum.IsDefined(value))
                {
                    throw new ArgumentOutOfRangeException(nameof(value));
                }
                lock (_appearanceGate)
                {
                    _queuedTheme = value;
                }
                _settings = _settings with { Appearance = value };
                SetField(ref _themePreference, value);
                RecordDiagnostic(DiagnosticArea.Settings, DiagnosticAction.ChangeAppearance, DiagnosticResult.Changed, value: (int)value);
                OnPropertyChanged(nameof(SelectedAppearanceOption));
                StartAppearanceSave();
            }
        }

        /// <summary>Gets or sets the material independently of the saved appearance preference.</summary>
        public SurfaceStyle MaterialPreference
        {
            get => _materialPreference;
            set
            {
                if (Volatile.Read(ref _isDisposing) || _materialPreference == value)
                {
                    return;
                }
                if (!Enum.IsDefined(value))
                {
                    throw new ArgumentOutOfRangeException(nameof(value));
                }
                lock (_appearanceGate)
                {
                    _queuedMaterial = value;
                }
                _settings = _settings with { Material = value };
                SetField(ref _materialPreference, value);
                RecordDiagnostic(DiagnosticArea.Settings, DiagnosticAction.ChangeMaterial, DiagnosticResult.Changed, value: (int)value);
                OnPropertyChanged(nameof(CanChooseAppearance));
                OnPropertyChanged(nameof(SelectedAppearanceOption));
                StartAppearanceSave();
            }
        }

        /// <summary>Gets whether the active material offers an independent appearance choice.</summary>
        public bool CanChooseAppearance => MaterialPreference != SurfaceStyle.Maji;

        /// <summary>Gets or selects the shown appearance, which is fixed to light for MAJI.</summary>
        public AppearanceOption? SelectedAppearanceOption
        {
            get
            {
                var appearance = CanChooseAppearance ? ThemePreference : AppearancePreference.Light;
                return AppearanceOptions.First(option => option.Value == appearance);
            }
            set
            {
                if (CanChooseAppearance && value is not null)
                {
                    ThemePreference = value.Value;
                }
            }
        }

        /// <summary>Gets completion of the most recently coalesced save.</summary>
        public Task AppearanceSettingsUpdate => Volatile.Read(ref _appearanceSettingsUpdate);
        internal bool IsAppearanceInitialized => _appearanceInitialized || _queuedTheme.HasValue;
        internal bool IsMaterialInitialized => _appearanceInitialized || _queuedMaterial.HasValue;

        private async Task PrepareAppearanceSettingsAsync()
        {
            await AppearanceSettingsUpdate;
            _appearanceInitialized = false;
        }

        /// <summary>Restores both axes independently so an early edit to one does not discard the other.</summary>
        private void RestoreAppearanceSettings(AppSettings loaded)
        {
            _themePreference = _queuedTheme ?? loaded.Appearance;
            _materialPreference = _queuedMaterial ?? loaded.Material;
            _settings = _settings with { Appearance = _themePreference, Material = _materialPreference };
            _appearanceInitialized = true;
            OnPropertyChanged(nameof(ThemePreference));
            OnPropertyChanged(nameof(CanChooseAppearance));
            OnPropertyChanged(nameof(SelectedAppearanceOption));
            OnPropertyChanged(nameof(MaterialPreference));
            StartAppearanceSave();
        }

        private void StartAppearanceSave()
        {
            long workerId;
            lock (_appearanceGate)
            {
                if (!_appearanceInitialized || _appearanceWorkerRunning || (!_queuedTheme.HasValue && !_queuedMaterial.HasValue))
                {
                    return;
                }
                _appearanceWorkerRunning = true;
                workerId = ++_appearanceWorkerId;
            }
            Volatile.Write(ref _appearanceSettingsUpdate, RunTrackedAsync(() => SaveAppearanceSettingsAsync(workerId)));
        }

        /// <summary>Drains edits in batches, including the last authorized write on shutdown.</summary>
        private async Task SaveAppearanceSettingsAsync(long workerId)
        {
            await Task.Yield();
            try
            {
                while (true)
                {
                    AppearancePreference? appearance;
                    SurfaceStyle? material;
                    lock (_appearanceGate)
                    {
                        appearance = _queuedTheme;
                        material = _queuedMaterial;
                        if (!appearance.HasValue && !material.HasValue)
                        {
                            _appearanceWorkerRunning = false;
                            return;
                        }
                        _queuedTheme = null;
                        _queuedMaterial = null;
                    }
                    if (_workspace is IAppearancePreferencesWorkspace preferences)
                    {
                        await preferences.UpdateVisualPreferencesAsync(appearance, material, CancellationToken.None);
                    }
                    else
                    {
                        var current = await _workspace.LoadSettingsAsync(CancellationToken.None);
                        await _workspace.SaveSettingsAsync(current with
                        {
                            Appearance = appearance ?? current.Appearance,
                            Material = material ?? current.Material
                        }, CancellationToken.None);
                    }
                }
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
            finally
            {
                lock (_appearanceGate)
                {
                    if (_appearanceWorkerId == workerId)
                    {
                        _appearanceWorkerRunning = false;
                    }
                }
            }
        }
    }

    /// <summary>Labels a toolkit-independent appearance choice.</summary>
    /// <param name="Value">The persisted appearance preference.</param>
    /// <param name="Name">The visible choice label.</param>
    public sealed record AppearanceOption(AppearancePreference Value, string Name);
}
