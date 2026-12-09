#nullable enable

using global::Android.App;
using global::Android.Content;
using global::Android.OS;
using global::Android.Provider;
using global::Android.Util;

namespace MajMusic.Android;

/// <summary>Requests high refresh for the foreground chart and restores the window's normal preference on pause.</summary>
internal sealed class ChartDisplayRefresh(Activity activity)
{
    private (int ModeId, float Rate)? _previous;

    /// <summary>Updates the refresh request on the main thread when chart playback or window focus changes.</summary>
    /// <param name="active">Whether the focused activity is playing a chart.</param>
    internal void Update(bool active)
    {
        if (!active)
        {
            Restore();
            return;
        }
        if (_previous is not null || activity.Window is not { Attributes: { } attributes } window
            || window.DecorView?.Display is not { } display || display.GetMode() is not { } current
            || activity.GetSystemService(Context.PowerService) is PowerManager { IsPowerSaveMode: true })
        {
            return;
        }

        var xiaomi = IsXiaomi(Build.Manufacturer);
        var limit = ReadLimit(activity.ContentResolver, "peak_refresh_rate");
        if (xiaomi)
        {
            limit = Math.Min(limit, ReadLimit(activity.ContentResolver, "user_refresh_rate"));
        }
        var preferred = display.GetSupportedModes()
            ?.Where(mode => mode.PhysicalWidth == current.PhysicalWidth && mode.PhysicalHeight == current.PhysicalHeight
                && mode.RefreshRate > 60.5f && mode.RefreshRate <= limit + .1f)
            .MaxBy(mode => mode.RefreshRate);
        if (preferred is null)
        {
            return;
        }

        _previous = (attributes.PreferredDisplayModeId, attributes.PreferredRefreshRate);
        attributes.PreferredDisplayModeId = preferred.ModeId;
        attributes.PreferredRefreshRate = preferred.RefreshRate;
        window.Attributes = attributes;
        // PowerKeeper may keep the display at 60 Hz even when the window requests a faster mode.
        if (xiaomi)
        {
            RequestPowerKeeperRate((int)Math.Round(preferred.RefreshRate));
        }
    }

    private void Restore()
    {
        if (_previous is { } previous && activity.Window is { Attributes: { } attributes } window)
        {
            attributes.PreferredDisplayModeId = previous.ModeId;
            attributes.PreferredRefreshRate = previous.Rate;
            window.Attributes = attributes;
        }
        _previous = null;
    }

    private void RequestPowerKeeperRate(int rate)
    {
        try
        {
            using var request = new Intent("com.xiaomi.joyose.OVERRIDE_GAME_FRESHRATE");
            request.SetPackage("com.miui.powerkeeper");
            request.PutExtra("override_pkg_name", activity.PackageName);
            request.PutExtra("override_freshrate", rate);
            activity.SendBroadcast(request);
        }
        catch (Java.Lang.SecurityException exception)
        {
            Log.Warn(nameof(ChartDisplayRefresh), exception.GetType().Name);
        }
    }

    private static float ReadLimit(ContentResolver? resolver, string setting)
    {
        try
        {
            var limit = Settings.System.GetFloat(resolver, setting, 0);
            return limit > 0 ? limit : float.PositiveInfinity;
        }
        catch (Java.Lang.SecurityException)
        {
            return float.PositiveInfinity;
        }
    }

    private static bool IsXiaomi(string? manufacturer) =>
        string.Equals(manufacturer, "Xiaomi", StringComparison.OrdinalIgnoreCase)
        || string.Equals(manufacturer, "Redmi", StringComparison.OrdinalIgnoreCase)
        || string.Equals(manufacturer, "POCO", StringComparison.OrdinalIgnoreCase);
}
