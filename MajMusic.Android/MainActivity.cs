#nullable enable

using Avalonia.Android;
using MajMusic.Presentation.Diagnostics;
using System.ComponentModel;
using MajMusic.Presentation.ViewModels;
using global::Android.App;
using global::Android.Content.PM;
using global::Android.OS;
using MajMusic.Android.Storage;

namespace MajMusic.Android
{
    /// <summary>Hosts the responsive music interface without owning or stopping background playback.</summary>
    [Activity(Name = "com.icecloud.majmusic.MainActivity", Label = "MajMusic",
        Theme = "@style/MajMusicTheme", MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTop,
        ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.SmallestScreenSize
            | ConfigChanges.ScreenLayout | ConfigChanges.UiMode | ConfigChanges.Density)]
    public sealed class MainActivity : AvaloniaMainActivity
    {
        private MainViewModel? _player;
        private ScreenOrientation? _beforePractice;
        private ChartDisplayRefresh? _chartDisplayRefresh;
        private bool _resumed;

        private void OnPracticeChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(MainViewModel.IsChartFullscreen)) ApplyPracticeOrientation();
            if (args.PropertyName is nameof(MainViewModel.IsPlaying) or nameof(MainViewModel.IsSongChartPreviewSelected))
            {
                RunOnUiThread(UpdateChartRefresh);
            }
        }

        private void UpdateChartRefresh()
        {
            var active = _resumed && HasWindowFocus && _player is { IsSongChartPreviewSelected: true, IsPlaying: true };
            if (active)
            {
                _chartDisplayRefresh ??= new ChartDisplayRefresh(this);
            }
            _chartDisplayRefresh?.Update(active);
        }

        /// <inheritdoc />
        public override void OnWindowFocusChanged(bool hasFocus)
        {
            base.OnWindowFocusChanged(hasFocus);
            UpdateChartRefresh();
        }

        private void ApplyPracticeOrientation()
        {
            if (_player?.IsChartFullscreen == true && _beforePractice is null)
            {
                _beforePractice = RequestedOrientation;
                RequestedOrientation = ScreenOrientation.FullSensor;
            }
            else if (_player?.IsChartFullscreen != true && _beforePractice is { } orientation)
            {
                _beforePractice = null;
                RequestedOrientation = orientation;
            }
        }

        /// <summary>Restores the native host and asks for media-notification visibility on supported devices.</summary>
        /// <param name="savedInstanceState">The previous Android activity state, when available.</param>
        protected override void OnCreate(Bundle? savedInstanceState)
        {
            base.OnCreate(savedInstanceState);
            if (OperatingSystem.IsAndroidVersionAtLeast(33)
                && CheckSelfPermission(global::Android.Manifest.Permission.PostNotifications) != Permission.Granted)
            {
                RequestPermissions([global::Android.Manifest.Permission.PostNotifications], 1001);
            }
        }

        /// <summary>Continues only an explicitly requested storage operation after returning from system settings.</summary>
        protected override void OnResume()
        {
            base.OnResume();
            _resumed = true;
            var application = Avalonia.Application.Current as MobileApplication;
            application?.Diagnostics?.RecordEvent(DiagnosticArea.Application, DiagnosticAction.Foreground, DiagnosticResult.Changed);
            if (_player is null && application?.Player is { } player)
            {
                _player = player;
                player.PropertyChanged += OnPracticeChanged;
                ApplyPracticeOrientation();
            }
            UpdateChartRefresh();
            AndroidStorageAccess.Instance.OnActivityResumed(this);
        }

        /// <summary>Records departure to the system storage page without starting another permission request.</summary>
        protected override void OnPause()
        {
            _resumed = false;
            UpdateChartRefresh();
            base.OnPause();
            AndroidStorageAccess.Instance.OnActivityPaused(this);
        }

        /// <summary>Stops foreground chart preview playback when this activity is no longer visible.</summary>
        protected override void OnStop()
        {
            var application = Avalonia.Application.Current as MobileApplication;
            application?.Diagnostics?.RecordEvent(DiagnosticArea.Application, DiagnosticAction.Background, DiagnosticResult.Changed);
            application?.Player?.PauseChart();
            base.OnStop();
        }

        /// <summary>Releases this native host while preserving pending work across configuration recreation.</summary>
        protected override void OnDestroy()
        {
            if (IsFinishing) _player?.CloseMajView();
            if (_player is not null) _player.PropertyChanged -= OnPracticeChanged;
            base.OnDestroy();
            AndroidStorageAccess.Instance.OnActivityDestroyed(this);
        }

        /// <summary>Forwards legacy storage grants after Avalonia handles its own permission results.</summary>
        /// <param name="requestCode">The native permission request identifier.</param>
        /// <param name="permissions">The requested Android permission names.</param>
        /// <param name="grantResults">The user's individual permission decisions.</param>
        public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
        {
            base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
            AndroidStorageAccess.Instance.OnLegacyPermissionsResult(requestCode);
        }
    }
}
