#nullable enable

using MajMusic.Core.Abstractions;
using MajMusic.Core.Models;

namespace MajMusic.Infrastructure.Application
{
    /// <summary>Persists appearance independently of unrelated preference editors.</summary>
    public sealed partial class MusicWorkspace : IAppearancePreferencesWorkspace
    {
        /// <inheritdoc />
        public Task<AppSettings> UpdateAppearanceAsync(AppearancePreference appearance, CancellationToken cancellationToken = default)
        {
            return UpdateVisualPreferencesAsync(appearance, null, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<AppSettings> UpdateVisualPreferencesAsync(AppearancePreference? appearance, SurfaceStyle? material, CancellationToken cancellationToken = default)
        {
            if (material.HasValue && !Enum.IsDefined(material.Value))
            {
                throw new ArgumentOutOfRangeException(nameof(material));
            }
            if (appearance.HasValue && !Enum.IsDefined(appearance.Value))
            {
                throw new ArgumentOutOfRangeException(nameof(appearance));
            }

            return await UpdatePreferencesAsync(settings => settings with
            {
                Appearance = appearance ?? settings.Appearance,
                Material = material ?? settings.Material
            }, cancellationToken).ConfigureAwait(false);
        }
    }
}
