#nullable enable

using MajMusic.Core.Models;

namespace MajMusic.Core.Abstractions
{
    /// <summary>Updates keyword-search source ordering independently of unrelated preferences.</summary>
    public interface ISearchPreferencesWorkspace
    {
        /// <summary>Atomically updates source priority and endpoint precedence for keyword searches.</summary>
        /// <param name="sourcePriority">The source group shown first.</param>
        /// <param name="endpointOrder">The preferred stable endpoint IDs.</param>
        /// <param name="cancellationToken">Cancels the local preference write.</param>
        /// <returns>The complete preferences after normalization.</returns>
        Task<AppSettings> UpdateSearchPreferencesAsync(SearchSourcePriority sourcePriority,
            IReadOnlyList<string> endpointOrder, CancellationToken cancellationToken = default);
    }
}
