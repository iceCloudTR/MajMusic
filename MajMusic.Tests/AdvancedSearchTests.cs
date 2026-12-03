#nullable enable

using System.Text.Json;
using MajMusic.Core.Models;
using MajMusic.Infrastructure.Storage;
using Microsoft.Data.Sqlite;

namespace MajMusic.Tests
{
    /// <summary>Exercises the actual SQLite field filters, suggestions and upgrade path using colliding song credits.</summary>
    internal static class AdvancedSearchTests
    {
        internal static async Task RunAsync()
        {
            var directory = Directory.CreateTempSubdirectory("MajMusic-fields-");
            try
            {
                var database = Path.Combine(directory.FullName, "library.db");
                var repo = new SqliteLibraryRepository(database);
                var first = new MusicTrack
                {
                    Id = "majnet:source:a", RemoteId = "chart-a", Title = "　Chunlian\t", Artist = "CHUN Music",
                    Designer = "CHUNITHM Chart Team", Uploader = "Account：01", Tags = ["CHUNITHM", "100%_\\", "タグ"],
                    MajChartHash = "aB+/A=", Revision = "different", Audio = new()
                };
                var second = first with { Id = "local:similar", RemoteId = null, Title = "CHUNITHM", Artist = "Account：01",
                    Designer = "", Uploader = "", Tags = ["CHUNITHM edit"], MajChartHash = "AB+/A=", Revision = "local-revision" };
                var third = first with { Id = "other", RemoteId = "other-id", Title = "Other", Artist = "Other",
                    Designer = "Other", Uploader = "Other", Tags = ["chunithm"], MajChartHash = null, Revision = "old-hash" };
                await repo.UpsertTracksAsync([first, second, third]);
                async Task CheckAsync(string expression, params string[] expected)
                {
                    var found = await repo.SearchAsync(expression);
                    TestAssert.True(found.Select(t => t.Id).Order().SequenceEqual(expected.Order()), $"Unexpected search results for {expression}");
                }
                await CheckAsync("ChUn", first.Id, second.Id, third.Id);
                await CheckAsync("id:chart-a", first.Id);
                await CheckAsync("id:" + first.Id);
                await CheckAsync("hash:aB+/A=", first.Id);
                await CheckAsync("hash:AB+/A=", second.Id);
                await CheckAsync("hash:local-revision");
                await CheckAsync("hash:old-hash", third.Id);
                await CheckAsync("TAG：chunithm", first.Id, third.Id);
                await CheckAsync("tag:100%_\\", first.Id);
                await CheckAsync("标签：タグ", first.Id);
                await CheckAsync("tag:%");
                await CheckAsync("uploader:Account：01", first.Id);
                await CheckAsync("曲师：Account：01", second.Id);
                await CheckAsync("谱师：CHUNITHM Chart Team", first.Id);
                await CheckAsync("title:CHUNITHM", second.Id);
                await CheckAsync("title:Chunlian", first.Id);
                await CheckAsync("id:");
                var suggestions = await repo.SuggestAsync(LibrarySearchQuery.Parse("chun"));
                TestAssert.True(suggestions.Count <= 6 && suggestions.Any(s => s.Field == LibrarySearchField.Artist)
                    && suggestions.Any(s => s.Field == LibrarySearchField.Designer) && suggestions.Count(s => s.Field == LibrarySearchField.Tag
                    && s.Value.Equals("CHUNITHM", StringComparison.OrdinalIgnoreCase)) == 1, "Typeahead balances categories and deduplicates label variants.");
                foreach (var suggestion in suggestions)
                {
                    TestAssert.True((await repo.SearchAsync(suggestion.ToString())).Count > 0, "Every actual suggestion must execute against its source field.");
                }
                var scoped = await repo.SuggestAsync(LibrarySearchQuery.Parse("tag:100%_\\"));
                TestAssert.Equal(new LibrarySearchQuery(LibrarySearchField.Tag, "100%_\\"), scoped.Single(), "Scoped suggestions treat LIKE metacharacters literally.");
                var hashes = await repo.SuggestAsync(LibrarySearchQuery.Parse("hash:aB"));
                TestAssert.Equal(first.MajChartHash, hashes.Single().Value, "Hash completions preserve Base64 case.");
                TestAssert.Equal("prefix:value", LibrarySearchQuery.Parse("prefix:value").Value, "Unrecognized colons remain ordinary song text.");

                await repo.UpsertTracksAsync([first with { Tags = ["fresh"], Designer = "New", Uploader = "New", Title = "Renamed" }]);
                await CheckAsync("designer:CHUNITHM Chart Team");
                await CheckAsync("tag:CHUNITHM", third.Id);
                await CheckAsync("tag:fresh", first.Id);
                await TestAssert.ThrowsAsync<OperationCanceledException>(() => repo.SuggestAsync(LibrarySearchQuery.Parse("chun"), new(true)));
                await VerifyUpgradeAsync(Path.Combine(directory.FullName, "v2.db"), first);
            }
            finally
            {
                SqliteConnection.ClearAllPools();
                directory.Delete(true);
            }
        }

        private static async Task VerifyUpgradeAsync(string database, MusicTrack track)
        {
            const string hash = "v2-Chart-Hash";
            await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database }.ToString()))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE tracks (id TEXT PRIMARY KEY, title TEXT, artist TEXT, description TEXT, tags TEXT, document TEXT);
                    INSERT INTO tracks VALUES ($id,'Legacy','Artist','','cached',$document);
                    PRAGMA user_version = 2;
                    """;
                command.Parameters.AddWithValue("$id", track.Id);
                command.Parameters.AddWithValue("$document", JsonSerializer.Serialize(new { track.Id, Title = "Legacy", Artist = "Artist",
                    track.Audio, track.RemoteId, Revision = hash, Tags = new[] { "cached" } }));
                await command.ExecuteNonQueryAsync();
            }
            var upgraded = new SqliteLibraryRepository(database);
            TestAssert.Equal(track.Id, (await upgraded.SearchAsync("hash:" + hash)).Single().Id, "Previously cached source hashes are usable before a resync.");
            TestAssert.Equal(track.Id, (await upgraded.SearchAsync("tag:cached")).Single().Id, "The upgrade recovers cached individual tags.");
            TestAssert.Equal(0, (await upgraded.SearchAsync("uploader:Artist")).Count, "Missing uploader credits must not be inferred from the artist.");
        }
    }
}
