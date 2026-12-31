using Microsoft.Data.Sqlite;

namespace FoxMem.Storage.Sqlite;

internal static class SqliteSchema
{
    internal const int CurrentVersion = 11;

    public static void Initialise(string connectionString)
    {
        using var connection = new SqliteConnection(connectionString);
        connection.Open();

        using var command = connection.CreateCommand();

        command.CommandText = "PRAGMA journal_mode = WAL;";
        command.ExecuteScalar();

        command.CommandText = "PRAGMA user_version;";
        var isOlder = Convert.ToInt32(command.ExecuteScalar()) < CurrentVersion;

        command.CommandText = "SELECT EXISTS (SELECT 1 FROM sqlite_master);";
        if (isOlder && Convert.ToInt32(command.ExecuteScalar()) == 1)
        {
            // Older versions of FoxMem cannot open the database after this, so keep a copy that they can.
            SqliteBackup.Write(connection, Path.ChangeExtension(connection.DataSource, "before-update.foxmem"));
        }

        Migrate(connection);
    }

    /// <summary>Upgrades the database in one transaction.</summary>
    internal static void Migrate(SqliteConnection connection)
    {
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();

        command.Transaction = transaction;
        command.CommandText = "PRAGMA user_version;";

        var version = Convert.ToInt32(command.ExecuteScalar());

        if (version > CurrentVersion)
        {
            throw new InvalidOperationException(
                $"Unsupported database version: {version}");
        }

        if (version == 0)
        {
            MigrateToVersion1(command);
            version = 1;
        }

        if (version < 2)
        {
            MigrateToVersion2(command);
            version = 2;
        }

        if (version < 3)
        {
            MigrateToVersion3(connection, transaction);
            version = 3;
        }

        if (version == 3)
        {
            MigrateToVersion4(connection, transaction);
            version = 4;
        }

        if (version == 4)
        {
            MigrateToVersion5(connection, transaction);
            version = 5;
        }

        if (version == 5)
        {
            MigrateToVersion6(connection, transaction);
            version = 6;
        }

        if (version == 6)
        {
            MigrateToVersion7(connection, transaction);
            version = 7;
        }

        if (version == 7)
        {
            MigrateToVersion8(connection, transaction);
            version = 8;
        }

        if (version == 8)
        {
            MigrateToVersion9(connection, transaction);
            version = 9;
        }

        if (version == 9)
        {
            MigrateToVersion10(connection, transaction);
            version = 10;
        }

        if (version == 10)
        {
            MigrateToVersion11(connection, transaction);
        }

        transaction.Commit();
    }

