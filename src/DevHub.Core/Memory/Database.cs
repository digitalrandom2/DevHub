using Microsoft.Data.Sqlite;

namespace DevHub.Core;

/// <summary>DevHub's own database. Each upgrade runs completely or not at all, after a copy of the old file is made.</summary>
public sealed class Database
{
    /// <summary>One entry for each schema version. Never change an entry that was released; add a new one.</summary>
    private static readonly string[] Upgrades =
    [
        """
        CREATE TABLE IF NOT EXISTS projects (
            id TEXT PRIMARY KEY, name TEXT NOT NULL, folder TEXT NOT NULL,
            created_at INTEGER NOT NULL, opened_at INTEGER NOT NULL);
        """,
        """
        CREATE TABLE features (
            project_id TEXT NOT NULL, number INTEGER NOT NULL, text TEXT NOT NULL, status TEXT NOT NULL,
            updated_at INTEGER NOT NULL, PRIMARY KEY (project_id, number));
        CREATE TABLE tasks (
            id TEXT PRIMARY KEY, project_id TEXT NOT NULL, run TEXT NOT NULL, position INTEGER NOT NULL, title TEXT NOT NULL,
            depends_on TEXT NOT NULL, agent TEXT NOT NULL, state TEXT NOT NULL, started_at INTEGER, ended_at INTEGER, problem TEXT);
        CREATE INDEX tasks_by_project ON tasks (project_id, run, position);
        CREATE TABLE evidence (
            id INTEGER PRIMARY KEY, project_id TEXT NOT NULL, feature INTEGER, what TEXT NOT NULL, passed INTEGER NOT NULL,
            details TEXT NOT NULL, at INTEGER NOT NULL);
        CREATE INDEX evidence_by_project ON evidence (project_id, at);
        CREATE TABLE artifacts (
            id INTEGER PRIMARY KEY, project_id TEXT NOT NULL, kind TEXT NOT NULL, path TEXT NOT NULL, size INTEGER NOT NULL,
            sha256 TEXT NOT NULL, at INTEGER NOT NULL);
        CREATE INDEX artifacts_by_project ON artifacts (project_id, at);
        CREATE TABLE events (
            id INTEGER PRIMARY KEY, project_id TEXT, at INTEGER NOT NULL, level TEXT NOT NULL, kind TEXT NOT NULL, text TEXT NOT NULL);
        CREATE INDEX events_by_project ON events (project_id, id);
        CREATE TABLE permissions (command TEXT PRIMARY KEY, allowed INTEGER NOT NULL);
        """,
        """
        CREATE TABLE github_branches (full_name TEXT PRIMARY KEY, branch TEXT NOT NULL);
        """,
    ];

    private readonly string _file;
    private readonly string _connection;

    /// <summary>True when a damaged file was set aside and an empty database took its place.</summary>
    public bool WasRebuilt { get; }

    public Database(string settingsFolder)
    {
        Directory.CreateDirectory(settingsFolder);
        _file = Path.Combine(settingsFolder, "devhub.db");
        _connection = new SqliteConnectionStringBuilder { DataSource = _file, Pooling = false }.ToString();
        try
        {
            Prepare();
        }
        catch (SqliteException e) when (e.SqliteErrorCode is 11 or 26) // damaged, or not a database
        {
            // Keep the damaged file for diagnosis and start a new one.
            File.Move(_file, $"{_file}.damaged-{DateTime.UtcNow:yyyyMMddHHmmssfff}");
            File.Delete(_file + "-journal");
            WasRebuilt = true;
            Prepare();
        }
    }

    internal int Execute(string sql, params (string Name, object? Value)[] values)
    {
        using var db = Connect();
        using var command = Command(db, sql, values);
        return command.ExecuteNonQuery();
    }

    /// <summary>Runs several changes as one: all of them are saved, or none.</summary>
    internal void Together(params IEnumerable<(string Sql, (string, object?)[] Values)> changes)
    {
        using var db = Connect();
        using var transaction = db.BeginTransaction();
        foreach (var (sql, values) in changes)
        {
            using var command = Command(db, sql, values);
            command.Transaction = transaction;
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    internal List<T> Read<T>(string sql, Func<SqliteDataReader, T> row, params (string Name, object? Value)[] values)
    {
        using var db = Connect();
        using var command = Command(db, sql, values);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(row(reader));
        return rows;
    }

    private static SqliteCommand Command(SqliteConnection db, string sql, (string Name, object? Value)[] values)
    {
        var command = db.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    private void Prepare()
    {
        using var db = Connect();
        using var command = db.CreateCommand();
        command.CommandText = "PRAGMA quick_check(1)";
        if ((string?)command.ExecuteScalar() != "ok") throw new SqliteException("The database is damaged.", 11);

        command.CommandText = "PRAGMA user_version";
        var version = (long)command.ExecuteScalar()!;
        if (version > Upgrades.Length)
        {
            throw new DevHubException(
                "Your projects were last opened with a newer version of DevHub.",
                "Install the newest version of DevHub, then open it again.");
        }
        if (version == Upgrades.Length) return;

        if (version > 0)
        {
            // SQLite's own copy command also includes anything still in its journal.
            var copy = $"{_file}.before-{Upgrades.Length}";
            File.Delete(copy);
            command.CommandText = "VACUUM INTO $copy";
            command.Parameters.AddWithValue("$copy", copy);
            command.ExecuteNonQuery();
            command.Parameters.Clear();
        }
        command.CommandText = $"BEGIN IMMEDIATE;\n{string.Join('\n', Upgrades.Skip((int)version))}\nPRAGMA user_version = {Upgrades.Length};\nCOMMIT;";
        command.ExecuteNonQuery();
    }

    private SqliteConnection Connect()
    {
        var db = new SqliteConnection(_connection);
        db.Open();
        return db;
    }
}
