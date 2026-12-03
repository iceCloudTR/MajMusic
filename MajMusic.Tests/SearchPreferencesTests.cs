#nullable enable

using MajMusic.Core.Abstractions;
using MajMusic.Core.Models;
using MajMusic.Core.Playback;
using MajMusic.Infrastructure.Application;
using MajMusic.Infrastructure.Storage;
using MajMusic.Presentation.ViewModels;

namespace MajMusic.Tests
{
    /// <summary>Checks the stable local and Net grouping used by keyword search results.</summary>
    internal static class SearchPreferencesTests
    {
        /// <summary>Runs source-priority and endpoint-order regressions without network access.</summary>
        /// <returns>A task representing the completed deterministic assertions.</returns>
        public static async Task RunAsync()
        {
            VerifySourceOrder();
            VerifyLegacyGroups();
            await TestAssert.ThrowsAsync<OperationCanceledException>(() => Task.FromResult(
                SearchPreferences.OrderSearchResults([], new AppSettings(), new CancellationToken(canceled: true))));
            await VerifySearchPagesAsync();
            await VerifyDelayedEditsAsync();
        }

        /// <summary>Checks normalized settings and both supported source priorities.</summary>
        private static void VerifySourceOrder()
        {
            var endpointA = Endpoint("a");
            var endpointB = Endpoint("b");
            var settings = new AppSettings
            {
                Endpoints = [endpointA, endpointB],
                SearchEndpointOrder = ["b", "missing", "b"]
            };
            var normalized = SearchPreferences.Normalize(settings);
            TestAssert.True(normalized.SearchEndpointOrder.SequenceEqual(["b", "a"]),
                "Search preferences must remove missing and duplicate endpoint IDs while appending new sources.");

            var tracks = new[]
            {
                Track("local", null),
                Track("a-1", "a"),
                Track("b-1", "b"),
                Track("b-2", "b")
            };
            var localFirst = SearchPreferences.OrderSearchResults(tracks, normalized);
            TestAssert.True(localFirst.Select(track => track.Id).SequenceEqual(["local", "b-1", "b-2", "a-1"]),
                "Local-first search must keep local results first and apply the configured Net endpoint order.");

            var onlineFirst = SearchPreferences.OrderSearchResults(tracks, normalized with
            {
                SearchSourcePriority = SearchSourcePriority.OnlineFirst
            });
            TestAssert.True(onlineFirst.Select(track => track.Id).SequenceEqual(["b-1", "b-2", "a-1", "local"]),
                "Net-first search must keep each endpoint's existing result order within its group.");
            var unsupported = SearchPreferences.Normalize(settings with { SearchSourcePriority = (SearchSourcePriority)99 });
            TestAssert.True(unsupported.SearchSourcePriority == SearchSourcePriority.LocalFirst
                && unsupported.SearchEndpointOrder.SequenceEqual(normalized.SearchEndpointOrder),
                "An unknown saved priority must restore a selectable default and retain the endpoint precedence.");
        }

        /// <summary>Separates ambiguous and removed sources while preserving exact ownership and unknown-group order.</summary>
        private static void VerifyLegacyGroups()
        {
            var settings = new AppSettings
            {
                Endpoints = [Endpoint("a") with { ServerId = "shared" }, Endpoint("b") with { ServerId = "shared" },
                    Endpoint("c") with { ServerId = "solo" }, Endpoint("reserved") with { Id = "source:ghost" }],
                SearchEndpointOrder = ["b", "c", "a", "source:ghost"],
                SearchSourcePriority = SearchSourcePriority.OnlineFirst
            };
            MusicTrack[] tracks = [Legacy("shared-1", "shared"), Track("removed", "ghost"), Legacy("ghost-1", "ghost"),
                Track("archive", null) with { SourceId = "local/archive" }, Track("owned-a", "a") with { SourceId = "shared" },
                Legacy("legacy-c", "solo"), Track("owned-b", "b"), Track("reserved", "source:ghost"), Legacy("shared-2", "shared"),
                Legacy("ghost-2", "ghost"), Track("owned-c", "c")];

            var ordered = SearchPreferences.OrderSearchResults(tracks, settings);
            TestAssert.True(ordered.Select(track => track.Id).SequenceEqual(["owned-b", "legacy-c", "owned-c", "owned-a", "reserved",
                "shared-1", "shared-2", "removed", "ghost-1", "ghost-2", "archive"]),
                "Only a unique legacy match joins a configured group. Unknown sources follow in first-seen order without ID collisions.");
            TestAssert.True(ReferenceEquals(ordered, SearchPreferences.OrderSearchResults(ordered, settings)),
                "A result already in source order should be reusable without another track-sized copy.");
        }

