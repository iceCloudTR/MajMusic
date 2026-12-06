#nullable enable

using System.Diagnostics;
using MajMusic.Core.Abstractions;
using MajMusic.Core.Models;
using MajMusic.Presentation.Diagnostics;
using MajMusicView;

namespace MajMusic.Presentation.ViewModels
{
    public sealed partial class MainViewModel
    {
        private NativePreparation? _nativePreparation;
        private (MusicTrack Track, MajMusicPreviewSession.PreparedVisual Visual)? _drawerInitialVisual;
        private MusicTrack? _drawerSourceTrack;
        private CancellationTokenSource? _drawerSourceRead;
        private bool? _drawerVideoAllowed;
        private readonly object _drawerVideoGate = new();
        private DrawerVideoLoad? _drawerVideoLoad;
        private bool IncludeVideoInInitialPreview => _drawerVideoAllowed is null && ShowPreviewVideo;
        private bool DeferDrawerVideo => _drawerVideoAllowed is not null && ShowPreviewVideo;

        /// <summary>Transferring the same preview between responsive shells keeps its media session open.</summary>
        internal bool IsChangingResponsiveShell { get; set; }

        internal CachedChartSource? DrawerChartSource { get; private set; }
        private MajMusicPreviewSession? _drawerPreviewSession;
        internal MajMusicPreviewSession? DrawerPreviewSession
        {
            get => _drawerPreviewSession;
            private set => SetField(ref _drawerPreviewSession, value);
        }
        internal double DrawerPreviewPosition { get; private set; }

        /// <summary>Updates the mobile preview's video timing, or releases the policy when the mobile view detaches.</summary>
        /// <param name="allowed">Whether the drawer has fully settled open, or null for desktop playback.</param>
        internal void SetDrawerVideoAllowed(bool? allowed)
        {
            if (_drawerVideoAllowed != allowed)
            {
                _drawerVideoAllowed = allowed;
                if (allowed is null && !IsSongDetailsExpanded)
                {
                    _ = ReleaseDrawerVideoAsync();
                }
                UpdateDrawerVideo();
            }
        }

        private void UpdateDrawerVideo()
        {
            var allowed = _drawerVideoAllowed != false && ShowPreviewVideo;
            if (allowed && _drawerVideoAllowed == true && !_usingNewChartAudio && NativeChartPreview is { } preview)
            {
                EnableDeferredVideo(preview, SelectedTrack);
            }
            DrawerPreviewSession?.SetVideoAllowed(_drawerVideoAllowed == true && ShowPreviewVideo);
            NativeChartPreview?.SetVideoAllowed(allowed);
        }

        private void EnableDeferredVideo(MajMusicPreviewSession session, MusicTrack? track)
        {
            if (track is not null && _workspace is IChartPreviewWorkspace source)
            {
                session.DeferVideo(token => WaitForDrawerVideoAsync(source, track, token));
            }
        }

        /// <summary>Shares an authorized PV transfer across the selected song's expanded tabs.</summary>
        /// <param name="source">The chart resource provider.</param>
        /// <param name="track">The song that opened the preview.</param>
        /// <param name="waiter">Cancels this renderer's wait independently of other tabs.</param>
        /// <returns>The downloaded PV path, when this chart has one.</returns>
        private Task<string?> WaitForDrawerVideoAsync(IChartPreviewWorkspace source, MusicTrack track, CancellationToken waiter)
        {
            lock (_drawerVideoGate)
            {
                waiter.ThrowIfCancellationRequested();
                if (!IsSongDetailsExpanded || !ShowPreviewVideo || !SamePreviewTrack(SelectedTrack, track))
                {
                    return Task.FromResult<string?>(null);
                }

                var load = _drawerVideoLoad;
                if (load is null || load.Work.IsFaulted || load.Work.IsCanceled)
                {
                    load?.Cancellation.Dispose();
                    var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                    var token = cancellation.Token;
                    var work = Task.Run(() => TraceOperationAsync(DiagnosticArea.Chart, DiagnosticAction.LoadPreviewVideo,
                        () => source.ResolveChartVideoAsync(track, token), value: static path => path is null ? 0 : 1));
                    _drawerVideoLoad = load = new DrawerVideoLoad(cancellation, work);
                }

                return load.Work.WaitAsync(waiter);
            }
        }

        /// <summary>Releases a download when the expanded details or selected song are dismissed.</summary>
        /// <returns>A task that completes once the released request has stopped.</returns>
        private Task ReleaseDrawerVideoAsync()
        {
            DrawerVideoLoad? load;
            lock (_drawerVideoGate)
            {
                load = _drawerVideoLoad;
                _drawerVideoLoad = null;
            }
            return load is null ? Task.CompletedTask : CancelDrawerVideoAsync(load);
        }

