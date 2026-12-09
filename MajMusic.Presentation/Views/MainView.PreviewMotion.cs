#nullable enable

using Avalonia.Controls;
using Avalonia.Threading;
using MajMusic.Presentation.Theme;
using MajMusic.Presentation.ViewModels;

namespace MajMusic.Presentation.Views
{
    public partial class MainView
    {
        private MainViewModel? _chartViewportOwner;

        private void UpdateChartViewportOwner(MainViewModel? owner)
        {
            if (ReferenceEquals(_chartViewportOwner, owner))
            {
                return;
            }
            if (_chartViewportOwner?.WaitForChartViewportAsync == WaitForChartViewportAsync)
            {
                _chartViewportOwner.WaitForChartViewportAsync = null;
                _chartViewportOwner.InterruptUnopenedChart();
            }
            _chartViewportOwner = owner;
            if (owner is not null)
            {
                owner.WaitForChartViewportAsync = WaitForChartViewportAsync;
            }
        }

        private async Task WaitForChartViewportAsync(TimeSpan quietPeriod, CancellationToken token)
        {
            var owner = _chartViewportOwner!;
            while (true)
            {
                // A command can set the detail state before its layout and flight have been posted.
                await Dispatcher.Yield(DispatcherPriority.Background);
                token.ThrowIfCancellationRequested();
                var motion = ReadChartMotion();
                var (center, side, tools, difficulty, reader) = motion.Panes;
                await Task.WhenAll(motion.Shell, motion.Flight, motion.Drag, center, side, tools, difficulty, reader).WaitAsync(token);
                if (motion != ReadChartMotion())
                {
                    continue;
                }
                await owner.WaitForChartQuietIntervalAsync(quietPeriod, token);
                await Dispatcher.Yield(DispatcherPriority.Background);
                token.ThrowIfCancellationRequested();
                if (motion == ReadChartMotion())
                {
                    return;
                }
            }
        }

        private ChartMotion ReadChartMotion()
        {
            var complete = Task.CompletedTask;
            if (IsMobileLayout && _mobileContent is { } mobile)
            {
                var (revision, sheet, drag, panes) = mobile.ChartMotion;
                return new ChartMotion(true, revision, 0, sheet, complete, drag, panes);
            }
            var overlay = this.FindControl<SongDetailsOverlay>("DesktopExpandedSongDetails");
            var flight = this.FindControl<SharedSongCardFlight>("DesktopSongCardFlight");
            var details = this.FindControl<DesktopSongDetailsView>("DesktopSongDetails");
            return new ChartMotion(false, _desktopDetailsRequest, details?.ResizeRevision ?? 0, overlay?.OverlayUpdate ?? complete,
                flight?.MoveUpdate ?? complete, details?.ResizeUpdate ?? complete,
                details?.ChartPaneMotion ?? (complete, complete, complete, complete, complete));
        }

        private readonly record struct ChartMotion(bool Mobile, long Revision, int ResizeRevision, Task Shell, Task Flight, Task Drag,
            (Task Center, Task Side, Task Tools, Task Difficulty, Task Reader) Panes);
    }
}
