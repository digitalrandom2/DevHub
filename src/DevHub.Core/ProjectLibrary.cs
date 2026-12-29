using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DevHub.Core;

/// <param name="ArchivedAt">When the owner put it in the archive, or null for a project in use.</param>
public sealed record Project(string Id, string Name, string Folder, DateTimeOffset CreatedAt, DateTimeOffset OpenedAt, DateTimeOffset? ArchivedAt = null);

/// <summary>
/// The list of projects. The list lives in a small database, and each project folder also carries
/// its own details, so a lost or damaged database is rebuilt from the folders.
/// </summary>
public sealed class ProjectLibrary
{
    private const int SchemaVersion = 1;
    private const string DetailsFile = "project.json";
    private const string UnfinishedPrefix = ".creating-";

    private readonly string _projectsFolder;
    private readonly string _connection;

    private sealed record Details(string Id, string Name, DateTimeOffset CreatedAt, DateTimeOffset? ArchivedAt = null);

    /// <param name="settingsFolder">Holds DevHub's own database.</param>
    /// <param name="projectsFolder">Holds one folder per project.</param>
    public ProjectLibrary(string settingsFolder, string projectsFolder)
    {
        _projectsFolder = Path.GetFullPath(projectsFolder);
        Directory.CreateDirectory(settingsFolder);
        Directory.CreateDirectory(_projectsFolder);
        var database = Path.Combine(settingsFolder, "devhub.db");
        _connection = new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString();

        try
        {
            Prepare();
        }
        catch (SqliteException e) when (e.SqliteErrorCode is 11 or 26) // damaged, or not a database
        {
            // Keep the damaged file for diagnosis and start a new list.
            File.Move(database, $"{database}.damaged-{DateTime.UtcNow:yyyyMMddHHmmssfff}");
            File.Delete(database + "-journal");
            Prepare();
        }

        AddMissingFromFolders();
    }