        /// <summary>Cancels and observes previously traced PV activity before disposing its token.</summary>
        /// <param name="load">The no-longer-selected background request.</param>
        /// <returns>A task that completes after the request releases its resources.</returns>
        private static async Task CancelDrawerVideoAsync(DrawerVideoLoad load)
        {
            using (load.Cancellation)
            {
                load.Cancellation.Cancel();
                await ((Task)load.Work).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }

        private sealed record DrawerVideoLoad(CancellationTokenSource Cancellation, Task<string?> Work);

        /// <summary>Stages the inspected score without opening media or changing the playing track.</summary>
        private void PrepareDrawerSource()
        {
            var track = SelectedTrack;
            if (_isDisposing || _workspace is not IChartPreviewWorkspace source ||
                SamePreviewTrack(_drawerSourceTrack, track) && (DrawerChartSource is not null || _drawerSourceRead is not null))
            {
                return;
            }
            _drawerSourceRead?.Cancel();
            _drawerSourceRead = null;
            _drawerSourceTrack = track;
            DrawerChartSource = null;
            OnPropertyChanged(nameof(DrawerChartSource));
            if (track is null)
            {
                return;
            }

            var read = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            _drawerSourceRead = read;
            _ = RunTrackedAsync(async () =>
            {
                using (read)
                {
                    try
                    {
                        var cached = await Task.Run(() => source.TryReadCachedChartSourceAsync(track, read.Token), read.Token);
                        if (ReferenceEquals(_drawerSourceRead, read) && SamePreviewTrack(SelectedTrack, track))
                        {
                            if (DrawerChartSource is null && cached is not null)
                            {
                                DrawerChartSource = cached;
                                OnPropertyChanged(nameof(DrawerChartSource));
                            }
                        }
                    }
                    catch (OperationCanceledException) when (read.IsCancellationRequested) { }
                    catch (Exception error)
                    {
                        Trace.TraceWarning("Drawer chart preparation: {0}", error.Message);
                    }
                    finally
                    {
                        if (ReferenceEquals(_drawerSourceRead, read))
                        {
                            _drawerSourceRead = null;
                        }
                    }
                }
            });
        }

        internal bool UsesNativeChartPreview => _workspace is IMajViewPreviewHost { UsesNativeChartPreview: true };

        /// <summary>Stages a paused preview once the expanded drawer has finished moving.</summary>
        private void BeginDrawerPreview()
        {
            if (_isDisposing || !IsSongDetailsExpanded || SelectedTrack is not { } track || !UsesNativeChartPreview)
            {
                return;
            }
            PrepareDrawerSource();
            StartPreparedNativePreview(track, forDrawer: true);
        }

        internal void EndDrawerPreview()
        {
            if (!IsSongDetailsExpanded && _nativePreparation is { ForDrawer: true })
            {
                CancelPreparedNativePreview();
            }
        }

        private void StartPreparedNativePreview(MusicTrack track, bool forDrawer = false)
        {
            if (_nativePreparation is not null || _workspace is not IMajViewPreviewHost { UsesNativeChartPreview: true } host)
            {
                return;
            }
            var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            var preparation = new NativePreparation(track, IncludeVideoInInitialPreview, DeferDrawerVideo, forDrawer, cancellation);
            _nativePreparation = preparation;
            var options = ChartOptions;
            var position = SamePreviewTrack(track, MusicTransportTrack) ? PositionSeconds : 0;
            var skin = forDrawer ? GetChartSkinAsync(options.Skin) : null;
            var source = SamePreviewTrack(_drawerSourceTrack, track) ? DrawerChartSource?.Document : null;
            var previous = forDrawer && _drawerInitialVisual is { } saved && SamePreviewTrack(saved.Track, track) ? saved.Visual : null;
            var token = cancellation.Token;
            preparation.Loading = Task.Run(async () =>
            {
                IMajViewPreviewSession? session = null;
                try
                {
                    var cached = await host.TryPrepareCachedNativePreviewAsync(track, preparation.IncludeVideo, token).ConfigureAwait(false);
                    preparation.Validate = cached?.IsCurrentAsync;
                    session = cached?.Session;
                    if (session is null && forDrawer)
                    {
                        session = await host.CreateMajViewPreviewAsync(track, preparation.IncludeVideo, token).ConfigureAwait(false);
                    }
                    if (session is MajMusicPreviewSession native)
                    {
                        if (preparation.DeferVideo)
                        {
                            EnableDeferredVideo(native, track);
                        }
                        if (source is not null && source.Text == native.Assets.ChartText)
                        {
                            native.UseSource(source);
                        }
                        // The prepared score can be published before opening the audio decoder and background.
                        preparation.InitialVisual = native.PrepareInitialVisual(token, prepareBackground: !forDrawer, previous: previous);
                        if (skin is not null)
                        {
                            await skin.WaitAsync(token).ConfigureAwait(false);
                        }
                    }
                    return session;
                }
                catch (Exception exception)
                {
                    if (session is not null)
                    {
                        await session.DisposeAsync().ConfigureAwait(false);
                    }
                    if (exception is not OperationCanceledException)
                    {
                        Trace.TraceWarning("Chart preparation: {0}", exception);
                    }
                    return null;
                }
            });
            if (forDrawer)
            {
                _ = RunTrackedAsync(async () =>
                {
                    if (await preparation.Loading is MajMusicPreviewSession native && ReferenceEquals(_nativePreparation, preparation))
                    {
                        RetainDrawerInitialVisual(preparation);
                        DrawerPreviewPosition = position;
                        if (native.SourceDocument is { } document && !ReferenceEquals(DrawerChartSource?.Document, document))
                        {
                            DrawerChartSource = new CachedChartSource(document, native.Assets.Difficulties);
                            OnPropertyChanged(nameof(DrawerChartSource));
                        }
                        DrawerPreviewSession = native;
                        UpdateDrawerVideo();
                    }
                });
            }
        }

        private async Task<IMajViewPreviewSession?> TakePreparedNativePreviewAsync(CancellationToken token)
        {
            if (Interlocked.Exchange(ref _nativePreparation, null) is not { } preparation)
            {
                return null;
            }
            if (preparation.IncludeVideo != IncludeVideoInInitialPreview || preparation.DeferVideo != DeferDrawerVideo
                || !SamePreviewTrack(preparation.Track, SelectedTrack))
            {
                await DiscardPreviewAsync(preparation);
                return null;
            }
            try
            {
                var session = await preparation.Loading.WaitAsync(token);
                if (session is not null and not MajMusicPreviewSession { MediaFailed: true }
                    && (preparation.Validate is null || await preparation.Validate(token)))
                {
                    RetainDrawerInitialVisual(preparation);
                    preparation.Cancellation.Dispose();
                    return session;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                await DiscardPreviewAsync(preparation);
                throw;
            }
            catch (Exception exception)
            {
                Trace.TraceWarning("Chart preparation validation: {0}", exception);
            }
            await DiscardPreviewAsync(preparation);
            return null;
        }

        private Task DiscardPreviewAsync(NativePreparation preparation)
        {
            if (preparation.Loading.IsCompletedSuccessfully && ReferenceEquals(DrawerPreviewSession, preparation.Loading.Result))
            {
                DrawerPreviewSession = null;
            }
            return preparation.DisposeAsync();
        }

        private void CancelPreparedNativePreview()
        {
            if (!_isDisposing)
            {
                _ = RunTrackedAsync(ReleasePreparedNativePreviewAsync);
            }
        }

        private Task ReleasePreparedNativePreviewAsync()
        {
            if (_isDisposing)
            {
                _drawerInitialVisual = null;
            }
            var preparation = Interlocked.Exchange(ref _nativePreparation, null);
            DrawerPreviewSession = null;
            return preparation?.DisposeAsync() ?? Task.CompletedTask;
        }

        private void RetainDrawerInitialVisual(NativePreparation preparation)
        {
            if (!_isDisposing && preparation.ForDrawer && preparation.InitialVisual is { } visual && SamePreviewTrack(SelectedTrack, preparation.Track))
            {
                _drawerInitialVisual = (preparation.Track, visual);
            }
        }

        private sealed record NativePreparation(MusicTrack Track, bool IncludeVideo, bool DeferVideo, bool ForDrawer,
            CancellationTokenSource Cancellation)
        {
            internal Task<IMajViewPreviewSession?> Loading { get; set; } = Task.FromResult<IMajViewPreviewSession?>(null);
            internal Func<CancellationToken, Task<bool>>? Validate { get; set; }
            internal MajMusicPreviewSession.PreparedVisual? InitialVisual { get; set; }

            internal async Task DisposeAsync()
            {
                using (Cancellation)
                {
                    Cancellation.Cancel();
                    if (await Loading.ConfigureAwait(false) is { } preview)
                    {
                        await preview.DisposeAsync().ConfigureAwait(false);
                    }
                }
            }
        }
    }
}
