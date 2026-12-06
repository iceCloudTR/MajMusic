#nullable enable

using System.Net;
using MajMusic.Android.Diagnostics;
using MajMusic.Android.Network;
using MajMusic.Core.Network;
using MajMusic.Core.Playback;
using MajMusic.Presentation.Diagnostics;
using MajMusic.Presentation.ViewModels;

namespace MajMusic.Tests
{
    internal static class DiagnosticLogTests
    {
        public static async Task RunAsync()
        {
            var journal = new DiagnosticJournal();
            journal.Record("old entry");
            for (var index = 0; index < 80; index++)
            {
                journal.Record("recent entry");
            }

            var workspace = new LibraryExperienceTests.ExperienceWorkspace();
            var host = new TestDiagnostics(journal);
            await using var model = new MainViewModel(workspace, new PlaybackService(new UnavailablePlaybackBackend()),
                static action => action()) { Diagnostics = host };
            TestAssert.Equal(0, host.Shares, "Opening the settings host cannot share diagnostics by itself.");
            const string privateText = "account-password https://example.invalid/private/path?token=123";
            try
            {
                throw new HttpRequestException(privateText, new InvalidDataException(privateText), HttpStatusCode.Forbidden);
            }
            catch (HttpRequestException error)
            {
                error.Data["Request"] = privateText;
                model.ReportError(error);
            }
            using var client = new HttpClient(new AndroidNetworkDiagnosticsHandler(new RejectLogin(), host));
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://private-endpoint.invalid/account/login?key=private-token")
            {
                Content = new StringContent("private-password")
            };
            request.Headers.TryAddWithoutValidation("Cookie", "session=private-cookie");
            using var response = await client.SendAsync(request);
            TestAssert.Equal(HttpStatusCode.Unauthorized, response.StatusCode, "Diagnostics must preserve the actual HTTP response.");
            await TestAssert.ExecuteAsync(model.ShareDiagnosticsCommand);
            TestAssert.Equal(1, host.Shares, "The settings command must send a single current snapshot.");
            TestAssert.True(host.SharedText.Contains("HttpRequestException") && host.SharedText.Contains("HTTP 403")
                && host.SharedText.Contains(nameof(DiagnosticLogTests))
                && !host.SharedText.Contains(privateText) && !host.SharedText.Contains("old entry"),
                "The bounded log keeps the error type and status without recording exception messages or old entries.");
            TestAssert.True(host.SharedText.Contains("Network.HttpLogin Started") && host.SharedText.Contains("Network.HttpLogin Failed status=401")
                && host.SharedText.Contains("Application.ShareLog Started") && !host.SharedText.Contains("private-"),
                "The share log must preserve the request category, outcome and operation order without URL, headers or content.");
            TestAssert.True(DiagnosticJournal.ShouldRecord(DiagnosticDetailLevel.Errors, DiagnosticArea.Network, DiagnosticResult.Failed)
                && !DiagnosticJournal.ShouldRecord(DiagnosticDetailLevel.Errors, DiagnosticArea.Chart, DiagnosticResult.Succeeded)
                && DiagnosticJournal.ShouldRecord(DiagnosticDetailLevel.Standard, DiagnosticArea.Chart, DiagnosticResult.Started)
                && !DiagnosticJournal.ShouldRecord(DiagnosticDetailLevel.Standard, DiagnosticArea.Network, DiagnosticResult.Started)
                && DiagnosticJournal.ShouldRecord(DiagnosticDetailLevel.Verbose, DiagnosticArea.Network, DiagnosticResult.Started),
                "Each detail level must retain its expected failures and operation events.");

            var networkError = new WebException(privateText, new System.Net.Sockets.SocketException(
                (int)System.Net.Sockets.SocketError.HostNotFound), WebExceptionStatus.NameResolutionFailure, null);
            using var failingClient = new HttpClient(new AndroidNetworkDiagnosticsHandler(new FailCommentRequest(networkError), host));
            try
            {
                using var unused = await failingClient.GetAsync("https://example.invalid/maichart/private-chart/comments?query=private-token");
                throw new InvalidOperationException("The original Android transport failure must propagate to callers.");
            }
            catch (WebException actual)
            {
                TestAssert.True(ReferenceEquals(networkError, actual), "The original transport error must be preserved.");
            }
            var failure = journal.Snapshot();
            TestAssert.True(failure.Contains("Network.HttpCommentList Failed") && failure.Contains("webStatus=NameResolutionFailure")
                && failure.Contains("socketError=HostNotFound") && !failure.Contains("private-"),
                "Network diagnostics must distinguish comment reads and keep structured failure details without disclosing request data.");
            TestAssert.Equal(DiagnosticAction.HttpInteractionSummary,
                AndroidNetworkDiagnosticsHandler.Classify(new Uri("https://example.invalid/maichart/private-chart/interactsum"), HttpMethod.Get),
                "The interaction summary must be distinguishable from a comment list.");
            TestAssert.Equal(DiagnosticAction.HttpCommentMutation,
                AndroidNetworkDiagnosticsHandler.Classify(new Uri("https://example.invalid/maichart/private-chart/comments"), HttpMethod.Post),
                "Writes must be distinguishable from comment list requests.");
            var standardFailure = DiagnosticFailureFormatter.Format("Network error", networkError, includeStack: false);
            TestAssert.True(standardFailure.Contains("webStatus=NameResolutionFailure") && standardFailure.Contains("socketError=HostNotFound")
                && !standardFailure.Contains("  at ") && !standardFailure.Contains(privateText),
                "Standard logs must retain structured network causes without stack frames or private exception messages.");

            await VerifyAndroidReadRecoveryAsync();
            await VerifyAndroidRetryExclusionsAsync();
            await VerifyAndroidRetryCancellationAsync();
            await VerifyAndroidRequestTimeoutAsync();
        }

