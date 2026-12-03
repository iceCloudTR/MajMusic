#nullable enable

using System.Security.Cryptography;
using System.Text;

namespace MajMusic.Core.Models
{
    /// <summary>The searchable song credits and digest of an original Simai chart.</summary>
    /// <param name="Title">The song title, or an empty string if absent.</param>
    /// <param name="Artist">The credited musician.</param>
    /// <param name="Designer">The credited chart author.</param>
    /// <param name="Hash">The Base64 MD5 of the original bytes.</param>
    public sealed record MaidataHeader(string Title, string Artist, string Designer, string Hash)
    {
        /// <summary>Reads credits from a seekable file or buffered document, preserving the original bytes for chart identity.</summary>
        /// <param name="stream">The original chart stream positioned at its start.</param>
        /// <param name="token">Cancels hashing or header reading.</param>
        /// <param name="encoding">The fallback encoding for files without a BOM. Defaults to strict UTF-8.</param>
        /// <param name="headerOnly">Whether to stop at the first note block. Managed file imports also accept trailing credits.</param>
        /// <returns>The source metadata shared by file and Android document imports.</returns>
        public static async Task<MaidataHeader> ReadAsync(Stream stream, CancellationToken token, Encoding? encoding = null, bool headerOnly = true)
        {
            var digest = await MD5.HashDataAsync(stream, token).ConfigureAwait(false);
            stream.Position = 0;
            using var reader = new StreamReader(stream, encoding ?? new UTF8Encoding(false, true), true, leaveOpen: true);
            var title = string.Empty;
            var artist = string.Empty;
            var designer = string.Empty;
            while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
            {
                var separator = line.IndexOf('=');
                if (separator < 0)
                {
                    continue;
                }

                var key = line.AsSpan(0, separator).Trim();
                if (headerOnly && key.StartsWith("&inote_", StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }
                if (key.Equals("&title", StringComparison.OrdinalIgnoreCase) && !line.AsSpan(separator + 1).IsWhiteSpace())
                {
                    title = line[(separator + 1)..].Trim();
                }
                else if (key.Equals("&artist", StringComparison.OrdinalIgnoreCase))
                {
                    artist = line[(separator + 1)..].Trim();
                }
                else if (key.Equals("&des", StringComparison.OrdinalIgnoreCase))
                {
                    designer = line[(separator + 1)..].Trim();
                }
            }
            return new(title, artist, designer, Convert.ToBase64String(digest));
        }
    }
}
