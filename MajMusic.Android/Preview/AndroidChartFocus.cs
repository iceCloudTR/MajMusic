#nullable enable

using Android.Content;
using Android.Media;

namespace MajMusic.Android.Preview;

/// <summary>Keeps chart practice focus separate from the queued music and its notification service.</summary>
internal sealed class AndroidChartFocus : Java.Lang.Object, AudioManager.IOnAudioFocusChangeListener
{
    private readonly AudioManager _manager;
    private readonly AudioFocusRequestClass? _request;
    private bool _requested;
    private readonly Lock _gate = new();
    public event Action? Lost;

    internal AndroidChartFocus(Context context)
    {
        _manager = (AudioManager)context.GetSystemService(Context.AudioService)!;
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            using var attributes = new AudioAttributes.Builder()!.SetUsage(AudioUsageKind.Media)!.SetContentType(AudioContentType.Music)!.Build()!;
            using var builder = new AudioFocusRequestClass.Builder(AudioFocus.GainTransient);
            _request = builder.SetAudioAttributes(attributes)!.SetOnAudioFocusChangeListener(this)!.Build();
        }
    }

    internal Task<bool> AcquireAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (!_requested)
            {
                _requested = (OperatingSystem.IsAndroidVersionAtLeast(26)
                    ? _manager.RequestAudioFocus(_request!)
                    : _manager.RequestAudioFocus(this, global::Android.Media.Stream.Music, AudioFocus.GainTransient)) == AudioFocusRequest.Granted;
            }
            return Task.FromResult(_requested);
        }
    }

    public void OnAudioFocusChange(AudioFocus focusChange)
    {
        if (focusChange is AudioFocus.Loss or AudioFocus.LossTransient or AudioFocus.LossTransientCanDuck)
        {
            Lost?.Invoke();
            Abandon();
        }
    }

    internal void Abandon()
    {
        lock (_gate)
        {
            if (!_requested) return;
            _requested = false;
            if (OperatingSystem.IsAndroidVersionAtLeast(26)) _manager.AbandonAudioFocusRequest(_request!);
            else _manager.AbandonAudioFocus(this);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Abandon();
            _request?.Dispose();
        }
        base.Dispose(disposing);
    }
}
