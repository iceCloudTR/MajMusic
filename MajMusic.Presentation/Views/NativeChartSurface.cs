#nullable enable

using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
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
        private int _updatePending;
        private int _attached;
        private bool _skinSettled;
        private ChartSkinPreset? _skinPreset;
        private CancellationTokenSource? _skinLoad;
        private (bool Enabled, double Expansion)? _drawerVideo;
        private MotionValue<double>? _videoFade;
        private bool _hadVideo;
        private double _exitOpacity;

        internal NativeChartSurface(MainViewModel owner, MajMusicPreviewSession session)
        {
            _owner = owner;
            Session = session;
            Child = _playfield;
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
            if (!enabled && _drawerVideo is { Enabled: true } && _videoFade is { } fade)
            {
                _exitOpacity = fade.Value;
                fade.Stop();
            }
            _drawerVideo = (enabled, expansion);
            _playfield.EnablePausedNoteFrames(enabled);
            UpdateDrawerBackground();
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            Volatile.Write(ref _attached, 1);
            Session.VisualChanged += OnVisualChanged;
            _owner.TimelineCursor.PropertyChanged += OnClockChanged;
            _owner.PropertyChanged += OnOwnerChanged;
            ApplySkin();
            ApplyVisual();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            Volatile.Write(ref _attached, 0);
            Session.VisualChanged -= OnVisualChanged;
            _owner.TimelineCursor.PropertyChanged -= OnClockChanged;
            _owner.PropertyChanged -= OnOwnerChanged;
            _skinPreset = null;
            _skinLoad?.Cancel();
            _skinLoad = null;
            _skinSettled = false;
            _videoFade?.Dispose();
            _videoFade = null;
            _exitOpacity = 0;
            _hadVideo = false;
            _playfield.SetVideoFrame(null);
            _playfield.SetChart(null);
            _playfield.SetSkin(null);
            base.OnDetachedFromVisualTree(e);
        }

        private void OnVisualChanged(object? sender, EventArgs e)
        {
            if (Volatile.Read(ref _attached) != 0 && Interlocked.Exchange(ref _updatePending, 1) == 0)
            {
                Dispatcher.UIThread.Post(ApplyVisual, DispatcherPriority.Render);
            }
        }

        private void ApplyVisual()
        {
            Volatile.Write(ref _updatePending, 0);
            if (Volatile.Read(ref _attached) == 0)
            {
                return;
            }
            if (_skinSettled)
            {
                Session.ApplyChartTo(_playfield);
            }
            _playfield.SetCover(Session.Cover);
            var frame = Session.VideoFrame;
            _playfield.SetVideoFrame(frame);
            if (_drawerVideo is not null)
            {
                _hadVideo |= frame is not null;
                UpdateDrawerBackground();
            }
            ApplyClock();
        }

        private void UpdateDrawerBackground()
        {
            if (_drawerVideo is not { } video)
            {
                return;
            }
            if (!video.Enabled)
            {
                // On the way down the last PV frame fades with the drawer itself.
                var opacity = _exitOpacity * Math.Clamp((video.Expansion - .5) * 2, 0, 1);
                _videoFade?.Jump(opacity);
                _playfield.SetBackgroundVisibility(opacity, showCover: false);
                return;
            }

            if (Session.VideoFrame is null || !_owner.ShowPreviewVideo)
            {
                _videoFade?.Jump(0);
                _playfield.SetBackgroundVisibility(0, showCover: !_hadVideo);
                return;
            }
            if (_videoFade is null)
            {
                _videoFade = new MotionValue<double>(this, 0, MotionVectors.Double);
                _videoFade.Changed += opacity => _playfield.SetBackgroundVisibility(opacity, showCover: false);
            }
            if (!_videoFade.IsAnimating && _videoFade.Value < 1)
            {
                if (ArcMotion.GetEffectiveLevel(this) == ArcMotionLevel.Off)
                {
                    _videoFade.Jump(1);
                }
                else
                {
                    _ = _videoFade.AnimateTo(1, VideoReveal);
                }
            }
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
                UpdateDrawerBackground();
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
                // A drawer preview is paused at its own initial seek while the regular song keeps playing.
                _playfield.SetPlaybackFrame(_owner.DrawerPreviewPosition, _owner.ChartOptions, 0, -1);
                return;
            }
            var (rate, seekRevision, scrubbing) = _owner.ChartEffectTransport;
            var seconds = _owner.TimelineCursor.Seconds;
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
                if (rate > 0 && Session.TryGetLivePosition(seekRevision, out var liveSeconds))
                {
                    seconds = liveSeconds;
                }
                _playfield.SetPlaybackFrame(seconds, _owner.ChartOptions, rate, seekRevision);
            }
        }
    }
}
