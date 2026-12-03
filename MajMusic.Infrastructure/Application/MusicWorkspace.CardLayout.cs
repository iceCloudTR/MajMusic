#nullable enable

using MajMusic.Core.Abstractions;
using MajMusic.Core.Models;

namespace MajMusic.Infrastructure.Application
{
    /// <summary>Persists list density without replacing other preference editors' changes.</summary>
    public sealed partial class MusicWorkspace : ICardLayoutPreferencesWorkspace
    {
        /// <inheritdoc />
        public async Task<AppSettings> UpdateCardLayoutAsync(SongCardLayout layout, CancellationToken cancellationToken = default)
        {
            if (!Enum.IsDefined(layout))
            {
                throw new ArgumentOutOfRangeException(nameof(layout));
            }

            return await UpdatePreferencesAsync(settings => settings with { CardLayout = layout }, cancellationToken).ConfigureAwait(false);
        }
    }
}
