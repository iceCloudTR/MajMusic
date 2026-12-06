#nullable enable

using System.Net;
using Xamarin.Android.Net;

namespace MajMusic.Android.Network
{
    /// <summary>Configures Android's native HTTP transport for endpoint and media requests.</summary>
    internal static class AndroidHttpTransport
    {
        /// <summary>Creates a transport with finite connect and native read deadlines.</summary>
        /// <returns>The caller-owned handler. Cookies and redirects remain application-owned.</returns>
        internal static AndroidMessageHandler CreateHandler() => new()
        {
            UseCookies = false,
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(8),
            // A response-body read can be blocked in Java even after managed cancellation.
            ReadTimeout = TimeSpan.FromSeconds(30),
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
    }
}
