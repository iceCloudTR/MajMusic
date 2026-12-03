#nullable enable

using MajMusic.Core.Abstractions;
using MajMusic.Core.Models;

namespace MajMusic.Infrastructure.Application
{
    /// <summary>Persists keyword-search source ordering without replacing account or media settings.</summary>
    public sealed partial class MusicWorkspace : ILibrarySearchSuggestions
    {
        /// <inheritdoc />
        public Task<IReadOnlyList<LibrarySearchQuery>> SuggestAsync(LibrarySearchQuery query, CancellationToken cancellationToken = default)
        {
            return _library.SuggestAsync(query, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<AppSettings> UpdateSearchPreferencesAsync(SearchSourcePriority sourcePriority,
            IReadOnlyList<string> endpointOrder, CancellationToken cancellationToken = default)
        {
            if (!Enum.IsDefined(sourcePriority))
            {
                throw new ArgumentOutOfRangeException(nameof(sourcePriority));
            }

            ArgumentNullException.ThrowIfNull(endpointOrder);
            return await UpdatePreferencesAsync(settings => SearchPreferences.Normalize(settings with
            {
                SearchSourcePriority = sourcePriority,
                SearchEndpointOrder = endpointOrder.ToArray()
            }), cancellationToken).ConfigureAwait(false);
        }
    }
}
