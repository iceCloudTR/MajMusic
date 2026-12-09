#nullable enable

using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MajMusic.Core.Models;
using MajMusic.Presentation.Theme;
using MajMusic.Presentation.ViewModels;
using global::MajMusicView;
using TKCode.Arc.Motion;

namespace MajMusic.Presentation.Views
{
    /// <summary>Displays a native chart on the existing practice stage and transport clock.</summary>
    internal sealed class NativeChartSurface : Decorator, IPracticeDisc
    {
        private static readonly MotionSpec VideoReveal = MotionSpec.Tween(TimeSpan.FromMilliseconds(200), MusicMotion.InOut);
        private readonly MainViewModel _owner;
        private readonly MajMusicPlayfield _playfield = new();
        private readonly TextBlock _videoLoading = new()
        {
            Text = "正在加载背景 PV…",
            FontSize = 12,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 8),
            IsVisible = false
        };
        private readonly DispatcherTimer _videoLoadingDelay = new() { Interval = TimeSpan.FromMilliseconds(750) };
        private readonly Action _applyUpdates;
        private readonly Action _applyDeferredVideo;
        private int _pendingUpdates;
        private int _attached;
        private int _deferredVideoQueued;
        private int _videoSequence;
        private int _appliedVideoSequence;
        private bool _followVideoClock;
        private double _lastVideoClockSeconds = double.NaN;
        private bool _skinSettled;
        private ChartSkinPreset? _skinPreset;
        private CancellationTokenSource? _skinLoad;
        private (bool Enabled, double Expansion)? _drawerVideo;
        private MotionValue<double>? _videoFade;
        private bool _hadVideo;
        private IImage? _videoFrame;
        private double _videoOpacity;
        private double _exitOpacity;

        internal NativeChartSurface(MainViewModel owner, MajMusicPreviewSession session)
        {
            _owner = owner;
            Session = session;
            _applyUpdates = ApplyUpdates;
            _applyDeferredVideo = ApplyDeferredVideo;
            Child = new Grid { Children = { _playfield, _videoLoading } };
            SetVideoOpacity(0);
            _videoLoadingDelay.Tick += (_, _) =>
            {
                _videoLoadingDelay.Stop();
                _videoLoading.IsVisible = WaitingForVideo;
            };
            IsHitTestVisible = false;
        }

        internal MajMusicPreviewSession Session { get; }

        public void SetAperture(double fraction) => _playfield.SetAperture(fraction);

        internal void SetDrawerVideo(bool enabled, double expansion)
        {
            if (_drawerVideo == (enabled, expansion))
            {
                return;
            }
            if (!enabled && _drawerVideo is { Enabled: true })
            {
                _exitOpacity = _videoOpacity;
                _videoFade?.Stop();
            }
            _drawerVideo = (enabled, expansion);
            _playfield.EnablePausedNoteFrames(enabled);
            UpdateVideoBackground();
            UpdateVideoLoading();
        }

        /// <summary>Applies the new shell's policy to the background already on screen.</summary>
        /// <param name="video">The expanded drawer's video state, or null for the desktop layout.</param>
        internal void RestoreDrawerVideo((bool Enabled, double Expansion)? video)
        {
            _drawerVideo = video;
            _playfield.EnablePausedNoteFrames(video?.Enabled ?? true);
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            Volatile.Write(ref _attached, 1);
            Session.VisualChanged += OnVisualChanged;
            Session.VideoFrameChanged += OnVideoFrameChanged;
            _owner.TimelineCursor.PropertyChanged += OnClockChanged;
            _owner.PropertyChanged += OnOwnerChanged;
            ApplySkin();
            ApplyVisual();
            UpdateVideoBackground();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            Volatile.Write(ref _attached, 0);
            Volatile.Write(ref _followVideoClock, false);
            _lastVideoClockSeconds = double.NaN;
            Session.VisualChanged -= OnVisualChanged;
            Session.VideoFrameChanged -= OnVideoFrameChanged;
            _owner.TimelineCursor.PropertyChanged -= OnClockChanged;
            _owner.PropertyChanged -= OnOwnerChanged;
            if (_skinLoad is { } loadingSkin)
            {
                _skinPreset = null;
                _skinLoad = null;
                loadingSkin.Cancel();
            }
            _videoFade?.Dispose();
            _videoFade = null;
            _exitOpacity = 0;
            _videoLoadingDelay.Stop();
            _videoLoading.IsVisible = false;
            if (!_owner.IsChangingResponsiveShell)
            {
                _skinPreset = null;
                _skinSettled = false;
                _hadVideo = false;
                Volatile.Write(ref _videoFrame, null);
                _playfield.SetVideoFrame(null);
                SetVideoOpacity(0);
                _playfield.SetChart(null);
                _playfield.SetSkin(null);
            }
            base.OnDetachedFromVisualTree(e);
        }

