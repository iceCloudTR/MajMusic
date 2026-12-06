#nullable enable

namespace MajMusic.Presentation.ViewModels
{
    public sealed partial class MainViewModel
    {
        private static readonly TimeSpan ChartLoadDelay = TimeSpan.FromMilliseconds(500);
        private CancellationTokenSource? _chartLoadWait;
        private Task? _chartLoadReady;
        private int _chartLoadRevision;

        /// <summary>Lets the attached shell wait for the animation and the following quiet interval.</summary>
        internal Func<TimeSpan, CancellationToken, Task>? WaitForChartViewportAsync { get; set; }

        private Task WaitForChartLoadAsync(CancellationToken token = default)
        {
            if (_chartLoadReady is null)
            {
                _chartLoadWait = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                var waitToken = _chartLoadWait.Token;
                _chartLoadReady = WaitForChartViewportAsync?.Invoke(ChartLoadDelay, waitToken)
                    ?? Task.Delay(ChartLoadDelay, waitToken);
            }
            return _chartLoadReady.WaitAsync(token);
        }

        private void ResetChartLoadDelay()
        {
            _chartLoadRevision++;
            _chartLoadReady = null;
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
