#nullable enable

using MajMusic.Core.Models;
using MajMusic.Presentation.Diagnostics;
using MajMusic.Presentation.ViewModels;

namespace MajMusic.Presentation.Converters
{
    /// <summary>Provides typed selection labels to Arc without runtime property lookup.</summary>
    public static class MusicSelectLabels
    {
        /// <summary>Gets the visible label of a light, dark or system appearance choice.</summary>
        public static Func<object?, string?> Appearance { get; } = static item => (item as AppearanceOption)?.Name;
        /// <summary>Gets the localized name of a spacious, compact or small card layout.</summary>
        public static Func<object?, string?> CardLayout { get; } = static item => (item as CardLayoutOption)?.Name;
        /// <summary>Gets the visible source-priority label for keyword searches.</summary>
        public static Func<object?, string?> SearchSourcePriority { get; } = static item => (item as SearchSourcePriorityOption)?.Name;
        /// <summary>Gets the visible range used by an explicitly requested local-music cleanup.</summary>
        public static Func<object?, string?> LocalMediaCleanup { get; } = static item => (item as LocalMediaCleanupOption)?.Name;
        /// <summary>Gets the label used for a diagnostic detail level.</summary>
        public static Func<object?, string?> DiagnosticDetail { get; } = static item => item switch
        {
            DiagnosticDetailLevel.Errors => "仅错误",
            DiagnosticDetailLevel.Standard => "标准",
            DiagnosticDetailLevel.Verbose => "详细",
            _ => null
        };
        /// <summary>Gets the local journal cap label in mebibytes.</summary>
        public static Func<object?, string?> DiagnosticSize { get; } = static item => item is int limit ? $"{limit} MiB" : null;
        /// <summary>Gets the display label of an independent endpoint and its current account.</summary>
        public static Func<object?, string?> Endpoint { get; } = static item => (item as EndpointProfile)?.DisplayName;
        /// <summary>Gets the display label of a remembered account or Guest.</summary>
        public static Func<object?, string?> Account { get; } = static item => (item as SavedAccountOption)?.DisplayName;
        /// <summary>Gets the display label of a configured directory role.</summary>
        public static Func<object?, string?> DirectoryKind { get; } = static item => (item as DirectoryKindOption)?.Name;
        /// <summary>Gets the display label of an audio output device.</summary>
        public static Func<object?, string?> OutputDevice { get; } = static item => (item as AudioOutputDevice)?.Name;
        /// <summary>Gets a playlist name and its local, mixed or cloud classification.</summary>
        public static Func<object?, string?> Playlist { get; } = static item => item is MusicPlaylist playlist
            ? playlist.Name + " · " + (playlist.IsCloud ? playlist.SourceName ?? "云端" : playlist.ContentKind switch
            {
                PlaylistContentKind.Local => "本地",
                PlaylistContentKind.Online => "在线",
                PlaylistContentKind.Mixed => "混合",
                PlaylistContentKind.Unresolved => "待匹配",
                _ => "空列表"
            }) : null;
    }
}
