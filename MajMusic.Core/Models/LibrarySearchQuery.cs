#nullable enable

namespace MajMusic.Core.Models
{
    /// <summary>Identifies the source metadata to which an exact catalog filter applies.</summary>
    public enum LibrarySearchField
    {
        /// <summary>The credited song title.</summary>
        Title,
        /// <summary>The credited musician.</summary>
        Artist,
        /// <summary>The credited chart author.</summary>
        Designer,
        /// <summary>An individual author or public tag.</summary>
        Tag,
        /// <summary>The account that published the chart.</summary>
        Uploader,
        /// <summary>The chart identifier assigned by a remote server.</summary>
        Id,
        /// <summary>The case-sensitive chart digest.</summary>
        Hash
    }

    /// <summary>A keyword, or one field and its complete value. Formatting round-trips spaces and embedded colons.</summary>
    /// <param name="Field">The exact field, or null for an ordinary keyword.</param>
    /// <param name="Value">The trimmed keyword or field value.</param>
    public readonly record struct LibrarySearchQuery(LibrarySearchField? Field, string Value)
    {
        /// <summary>Reads a leading field name, treating unrecognized prefixes as ordinary song text.</summary>
        /// <param name="input">The player's input.</param>
        /// <returns>The normalized catalog query.</returns>
        public static LibrarySearchQuery Parse(string? input)
        {
            var text = input?.Trim() ?? string.Empty;
            var separator = text.AsSpan().IndexOfAny(':', '：');
            if (separator > 0)
            {
                LibrarySearchField? field = text[..separator].Trim().ToLowerInvariant() switch
                {
                    "title" or "曲名" => LibrarySearchField.Title,
                    "artist" or "曲师" => LibrarySearchField.Artist,
                    "designer" or "谱师" => LibrarySearchField.Designer,
                    "tag" or "标签" => LibrarySearchField.Tag,
                    "uploader" or "上传人" => LibrarySearchField.Uploader,
                    "id" => LibrarySearchField.Id,
                    "hash" => LibrarySearchField.Hash,
                    _ => null
                };
                if (field.HasValue)
                {
                    return new(field, text[(separator + 1)..].Trim());
                }
            }

            return new(null, text);
        }

        /// <summary>Checks whether two completions apply the same field and value, preserving digest case.</summary>
        /// <param name="other">The completion to compare.</param>
        /// <returns>Whether a live update can reuse the already selected filter.</returns>
        public bool MatchesFilter(LibrarySearchQuery other)
        {
            var comparison = Field == LibrarySearchField.Hash ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            return Field == other.Field && string.Equals(Value, other.Value, comparison);
        }

        /// <summary>Formats the same expression accepted by the search box.</summary>
        /// <returns>The keyword or a canonical field expression.</returns>
        public override string ToString() => Field is { } field ? $"{field.ToString().ToLowerInvariant()}:{Value}" : Value;
    }
}