        /// <summary>Exercises SQLite title ordering, workspace grouping and the visible page boundary together.</summary>
        /// <returns>A task representing the offline search, preference change and cancel.</returns>
        private static async Task VerifySearchPagesAsync()
        {
            var directory = Directory.CreateTempSubdirectory("MajMusic-search-");
            try
            {
                var index = new SqliteLibraryRepository(Path.Combine(directory.FullName, "library.db"));
                await index.UpsertTracksAsync([Track("06-hit-b", "b"), Track("05-hit-local", null), Track("04-hit-a", "a"),
                    Track("03-hit-b", "b"), Track("02-hit-local", null), Track("01-hit-a", "a"), Track("00-other", null)]);
                using var workspace = new MusicWorkspace(directory.FullName);
                await workspace.SaveSettingsAsync(new AppSettings
                {
                    Endpoints = [Endpoint("a"), Endpoint("b")], SearchEndpointOrder = ["b", "a"],
                    SearchSourcePriority = SearchSourcePriority.OnlineFirst
                });
                await using var view = CreateView(workspace);
                await view.InitializeAsync();
                view.SetLibraryViewportHeight(168);
                TestAssert.Equal(3, view.VisiblePageSize, "The fixture must split a source group across pages.");
                await TestAssert.ExecuteAsync(view.BeginSearchCommand);
                await view.HomeUpdate;
                view.SearchText = "hit";
                await view.HomeUpdate;
                TestAssert.True(view.VisibleTracks.Select(track => track.Id).SequenceEqual(["03-hit-b", "06-hit-b", "01-hit-a"]),
                    "The preferred endpoint leads the whole keyword result before it is paged.");
                TestAssert.True(view.NextLibraryPageCommand.CanExecute(null), "The first page must allow a move to page two.");
                view.NextLibraryPageCommand.Execute(null);
                await view.MetadataRefresh.WaitAsync(TimeSpan.FromSeconds(5));
                TestAssert.True(view.PreviousLibraryPageCommand.CanExecute(null) && !view.NextLibraryPageCommand.CanExecute(null),
                    "On the final page only backward navigation is available.");
                TestAssert.True(view.VisibleTracks.Select(track => track.Id).SequenceEqual(["04-hit-a", "02-hit-local", "05-hit-local"]),
                    "The second page must continue the split source in title order without a duplicate or gap.");

                view.SelectedSearchSourcePriority = SearchSourcePriority.LocalFirst;
                await view.SearchPreferencesUpdate;
                await view.HomeUpdate;
                TestAssert.True(view.VisibleTracks.Select(track => track.Id).SequenceEqual(["02-hit-local", "05-hit-local", "03-hit-b"]),
                    "A saved change must refresh the existing keyword and open its newly ordered first page.");
                await TestAssert.ExecuteAsync(view.CancelSearchCommand);
                await view.HomeUpdate;
                TestAssert.True(!view.IsSearchExpanded && view.Tracks.Select(track => track.Id).SequenceEqual(["00-other", "01-hit-a",
                    "02-hit-local", "03-hit-b", "04-hit-a", "05-hit-local", "06-hit-b"]),
                    "Cancel must restore the complete library in its repository order.");
            }
            finally
            {
                if (directory.Parent?.FullName != Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()))
                    || !directory.Name.StartsWith("MajMusic-search-", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("Unrecognized search fixture directory.");
                }
                directory.Delete(recursive: true);
            }
        }

        /// <summary>Edits an order during a blocked save, cancels a search, then moves a source during settings reload.</summary>
        /// <returns>A task representing both deterministic preference races.</returns>
        private static async Task VerifyDelayedEditsAsync()
        {
            var workspace = new DelayedWorkspace
            {
                Settings = new AppSettings { Endpoints = [Endpoint("a"), Endpoint("b"), Endpoint("c")], ActiveEndpointId = "a" }
            };
            workspace.Library.AddRange([Track("other", null), Track("hit", "a")]);
            await using var view = CreateView(workspace);
            await view.InitializeAsync();
            var browsingProfile = view.SelectedEndpointProfile;
            await TestAssert.ExecuteAsync(view.BeginSearchCommand);
            await view.HomeUpdate;
            view.SearchText = "hit";
            await view.HomeUpdate;
            await view.MoveSearchEndpointAsync("c", -1);
            try
            {
                await workspace.SaveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await view.MoveSearchEndpointAsync("c", -1);
                view.SelectedSearchSourcePriority = SearchSourcePriority.OnlineFirst;
                TestAssert.True(browsingProfile?.Configuration.Id == "a" && ReferenceEquals(browsingProfile, view.SelectedEndpointProfile),
                    "Moving a source must preserve the selected browsing profile.");
                await TestAssert.ExecuteAsync(view.CancelSearchCommand);
                await view.HomeUpdate;
            }
            finally
            {
                workspace.ReleaseSave.TrySetResult();
            }
            await view.SearchPreferencesUpdate.WaitAsync(TimeSpan.FromSeconds(5));
            TestAssert.True(view.IsLibraryMode && view.Tracks.Select(track => track.Id).SequenceEqual(["other", "hit"])
                && workspace.Settings.SearchSourcePriority == SearchSourcePriority.OnlineFirst
                && workspace.Settings.SearchEndpointOrder.SequenceEqual(["c", "a", "b"]),
                "A late save cannot roll back the second move, the priority change or the canceled search.");

            workspace.Settings = workspace.Settings with
            {
                Endpoints = [Endpoint("a"), Endpoint("c"), Endpoint("d")], SearchEndpointOrder = ["a", "d", "c"],
                SearchSourcePriority = SearchSourcePriority.LocalFirst
            };
            workspace.DelayLoad = true;
            var reload = view.InitializeAsync();
            try
            {
                await workspace.LoadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await view.MoveSearchEndpointAsync("a", -1);
            }
            finally
            {
                workspace.ReleaseLoad.TrySetResult();
            }
            await reload.WaitAsync(TimeSpan.FromSeconds(5));
            await view.SearchPreferencesUpdate.WaitAsync(TimeSpan.FromSeconds(5));
            TestAssert.True(view.SelectedSearchSourcePriority == SearchSourcePriority.LocalFirst
                && view.EndpointProfiles.Select(profile => profile.Configuration.Id).SequenceEqual(["a", "c", "d"])
                && workspace.Settings.SearchEndpointOrder.SequenceEqual(["a", "c", "d"]),
                "A move during reload must keep surviving IDs, append new endpoints and restore the independently saved priority.");
        }

