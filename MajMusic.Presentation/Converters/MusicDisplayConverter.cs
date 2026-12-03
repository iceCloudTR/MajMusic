#nullable enable

using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media.Imaging;
using MajMusic.Core.Models;

namespace MajMusic.Presentation.Converters
{
    /// <summary>Formats library and playlist metadata without doing I/O from a binding.</summary>
    public sealed class MusicDisplayConverter : IValueConverter
    {
        /// <summary>Shows the chart designer, falling back to the artist for tracks without a designer credit.</summary>
        public static IValueConverter ChartCredit { get; } = new FuncValueConverter<MusicTrack?, string>(Credit);

        private static string Credit(MusicTrack? track) =>
            string.IsNullOrWhiteSpace(track?.Designer) ? track?.Artist ?? string.Empty : track.Designer;

        /// <summary>Reuses visible card artwork while the selected song's detail cover is loading.</summary>
        public static IMultiValueConverter InspectedArtwork { get; } =
            new FuncMultiValueConverter<object?, Bitmap?>((IReadOnlyList<object?> values) =>
                values is [var thumbnail, var cover] ? thumbnail as Bitmap ?? cover as Bitmap : null);

        /// <summary>Shows an explicit play action only when the inspected song does not own the transport.</summary>
        public static IMultiValueConverter IsOtherTrack { get; } =
            new FuncMultiValueConverter<object?, bool>((IReadOnlyList<object?> values) =>
                values is [MusicTrack selected, var transport] && selected.Id != (transport as MusicTrack)?.Id);

        /// <summary>Identifies the inspected song beside its audio details when another song owns the player.</summary>
        public static IMultiValueConverter InspectedTrackCaption { get; } =
            new FuncMultiValueConverter<object?, string>((IReadOnlyList<object?> values) =>
            {
                if (values is not [MusicTrack selected, var transport] || selected.Id == (transport as MusicTrack)?.Id)
                {
                    return string.Empty;
                }
                var credit = Credit(selected);
                return string.IsNullOrWhiteSpace(credit) ? selected.Title : $"{selected.Title} · {credit}";
            });

        /// <summary>Shows the library duration when the seek bar does not already display this song's duration.</summary>
        public static IMultiValueConverter InspectedTrackDuration { get; } =
            new FuncMultiValueConverter<object?, string>((IReadOnlyList<object?> values) => values switch
            {
                [MusicTrack selected, MusicTrack playing, string duration] when selected.Id == playing.Id && duration != "--:--"
                    => string.Empty,
                [MusicTrack selected, _, _] => DurationLabel(selected),
                _ => string.Empty
            });

        /// <inheritdoc />
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is MusicTrack track)
            {
                return (parameter as string) switch
                {
                    "duration" => DurationLabel(track),
                    "audio" => AudioLabel(track),
                    "sourceAudio" => AudioLabel(track, includeSource: true),
                    "source" => SourceLabel(track),
                    _ => string.Empty
                };
            }

            if (value is MusicPlaylist playlist)
            {
                var label = playlist.IsCloud ? "云端" + (playlist.SourceName is { Length: > 0 } source ? " · " + source : string.Empty) : playlist.ContentKind switch
                {
                    PlaylistContentKind.Local => "纯本地",
                    PlaylistContentKind.Online => "纯在线",
                    PlaylistContentKind.Mixed => "混合",
                    PlaylistContentKind.Unresolved => "待匹配",
                    _ => "空列表"
                };
                return playlist.UnresolvedCount > 0 ? $"{label} · {playlist.UnresolvedCount} 首待匹配" : label;
            }

            if (value is LocalDirectorySource directory)
            {
                return directory.Kind == LocalDirectoryKind.MusicLibrary ? "曲库" : "收藏夹索引";
            }

            return string.Empty;
        }

        /// <inheritdoc />
        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }

        private static string SourceLabel(MusicTrack track) => track.RemoteId is null ? "本地" : track.SourceName ?? "云端";

        private static string DurationLabel(MusicTrack track) => track.Duration is { TotalSeconds: > 0 } duration
            ? duration.TotalHours >= 1 ? $"{(long)duration.TotalHours}:{duration.Minutes:00}:{duration.Seconds:00}"
                : $"{(long)duration.TotalMinutes:00}:{duration.Seconds:00}" : "--:--";

        /// <summary>Formats the available audio metadata in display order.</summary>
        /// <param name="track">The immutable indexed entry.</param>
        /// <param name="includeSource">Whether to put the source immediately before the encoding.</param>
        /// <returns>A compact bitrate and sample-rate label.</returns>
        private static string AudioLabel(MusicTrack track, bool includeSource = false)
        {
            var parts = new List<string>();
            if (includeSource)
            {
                parts.Add(SourceLabel(track));
            }
            if (track.AudioInfo?.BitrateBitsPerSecond is { } bitrate)
            {
                parts.Add($"{(track.AudioInfo.IsBitrateEstimated ? "≈" : "")}{bitrate / 1000d:0.#} kbps");
            }

            if (track.AudioInfo?.SampleRateHz is { } rate)
            {
                parts.Add($"{rate / 1000d:0.##} kHz");
            }

            return parts.Count > 0 ? string.Join(" · ", parts) : track.RemoteId is not null ? "云端" : "—";
        }
    }
}