        private void OnVisualChanged(object? sender, EventArgs e) => QueueUpdate(SurfaceUpdate.Scene);

        private void OnVideoFrameChanged(object? sender, EventArgs e)
        {
            if (OperatingSystem.IsAndroid() && Volatile.Read(ref _attached) != 0 && Volatile.Read(ref _followVideoClock)
                && Volatile.Read(ref _videoFrame) is { } displayed && ReferenceEquals(displayed, Session.VideoFrame))
            {
                // The running playfield reads the updated bitmap on its next clock frame.
                // Keep a background update in case the clock stops before redrawing the surface.
                Interlocked.Increment(ref _videoSequence);
                if (Interlocked.Exchange(ref _deferredVideoQueued, 1) == 0)
                {
                    Dispatcher.UIThread.Post(_applyDeferredVideo, DispatcherPriority.Background);
                }
                return;
            }
            QueueUpdate(SurfaceUpdate.Video);
        }

        private void ApplyDeferredVideo()
        {
            Volatile.Write(ref _deferredVideoQueued, 0);
            if (Volatile.Read(ref _attached) != 0 && _appliedVideoSequence != Volatile.Read(ref _videoSequence))
            {
                ApplyVideoFrame();
            }
        }

        private void QueueUpdate(SurfaceUpdate update)
        {
            if (Volatile.Read(ref _attached) != 0 && Interlocked.Or(ref _pendingUpdates, (int)update) == 0)
            {
                Dispatcher.UIThread.Post(_applyUpdates, DispatcherPriority.Render);
            }
        }

        private void ApplyUpdates()
        {
            var pending = (SurfaceUpdate)Interlocked.Exchange(ref _pendingUpdates, 0);
            if (Volatile.Read(ref _attached) == 0)
            {
                return;
            }
            if ((pending & SurfaceUpdate.Scene) != 0)
            {
                ApplyVisual();
            }
            else
            {
                ApplyVideoFrame();
            }
        }

        private void ApplyVisual()
        {
            if (_skinSettled)
            {
                Session.ApplyChartTo(_playfield);
            }
            _playfield.SetCover(Session.Cover);
            ApplyVideoFrame();
            UpdateVideoLoading();
            ApplyClock();
        }

        private void ApplyVideoFrame()
        {
            _appliedVideoSequence = Volatile.Read(ref _videoSequence);
            var frame = Session.VideoFrame;
            var previous = _videoFrame;
            _playfield.SetVideoFrame(frame);
            if (!ReferenceEquals(previous, frame))
            {
                Volatile.Write(ref _videoFrame, frame);
                _hadVideo |= frame is not null;
                if ((previous is null) != (frame is null))
                {
                    UpdateVideoBackground();
                }
            }
        }

        private bool WaitingForVideo => _drawerVideo is { Enabled: true } && _owner.ShowPreviewVideo && Session.IsResolvingVideo;

        private void UpdateVideoLoading()
        {
            if (!WaitingForVideo)
            {
                _videoLoadingDelay.Stop();
                _videoLoading.IsVisible = false;
            }
            else if (!_videoLoading.IsVisible && !_videoLoadingDelay.IsEnabled)
            {
                _videoLoadingDelay.Start();
            }
        }

        private void UpdateVideoBackground()
        {
            if (_drawerVideo is { Enabled: false } video)
            {
                // On the way down the last PV frame fades with the drawer itself.
                SetVideoOpacity(_exitOpacity * Math.Clamp((video.Expansion - .5) * 2, 0, 1));
                return;
            }

            if (_videoFrame is null || !_owner.ShowPreviewVideo)
            {
                _videoFade?.Stop();
                SetVideoOpacity(0);
                return;
            }
            if (Volatile.Read(ref _attached) == 0)
            {
                return;
            }
            if (_videoOpacity >= 1 || ArcMotion.GetEffectiveLevel(this) == ArcMotionLevel.Off)
            {
                _videoFade?.Stop();
                SetVideoOpacity(1);
                return;
            }
            if (_videoFade is null)
            {
                _videoFade = new MotionValue<double>(this, _videoOpacity, MotionVectors.Double);
                _videoFade.Changed += SetVideoOpacity;
            }
            if (!_videoFade.IsAnimating)
            {
                _videoFade.Jump(_videoOpacity);
                _ = _videoFade.AnimateTo(1, VideoReveal);
            }
        }

