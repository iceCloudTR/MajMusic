#nullable enable

using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using MajMusic.Core.Models;
using MajMusic.Presentation.ViewModels;
using global::MajMusicView;

namespace MajMusic.Presentation.Views
{
    /// <summary>Displays a native chart on the existing practice stage and transport clock.</summary>
    internal sealed class NativeChartSurface : Decorator, IPracticeDisc
    {
        private readonly MainViewModel _owner;
        private readonly MajMusicPlayfield _playfield = new();
        private int _updatePending;
        private int _attached;
        private bool _skinSettled;
        private ChartSkinPreset? _skinPreset;
        private CancellationTokenSource? _skinLoad;

        internal NativeChartSurface(MainViewModel owner, MajMusicPreviewSession session)
        {
            _owner = owner;
            Session = session;
            Child = _playfield;
            IsHitTestVisible = false;
        }

        internal MajMusicPreviewSession Session { get; }

        public void SetAperture(double fraction) => _playfield.SetAperture(fraction);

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
            _playfield.SetVideoFrame(Session.VideoFrame);
            ApplyClock();
        }

        private void OnClockChanged(object? sender, PropertyChangedEventArgs e) => ApplyClock();

        private void OnOwnerChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.ChartOptions))
            {
                ApplySkin();
            }
            if (e.PropertyName is nameof(MainViewModel.ChartOptions) or nameof(MainViewModel.IsSongChartPreviewSelected)
                or nameof(MainViewModel.PositionSeconds) or nameof(MainViewModel.MajViewAddress))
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
                _playfield.SetPlaybackFrame(seconds, _owner.ChartOptions, rate, seekRevision);
            }
        }
    }
}
