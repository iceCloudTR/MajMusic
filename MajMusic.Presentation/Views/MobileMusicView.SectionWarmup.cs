#nullable enable

using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace MajMusic.Presentation.Views
{
    public partial class MobileMusicView
    {
        private static readonly TimeSpan WarmupQuietInterval = TimeSpan.FromMilliseconds(650);
        private static readonly TimeSpan WarmupBatchInterval = TimeSpan.FromMilliseconds(32);
        private static readonly TimeSpan WarmupBatchBudget = TimeSpan.FromMilliseconds(4);
        private readonly DispatcherTimer _sectionWarmup = new(DispatcherPriority.Background);
        private readonly Queue<Visual> _sectionTemplateQueue = new();
        private int _nextSectionToWarm = 1;
        private Control? _warmingSection;
        private bool _preparingRequestedSection;
        private IPointer? _sectionWarmupPointer;
        private long _lastSectionWarmupInput;

        /// <summary>Holds optional Home work through a drawer settle and resumes only for the current motion.</summary>
        private async void UpdateDrawerHomeBrowseWarmup()
        {
            UpdateHomeBrowseWarmup();
            var settling = MobileTrackSheet.SheetUpdate;
            if (!settling.IsCompleted && await settling && _attached
                && ReferenceEquals(settling, MobileTrackSheet.SheetUpdate))
            {
                UpdateHomeBrowseWarmup();
            }
        }

        /// <summary>Defers first-visit layout until there has been no input for a short interval.</summary>
        private void InitializeSectionWarmup()
        {
            _sectionWarmup.Tick += WarmNextSection;
            AddHandler(PointerPressedEvent, OnSectionWarmupInput, RoutingStrategies.Tunnel, true);
            AddHandler(PointerReleasedEvent, OnSectionWarmupInput, RoutingStrategies.Tunnel, true);
            AddHandler(PointerCaptureLostEvent, OnSectionWarmupInput, RoutingStrategies.Direct, true);
            AddHandler(PointerMovedEvent, OnSectionWarmupInput, RoutingStrategies.Tunnel, true);
            AddHandler(PointerWheelChangedEvent, OnSectionWarmupInput, RoutingStrategies.Tunnel, true);
            AddHandler(KeyDownEvent, OnSectionWarmupInput, RoutingStrategies.Tunnel, true);
        }

        private void OnSectionWarmupInput(object? sender, RoutedEventArgs e)
        {
            if (_warmingSection is null && _nextSectionToWarm >= _sections.Length)
            {
                return;
            }
            if (e is PointerPressedEventArgs pressed)
            {
                _sectionWarmupPointer = pressed.Pointer;
            }
            else if ((e is PointerReleasedEventArgs released && ReferenceEquals(_sectionWarmupPointer, released.Pointer))
                || (e is PointerCaptureLostEventArgs lost && ReferenceEquals(_sectionWarmupPointer, lost.Pointer)))
            {
                _sectionWarmupPointer = null;
            }
            DelaySectionWarmup();
        }

        private void DelaySectionWarmup()
        {
            _lastSectionWarmupInput = Stopwatch.GetTimestamp();
            if (!_preparingRequestedSection && !_sectionWarmup.IsEnabled)
            {
                ScheduleSectionWarmup(WarmupQuietInterval);
            }
        }

        /// <summary>Lets the first page paint before doing any preparation for the other tabs.</summary>
        private void StartSectionWarmupAfterFirstFrame()
        {
            var request = _sectionPresentationRequest;
            TopLevel.GetTopLevel(this)?.RequestAnimationFrame(_ =>
            {
                if (_attached && request == _sectionPresentationRequest && !_sectionWarmup.IsEnabled)
                {
                    ScheduleSectionWarmup(WarmupBatchInterval);
                }
            });
        }

        private void ScheduleSectionWarmup(TimeSpan interval)
        {
            if (_attached && _owner is not null && (_warmingSection is not null || _nextSectionToWarm < _sections.Length))
            {
                _sectionWarmup.Interval = interval;
                _sectionWarmup.Start();
            }
        }

        private void ResetSectionWarmup()
        {
            _sectionWarmup.Stop();
            _lastSectionWarmupInput = 0;
            _nextSectionToWarm = 1;
            _sectionWarmupPointer = null;
            _preparingRequestedSection = false;
            _warmingSection = null;
            _sectionTemplateQueue.Clear();
        }

        /// <summary>Prepares one original page per idle slot without making it visible or changing selected controls.</summary>
        private void WarmNextSection(object? sender, EventArgs e)
        {
            _sectionWarmup.Stop();
            if (!_attached || _owner is not { } owner)
            {
                return;
            }
            var quietRemaining = WarmupQuietInterval - Stopwatch.GetElapsedTime(_lastSectionWarmupInput);
            if (quietRemaining > TimeSpan.Zero)
            {
                ScheduleSectionWarmup(quietRemaining);
                return;
            }
            if (_sectionWarmupPointer is not null || MobileTrackSheet.IsOpen || MobileTrackSheet.IsDragging
                || !MobileTrackSheet.SheetUpdate.IsCompleted || !MobileSectionHost.TransitionUpdate.IsCompleted
                || _homeBrowser is { ResidentTransitionUpdate.IsCompleted: false }
                || MobilePage.KeyboardInset > 0 || MobileSectionHost.Bounds is not { Width: > 0, Height: > 0 })
            {
                DelaySectionWarmup();
                return;
            }

            if (_warmingSection is { } warming && MobileSectionHost.IsPrepared(warming))
            {
                StopPreparingSection();
            }

            if (_warmingSection is null)
            {
                while (_nextSectionToWarm < _sections.Length && _sections[_nextSectionToWarm] is { } page
                    && MobileSectionHost.IsPrepared(page))
                {
                    _nextSectionToWarm++;
                }
                if (_nextSectionToWarm >= _sections.Length)
                {
                    return;
                }

                var section = GetOrBuildSection(owner, _nextSectionToWarm);
                MobileSectionHost.MountHidden(section);
                BeginSectionPreparation(section);
                ScheduleSectionWarmup(WarmupBatchInterval);
                return;
            }

            AdvanceSectionPreparation();
            ScheduleSectionWarmup(WarmupBatchInterval);
        }

        /// <summary>Advances the selected cold page on render boundaries without waiting for idle preparation.</summary>
        /// <param name="section">The original control already moving inside its reserved pane.</param>
        private void PrepareRequestedSection(Control section)
        {
            _sectionWarmup.Stop();
            _preparingRequestedSection = true;
            BeginSectionPreparation(section);
            QueueRequestedSectionBatch(section, _sectionPresentationRequest);
        }

        private void QueueRequestedSectionBatch(Control section, long request)
        {
            TopLevel.GetTopLevel(this)?.RequestAnimationFrame(_ => Dispatcher.UIThread.Post(() =>
            {
                if (!_attached || !_preparingRequestedSection || request != _sectionPresentationRequest
                    || !ReferenceEquals(section, MobileSectionHost.ActivePage))
                {
                    return;
                }
                AdvanceSectionPreparation();
                if (_preparingRequestedSection)
                {
                    QueueRequestedSectionBatch(section, request);
                }
                else
                {
                    DelaySectionWarmup();
                }
            }, DispatcherPriority.Background));
        }

        private void BeginSectionPreparation(Control section)
        {
            if (!ReferenceEquals(section, _warmingSection))
            {
                _sectionTemplateQueue.Clear();
                _sectionTemplateQueue.Enqueue(section);
                _warmingSection = section;
            }
        }

        private void AdvanceSectionPreparation()
        {
            if (_sectionTemplateQueue.Count != 0)
            {
                WarmSectionTemplates();
                return;
            }

            MobileSectionHost.CompletePreparation(_warmingSection!);
            StopPreparingSection();
        }

        private void StopPreparingSection()
        {
            _warmingSection = null;
            _sectionTemplateQueue.Clear();
            _preparingRequestedSection = false;
        }

        /// <summary>Yields between small batches instead of realizing an entire new page in one frame.</summary>
        private void WarmSectionTemplates()
        {
            var started = Stopwatch.GetTimestamp();
            while (_sectionTemplateQueue.TryDequeue(out var visual))
            {
                if (visual is Control control)
                {
                    control.ApplyTemplate();
                }
                foreach (var child in visual.GetVisualChildren())
                {
                    _sectionTemplateQueue.Enqueue(child);
                }
                if (Stopwatch.GetElapsedTime(started) >= WarmupBatchBudget)
                {
                    return;
                }
            }
        }
    }
}
