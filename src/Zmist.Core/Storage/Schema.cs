namespace Zmist.Core.Storage;

/// <summary>
/// The database schema (1.0 spec §5.1 «Tables»): the Mac's migrations, with the same names
/// and the same SQL, except <c>chunk_vectors</c>, which is a plain table here
/// (docs/decisions/2026-12-07-vectors-without-sqlite-vec.md). Migrations are append-only:
/// a shipped migration is never edited, a change is a new one.
/// </summary>
public static class Schema
{
    /// <summary>The table GRDB keeps on the Mac; the same name and shape here.</summary>
    public const string MigrationsTable = "CREATE TABLE grdb_migrations (identifier TEXT NOT NULL PRIMARY KEY)";

    public static IReadOnlyList<(string Identifier, IReadOnlyList<string> Statements)> Migrations { get; } =
    [
        ("v1-all-tables", [V1]),
        ("v2-table-row-count", ["ALTER TABLE files ADD COLUMN table_row_count INTEGER"]),
        ("v3-other-side-name", ["ALTER TABLE spaces ADD COLUMN other_side_name TEXT NOT NULL DEFAULT ''"]),
        ("v4-conversation-record-only-and-summary",
        [
            "ALTER TABLE conversations ADD COLUMN record_only BOOLEAN NOT NULL DEFAULT 0",
            "ALTER TABLE conversations ADD COLUMN after_call_summary TEXT",
        ]),
    ];

