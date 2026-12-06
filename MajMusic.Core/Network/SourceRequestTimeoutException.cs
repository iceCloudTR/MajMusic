#nullable enable

using System.Net;
using System.Net.Sockets;

namespace MajMusic.Core.Network
{
    /// <summary>Indicates that an online source did not respond within the transport deadline.</summary>
    public sealed class SourceRequestTimeoutException : TimeoutException
    {
        /// <summary>Creates a timeout with its original cause for diagnostics.</summary>
        /// <param name="innerException">The observed transport failure or deadline cancellation.</param>
        public SourceRequestTimeoutException(Exception innerException)
            : base("The source did not respond in time.", innerException)
        {
        }

        /// <summary>Recognizes a transport deadline even when the error is wrapped by an HTTP or stream API.</summary>
        /// <param name="exception">The failure returned by the transport.</param>
        /// <returns>Whether the failure chain contains a transport timeout without an HTTP response.</returns>
        public static bool IsTransportTimeout(Exception exception)
        {
            for (Exception? cause = exception; cause is not null; cause = cause.InnerException)
            {
                if (cause is WebException { Status: WebExceptionStatus.Timeout, Response: null }
                    or SocketException { SocketErrorCode: SocketError.TimedOut }
                    || cause.GetType().FullName == "Java.Net.SocketTimeoutException")
                {
                    return true;
                }
            }
            return false;
        }
    }
}
