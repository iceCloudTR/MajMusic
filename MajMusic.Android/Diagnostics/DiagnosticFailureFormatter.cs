#nullable enable

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace MajMusic.Android.Diagnostics
{
    /// <summary>Reports exception classifications and code locations without copying exception messages or response contents.</summary>
    internal static class DiagnosticFailureFormatter
    {
        /// <summary>Limits how many exceptions are inspected in a nested failure.</summary>
        private const int MaximumCauses = 4;

        /// <summary>Limits the number of stack frames included at the detailed level.</summary>
        private const int MaximumFrames = 8;

        /// <summary>Formats a failure using type names, numeric codes and optional managed method names.</summary>
        /// <param name="category">A fixed application-owned label for the failure.</param>
        /// <param name="exception">The failure to classify.</param>
        /// <param name="includeStack">Whether to include a bounded managed stack with no file information.</param>
        /// <returns>Formatted diagnostic text with no exception messages, file paths or network addresses.</returns>
        internal static string Format(string category, Exception exception, bool includeStack)
        {
            var text = new StringBuilder(category).Append(": ");
            var depth = 0;
            foreach (var failure in ReadCauses(exception))
            {
                if (depth++ > 0)
                {
                    text.AppendLine().Append("  caused by ");
                }

                text.Append(failure.GetType().FullName)
                    .Append(" (0x").Append(failure.HResult.ToString("X8")).Append(')');
                if (TryGetStatus(failure) is { } status)
                {
                    text.Append(" HTTP ").Append((int)status);
                }
                switch (failure)
                {
                    case WebException network:
                        text.Append(" webStatus=").Append(network.Status);
                        break;
                    case HttpRequestException request:
                        text.Append(" httpError=").Append(request.HttpRequestError);
                        break;
                    case HttpIOException response:
                        text.Append(" httpError=").Append(response.HttpRequestError);
                        break;
                    case SocketException socket:
                        text.Append(" socketError=").Append(socket.SocketErrorCode);
                        break;
                }
            }

            if (includeStack)
            {
                foreach (var frame in new StackTrace(exception, fNeedFileInfo: false).GetFrames().Take(MaximumFrames))
                {
                    if (frame.GetMethod() is { } method)
                    {
                        var declaringType = method.DeclaringType;
                        if (declaringType is { IsConstructedGenericType: true })
                        {
                            declaringType = declaringType.GetGenericTypeDefinition();
                        }
                        text.AppendLine().Append("  at ").Append(declaringType?.FullName).Append('.').Append(method.Name);
                    }
                }
            }

            return text.ToString();
        }

        /// <summary>Finds the first available HTTP status in the exception's bounded cause chain.</summary>
        /// <param name="exception">The error thrown by the native HTTP handler.</param>
        /// <returns>The numeric HTTP status, or null if the failure provides none.</returns>
        internal static int? GetHttpStatusCode(Exception exception)
        {
            foreach (var failure in ReadCauses(exception))
            {
                if (TryGetStatus(failure) is { } status)
                {
                    return (int)status;
                }
            }
            return null;
        }

        /// <summary>Reads response status from known framework exception types.</summary>
        /// <param name="exception">One failure in the cause chain.</param>
        /// <returns>The HTTP status if it was captured by the framework.</returns>
        private static HttpStatusCode? TryGetStatus(Exception exception) => exception switch
        {
            HttpRequestException request => request.StatusCode,
            WebException { Response: HttpWebResponse response } => response.StatusCode,
            _ => null
        };

        /// <summary>Traverses a bounded number of managed exception wrappers.</summary>
        /// <param name="exception">The outer failure.</param>
        /// <returns>The outermost failure followed by its available causes.</returns>
        private static IEnumerable<Exception> ReadCauses(Exception exception)
        {
            var current = (Exception?)exception;
            for (var depth = 0; depth < MaximumCauses && current is not null; depth++)
            {
                yield return current;
                current = current.InnerException;
            }
        }
    }
}