        private const string CommentsUrl = "https://example.invalid/maichart/private-chart/comments?query=private-token";

        /// <summary>Exercises read-only retries using both exception wrappers exposed by Android runtimes.</summary>
        private static async Task VerifyAndroidReadRecoveryAsync()
        {
            await using var journal = new DiagnosticJournal();
            var host = new TestDiagnostics(journal);
            var nativeFailure = NativeFailure();
            var transport = new ScriptedTransport((request, _, attempt) =>
            {
                TestAssert.Equal(HttpMethod.Get, request.Method, "Retry preserves the comment read method");
                TestAssert.Equal(new Uri(CommentsUrl), request.RequestUri, "Retry preserves the target URI");
                TestAssert.Equal("session=private-cookie", request.Headers.GetValues("Cookie").Single(),
                    "Retry retains the session header");
                return attempt == 1 ? Task.FromException<HttpResponseMessage>(nativeFailure)
                    : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            });
            using var client = new HttpMessageInvoker(new AndroidNetworkDiagnosticsHandler(transport, host));
            using var request = new HttpRequestMessage(HttpMethod.Get, CommentsUrl);
            request.Headers.Add("Cookie", "session=private-cookie");
            using var response = await client.SendAsync(request, CancellationToken.None);
            TestAssert.Equal(HttpStatusCode.OK, response.StatusCode, "Transient comment failure recovers automatically");
            TestAssert.Equal(2, transport.Attempts, "Recovery sends exactly one retry");

            var history = journal.Snapshot();
            var events = history.Split(Environment.NewLine)
                .Where(static entry => entry.Contains("Network.HttpCommentList ", StringComparison.Ordinal)).ToArray();
            TestAssert.True(events is [var started, var retrying, var succeeded]
                && started.Contains(" Started", StringComparison.Ordinal) && retrying.Contains(" Retrying", StringComparison.Ordinal)
                && succeeded.Contains(" Succeeded status=200", StringComparison.Ordinal),
                "The diagnostic timeline includes the retry and its final outcome in order.");
            TestAssert.Equal(1, events.Select(static entry => entry.Split(" value=")[^1]).Distinct().Count(),
                "Both attempts share a diagnostic request number");
            TestAssert.True(!history.Contains("private-", StringComparison.Ordinal),
                "Recovery logging preserves the privacy of the URI, session header and native exception text.");

            var wrappedFailure = new HttpRequestException("private-wrapper", NativeFailure(new Java.Net.SocketException("private-socket")));
            var persistent = new ScriptedTransport((_, _, _) => Task.FromException<HttpResponseMessage>(wrappedFailure));
            using var persistentClient = new HttpMessageInvoker(new AndroidNetworkDiagnosticsHandler(persistent, host));
            using var head = new HttpRequestMessage(HttpMethod.Head, CommentsUrl);
            await TestAssert.ThrowsAsync<HttpRequestException>(() => persistentClient.SendAsync(head, CancellationToken.None));
            TestAssert.Equal(2, persistent.Attempts, "A persistent native failure reaches the caller after one retry");

            var interruptedTls = new HttpRequestException(HttpRequestError.SecureConnectionError, "private-tls",
                new Javax.Net.Ssl.SSLHandshakeException(new Java.IO.EOFException()));
            var interrupted = new ScriptedTransport((_, _, attempt) => attempt == 1
                ? Task.FromException<HttpResponseMessage>(interruptedTls)
                : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
            using var interruptedClient = new HttpMessageInvoker(new AndroidNetworkDiagnosticsHandler(interrupted, host));
            using var interruptedRequest = new HttpRequestMessage(HttpMethod.Get, "https://example.invalid/maichart/example/image");
            using var interruptedResponse = await interruptedClient.SendAsync(interruptedRequest, CancellationToken.None);
            TestAssert.Equal(HttpStatusCode.OK, interruptedResponse.StatusCode, "An interrupted TLS handshake can recover");
            TestAssert.Equal(2, interrupted.Attempts, "The TLS EOF is retried once");
        }

        /// <summary>Checks that unsafe methods, requests with content and server decisions keep their existing behavior.</summary>
        private static async Task VerifyAndroidRetryExclusionsAsync()
        {
            await using var journal = new DiagnosticJournal();
            var host = new TestDiagnostics(journal);
            await VerifyFailureAsync(new HttpRequestMessage(HttpMethod.Post, CommentsUrl)
                { Content = new StringContent("private-comment") }, NativeFailure());
            await VerifyFailureAsync(new HttpRequestMessage(HttpMethod.Get, CommentsUrl)
                { Content = new StringContent("private-payload") }, NativeFailure());
            await VerifyFailureAsync(new HttpRequestMessage(HttpMethod.Get, CommentsUrl),
                new WebException("private-tls", new Java.IO.IOException("private-certificate"),
                    WebExceptionStatus.TrustFailure, null));
            await VerifyFailureAsync(new HttpRequestMessage(HttpMethod.Get, CommentsUrl),
                new HttpRequestException(HttpRequestError.SecureConnectionError, "private-tls",
                    new Javax.Net.Ssl.SSLHandshakeException(new System.Security.Authentication.AuthenticationException("private-certificate"))));

            var rejected = new ScriptedTransport((_, _, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)));
            using var client = new HttpMessageInvoker(new AndroidNetworkDiagnosticsHandler(rejected, host));
            using var read = new HttpRequestMessage(HttpMethod.Get, CommentsUrl);
            using var response = await client.SendAsync(read, CancellationToken.None);
            TestAssert.Equal(HttpStatusCode.Forbidden, response.StatusCode, "HTTP authentication responses are preserved");
            TestAssert.Equal(1, rejected.Attempts, "HTTP responses do not start a transport retry");
            TestAssert.True(!journal.Snapshot().Contains(" Retrying", StringComparison.Ordinal),
                "Ineligible failures are not logged as retries.");

            async Task VerifyFailureAsync<TException>(HttpRequestMessage request, TException failure) where TException : Exception
            {
                using (request)
                {
                    var transport = new ScriptedTransport((_, _, _) => Task.FromException<HttpResponseMessage>(failure));
                    using var client = new HttpMessageInvoker(new AndroidNetworkDiagnosticsHandler(transport, host));
                    await TestAssert.ThrowsAsync<TException>(() => client.SendAsync(request, CancellationToken.None));
                    TestAssert.Equal(1, transport.Attempts, "Ineligible requests reach the native handler only once");
                }
            }
        }