        /// <summary>Creates a view without native playback or an interactive dispatcher.</summary>
        /// <param name="workspace">The offline workspace for the scenario.</param>
        /// <returns>The test-owned view.</returns>
        private static MainViewModel CreateView(IMusicWorkspace workspace) =>
            new(workspace, new PlaybackService(new UnavailablePlaybackBackend()), static action => action());

        /// <summary>Controls when the first preference response and a later reload reach the view.</summary>
        private sealed class DelayedWorkspace : LibraryExperienceTests.ExperienceWorkspace, IMusicWorkspace, ISearchPreferencesWorkspace
        {
            /// <summary>Signals that the old write captured its complete response.</summary>
            public TaskCompletionSource SaveStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            /// <summary>Allows the old write to return.</summary>
            public TaskCompletionSource ReleaseSave { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            /// <summary>Enables pausing a reload after initial view setup.</summary>
            public bool DelayLoad { get; set; }
            /// <summary>Signals the settings snapshot has been captured.</summary>
            public TaskCompletionSource LoadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            /// <summary>Allows the captured settings to reach the view.</summary>
            public TaskCompletionSource ReleaseLoad { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            /// <inheritdoc />
            async Task<AppSettings> IMusicWorkspace.LoadSettingsAsync(CancellationToken cancellationToken)
            {
                var snapshot = await base.LoadSettingsAsync(cancellationToken);
                if (DelayLoad && LoadStarted.TrySetResult())
                {
                    await ReleaseLoad.Task.WaitAsync(cancellationToken);
                }
                return snapshot;
            }

            /// <inheritdoc />
            public async Task<AppSettings> UpdateSearchPreferencesAsync(SearchSourcePriority sourcePriority,
                IReadOnlyList<string> endpointOrder, CancellationToken cancellationToken = default)
            {
                var saved = SearchPreferences.Normalize(Settings with { SearchSourcePriority = sourcePriority, SearchEndpointOrder = endpointOrder });
                Settings = saved;
                if (SaveStarted.TrySetResult())
                {
                    await ReleaseSave.Task.WaitAsync(cancellationToken);
                }
                return saved;
            }
        }

        /// <summary>Creates an older online track from before endpoint IDs were indexed.</summary>
        /// <param name="id">The track identity.</param>
        /// <param name="sourceId">The saved source identity to resolve.</param>
        /// <returns>The legacy online fixture.</returns>
        private static MusicTrack Legacy(string id, string sourceId) => Track(id, null) with { RemoteId = id, SourceId = sourceId };

        /// <summary>Creates a valid endpoint configuration for preference normalization.</summary>
        /// <param name="id">The stable endpoint identity.</param>
        /// <returns>The endpoint fixture.</returns>
        private static EndpointConfiguration Endpoint(string id) => new()
        {
            Id = id,
            Name = id,
            BaseUri = new Uri("https://" + id + ".example.test/api/")
        };

        /// <summary>Creates a minimal playable track tagged with an optional online source.</summary>
        /// <param name="id">The track identity.</param>
        /// <param name="endpointId">The source endpoint identity, or null for local music.</param>
        /// <returns>The track fixture.</returns>
        private static MusicTrack Track(string id, string? endpointId) => new()
        {
            Id = id,
            Title = id,
            EndpointId = endpointId,
            RemoteId = endpointId is null ? null : id,
            Audio = new MediaResource()
        };
    }
}
