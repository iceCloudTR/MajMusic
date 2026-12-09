#nullable enable

namespace MajMusic.Core.Models
{
    /// <summary>Stores non-secret preferences; new installations perform no online requests.</summary>
    public sealed record AppSettings
    {
        /// <summary>The shared card density to use before a preference has been saved.</summary>
        public const SongCardLayout DefaultCardLayout = SongCardLayout.Small;

        /// <summary>The visual style to use before a material preference has been saved.</summary>
        public const SurfaceStyle DefaultMaterial = SurfaceStyle.Maji;

        /// <summary>Gets whether the user has explicitly enabled configured online sources.</summary>
        public bool OnlineEnabled { get; init; }

        /// <summary>Gets the saved light, dark or system appearance; existing installations retain dark mode.</summary>
        public AppearancePreference Appearance { get; init; } = AppearancePreference.Dark;

        /// <summary>Gets the saved visual style, defaulting to MAJI when the setting is absent.</summary>
        public SurfaceStyle Material { get; init; } = DefaultMaterial;

        /// <summary>Gets the saved music-list layout, defaulting to small cards when the setting is absent.</summary>
        public SongCardLayout CardLayout { get; init; } = DefaultCardLayout;

        /// <summary>Gets the configured endpoint selected for explicit online actions.</summary>
        public string? ActiveEndpointId { get; init; }

        /// <summary>Gets whether local or Net entries appear first in keyword searches.</summary>
        public SearchSourcePriority SearchSourcePriority { get; init; } = SearchSourcePriority.LocalFirst;

        /// <summary>Gets the stable endpoint IDs used to order Net groups in keyword searches.</summary>
        public IReadOnlyList<string> SearchEndpointOrder { get; init; } = Array.Empty<string>();

        /// <summary>Gets user-supplied endpoints; the default list is empty.</summary>
        public IReadOnlyList<EndpointConfiguration> Endpoints { get; init; } = Array.Empty<EndpointConfiguration>();

        /// <summary>Gets the explicitly selected read-only music roots used for rescanning and export protection.</summary>
        public IReadOnlyList<string> LocalMusicDirectories { get; init; } = Array.Empty<string>();

        /// <summary>Gets the independently configured music-library and collection-index directories.</summary>
        public IReadOnlyList<LocalDirectorySource> LocalDirectorySources { get; init; } = Array.Empty<LocalDirectorySource>();

        /// <summary>Gets the directory configuration version used to migrate legacy music roots exactly once.</summary>
        public int LocalDirectoryFormatVersion { get; init; }

        /// <summary>Gets the independent media root, or null for the application's own data directory.</summary>
        public string? MediaStorageDirectory { get; init; }

        /// <summary>Gets the maximum size of automatically evictable cached resources in bytes.</summary>
        public long CacheLimitBytes { get; init; } = 1024L * 1024 * 1024;

        /// <summary>Gets native chart practice preferences.</summary>
        public ChartPracticeOptions ChartPractice { get; init; } = new();

        /// <summary>Gets persistent application-volume and native-device preferences.</summary>
        public AudioOutputPreferences AudioOutput { get; init; } = new();
    }
}
