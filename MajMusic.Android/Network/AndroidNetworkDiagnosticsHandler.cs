#nullable enable

using System.Diagnostics;
using System.Net;
using MajMusic.Android.Diagnostics;
using MajMusic.Core.Network;
using MajMusic.Presentation.Diagnostics;

namespace MajMusic.Android.Network
{
    /// <summary>Recovers transient native read failures and records results without exposing request data.</summary>
    internal sealed class AndroidNetworkDiagnosticsHandler(HttpMessageHandler transport, IAppDiagnostics diagnostics,
        DiagnosticAction defaultAction = DiagnosticAction.HttpRequest, TimeSpan? commentHeaderTimeout = null) : DelegatingHandler(transport)
    {
        /// <summary>Links requests to their outcomes within the current application process.</summary>
        private static int _requestSequence;
        /// <summary>Allows the transport a brief interval to recover within the original request lifetime.</summary>
        private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(150);
        /// <summary>Limits each comment read's wait for headers without shortening media transfers.</summary>
        private readonly TimeSpan _commentHeaderTimeout = commentHeaderTimeout ?? TimeSpan.FromSeconds(10);

        /// <summary>Logs only a predefined route category, HTTP status, request timing and an in-process sequence.</summary>
        /// <param name="request">The original request, whose content and header values are never logged.</param>
        /// <param name="cancellationToken">Cancels the native request.</param>
        /// <returns>The unchanged native response.</returns>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var operation = defaultAction == DiagnosticAction.HttpRequest ? Classify(request.RequestUri, request.Method) : defaultAction;
            var safeRead = request.Content is null && (request.Method == HttpMethod.Get || request.Method == HttpMethod.Head);
            var hasHeaderDeadline = safeRead && operation is DiagnosticAction.HttpCommentList or DiagnosticAction.HttpCommentDetail
                or DiagnosticAction.HttpInteractionSummary;
            var requestNumber = Interlocked.Increment(ref _requestSequence);
            var started = Stopwatch.GetTimestamp();
            diagnostics.RecordEvent(DiagnosticArea.Network, operation, DiagnosticResult.Started, value: requestNumber);
            try
            {
                HttpResponseMessage response;
                try
                {
                    response = await SendAttemptAsync(request, hasHeaderDeadline, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (!cancellationToken.IsCancellationRequested
                    && safeRead && (IsTransientReadFailure(exception) || (hasHeaderDeadline && exception is SourceRequestTimeoutException)))
                {
                    diagnostics.RecordEvent(DiagnosticArea.Network, operation, DiagnosticResult.Retrying,
                        elapsedMilliseconds: Elapsed(started), value: requestNumber);
                    if (diagnostics.Options.DetailLevel == DiagnosticDetailLevel.Verbose)
                    {
                        diagnostics.RecordFailure(exception);
                    }
                    await Task.Delay(RetryDelay, cancellationToken).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    // The inner transports have automatic redirects disabled. Resend the same
                    // bodyless request directly, preserving the endpoint's headers and credentials.
                    response = await SendAttemptAsync(request, hasHeaderDeadline, cancellationToken).ConfigureAwait(false);
                }

                var status = response.StatusCode;
                diagnostics.RecordEvent(DiagnosticArea.Network, operation, ClassifyResponse(status),
                    statusCode: (int)status, elapsedMilliseconds: Elapsed(started), value: requestNumber);
                return response;
            }
            catch (Exception exception) when (cancellationToken.IsCancellationRequested
                && (exception is OperationCanceledException or SourceRequestTimeoutException or IOException or WebException { Response: null }
                    or HttpRequestException { StatusCode: null } || IsKnownNativeIoFailure(exception)))
            {
                diagnostics.RecordEvent(DiagnosticArea.Network, operation, DiagnosticResult.Canceled,
                    elapsedMilliseconds: Elapsed(started), value: requestNumber);
                if (exception is OperationCanceledException)
                {
                    throw;
                }
                throw new OperationCanceledException("The native request was canceled.", exception, cancellationToken);
            }
            catch (Exception exception)
            {
                var failure = exception is not SourceRequestTimeoutException && SourceRequestTimeoutException.IsTransportTimeout(exception)
                    ? new SourceRequestTimeoutException(exception) : exception;
                diagnostics.RecordEvent(DiagnosticArea.Network, operation, DiagnosticResult.Failed,
                    statusCode: DiagnosticFailureFormatter.GetHttpStatusCode(exception),
                    elapsedMilliseconds: Elapsed(started), value: requestNumber);
                diagnostics.RecordFailure(failure);
                if (!ReferenceEquals(failure, exception))
                {
                    throw failure;
                }
                throw;
            }
        }

        /// <summary>Sends one request and awaits native cancellation before a retry can begin.</summary>
        /// <param name="request">The original request.</param>
        /// <param name="hasHeaderDeadline">Whether the comment response header deadline applies.</param>
        /// <param name="cancellationToken">The outer request cancellation token.</param>
        /// <returns>The completed HTTP response.</returns>
        /// <exception cref="SourceRequestTimeoutException">The private header deadline expired.</exception>
        private async Task<HttpResponseMessage> SendAttemptAsync(HttpRequestMessage request, bool hasHeaderDeadline,
            CancellationToken cancellationToken)
        {
            if (!hasHeaderDeadline)
            {
                return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            }

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(_commentHeaderTimeout);
            try
            {
                return await base.SendAsync(request, deadline.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested
                && (exception is OperationCanceledException || IsTransientReadFailure(exception)))
            {
                throw new SourceRequestTimeoutException(exception);
            }
        }

        /// <summary>Identifies connection interruptions without relying on exception messages.</summary>
        /// <param name="exception">The error from the first attempt.</param>
        /// <returns>Whether another read may succeed within the same request lifetime.</returns>
        private static bool IsTransientReadFailure(Exception exception)
        {
            if (exception is HttpRequestException { StatusCode: null, InnerException: { } cause,
                HttpRequestError: HttpRequestError.Unknown or HttpRequestError.ConnectionError or HttpRequestError.ResponseEnded })
            {
                return cause is WebException web ? IsRetryableWebFailure(web) : IsKnownNativeIoFailure(cause);
            }
            if (exception is HttpRequestException { StatusCode: null, HttpRequestError: HttpRequestError.SecureConnectionError } secure)
            {
                return IsInterruptedTlsHandshake(secure.InnerException);
            }
            return exception is WebException failure ? IsRetryableWebFailure(failure) : IsKnownNativeIoFailure(exception);
        }

        /// <summary>Distinguishes transient native I/O from HTTP, DNS, SSL and protocol errors.</summary>
        /// <param name="exception">The managed wrapper for the native transport failure.</param>
        /// <returns>Whether the reported failure is eligible for a single read retry.</returns>
        private static bool IsRetryableWebFailure(WebException exception) => exception.Response is null && exception.Status switch
        {
            WebExceptionStatus.UnknownError => IsKnownNativeIoFailure(exception.InnerException),
            WebExceptionStatus.ConnectionClosed or WebExceptionStatus.KeepAliveFailure
                or WebExceptionStatus.ReceiveFailure or WebExceptionStatus.SendFailure => true,
            _ => false
        };

        /// <summary>Recognizes the plain Java I/O and socket errors emitted by Android's HTTP handler.</summary>
        /// <param name="cause">The underlying exception, if supplied by Android.</param>
        /// <returns>Whether the cause matches a known native transport interruption.</returns>
        private static bool IsKnownNativeIoFailure(Exception? cause) =>
            cause?.GetType().FullName is "Java.IO.IOException" or "Java.Net.SocketException" || IsInterruptedTlsHandshake(cause);

        /// <summary>Matches an interrupted TLS handshake while preserving certificate errors.</summary>
        /// <param name="failure">The native exception itself.</param>
        /// <returns>Whether the peer closed the connection during its handshake.</returns>
        private static bool IsInterruptedTlsHandshake(Exception? failure) =>
            failure?.GetType().FullName == "Javax.Net.Ssl.SSLHandshakeException"
                && failure.InnerException?.GetType().FullName == "Java.IO.EOFException";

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
