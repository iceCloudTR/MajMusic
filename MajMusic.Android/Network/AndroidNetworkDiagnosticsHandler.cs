#nullable enable

using System.Diagnostics;
using MajMusic.Presentation.Diagnostics;

namespace MajMusic.Android.Network
{
    /// <summary>Records bounded native transport results without logging request data, account identities or session values.</summary>
    internal sealed class AndroidNetworkDiagnosticsHandler(HttpMessageHandler transport, IAppDiagnostics diagnostics,
        DiagnosticAction defaultAction = DiagnosticAction.HttpRequest) : DelegatingHandler(transport)
    {
        /// <summary>Logs only a predefined route category, HTTP status and request timing.</summary>
        /// <param name="request">The original request, whose content and header values are never logged.</param>
        /// <param name="cancellationToken">Cancels the native request.</param>
        /// <returns>The unchanged native response.</returns>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var operation = defaultAction == DiagnosticAction.HttpRequest ? Classify(request.RequestUri) : defaultAction;
            var started = Stopwatch.GetTimestamp();
            diagnostics.RecordEvent(DiagnosticArea.Network, operation, DiagnosticResult.Started);
            try
            {
                var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
                var status = (int)response.StatusCode;
                diagnostics.RecordEvent(DiagnosticArea.Network, operation,
                    status >= 400 ? DiagnosticResult.Failed : DiagnosticResult.Succeeded,
                    statusCode: status, elapsedMilliseconds: Elapsed(started));
                return response;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                diagnostics.RecordEvent(DiagnosticArea.Network, operation, DiagnosticResult.Canceled,
                    elapsedMilliseconds: Elapsed(started));
                throw;
            }
            catch (Exception exception)
            {
                diagnostics.RecordEvent(DiagnosticArea.Network, operation, DiagnosticResult.Failed,
                    statusCode: exception is HttpRequestException { StatusCode: { } status } ? (int)status : null,
                    elapsedMilliseconds: Elapsed(started));
                diagnostics.RecordFailure(exception);
                throw;
            }
        }

        private static long Elapsed(long started) => (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;

        internal static DiagnosticAction Classify(Uri? uri)
        {
            var path = uri is { IsAbsoluteUri: true } ? uri.AbsolutePath : string.Empty;
            const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
            if (path.EndsWith("/account/login", comparison)) return DiagnosticAction.HttpLogin;
            if (path.Contains("/collection/", comparison)) return DiagnosticAction.HttpCollections;
            if (path.Contains("/account/", comparison)) return DiagnosticAction.HttpAccount;
            if (path.Contains("/comment/", comparison) || path.EndsWith("/comments", comparison)
                || path.EndsWith("/vote", comparison) || path.EndsWith("/interactsum", comparison)) return DiagnosticAction.HttpComments;
            if (path.EndsWith("/image", comparison)) return DiagnosticAction.HttpCover;
            if (path.EndsWith("/track", comparison)) return DiagnosticAction.HttpAudio;
            if (path.EndsWith("/video", comparison) || path.EndsWith(".mp4", comparison)) return DiagnosticAction.HttpVideo;
            if (path.EndsWith("/maichart/list", comparison) || path.EndsWith("/maichart/search", comparison)) return DiagnosticAction.HttpCatalog;
            if (path.Contains("/maichart/", comparison)) return DiagnosticAction.HttpChart;
            return DiagnosticAction.HttpRequest;
        }
    }
}
