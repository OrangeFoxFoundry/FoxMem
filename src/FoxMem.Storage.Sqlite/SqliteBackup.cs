using System.Globalization;
using FoxMem.Core.Models;
using Microsoft.Data.Sqlite;

namespace FoxMem.Storage.Sqlite;

/// <summary>
/// Saves the whole database to one file and restores it while FoxMem is running. A restore replaces everything.
/// </summary>
public sealed class SqliteBackup
{
    private const string Damaged = "This file is damaged or is not a FoxMem backup.";

    private readonly string _databasePath;
    private readonly string _folder;
    private readonly string _name;
    private readonly Lock _lock = new();
    private (Guid Id, string Path)? _upload;

    public SqliteBackup(string databasePath)
    {
        _databasePath = Path.GetFullPath(databasePath);
        _folder = Path.GetDirectoryName(_databasePath)!;
        _name = Path.GetFileNameWithoutExtension(_databasePath);
        SqliteSchema.Initialise(new SqliteConnectionStringBuilder { DataSource = _databasePath }.ToString());

        // A crash can leave these behind, and they hold private data.
        foreach (var path in Directory.GetFiles(_folder, $"{_name}.backup-*.tmp*")
            .Concat(Directory.GetFiles(_folder, $"{_name}.before-restore-*.tmp*")))
        {
            TryDelete(path);
        }
    }

    public BackupStatus GetStatus()
    {
        lock (_lock)
        {
            using var live = Open(_databasePath);
            var current = Summarise(live, DateTimeOffset.UtcNow);
            if (FindPrevious() is not { } path)
            {
                return new BackupStatus(current, null);
            }

            using var previous = Open(path);
            return new BackupStatus(current, Summarise(previous, ReadCreatedAt(previous)));
        }
    }

