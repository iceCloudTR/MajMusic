#nullable enable

namespace MajMusic.Core.Models
{
    /// <summary>Normalizes search ordering preferences and applies them to indexed results.</summary>
    public static class SearchPreferences
    {
        /// <summary>Restores a supported source priority and a stable, duplicate-free order of configured endpoints.</summary>
        /// <param name="settings">The settings snapshot to normalize.</param>
        /// <returns>The settings with newly configured endpoints appended after surviving preferences.</returns>
        public static AppSettings Normalize(AppSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            return settings with
            {
                SearchSourcePriority = Enum.IsDefined(settings.SearchSourcePriority) ? settings.SearchSourcePriority : SearchSourcePriority.LocalFirst,
                SearchEndpointOrder = GetEndpointOrder(settings)
            };
        }

        /// <summary>Lists each configured ID once, in saved order followed by configuration order.</summary>
        /// <param name="settings">The saved order and current endpoint configurations.</param>
        /// <returns>The effective order for a keyword search.</returns>
        private static List<string> GetEndpointOrder(AppSettings settings)
        {
            var endpoints = settings.Endpoints ?? Array.Empty<EndpointConfiguration>();
            var remaining = new HashSet<string>(StringComparer.Ordinal);
            foreach (var endpoint in endpoints)
            {
                if (!string.IsNullOrWhiteSpace(endpoint?.Id))
                {
                    remaining.Add(endpoint.Id);
                }
            }

            var order = new List<string>(remaining.Count);
            foreach (var id in settings.SearchEndpointOrder ?? Array.Empty<string>())
            {
                if (remaining.Remove(id))
                {
                    order.Add(id);
                }
            }

            foreach (var endpoint in endpoints)
            {
                if (endpoint is not null && remaining.Remove(endpoint.Id))
                {
                    order.Add(endpoint.Id);
                }
            }

            return order;
        }

        /// <summary>Groups keyword matches before paging, preserving repository order within each source.</summary>
        /// <param name="tracks">The repository result in its existing stable order.</param>
        /// <param name="settings">The current source-order preferences.</param>
        /// <param name="cancellationToken">Stops grouping when the query is replaced or dismissed.</param>
        /// <returns>The original result if already ordered, otherwise a stable grouping of the same entries.</returns>
        public static IReadOnlyList<MusicTrack> OrderSearchResults(IReadOnlyList<MusicTrack> tracks, AppSettings settings,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(tracks);
            ArgumentNullException.ThrowIfNull(settings);
            if (tracks.Count < 2)
            {
                return tracks;
            }

            var onlineFirst = settings.SearchSourcePriority == SearchSourcePriority.OnlineFirst;
            var local = new SourceGroup(onlineFirst ? int.MaxValue : -1);
            var online = new List<SourceGroup>();
            var endpoints = new Dictionary<string, SourceGroup?>(StringComparer.Ordinal);
            Dictionary<string, SourceGroup?>? legacySources = null;
            foreach (var id in GetEndpointOrder(settings))
            {
                GetOnlineGroup(endpoints, id);
            }

            // Configured groups already have their rank. Unknown groups get theirs on first sight.
            var ordered = true;
            var previousRank = int.MinValue;
            foreach (var track in tracks)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var group = GroupFor(track);
                group.Count++;
                ordered &= previousRank <= group.Rank;
                previousRank = group.Rank;
            }

            if (ordered)
            {
                return tracks;
            }

            var offset = onlineFirst ? 0 : local.Count;
            foreach (var group in online)
            {
                group.NextIndex = offset;
                offset += group.Count;
            }
            local.NextIndex = onlineFirst ? offset : 0;

            var result = new MusicTrack[tracks.Count];
            foreach (var track in tracks)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var group = GroupFor(track);
                result[group.NextIndex++] = track;
            }
            return result;

            SourceGroup GroupFor(MusicTrack track)
            {
                if (track.EndpointId is { } id)
                {
                    return GetOnlineGroup(endpoints, id);
                }
                if (track.RemoteId is null)
                {
                    return local;
                }

                legacySources ??= IndexLegacySources(settings.Endpoints ?? Array.Empty<EndpointConfiguration>(), endpoints);
                return GetOnlineGroup(legacySources, track.SourceId);
            }

            SourceGroup GetOnlineGroup(Dictionary<string, SourceGroup?> groups, string id)
            {
                if (!groups.TryGetValue(id, out var group) || group is null)
                {
                    group = new SourceGroup(online.Count);
                    groups[id] = group;
                    online.Add(group);
                }
                return group;
            }
        }

        /// <summary>Maps legacy source IDs to configured groups only when routing would find a unique endpoint.</summary>
        /// <param name="endpoints">The configured endpoints that can claim an identity.</param>
        /// <param name="groups">The groups keyed by explicit endpoint ID.</param>
        /// <returns>A separate legacy identity map, with ambiguous identities left unassigned.</returns>
        private static Dictionary<string, SourceGroup?> IndexLegacySources(IReadOnlyList<EndpointConfiguration> endpoints,
            Dictionary<string, SourceGroup?> groups)
        {
            var sources = new Dictionary<string, SourceGroup?>(StringComparer.Ordinal);
            foreach (var endpoint in endpoints)
            {
                if (endpoint is null || string.IsNullOrWhiteSpace(endpoint.Id))
                {
                    continue;
                }

                var group = groups[endpoint.Id]!;
                AddAlias(endpoint.Id, group);
                if (endpoint.ServerId is { } serverId && serverId != endpoint.Id)
                {
                    AddAlias(serverId, group);
                }
            }
            return sources;

            void AddAlias(string id, SourceGroup group)
            {
                if (!sources.TryAdd(id, group))
                {
                    sources[id] = null;
                }
            }
        }

        /// <summary>Counts a source's entries and locates its contiguous slice in the result.</summary>
        /// <param name="rank">The group's position in source precedence.</param>
        private sealed class SourceGroup(int rank)
        {
            /// <summary>Gets the rank used to detect an already ordered result.</summary>
            public int Rank { get; } = rank;
            /// <summary>Gets or sets the number of matching entries in this source.</summary>
            public int Count { get; set; }
            /// <summary>Gets or sets the destination of the next entry in repository order.</summary>
            public int NextIndex { get; set; }
        }
    }
}
