#nullable enable

using MajMusic.Core.Models;
using Microsoft.Data.Sqlite;

namespace MajMusic.Infrastructure.Storage
{
    public sealed partial class SqliteLibraryRepository
    {
        // A compact covering index lets typeahead read labels without decoding track documents or loading audio metadata.
        // The same projection is used for the v2 backfill and incremental writes, including individual public/author tags.
        private const string CreateSearchIndexSql = """
            CREATE TABLE IF NOT EXISTS track_terms (
                track_id TEXT NOT NULL, field TEXT NOT NULL, value TEXT COLLATE NOCASE NOT NULL,
                PRIMARY KEY(track_id, field, value)
            ) WITHOUT ROWID;
            CREATE INDEX IF NOT EXISTS ix_track_terms_lookup ON track_terms(field, value);
            CREATE VIEW IF NOT EXISTS track_term_source(track_id, field, value) AS
                -- Match String.Trim used by the editor, including Japanese full-width spaces and pasted line breaks.
                SELECT track_id, field, trim(raw, char(9,10,11,12,13,32,133,160,5760,8192,8193,8194,8195,8196,
                    8197,8198,8199,8200,8201,8202,8232,8233,8239,8287,12288)) AS value FROM (
                    SELECT id AS track_id, 'title' AS field, title AS raw FROM tracks
                    UNION ALL SELECT id, 'artist', artist FROM tracks
                    UNION ALL SELECT id, 'designer', json_extract(document, '$.Designer') FROM tracks
                    UNION ALL SELECT id, 'uploader', json_extract(document, '$.Uploader') FROM tracks
                    UNION ALL SELECT id, 'id', json_extract(document, '$.RemoteId') FROM tracks
                    UNION ALL SELECT id, 'hash', coalesce(nullif(json_extract(document, '$.MajChartHash'), ''),
                        CASE WHEN json_extract(document, '$.RemoteId') IS NOT NULL THEN json_extract(document, '$.Revision') END) FROM tracks
                    UNION ALL SELECT t.id, 'tag', j.value FROM tracks t, json_each(t.document, '$.Tags') j WHERE j.type = 'text'
                ) WHERE value <> '';
            INSERT OR IGNORE INTO track_terms SELECT * FROM track_term_source;
            CREATE TRIGGER IF NOT EXISTS track_terms_insert AFTER INSERT ON tracks BEGIN
                INSERT OR IGNORE INTO track_terms SELECT * FROM track_term_source WHERE track_id = NEW.id;
            END;
            CREATE TRIGGER IF NOT EXISTS track_terms_update AFTER UPDATE ON tracks
            WHEN OLD.title <> NEW.title OR OLD.artist <> NEW.artist OR OLD.tags <> NEW.tags OR
                json_extract(OLD.document, '$.Designer', '$.Uploader', '$.RemoteId', '$.MajChartHash', '$.Revision', '$.Tags') <>
                json_extract(NEW.document, '$.Designer', '$.Uploader', '$.RemoteId', '$.MajChartHash', '$.Revision', '$.Tags')
            BEGIN
                DELETE FROM track_terms WHERE track_id = OLD.id;
                INSERT OR IGNORE INTO track_terms SELECT * FROM track_term_source WHERE track_id = NEW.id;
            END;
            CREATE TRIGGER IF NOT EXISTS track_terms_delete AFTER DELETE ON tracks BEGIN
                DELETE FROM track_terms WHERE track_id = OLD.id;
            END;
            PRAGMA user_version = 3;
            """;

        private const string BrowsableFields = "field IN ('title','artist','designer','tag','uploader')";

        /// <summary>Uses the same exact field identity for a suggested value and a manually entered expression.</summary>
        private static void ConfigureTrackSearch(SqliteCommand command, LibrarySearchQuery query)
        {
            const string select = "SELECT document FROM tracks ";
            const string order = " ORDER BY title COLLATE NOCASE, id;";
            if (query.Field is { } field)
            {
                var comparison = field == LibrarySearchField.Hash ? " AND value = $value COLLATE BINARY" : string.Empty;
                command.CommandText = select + "WHERE id IN (SELECT track_id FROM track_terms WHERE field = $field AND value = $value" + comparison + ")" + order;
                command.Parameters.AddWithValue("$field", field.ToString().ToLowerInvariant());
                command.Parameters.AddWithValue("$value", query.Value);
            }
            else if (query.Value.Length > 0)
            {
                command.CommandText = select + $"""
                    WHERE description LIKE $pattern ESCAPE '\' OR id IN (
                        SELECT track_id FROM track_terms WHERE {BrowsableFields} AND value LIKE $pattern ESCAPE '\')
                    """ + order;
                command.Parameters.AddWithValue("$pattern", $"%{EscapeLike(query.Value)}%");
            }
            else
            {
                command.CommandText = select + order;
            }
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<LibrarySearchQuery>> SuggestAsync(LibrarySearchQuery query, CancellationToken cancellationToken = default)
        {
            return Task.Run(() => ReadSuggestionsAsync(query, cancellationToken), cancellationToken);
        }

        /// <summary>Ranks exact and prefix matches, allowing different kinds of credit to share the six visible slots.</summary>
        private async Task<IReadOnlyList<LibrarySearchQuery>> ReadSuggestionsAsync(LibrarySearchQuery query, CancellationToken token)
        {
            if (query.Value.Length == 0 && query.Field is null or LibrarySearchField.Hash or LibrarySearchField.Id)
            {
                return [];
            }

            await InitializeAsync(token).ConfigureAwait(false);
            await using var connection = await OpenConnectionAsync(token).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            var scope = query.Field is null ? BrowsableFields : "field = $field";
            var digest = query.Field == LibrarySearchField.Hash;
            var collation = digest ? "BINARY" : "NOCASE";
            var match = digest ? "instr(value, $fragment) > 0" : "value LIKE $pattern ESCAPE '\\'";
            command.CommandText = $"""
                WITH hits AS (
                    SELECT field, min(value COLLATE BINARY) AS label, count(*) AS uses
                    FROM track_terms WHERE {scope} AND {match} GROUP BY field, value COLLATE {collation}
                ), scored AS (
                    SELECT *, CASE WHEN label = $fragment COLLATE {collation} THEN 0
                        WHEN substr(label, 1, length($fragment)) = $fragment COLLATE {collation} THEN 1 ELSE 2 END AS quality FROM hits
                ), ranked AS (
                    SELECT *, row_number() OVER (PARTITION BY field ORDER BY quality, uses DESC, length(label), label COLLATE {collation}, label) AS position FROM scored
                )
                SELECT field, label FROM ranked ORDER BY (quality = 0) DESC, position, quality,
                    CASE field WHEN 'title' THEN 0 WHEN 'designer' THEN 1 WHEN 'tag' THEN 2 WHEN 'artist' THEN 3 ELSE 4 END LIMIT 6;
                """;
            command.Parameters.AddWithValue("$fragment", query.Value);
            if (!digest)
            {
                command.Parameters.AddWithValue("$pattern", $"%{EscapeLike(query.Value)}%");
            }
            if (query.Field is { } field)
            {
                command.Parameters.AddWithValue("$field", field.ToString().ToLowerInvariant());
            }

            var matches = new List<LibrarySearchQuery>(6);
            await using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
            while (await reader.ReadAsync(token).ConfigureAwait(false))
            {
                token.ThrowIfCancellationRequested();
                matches.Add(new(Enum.Parse<LibrarySearchField>(reader.GetString(0), true), reader.GetString(1)));
            }
            return matches;
        }
    }
}