    /// <summary>Creates a backup. The file is deleted when the stream is closed.</summary>
    public Stream Create()
    {
        var path = TemporaryPath();
        using (var live = Open(_databasePath))
        {
            Write(live, path);
        }

        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.DeleteOnClose);
    }

    /// <summary>Checks a backup and keeps it until it is restored, discarded or replaced by another upload.</summary>
    /// <exception cref="InvalidDataException">The file cannot be restored. The message is for the user.</exception>
    public async Task<BackupUpload> UploadAsync(Stream content, CancellationToken ct = default)
    {
        var path = TemporaryPath();
        try
        {
            await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            {
                await content.CopyToAsync(file, ct);
            }

            var upload = new BackupUpload(Guid.NewGuid(), Prepare(path));
            lock (_lock)
            {
                DiscardUpload();
                _upload = (upload.Id, path);
            }

            return upload;
        }
        catch
        {
            TryDelete(path);
            throw;
        }
    }

    /// <summary>Replaces all data with an upload. The data it replaces can be brought back with <see cref="Undo"/>.</summary>
    /// <returns>False if the upload is no longer available.</returns>
    public bool Restore(Guid id)
    {
        lock (_lock)
        {
            if (_upload is not { } upload || upload.Id != id)
            {
                return false;
            }

            Replace(upload.Path);
            DiscardUpload();
            return true;
        }
    }

    public void Discard(Guid id)
    {
        lock (_lock)
        {
            if (_upload?.Id == id)
            {
                DiscardUpload();
            }
        }
    }

    /// <summary>
    /// Swaps the current data with the data from before the last restore, so undoing twice changes nothing.
    /// </summary>
    /// <returns>False if there is nothing to undo.</returns>
    public bool Undo()
    {
        lock (_lock)
        {
            if (FindPrevious() is not { } previous)
            {
                return false;
            }

            var path = TemporaryPath();
            try
            {
                File.Copy(previous, path);
                Prepare(path);
                Replace(path);
                return true;
            }
            finally
            {
                TryDelete(path);
            }
        }
    }

    /// <summary>Writes a compact copy of the database to a new file, replacing any older one when it is complete.</summary>
    internal static void Write(SqliteConnection source, string path)
    {
        var partial = path + ".tmp";
        File.Delete(partial);
        try
        {
            using (var command = source.CreateCommand())
            {
                // Copying the file itself would include deleted rows and could miss recent changes in the WAL file.
                command.CommandText = "VACUUM INTO $path;";
                command.Parameters.AddWithValue("$path", partial);
                command.ExecuteNonQuery();
            }

            using (var copy = Open(partial))
            {
                if (GetObjects(copy).Contains(("table", "memories_fts")))
                {
                    // The index can keep words from deleted memories until it is rebuilt.
                    Execute(copy, "INSERT INTO memories_fts(memories_fts) VALUES ('rebuild'); VACUUM;");
                }

                using var command = copy.CreateCommand();
                // The table is already there if someone put a backup in place of the database by hand.
                command.CommandText = """
                    CREATE TABLE IF NOT EXISTS foxmem_backup (created_at TEXT NOT NULL);
                    DELETE FROM foxmem_backup;
                    INSERT INTO foxmem_backup VALUES ($now);
                    """;
                command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                command.ExecuteNonQuery();
            }

            File.Move(partial, path, true);
        }
        finally
        {
            TryDelete(partial);
        }
    }

    /// <summary>Checks a private copy of a backup and upgrades it to the current version.</summary>
    private static BackupSummary Prepare(string path)
    {
        try
        {
            using var connection = Open(path);
            if (Scalar(connection, "PRAGMA integrity_check(1);") is not "ok" ||
                !GetObjects(connection).Contains(("table", "foxmem_backup")))
            {
                throw new InvalidDataException(Damaged);
            }

            var version = Convert.ToInt32(Scalar(connection, "PRAGMA user_version;"), CultureInfo.InvariantCulture);
            if (version > SqliteSchema.CurrentVersion)
            {
                throw new InvalidDataException(
                    "This backup is from a newer version of FoxMem. Update FoxMem, then try again.");
            }

            var createdAt = ReadCreatedAt(connection);

            using var expected = Open(":memory:");
            SqliteSchema.Migrate(expected);
            var expectedObjects = ObjectsWithSql(expected);

            // Before migrating, reject any trigger or view the backup carries of its own. These run code, and the
            // migration writes to the tables they watch, so a hidden one could change data or escalate as it upgrades.
            // Tables and indexes are passive and may legitimately differ by version; the exact check below covers them.
            foreach (var ((type, name), sql) in ObjectsWithSql(connection))
            {
                if (type is "trigger" or "view" &&
                    (!expectedObjects.TryGetValue((type, name), out var allowed) || allowed != sql))
                {
                    throw new InvalidDataException(Damaged);
                }
            }

            Execute(connection, "DROP TABLE foxmem_backup;");
            SqliteSchema.Migrate(connection);

            // After migrating, the schema must be exactly what FoxMem creates: nothing extra, nothing missing, and
            // every definition unchanged. A superset check would let a tampered backup smuggle in its own objects.
            var migrated = ObjectsWithSql(connection);
            if (migrated.Count != expectedObjects.Count ||
                migrated.Any(o => !expectedObjects.TryGetValue(o.Key, out var sql) || sql != o.Value) ||
                Scalar(connection, "PRAGMA foreign_key_check;") is not null)
            {
                throw new InvalidDataException(Damaged);
            }

            return Summarise(connection, createdAt);
        }
        // A full disk (13) or a disk error (10) says nothing about the backup.
        catch (SqliteException ex) when (ex.SqliteErrorCode is not (10 or 13))
        {
            throw new InvalidDataException(Damaged, ex);
        }
    }

    private void Replace(string path)
    {
        var older = FindAllPrevious();
        var previous = Path.Combine(_folder, $"{_name}.before-restore-{DateTime.UtcNow:yyyyMMddHHmmssfff}.foxmem");
        using (var live = Open(_databasePath))
        {
            Write(live, previous);
            try
            {
                using var source = Open(path);
                Load(source, live);
            }
            catch
            {
                TryDelete(previous);
                throw;
            }
        }

        foreach (var file in older)
        {
            TryDelete(file);
        }
    }

    /// <summary>Replaces the live data in one transaction. Open connections see the new data on their next query.</summary>
    private static void Load(SqliteConnection source, SqliteConnection live)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                source.BackupDatabase(live);
                return;
            }
            // This call does not wait for other writers by itself.
            catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6 && attempt < 50)
            {
                Thread.Sleep(100);
            }
        }
    }

    private static BackupSummary Summarise(SqliteConnection connection, DateTimeOffset createdAt)
    {
        int Count(string table) =>
            Convert.ToInt32(Scalar(connection, $"SELECT COUNT(*) FROM {table};"), CultureInfo.InvariantCulture);

        return new BackupSummary(createdAt, Count("chat_sessions"), Count("memories"));
    }

    private static DateTimeOffset ReadCreatedAt(SqliteConnection connection) =>
        DateTimeOffset.TryParse(Scalar(connection, "SELECT created_at FROM foxmem_backup;") as string,
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? time
            : throw new InvalidDataException(Damaged);

    private static HashSet<(string Type, string Name)> GetObjects(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT type, name FROM sqlite_master;";
        using var reader = command.ExecuteReader();
        var objects = new HashSet<(string, string)>();
        while (reader.Read())
        {
            objects.Add((reader.GetString(0), reader.GetString(1)));
        }

        return objects;
    }

    /// <summary>Maps each schema object to its definition, so a restore can check the definitions and not just the names.</summary>
    private static Dictionary<(string Type, string Name), string> ObjectsWithSql(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT type, name, COALESCE(sql, '') FROM sqlite_master;";
        using var reader = command.ExecuteReader();
        var objects = new Dictionary<(string, string), string>();
        while (reader.Read())
        {
            objects[(reader.GetString(0), reader.GetString(1))] = NormaliseSql(reader.GetString(2));
        }

        return objects;
    }

    // Whitespace in the stored definition can vary between a fresh schema and one migrated up, so compare the tokens.
    private static string NormaliseSql(string sql) =>
        string.Join(' ', sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    // Pooled connections would keep the files open, and Windows cannot delete or replace an open file.
    private static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private string TemporaryPath() => Path.Combine(_folder, $"{_name}.backup-{Guid.NewGuid():N}.tmp");

    private string[] FindAllPrevious() => Directory.GetFiles(_folder, $"{_name}.before-restore-*.foxmem");

    // The names contain the time, so the last one is the newest.
    private string? FindPrevious() => FindAllPrevious().Max(StringComparer.Ordinal);

    private void DiscardUpload()
    {
        if (_upload is { } upload)
        {
            TryDelete(upload.Path);
            _upload = null;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Another program, such as a virus scanner, may have it open. The next start tries again.
        }
    }
}