    private static void MigrateToVersion1(SqliteCommand command)
    {
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS memories (
                id TEXT NOT NULL,
                user_id TEXT NOT NULL,
                content TEXT NOT NULL,
                type INTEGER NOT NULL,
                subject TEXT,
                tags TEXT NOT NULL DEFAULT '[]',
                importance REAL NOT NULL
                    CHECK (importance BETWEEN 0 AND 1),
                confidence REAL NOT NULL
                    CHECK (confidence BETWEEN 0 AND 1),
                is_pinned INTEGER NOT NULL DEFAULT 0,
                source_conversation_id TEXT,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                expires_at TEXT,

                PRIMARY KEY (user_id, id)
            );

            CREATE INDEX IF NOT EXISTS idx_memories_subject
                ON memories(user_id, subject);

            CREATE INDEX IF NOT EXISTS idx_memories_type
                ON memories(user_id, type);

            CREATE INDEX IF NOT EXISTS idx_memories_updated
                ON memories(user_id, updated_at);

            PRAGMA user_version = 1;
            """;

        command.ExecuteNonQuery();
    }

    private static void MigrateToVersion2(SqliteCommand command)
    {
        command.CommandText = """
            CREATE VIRTUAL TABLE memories_fts USING fts5(
                memory_id UNINDEXED,
                user_id UNINDEXED,
                content,
                subject,
                tags,
                tokenize = 'unicode61'
            );

            INSERT INTO memories_fts (
                memory_id, user_id, content, subject, tags
            )
            SELECT id, user_id, content, subject, tags
            FROM memories;

            CREATE TRIGGER memories_fts_insert
            AFTER INSERT ON memories
            BEGIN
                INSERT INTO memories_fts (
                    memory_id, user_id, content, subject, tags
                )
                VALUES (
                    new.id,
                    new.user_id,
                    new.content,
                    new.subject,
                    new.tags
                );
            END;

            CREATE TRIGGER memories_fts_delete
            AFTER DELETE ON memories
            BEGIN
                DELETE FROM memories_fts
                WHERE memory_id = old.id
                  AND user_id = old.user_id;
            END;

            CREATE TRIGGER memories_fts_update
            AFTER UPDATE ON memories
            BEGIN
                DELETE FROM memories_fts
                WHERE memory_id = old.id
                  AND user_id = old.user_id;

                INSERT INTO memories_fts (
                    memory_id, user_id, content, subject, tags
                )
                VALUES (
                    new.id,
                    new.user_id,
                    new.content,
                    new.subject,
                    new.tags
                );
            END;

            PRAGMA user_version = 2;
            """;

        command.ExecuteNonQuery();
    }

    private static void MigrateToVersion3(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();

        command.Transaction = transaction;

        command.CommandText = """
            CREATE TABLE memory_embeddings (
                user_id TEXT NOT NULL,
                memory_id TEXT NOT NULL,
                embedding_space_id TEXT NOT NULL,
                dimensions INTEGER NOT NULL,
                vector BLOB NOT NULL,
                content_hash TEXT NOT NULL,
                created_at TEXT NOT NULL,

                PRIMARY KEY (
                    user_id,
                    memory_id,
                    embedding_space_id
                ),

                FOREIGN KEY (user_id, memory_id)
                    REFERENCES memories(user_id, id)
                    ON DELETE CASCADE,

                CHECK (dimensions > 0),
                CHECK (length(vector) = dimensions * 4)
            );

            CREATE INDEX idx_memory_embeddings_space
            ON memory_embeddings (
                user_id,
                embedding_space_id
            );

            CREATE TRIGGER memory_embeddings_after_delete
            AFTER DELETE ON memories
            BEGIN
                DELETE FROM memory_embeddings
                WHERE user_id = OLD.user_id
                AND memory_id = OLD.id;
            END;

            CREATE TRIGGER memory_embeddings_after_update
            AFTER UPDATE OF content, subject, tags ON memories
            WHEN OLD.content IS NOT NEW.content
            OR OLD.subject IS NOT NEW.subject
            OR OLD.tags IS NOT NEW.tags
            BEGIN
                DELETE FROM memory_embeddings
                WHERE user_id = OLD.user_id
                AND memory_id = OLD.id;
            END;

            PRAGMA user_version = 3;
            """;

        command.ExecuteNonQuery();
    }

    private static void MigrateToVersion4(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();

        command.Transaction = transaction;

        command.CommandText = """
            CREATE TABLE memory_candidates (
                id TEXT NOT NULL,
                user_id TEXT NOT NULL,
                subject TEXT NOT NULL,
                content TEXT NOT NULL,
                type TEXT NOT NULL
                    CHECK (type IN (
                        'semantic',
                        'episodic',
                        'procedural'
                    )),
                tags TEXT NOT NULL,
                evidence TEXT NOT NULL,
                importance REAL NOT NULL
                    CHECK (importance BETWEEN 0 AND 1),
                status TEXT NOT NULL DEFAULT 'pending'
                    CHECK (status IN (
                        'pending',
                        'approved',
                        'rejected'
                    )),
                created_at TEXT NOT NULL,
                reviewed_at TEXT NULL,

                PRIMARY KEY (user_id, id)
            );

            CREATE INDEX ix_memory_candidates_user_status
                ON memory_candidates (
                    user_id,
                    status,
                    created_at
                );

            CREATE UNIQUE INDEX ux_memory_candidates_pending
                ON memory_candidates (
                    user_id,
                    subject,
                    content
                )
                WHERE status = 'pending';

            PRAGMA user_version = 4;
            """;

        command.ExecuteNonQuery();
    }

    private static void MigrateToVersion5(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();

        command.Transaction = transaction;

        command.CommandText = """
            CREATE TABLE memory_candidate_resolutions (
                user_id TEXT NOT NULL,
                candidate_id TEXT NOT NULL,

                recommendation TEXT NOT NULL
                    CHECK (recommendation IN (
                        'review_new',
                        'review_duplicate',
                        'review_additional',
                        'review_conflict',
                        'review_uncertain'
                    )),

                comparison_limit_reached INTEGER NOT NULL
                    CHECK (comparison_limit_reached IN (0, 1)),

                generated_at TEXT NOT NULL,
                comparisons TEXT NOT NULL,

                PRIMARY KEY (user_id, candidate_id),

                FOREIGN KEY (user_id, candidate_id)
                    REFERENCES memory_candidates (user_id, id)
                    ON DELETE CASCADE
            );

            PRAGMA user_version = 5;
            """;

        command.ExecuteNonQuery();
    }
    private static void MigrateToVersion6(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE chat_sessions (
                user_id TEXT NOT NULL,
                id TEXT NOT NULL,
                title TEXT NOT NULL,
                model TEXT NOT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                PRIMARY KEY (user_id, id)
            );

            CREATE INDEX idx_chat_sessions_recent
                ON chat_sessions(user_id, updated_at DESC, id);

            CREATE TABLE chat_messages (
                user_id TEXT NOT NULL,
                session_id TEXT NOT NULL,
                sequence INTEGER NOT NULL CHECK (sequence > 0),
                role TEXT NOT NULL CHECK (role IN ('user', 'assistant')),
                content TEXT NOT NULL,
                created_at TEXT NOT NULL,
                is_partial INTEGER NOT NULL DEFAULT 0 CHECK (is_partial IN (0, 1)),
                PRIMARY KEY (user_id, session_id, sequence),
                FOREIGN KEY (user_id, session_id)
                    REFERENCES chat_sessions(user_id, id) ON DELETE CASCADE
            );

            PRAGMA user_version = 6;
            """;
        command.ExecuteNonQuery();
    }

