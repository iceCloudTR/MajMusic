#nullable enable

using MajMusic.Core.Models;

namespace MajMusic.Core.Abstractions
{
    /// <summary>Looks up bounded, distinct field values in the synchronized local catalog.</summary>
    public interface ILibrarySearchSuggestions
    {
        /// <summary>Completes the given fragment without resolving media or contacting an endpoint.</summary>
        /// <param name="query">The keyword or field being edited.</param>
        /// <param name="cancellationToken">Cancels superseded input.</param>
        /// <returns>Ranked, executable field expressions drawn from the index.</returns>
        Task<IReadOnlyList<LibrarySearchQuery>> SuggestAsync(LibrarySearchQuery query, CancellationToken cancellationToken = default);
    }
}
