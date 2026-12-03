#nullable enable

using System.Diagnostics;
using Avalonia;

namespace MajMusic.Presentation.Views
{
    public sealed partial class XxlbCompanion
    {
        private XxlbRig? _rig;
        private XxlbPose? _pose;
        private CancellationTokenSource? _loading;
        private Action<TimeSpan>? _animationFrame;
        private long _origin;
        private double _lastFrame;
        private int _pendingReaction;

        private double AnimationSeconds => Stopwatch.GetElapsedTime(_origin).TotalSeconds;

        private async Task LoadModelAsync(CancellationTokenSource request)
        {
            try
            {
                var rig = await Task.Run(() => XxlbRig.Load(request.Token), request.Token);
                if (request.IsCancellationRequested || _host is not { } host)
                {
                    rig.Dispose();
                    return;
                }
                _rig = rig;
                var pose = _pose = new XxlbPose(rig);
                _origin = Stopwatch.GetTimestamp();
                _lastFrame = 0;
                if (_pendingReaction != 0)
                {
                    _pose.Play(_pendingReaction, 0);
                    _pendingReaction = 0;
                }
                _pose.Sample(0, Gaze);
                InvalidateVisual();
                // The callback identity belongs to this visible List session. Stale requests cannot restart it.
                void Advance(TimeSpan timestamp)
                {
                    if (_pose != pose)
                    {
                        return;
                    }
                    if (!IsEffectivelyVisible || !host.IsVisible || host is Avalonia.Controls.Window { WindowState: Avalonia.Controls.WindowState.Minimized })
                    {
                        Refresh();
                        return;
                    }
                    var now = AnimationSeconds;
                    var delta = _targetGaze - Gaze;
                    Gaze = delta.Length < .002 ? _targetGaze : Gaze + delta * (1 - Math.Exp(-18 * (now - _lastFrame)));
                    _lastFrame = now;
                    pose.Sample(now, Gaze);
                    InvalidateVisual();
                    host.RequestAnimationFrame(_animationFrame!);
                }
                _animationFrame = Advance;
                host.RequestAnimationFrame(_animationFrame!);
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
            {
                Trace.TraceWarning("XXLB motion: {0}", ex.Message);
            }
            finally
            {
                if (ReferenceEquals(_loading, request))
                {
                    _loading = null;
                }
                request.Dispose();
            }
        }

        private void ReleaseModel()
        {
            _animationFrame = null;
            _loading?.Cancel();
            _loading = null;
            _pendingReaction = 0;
            _pose = null;
            _rig?.Dispose();
            _rig = null;
        }

        private void StartReaction(int clip)
        {
            if (_clip == CompanionMode.List)
            {
                if (_pose is { } pose)
                {
                    pose.Play(clip, AnimationSeconds);
                }
                else
                {
                    _pendingReaction = clip;
                }
            }
        }
    }
}