        /// <summary>Verifies deadline recovery, a final timeout, and the native connection timeout path.</summary>
        private static async Task VerifyAndroidRequestTimeoutAsync()
        {
            await using var journal = new DiagnosticJournal();
            var host = new TestDiagnostics(journal);
            var shortDeadline = TimeSpan.FromMilliseconds(35);
            using var testLifetime = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var previousAttemptCompleted = false;
            var recoverable = new ScriptedTransport(async (_, token, attempt) =>
            {
                if (attempt == 1)
                {
                    try
                    {
                        return await WaitForCancellationAsync(token);
                    }
                    finally
                    {
                        previousAttemptCompleted = true;
                    }
                }
                TestAssert.True(previousAttemptCompleted, "The first request must finish cancellation before it is retried.");
                return new HttpResponseMessage(HttpStatusCode.OK);
            });
            using var recoveredClient = new HttpMessageInvoker(new AndroidNetworkDiagnosticsHandler(recoverable, host,
                commentHeaderTimeout: shortDeadline));
            using var recoverableRequest = new HttpRequestMessage(HttpMethod.Get, CommentsUrl);
            using var response = await recoveredClient.SendAsync(recoverableRequest, testLifetime.Token);
            TestAssert.Equal(HttpStatusCode.OK, response.StatusCode, "A short comment header timeout can recover on retry");
            TestAssert.Equal(2, recoverable.Attempts, "The deadline starts one retry");

            var slow = new ScriptedTransport((_, token, _) => WaitForCancellationAsync(token));
            using var slowClient = new HttpMessageInvoker(new AndroidNetworkDiagnosticsHandler(slow, host,
                commentHeaderTimeout: shortDeadline));
            using var slowRequest = new HttpRequestMessage(HttpMethod.Get, "https://example.invalid/maichart/example/interactsum");
            await TestAssert.ThrowsAsync<SourceRequestTimeoutException>(() => slowClient.SendAsync(slowRequest, testLifetime.Token));
            TestAssert.Equal(2, slow.Attempts, "Repeated header timeouts fail after one retry");

            var native = new ScriptedTransport((_, _, _) => Task.FromException<HttpResponseMessage>(
                new HttpRequestException("private-connect", new Java.Net.SocketTimeoutException())));
            using var nativeClient = new HttpMessageInvoker(new AndroidNetworkDiagnosticsHandler(native, host));
            using var nativeRequest = new HttpRequestMessage(HttpMethod.Get, "https://example.invalid/info");
            await TestAssert.ThrowsAsync<SourceRequestTimeoutException>(() => nativeClient.SendAsync(nativeRequest, testLifetime.Token));
            TestAssert.Equal(1, native.Attempts, "A native connect timeout reports failure promptly");
            var history = journal.Snapshot();
            TestAssert.True(history.Contains("HttpInteractionSummary Failed", StringComparison.Ordinal)
                && history.Contains(nameof(SourceRequestTimeoutException), StringComparison.Ordinal)
                && history.Contains("Java.Net.SocketTimeoutException", StringComparison.Ordinal)
                && !history.Contains(" Canceled", StringComparison.Ordinal),
                "Both kinds of timeout log failure distinct from caller cancellation.");

            static async Task<HttpResponseMessage> WaitForCancellationAsync(CancellationToken token)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
        }

