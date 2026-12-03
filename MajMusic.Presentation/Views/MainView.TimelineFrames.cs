#nullable enable

using Avalonia.Controls;
using Avalonia.VisualTree;
using MajMusic.Presentation.ViewModels;

namespace MajMusic.Presentation.Views
{
    public partial class MainView
    {
        private TopLevel? _timelineHost;
        private PlaybackTimelineCursor? _frameCursor;
        private Action<TimeSpan>? _timelineFrame;
        private bool _timelineFramePending;
        private int _timelineAttachment;

        /// <summary>Runs one display-frame subscription for whichever timelines are on screen.</summary>
        private void InitializeTimelineFrames()
        {
            AttachedToVisualTree += (_, _) => ObserveTimelineFrames();
            DetachedFromVisualTree += (_, _) => BindTimelineFrames(null, null);
            DataContextChanged += (_, _) => ObserveTimelineFrames();
        }

        private void ObserveTimelineFrames()
        {
            var host = this.IsAttachedToVisualTree() ? TopLevel.GetTopLevel(this) : null;
            BindTimelineFrames(host, host is null ? null : (DataContext as MainViewModel)?.TimelineCursor);
        }

        private void BindTimelineFrames(TopLevel? host, PlaybackTimelineCursor? cursor)
        {
            if (_timelineHost == host && _frameCursor == cursor)
            {
                return;
            }
            if (_frameCursor is not null)
            {
                _frameCursor.FrameRequested -= RequestTimelineFrame;
            }
            var attachment = ++_timelineAttachment;
            _timelineHost = host;
            _frameCursor = cursor;
            _timelineFramePending = false;
            _timelineFrame = null;
            if (cursor is null)
            {
                return;
            }

            _timelineFrame = _ =>
            {
                // A queued frame can outlive the window or the model which requested it.
                if (attachment != _timelineAttachment)
                {
                    return;
                }
                _timelineFramePending = false;
                if (IsEffectivelyVisible && _timelineHost is not Window { WindowState: WindowState.Minimized })
                {
                    cursor.AdvanceFrame();
                    RequestTimelineFrame();
                }
            };
            cursor.FrameRequested += RequestTimelineFrame;
            RequestTimelineFrame();
        }

        private void RequestTimelineFrame()
        {
            if (IsEffectivelyVisible && !_timelineFramePending && _frameCursor?.NeedsFrame == true && _timelineFrame is not null &&
                _timelineHost is { } host && host is not Window { WindowState: WindowState.Minimized })
            {
                _timelineFramePending = true;
                host.RequestAnimationFrame(_timelineFrame);
            }
        }
    }
}