    private static void MigrateToVersion7(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        // Older replies stay empty. A chat only kept its latest model, so a guess could be wrong.
        command.CommandText = """
            ALTER TABLE chat_messages ADD COLUMN model TEXT;
            ALTER TABLE chat_messages ADD COLUMN input_tokens INTEGER CHECK (input_tokens >= 0);
            ALTER TABLE chat_messages ADD COLUMN output_tokens INTEGER CHECK (output_tokens >= 0);
            ALTER TABLE chat_messages ADD COLUMN reasoning_tokens INTEGER CHECK (reasoning_tokens >= 0);

            PRAGMA user_version = 7;
            """;
        command.ExecuteNonQuery();
    }

    private static void MigrateToVersion8(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        // Prices change, so a reply keeps the cost that was estimated when it was written.
        command.CommandText = """
            ALTER TABLE chat_messages ADD COLUMN cost REAL CHECK (cost >= 0);

            PRAGMA user_version = 8;
            """;
        command.ExecuteNonQuery();
    }

    private static void MigrateToVersion9(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        // The messages stay in chat_messages. This only replaces the earlier ones when a chat is sent.
        command.CommandText = """
            CREATE TABLE chat_summaries (
                user_id TEXT NOT NULL,
                session_id TEXT NOT NULL,
                through_sequence INTEGER NOT NULL CHECK (through_sequence > 0),
                content TEXT NOT NULL,
                corrections TEXT NOT NULL DEFAULT '',
                created_at TEXT NOT NULL,
                model TEXT NOT NULL,
                cost REAL CHECK (cost >= 0),
                PRIMARY KEY (user_id, session_id),
                FOREIGN KEY (user_id, session_id)
                    REFERENCES chat_sessions(user_id, id) ON DELETE CASCADE
            );

            PRAGMA user_version = 9;
            """;
        command.ExecuteNonQuery();
    }

    private static void MigrateToVersion10(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        // The IDs of the memories that went to an online provider. The text is not copied, so that deleting a memory
        // really deletes it.
        command.CommandText = """
            ALTER TABLE chat_messages ADD COLUMN memories TEXT CHECK (json_valid(memories));

            PRAGMA user_version = 10;
            """;
        command.ExecuteNonQuery();
    }

    private static void MigrateToVersion11(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        // Only the latest run is kept. Deleting a memory deletes its row here too, as tags can repeat its words.
        command.CommandText = """
            CREATE TABLE memory_category_undo (
                user_id TEXT NOT NULL,
                memory_id TEXT NOT NULL,
                run_id TEXT NOT NULL,
                changed_at TEXT NOT NULL,
                old_type INTEGER NOT NULL,
                old_subject TEXT,
                old_tags TEXT NOT NULL,
                new_type INTEGER NOT NULL,
                new_subject TEXT,
                new_tags TEXT NOT NULL,
                PRIMARY KEY (user_id, memory_id),
                FOREIGN KEY (user_id, memory_id)
                    REFERENCES memories(user_id, id) ON DELETE CASCADE
            );

            PRAGMA user_version = 11;
            """;
        command.ExecuteNonQuery();
    }
}
