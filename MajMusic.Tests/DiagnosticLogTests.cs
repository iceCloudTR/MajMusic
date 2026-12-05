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
        }

        private sealed class TestDiagnostics(DiagnosticJournal journal) : IAppDiagnostics
        {
            public int Shares { get; private set; }
            public string SharedText { get; private set; } = string.Empty;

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
    }
}