        private void SetVideoOpacity(double opacity)
        {
            _videoOpacity = opacity;
            _playfield.SetBackgroundVisibility(opacity,
                showCover: _drawerVideo is null || (_drawerVideo is { Enabled: true } && !_hadVideo));
        }

        private void OnClockChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (ReferenceEquals(Session, _owner.NativeChartPreview))
            {
                ApplyClock();
            }
        }

        private void OnOwnerChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.ShowPreviewVideo))
            {
                UpdateVideoBackground();
                UpdateVideoLoading();
            }
            if (e.PropertyName == nameof(MainViewModel.ChartOptions))
            {
                ApplySkin();
            }
            if (e.PropertyName is nameof(MainViewModel.ChartOptions) or nameof(MainViewModel.IsSongChartPreviewSelected)
                or nameof(MainViewModel.MajViewAddress) || e.PropertyName == nameof(MainViewModel.PositionSeconds)
                && ReferenceEquals(Session, _owner.NativeChartPreview))
            {
                ApplyClock();
            }
        }

        private void ApplySkin()
        {
            var preset = _owner.ChartOptions.Skin;
            if (_skinPreset == preset)
            {
                return;
            }
            _skinPreset = preset;
            _skinLoad?.Cancel();
            _skinLoad = new CancellationTokenSource();
            _ = LoadSkinAsync(preset, _skinLoad);
        }

        private async Task LoadSkinAsync(ChartSkinPreset preset, CancellationTokenSource load)
        {
            try
            {
                var skin = await _owner.GetChartSkinAsync(preset).WaitAsync(load.Token);
                if (_skinLoad == load)
                {
                    _playfield.SetSkin(skin);
                }
            }
            catch (OperationCanceledException) when (load.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                if (_skinLoad == load)
                {
                    _owner.ReportError(exception);
                }
            }
            finally
            {
                if (_skinLoad == load)
                {
                    _skinLoad = null;
                    if (!_skinSettled)
                    {
                        _skinSettled = true;
                        ApplyVisual();
                    }
                }
                load.Dispose();
            }
        }

        private void ApplyClock()
        {
            if (!ReferenceEquals(Session, _owner.NativeChartPreview))
            {
                Volatile.Write(ref _followVideoClock, false);
                // A drawer preview is paused at its own initial seek while the regular song keeps playing.
                _playfield.SetPlaybackFrame(_owner.DrawerPreviewPosition, _owner.ChartOptions, 0, -1);
                return;
            }
            var (seekRevision, scrubbing, seeking) = _owner.ChartEffectTransport;
            var seconds = _owner.PositionSeconds;
            var followVideoClock = false;
            if (scrubbing)
            {
                _playfield.SetScrubFrame(seconds, _owner.ChartOptions);
            }
            else if (!_owner.IsSongChartPreviewSelected)
            {
                _playfield.SetFrame(seconds, _owner.ChartOptions);
            }
            else
            {
                var rate = 0d;
                if (!seeking && Session.TryGetLivePosition(seekRevision, out var liveSeconds, out rate))
                {
                    seconds = liveSeconds;
                }
                if (OperatingSystem.IsAndroid() && rate > 0 && _owner.TimelineCursor.NeedsFrame && IsEffectivelyVisible)
                {
                    if (seconds != _lastVideoClockSeconds)
                    {
                        _appliedVideoSequence = Volatile.Read(ref _videoSequence);
                    }
                    _lastVideoClockSeconds = seconds;
                    followVideoClock = true;
                }
                _playfield.SetPlaybackFrame(seconds, _owner.ChartOptions, rate, seekRevision);
            }
            Volatile.Write(ref _followVideoClock, followVideoClock);
        }

        [Flags]
        private enum SurfaceUpdate { Scene = 1, Video = 2 }
    }
}
