#nullable enable

using System.Diagnostics;

namespace MajMusic.Presentation.ViewModels
{
    /// <summary>Identifies the actual quiet interval before preview work starts.</summary>
    internal readonly record struct ChartLoadInterval(long StartedAt, TimeSpan Duration);

    public sealed partial class MainViewModel
    {
        private static readonly TimeSpan ChartLoadDelay = TimeSpan.FromMilliseconds(500);
        private CancellationTokenSource? _chartLoadWait;
        private Task? _chartLoadReady;
        private int _chartLoadRevision;
        private ChartLoadInterval? _chartLoadInterval;

        /// <summary>Gets the current quiet interval after the preview viewport settles.</summary>
        internal ChartLoadInterval? ChartLoadQuietInterval => _chartLoadInterval;

        /// <summary>Lets the attached shell wait for the animation and the following quiet interval.</summary>
        internal Func<TimeSpan, CancellationToken, Task>? WaitForChartViewportAsync { get; set; }

        private Task WaitForChartLoadAsync(CancellationToken token = default)
        {
            if (_chartLoadReady is null)
            {
                _chartLoadWait = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                var waitToken = _chartLoadWait.Token;
                _chartLoadReady = WaitForChartViewportAsync?.Invoke(ChartLoadDelay, waitToken)
                    ?? WaitForChartQuietIntervalAsync(ChartLoadDelay, waitToken);
            }
            return _chartLoadReady.WaitAsync(token);
        }

        /// <summary>Publishes the same interval that gates preview work so its indicator follows the actual wait.</summary>
        internal async Task WaitForChartQuietIntervalAsync(TimeSpan duration, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var interval = new ChartLoadInterval(Stopwatch.GetTimestamp(), duration);
            var wait = Task.Delay(duration, token);
            SetField(ref _chartLoadInterval, interval, nameof(ChartLoadQuietInterval));
            try
            {
                await wait;
            }
            finally
            {
                if (_chartLoadInterval == interval)
                {
                    SetField(ref _chartLoadInterval, null, nameof(ChartLoadQuietInterval));
                }
            }
        }

        private void ResetChartLoadDelay()
        {
            _chartLoadRevision++;
            _chartLoadReady = null;
            SetField(ref _chartLoadInterval, null, nameof(ChartLoadQuietInterval));
            if (_chartLoadWait is { } wait)
            {
                _chartLoadWait = null;
                wait.Cancel();
                wait.Dispose();
            }
        }

        private void CancelDifficultyLookup()
        {
            var lookup = _majViewLookupCancellation;
            _majViewLookupCancellation = null;
            lookup?.Cancel();
        }

        /// <summary>Cancels in-flight preparation while keeping the selected chart tab and its placeholder.</summary>
        internal bool InterruptUnopenedChart()
        {
            if (!IsSongChartPreviewSelected || _majViewSession is not null ||
                (_majViewLookupCancellation is null && _majViewOpening is null))
            {
                return false;
            }
            ResetChartLoadDelay();
            CancelDifficultyLookup();
            _majViewOpening?.Cancel();
            _drawerSourceRead?.Cancel();
            CancelPreparedNativePreview();
            _ = ReleaseDrawerVideoAsync();
            return true;
        }
    }
}