    private const string V1 = """
        CREATE TABLE spaces (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            name TEXT NOT NULL,
            icon TEXT NOT NULL,
            description TEXT NOT NULL DEFAULT '',
            about_me TEXT NOT NULL DEFAULT '',
            detailed_model TEXT NOT NULL CHECK (detailed_model IN ('opus', 'sonnet')),
            pregenerate BOOLEAN NOT NULL DEFAULT 0,
            record_only_by_default BOOLEAN NOT NULL DEFAULT 0,
            work_tools BOOLEAN NOT NULL DEFAULT 0,
            created_at DATETIME NOT NULL
        );

        CREATE TABLE conversations (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            space_id INTEGER NOT NULL REFERENCES spaces(id) ON DELETE CASCADE,
            topic TEXT NOT NULL DEFAULT '',
            started_at DATETIME NOT NULL,
            ended_at DATETIME,
            rolling_summary TEXT NOT NULL DEFAULT '',
            summary_covers_until DATETIME
        );
        CREATE INDEX conversations_by_space ON conversations(space_id, started_at);

        CREATE TABLE messages (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            conversation_id INTEGER NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
            kind TEXT NOT NULL CHECK (kind IN ('utterance', 'typed_question', 'quick_answer', 'detailed_answer')),
            speaker TEXT CHECK (speaker IN ('me', 'them')),
            text TEXT NOT NULL,
            started_at DATETIME NOT NULL,
            ended_at DATETIME NOT NULL,
            model TEXT,
            sources TEXT,
            question_message_id INTEGER REFERENCES messages(id) ON DELETE SET NULL,
            CHECK ((kind = 'utterance') = (speaker IS NOT NULL))
        );
        CREATE INDEX messages_by_conversation ON messages(conversation_id, started_at);

        CREATE TABLE files (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            space_id INTEGER REFERENCES spaces(id) ON DELETE CASCADE,
            conversation_id INTEGER REFERENCES conversations(id) ON DELETE CASCADE,
            name TEXT NOT NULL,
            format TEXT NOT NULL,
            sha256 TEXT NOT NULL,
            byte_count INTEGER NOT NULL,
            stored_path TEXT NOT NULL,
            weight_tokens INTEGER,
            mode TEXT NOT NULL DEFAULT 'searched' CHECK (mode IN ('reads_in_full', 'searched')),
            mode_chosen_by_user BOOLEAN NOT NULL DEFAULT 0,
            status TEXT NOT NULL CHECK (status IN ('processing', 'ready', 'failed')),
            completed_step INTEGER NOT NULL DEFAULT 0,
            failure TEXT,
            added_at DATETIME NOT NULL,
            CHECK ((space_id IS NULL) != (conversation_id IS NULL))
        );
        CREATE UNIQUE INDEX files_unique_in_space ON files(space_id, sha256) WHERE space_id IS NOT NULL;
        CREATE UNIQUE INDEX files_unique_in_conversation ON files(conversation_id, sha256) WHERE conversation_id IS NOT NULL;

        CREATE TABLE pages (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            file_id INTEGER NOT NULL REFERENCES files(id) ON DELETE CASCADE,
            number INTEGER NOT NULL,
            section TEXT NOT NULL DEFAULT '',
            text TEXT NOT NULL,
            is_visual BOOLEAN NOT NULL DEFAULT 0,
            image_path TEXT,
            description TEXT,
            weight_tokens INTEGER,
            enabled BOOLEAN NOT NULL DEFAULT 1,
            UNIQUE (file_id, number)
        );

        CREATE TABLE maps (
            file_id INTEGER PRIMARY KEY REFERENCES files(id) ON DELETE CASCADE,
            file_line TEXT NOT NULL,
            section_lines TEXT NOT NULL,
            page_lines TEXT NOT NULL,
            written_at DATETIME NOT NULL
        );

        CREATE TABLE chunks (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            page_id INTEGER NOT NULL REFERENCES pages(id) ON DELETE CASCADE,
            ordinal INTEGER NOT NULL,
            header TEXT NOT NULL,
            text TEXT NOT NULL,
            UNIQUE (page_id, ordinal)
        );

        CREATE VIRTUAL TABLE chunks_fts USING fts5(
            header, text,
            content = 'chunks', content_rowid = 'id',
            tokenize = 'trigram'
        );
        CREATE TRIGGER chunks_after_insert AFTER INSERT ON chunks BEGIN
            INSERT INTO chunks_fts(rowid, header, text) VALUES (new.id, new.header, new.text);
        END;
        CREATE TRIGGER chunks_after_delete AFTER DELETE ON chunks BEGIN
            INSERT INTO chunks_fts(chunks_fts, rowid, header, text) VALUES ('delete', old.id, old.header, old.text);
            DELETE FROM chunk_vectors WHERE chunk_id = old.id;
        END;
        CREATE TRIGGER chunks_after_update AFTER UPDATE ON chunks BEGIN
            INSERT INTO chunks_fts(chunks_fts, rowid, header, text) VALUES ('delete', old.id, old.header, old.text);
            INSERT INTO chunks_fts(rowid, header, text) VALUES (new.id, new.header, new.text);
        END;

        CREATE TABLE chunk_vectors (
            chunk_id INTEGER PRIMARY KEY,
            embedding BLOB NOT NULL
        );

        CREATE TABLE attachments (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            conversation_id INTEGER NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
            kind TEXT NOT NULL CHECK (kind IN ('screenshot', 'pasted_image')),
            path TEXT NOT NULL,
            pixel_width INTEGER NOT NULL,
            pixel_height INTEGER NOT NULL,
            taken_at DATETIME NOT NULL,
            used_by_message_id INTEGER REFERENCES messages(id) ON DELETE SET NULL
        );

        CREATE TABLE usage_log (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            conversation_id INTEGER REFERENCES conversations(id) ON DELETE SET NULL,
            file_id INTEGER REFERENCES files(id) ON DELETE SET NULL,
            message_id INTEGER REFERENCES messages(id) ON DELETE SET NULL,
            step TEXT NOT NULL,
            model TEXT NOT NULL,
            input_tokens INTEGER NOT NULL DEFAULT 0,
            cache_write_five_minute_tokens INTEGER NOT NULL DEFAULT 0,
            cache_write_one_hour_tokens INTEGER NOT NULL DEFAULT 0,
            cache_read_tokens INTEGER NOT NULL DEFAULT 0,
            output_tokens INTEGER NOT NULL DEFAULT 0,
            audio_milliseconds INTEGER NOT NULL DEFAULT 0,
            started_at DATETIME NOT NULL,
            duration_milliseconds INTEGER NOT NULL,
            price_nanodollars INTEGER NOT NULL
        );
        CREATE INDEX usage_by_conversation ON usage_log(conversation_id);
        CREATE INDEX usage_by_day ON usage_log(started_at);
        """;
}