    /// <summary>All projects, archived ones included, most recently opened first.</summary>
    public IReadOnlyList<Project> All()
    {
        using var db = Connect();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT id, name, folder, created_at, opened_at FROM projects ORDER BY opened_at DESC, name";
        using var reader = command.ExecuteReader();
        var projects = new List<Project>();
        while (reader.Read())
        {
            projects.Add(new Project(
                reader.GetString(0), reader.GetString(1), reader.GetString(2),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3)),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4)),
                // Kept only in the project folder, so that it survives a lost database.
                ReadDetails(reader.GetString(2))?.ArchivedAt));
        }
        return projects;
    }

    /// <summary>Creates a project. The folder appears complete or not at all.</summary>
    public Project Create(string name)
    {
        name = CleanName(name);
        var now = DateTimeOffset.UtcNow;
        var details = new Details(Guid.NewGuid().ToString("N"), name, now);
        var unfinished = Path.Combine(_projectsFolder, UnfinishedPrefix + details.Id);
        string folder;
        try
        {
            Directory.CreateDirectory(unfinished);
            ProjectHistory.Initialise(unfinished);
            SafeFiles.WriteAllTextAtomic(Path.Combine(unfinished, DetailsFile), JsonSerializer.Serialize(details));
            folder = FreeFolder(name);
            Directory.Move(unfinished, folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new DevHubException(
                "The project folder couldn't be created.",
                "Check that the disk has free space and that you can save files in your projects folder.",
                inner: e);
        }

        var project = new Project(details.Id, name, folder, now, now);
        Save(project);
        return project;
    }

    /// <summary>Opens a project and repairs anything a crash interrupted.</summary>
    public ProjectHistory Open(Project project)
    {
        NeedFolder(project);
        var history = ProjectHistory.Open(project.Folder);
        Save(project with { OpenedAt = DateTimeOffset.UtcNow });
        return history;
    }

    /// <summary>Puts a project in the archive, or brings it back. Its files stay where they are.</summary>
    public Project SetArchived(Project project, bool archived)
    {
        NeedFolder(project);
        project = project with { ArchivedAt = archived ? DateTimeOffset.UtcNow : null };
        try
        {
            SafeFiles.WriteAllTextAtomic(Path.Combine(project.Folder, DetailsFile),
                JsonSerializer.Serialize(new Details(project.Id, project.Name, project.CreatedAt, project.ArchivedAt)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new DevHubException(
                archived ? "The project couldn't be archived." : "The project couldn't be brought back.",
                "Check that the disk has free space, then try again.",
                inner: e);
        }
        return project;
    }

    /// <summary>Adds a project from a backup. The folder appears complete or not at all.</summary>
    internal Project BringBack(string id, BackupPlace place, CancellationToken cancel)
    {
        var unfinished = Path.Combine(_projectsFolder, UnfinishedPrefix + id);
        try
        {
            SafeFiles.DeleteFolder(unfinished);
            Directory.CreateDirectory(unfinished);
            ProjectHistory.BringBack(unfinished, id, place, cancel);
            if (ReadDetails(unfinished) is not { Name: not null } details || details.Id != id)
                throw new DevHubException("This project's backup can't be read.", "Back it up again on the PC that has it.");
            var folder = FreeFolder(details.Name);
            Directory.Move(unfinished, folder);
            var project = new Project(id, details.Name, folder, details.CreatedAt, details.CreatedAt, details.ArchivedAt);
            Save(project);
            return project;
        }
        catch
        {
            try { SafeFiles.DeleteFolder(unfinished); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    private static void NeedFolder(Project project)
    {
        if (Directory.Exists(project.Folder)) return;
        throw new DevHubException(
            $"The folder for \"{project.Name}\" is missing.",
            $"Put it back at {project.Folder}, then open the project again.",
            workIsSafe: false);
    }

    private static Details? ReadDetails(string folder)
    {
        try { return JsonSerializer.Deserialize<Details>(File.ReadAllText(Path.Combine(folder, DetailsFile))); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    private void AddMissingFromFolders()
    {
        var known = All().ToDictionary(p => p.Id);
        foreach (var folder in Directory.EnumerateDirectories(_projectsFolder))
        {
            if (Path.GetFileName(folder).StartsWith(UnfinishedPrefix, StringComparison.Ordinal)) continue;
            var details = ReadDetails(folder);
            if (details?.Id is null || details.Name is null) continue;

            // Also follows a project folder that the owner renamed.
            if (known.TryGetValue(details.Id, out var existing))
            {
                if (existing.Folder != folder && !Directory.Exists(existing.Folder)) Save(existing with { Folder = folder });
            }
            else
            {
                var project = new Project(details.Id, details.Name, folder, details.CreatedAt, details.CreatedAt);
                Save(project);
                known.Add(project.Id, project);
            }
        }
    }

    private void Save(Project project)
    {
        using var db = Connect();
        using var command = db.CreateCommand();
        command.CommandText = """
            INSERT INTO projects (id, name, folder, created_at, opened_at) VALUES ($id, $name, $folder, $created, $opened)
            ON CONFLICT (id) DO UPDATE SET name = $name, folder = $folder, opened_at = $opened
            """;
        command.Parameters.AddWithValue("$id", project.Id);
        command.Parameters.AddWithValue("$name", project.Name);
        command.Parameters.AddWithValue("$folder", project.Folder);
        command.Parameters.AddWithValue("$created", project.CreatedAt.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$opened", project.OpenedAt.ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
    }

    private void Prepare()
    {
        using var db = Connect();
        using var command = db.CreateCommand();
        command.CommandText = "PRAGMA quick_check(1)";
        if ((string?)command.ExecuteScalar() != "ok") throw new SqliteException("The database is damaged.", 11);

        command.CommandText = "PRAGMA user_version";
        var version = (long)command.ExecuteScalar()!;
        if (version > SchemaVersion)
        {
            throw new DevHubException(
                "Your projects were last opened with a newer version of DevHub.",
                "Install the newest version of DevHub, then open it again.");
        }

        if (version == SchemaVersion) return;
        command.CommandText = $"""
            BEGIN IMMEDIATE;
            CREATE TABLE IF NOT EXISTS projects (
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                folder TEXT NOT NULL,
                created_at INTEGER NOT NULL,
                opened_at INTEGER NOT NULL
            );
            PRAGMA user_version = {SchemaVersion};
            COMMIT;
            """;
        command.ExecuteNonQuery();
    }

    private SqliteConnection Connect()
    {
        var db = new SqliteConnection(_connection);
        db.Open();
        return db;
    }

    private static string CleanName(string name)
    {
        name = string.Join(' ', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return name.Length is > 0 and <= 60
            ? name
            : throw new DevHubException("A project needs a name of up to 60 letters.", "Type a short name, such as \"Shop list\".");
    }

    /// <summary>Turns a name in any language into a folder name that Windows accepts and nobody uses yet.</summary>
    private string FreeFolder(string name)
    {
        var safe = new string(name.Select(c => c < 32 || "<>:\"/\\|?*".Contains(c) ? '-' : c).ToArray()).Trim(' ', '.');
        var stem = safe.Split('.')[0].Trim();
        string[] reserved = ["CON", "PRN", "AUX", "NUL"];
        var isDevice = stem.Length == 4 && char.IsDigit(stem[3])
            && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase));
        if (safe.Length == 0 || isDevice || reserved.Contains(stem, StringComparer.OrdinalIgnoreCase)) safe = "Project " + safe;
        safe = safe.TrimEnd();

        var folder = Path.Combine(_projectsFolder, safe);
        for (var i = 2; Path.Exists(folder); i++) folder = Path.Combine(_projectsFolder, $"{safe} ({i})");
        return folder;
    }
}
