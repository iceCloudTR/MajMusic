#nullable enable

using System.Net;
using MajMusic.Android.Diagnostics;
using MajMusic.Android.Network;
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
        }

        private sealed class TestDiagnostics(DiagnosticJournal journal) : IAppDiagnostics
        {
            public int Shares { get; private set; }
            public string SharedText { get; private set; } = string.Empty;
            public AppDiagnosticOptions Options { get; private set; } = AppDiagnosticOptions.Default;

            public void Configure(AppDiagnosticOptions options) => Options = options.Normalize();

            public void RecordFailure(Exception exception) => journal.RecordFailure("Application error", exception);

            public void RecordEvent(DiagnosticArea area, DiagnosticAction action, DiagnosticResult result,
                int? statusCode = null, long? elapsedMilliseconds = null, int? value = null) =>
                journal.Record($"{area}.{action} {result} status={statusCode} elapsedMs={elapsedMilliseconds} value={value}");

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
    }
}
