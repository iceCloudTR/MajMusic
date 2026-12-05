#nullable enable

using System.Diagnostics;
using System.Net;
using MajMusic.Android.Diagnostics;
using MajMusic.Presentation.Diagnostics;

namespace MajMusic.Android.Network
{
    /// <summary>Records bounded native transport results without logging request data, account identities or session values.</summary>
    internal sealed class AndroidNetworkDiagnosticsHandler(HttpMessageHandler transport, IAppDiagnostics diagnostics,
        DiagnosticAction defaultAction = DiagnosticAction.HttpRequest) : DelegatingHandler(transport)
    {
        /// <summary>Links requests to their outcomes within the current application process.</summary>
        private static int _requestSequence;

        /// <summary>Logs only a predefined route category, HTTP status, request timing and an in-process sequence.</summary>
        /// <param name="request">The original request, whose content and header values are never logged.</param>
        /// <param name="cancellationToken">Cancels the native request.</param>
        /// <returns>The unchanged native response.</returns>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var operation = defaultAction == DiagnosticAction.HttpRequest ? Classify(request.RequestUri, request.Method) : defaultAction;
            var requestNumber = Interlocked.Increment(ref _requestSequence);
            var started = Stopwatch.GetTimestamp();
            diagnostics.RecordEvent(DiagnosticArea.Network, operation, DiagnosticResult.Started, value: requestNumber);
            try
            {
                var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
                var status = response.StatusCode;
                diagnostics.RecordEvent(DiagnosticArea.Network, operation, ClassifyResponse(status),
                    statusCode: (int)status, elapsedMilliseconds: Elapsed(started), value: requestNumber);
                return response;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                diagnostics.RecordEvent(DiagnosticArea.Network, operation, DiagnosticResult.Canceled,
                    elapsedMilliseconds: Elapsed(started), value: requestNumber);
                throw;
            }
            catch (Exception exception)
            {
                diagnostics.RecordEvent(DiagnosticArea.Network, operation, DiagnosticResult.Failed,
                    statusCode: DiagnosticFailureFormatter.GetHttpStatusCode(exception),
                    elapsedMilliseconds: Elapsed(started), value: requestNumber);
                diagnostics.RecordFailure(exception);
                throw;
            }
        }

        /// <summary>Computes request duration from a monotonic timestamp.</summary>
        /// <param name="started">Timestamp when the request started.</param>
        /// <returns>Elapsed whole milliseconds.</returns>
        private static long Elapsed(long started) => (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;

        /// <summary>Separates redirect responses from completed requests.</summary>
        /// <param name="status">The native handler's HTTP status.</param>
        /// <returns>The logged outcome for the response.</returns>
        private static DiagnosticResult ClassifyResponse(HttpStatusCode status) => status switch
        {
            HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect => DiagnosticResult.Redirected,
            _ when (int)status >= 400 => DiagnosticResult.Failed,
            _ => DiagnosticResult.Succeeded
        };

        /// <summary>Classifies known route patterns without recording paths, identifiers or query strings.</summary>
        /// <param name="uri">The request address to match against known endpoints.</param>
        /// <param name="method">The HTTP method used to distinguish comment reads from changes.</param>
        /// <returns>The predefined operation recorded for this request.</returns>
        internal static DiagnosticAction Classify(Uri? uri, HttpMethod method)
        {
            var path = uri is { IsAbsoluteUri: true } ? uri.AbsolutePath : string.Empty;
            const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
            if (path.EndsWith("/account/login", comparison))
            {
                return DiagnosticAction.HttpLogin;
            }
            if (path.Contains("/collection/", comparison))
            {
                return DiagnosticAction.HttpCollections;
            }
            if (path.Contains("/account/", comparison))
            {
                return DiagnosticAction.HttpAccount;
            }
            if (path.EndsWith("/interactsum", comparison))
            {
                return DiagnosticAction.HttpInteractionSummary;
            }
            if (path.EndsWith("/vote", comparison))
            {
                return DiagnosticAction.HttpVote;
            }
            if (path.EndsWith("/comments", comparison))
            {
                return method == HttpMethod.Get ? DiagnosticAction.HttpCommentList : DiagnosticAction.HttpCommentMutation;
            }
            if (path.Contains("/comment/", comparison))
            {
                return method == HttpMethod.Get ? DiagnosticAction.HttpCommentDetail : DiagnosticAction.HttpCommentMutation;
            }
            if (path.EndsWith("/image", comparison))
            {
                return DiagnosticAction.HttpCover;
            }
            if (path.EndsWith("/track", comparison))
            {
                return DiagnosticAction.HttpAudio;
            }
            if (path.EndsWith("/video", comparison) || path.EndsWith(".mp4", comparison))
            {
                return DiagnosticAction.HttpVideo;
            }
            if (path.EndsWith("/maichart/list", comparison) || path.EndsWith("/maichart/search", comparison))
            {
                return DiagnosticAction.HttpCatalog;
            }
            if (path.Contains("/maichart/", comparison))
            {
                return DiagnosticAction.HttpChart;
            }
            return DiagnosticAction.HttpRequest;
        }
    }
}