        /// <summary>Covers the native cancellation race and a cancellation during the retry delay.</summary>
        private static async Task VerifyAndroidRetryCancellationAsync()
        {
            await using var journal = new DiagnosticJournal();
            using var nativeCancel = new CancellationTokenSource();
            var nativeRace = new ScriptedTransport((_, _, _) =>
            {
                nativeCancel.Cancel();
                return Task.FromException<HttpResponseMessage>(NativeFailure());
            });
            using var raceClient = new HttpMessageInvoker(new AndroidNetworkDiagnosticsHandler(nativeRace, new TestDiagnostics(journal)));
            using var raceRequest = new HttpRequestMessage(HttpMethod.Get, CommentsUrl);
            await TestAssert.ThrowsAsync<OperationCanceledException>(() => raceClient.SendAsync(raceRequest, nativeCancel.Token));
            TestAssert.Equal(1, nativeRace.Attempts, "An I/O cancellation does not send another request");
            TestAssert.True(!journal.Snapshot().Contains(" Retrying", StringComparison.Ordinal),
                "A native exception raised after cancellation does not start a retry.");

            using var delayCancel = new CancellationTokenSource();
            var host = new TestDiagnostics(journal)
            {
                EventRecorded = result =>
                {
                    if (result == DiagnosticResult.Retrying)
                    {
                        delayCancel.Cancel();
                    }
                }
            };
            var delayRace = new ScriptedTransport((_, _, _) => Task.FromException<HttpResponseMessage>(NativeFailure()));
            using var delayClient = new HttpMessageInvoker(new AndroidNetworkDiagnosticsHandler(delayRace, host));
            using var delayRequest = new HttpRequestMessage(HttpMethod.Get, CommentsUrl);
            await TestAssert.ThrowsAsync<OperationCanceledException>(() => delayClient.SendAsync(delayRequest, delayCancel.Token));
            TestAssert.Equal(1, delayRace.Attempts, "Cancellation while waiting for a retry stops the second attempt");
            var history = journal.Snapshot();
            TestAssert.Equal(2, history.Split(Environment.NewLine).Count(static entry => entry.Contains(" Canceled", StringComparison.Ordinal)),
                "Both requests that are canceled emit a cancellation outcome");
            TestAssert.True(!history.Contains(" Failed", StringComparison.Ordinal),
                "Canceled native requests are absent from failure diagnostics.");
        }

