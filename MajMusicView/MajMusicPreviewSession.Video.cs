#nullable enable

using System.Diagnostics;

namespace MajMusicView
{
    public sealed partial class MajMusicPreviewSession
    {
        private Func<CancellationToken, Task<string?>>? _resolveVideo;
        private CancellationTokenSource? _videoRequest;
        private Task? _videoWork;
        private bool _mediaOpened;
        private bool _videoAllowed;
        private bool _videoResolved;
        private bool _videoLoadFailed;
        private string? _resolvedVideoPath;

        /// <summary>Gets the optional video resolved for a chart copy without opening any new media.</summary>
        public string? ResolvedVideoPath => Volatile.Read(ref _resolvedVideoPath) ?? Assets.VideoPath;

        /// <summary>Gets whether the optional background is being resolved for the expanded preview.</summary>
        public bool IsResolvingVideo => Volatile.Read(ref _videoWork) is not null;

        /// <summary>Defers loading the background independently of the preview's soundtrack.</summary>
        /// <param name="resolveVideo">Resolves the background once the host finishes opening.</param>
        public void DeferVideo(Func<CancellationToken, Task<string?>> resolveVideo)
        {
            lock (_gate)
            {
                if (!_closed && _resolveVideo is null && Assets.VideoPath is null)
                {
                    _resolveVideo = resolveVideo;
                    UpdateDeferredVideo();
                }
            }
        }

        /// <summary>Controls loading and decoding while preserving the last frame for the transition.</summary>
        /// <param name="allowed">Whether the host has reached its fully expanded detent.</param>
        public void SetVideoAllowed(bool allowed)
        {
            lock (_gate)
            {
                if (_videoAllowed != allowed)
                {
                    _videoAllowed = allowed;
                    if (allowed && _videoLoadFailed)
                    {
                        _videoLoadFailed = false;
                        _videoResolved = false;
                    }
                    UpdateDeferredVideo();
                }
            }
        }

        private void UpdateDeferredVideo()
        {
            if (_closed || !_mediaOpened || _resolveVideo is not { } resolveVideo || _media is not { } media)
            {
                return;
            }

            media.SetVideoActive(_videoAllowed);
            if (!_videoAllowed)
            {
                _videoRequest?.Cancel();
            }
            else if (!_videoResolved && _videoWork is null)
            {
                var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                _videoRequest = request;
                _videoWork = Task.Run(() => LoadDeferredVideoAsync(resolveVideo, media, request));
                VisualChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        private async Task LoadDeferredVideoAsync(Func<CancellationToken, Task<string?>> resolveVideo, INativeChartMedia media,
            CancellationTokenSource request)
        {
            try
            {
                var path = await resolveVideo(request.Token).ConfigureAwait(false);
                lock (_gate)
                {
                    if (!_closed && _videoAllowed && !request.IsCancellationRequested)
                    {
                        _videoResolved = true;
                        if (path is not null)
                        {
                            Volatile.Write(ref _resolvedVideoPath, path);
                            media.StartVideo(path);
                        }
                        else
                        {
                            PrepareStillBackground(videoUnavailable: true);
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                Trace.TraceWarning("Chart preview video: {0}", exception.GetType().Name);
                lock (_gate)
                {
                    if (!_closed && !request.IsCancellationRequested)
                    {
                        _videoResolved = true;
                        _videoLoadFailed = true;
                        PrepareStillBackground(videoUnavailable: true);
                    }
                }
            }
            finally
            {
                lock (_gate)
                {
                    _videoRequest = null;
                    _videoWork = null;
                    request.Dispose();
                    UpdateDeferredVideo();
                    VisualChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }
    }
}
