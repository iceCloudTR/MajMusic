#nullable enable

using MajMusic.Core.Models;
using MajMusicView;

namespace MajMusic.Presentation.ViewModels
{
    public sealed partial class MainViewModel
    {
        private readonly Dictionary<ChartSkinPreset, Task<ChartSkin?>> _chartSkins = new();

        // Mapping and decoding the bundled sprites is independent of the selected difficulty.
        // Keep each visited preset for this window, including when the view reattaches for fullscreen.
        internal Task<ChartSkin?> GetChartSkinAsync(ChartSkinPreset preset)
        {
            if (_isDisposing)
            {
                return Task.FromResult<ChartSkin?>(null);
            }
            if (_chartSkins.TryGetValue(preset, out var existing) && !existing.IsFaulted)
            {
                return existing;
            }
            var token = _lifetime.Token;
            var loading = Task.Run(() =>
            {
                PlayfieldEffectTextures.Prepare();
                return ChartSkin.LoadBuiltIn(preset, token);
            }, token);
            _chartSkins[preset] = loading;
            return loading;
        }

        private async Task ReleaseChartSkinsAsync()
        {
            foreach (var loading in _chartSkins.Values)
            {
                try
                {
                    (await loading)?.Dispose();
                }
                catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
                {
                }
                catch (Exception error) when (loading.IsFaulted)
                {
                    System.Diagnostics.Trace.TraceWarning("Native chart skin load: {0}", error);
                }
            }
            _chartSkins.Clear();
        }
    }
}