        private static WebException NativeFailure(Exception? exactAndroidCause = null) =>
            new("private-native-io", exactAndroidCause ?? new Java.IO.IOException("private-java-io"), WebExceptionStatus.UnknownError, null);

        private sealed class TestDiagnostics(DiagnosticJournal journal) : IAppDiagnostics
        {
            public int Shares { get; private set; }
            public string SharedText { get; private set; } = string.Empty;
            public AppDiagnosticOptions Options { get; private set; } = AppDiagnosticOptions.Default;
            public Action<DiagnosticResult>? EventRecorded { get; init; }

            public void Configure(AppDiagnosticOptions options) => Options = options.Normalize();

            public void RecordFailure(Exception exception) => journal.RecordFailure("Application error", exception);

            public void RecordEvent(DiagnosticArea area, DiagnosticAction action, DiagnosticResult result,
                int? statusCode = null, long? elapsedMilliseconds = null, int? value = null)
            {
                journal.Record($"{area}.{action} {result} status={statusCode} elapsedMs={elapsedMilliseconds} value={value}");
                EventRecorded?.Invoke(result);
            }

            public Task ShareAsync(CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Shares++;
                SharedText = journal.Snapshot();
                return Task.CompletedTask;
            }
        }

        private sealed class RejectLogin : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var response = new HttpResponseMessage(HttpStatusCode.Unauthorized);
                response.Headers.TryAddWithoutValidation("Set-Cookie", "session=private-response");
                return Task.FromResult(response);
            }
        }

        private sealed class FailCommentRequest(WebException failure) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromException<HttpResponseMessage>(failure);
        }

        private sealed class ScriptedTransport(
            Func<HttpRequestMessage, CancellationToken, int, Task<HttpResponseMessage>> send) : HttpMessageHandler
        {
            public int Attempts { get; private set; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                send(request, cancellationToken, ++Attempts);
        }
    }
}

namespace Java.IO
{
    /// <summary>Provides the Android exception name to the desktop diagnostic test runner.</summary>
    internal sealed class IOException(string message) : Exception(message);

    /// <summary>Provides the native end-of-stream exception name to the desktop test runner.</summary>
    internal sealed class EOFException : Exception;
}

namespace Java.Net
{
    /// <summary>Provides the Android socket exception name to the desktop diagnostic test runner.</summary>
    internal sealed class SocketException(string message) : Exception(message);

    /// <summary>Provides the native socket timeout exception name to the desktop test runner.</summary>
    internal sealed class SocketTimeoutException : Exception;
}

namespace Javax.Net.Ssl
{
    /// <summary>Models a native handshake wrapper for its EOF or certificate cause.</summary>
    internal sealed class SSLHandshakeException(Exception cause) : Exception("private-handshake", cause);
}
