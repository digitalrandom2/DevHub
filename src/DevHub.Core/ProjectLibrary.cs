using System.Text.Json;

namespace DevHub.Core;

/// <param name="ArchivedAt">When the owner put it in the archive, or null for a project in use.</param>
/// <param name="Imported">True when its files came from outside this DevHub, so its code may not be trusted.</param>
/// <param name="Real">True for an app the owner depends on. DevHub asks before each step that changes it. Others are for testing.</param>
/// <param name="GitHub">Set when the project is one of the owner's GitHub apps. Its code is in the "repo" folder.</param>
public sealed record Project(string Id, string Name, string Folder, DateTimeOffset CreatedAt, DateTimeOffset OpenedAt, DateTimeOffset? ArchivedAt = null, bool Imported = false, bool Real = false,
    GitHubLink? GitHub = null)
{
    /// <summary>What a screen reader says for a project in a list.</summary>
    public override string ToString() => Name;
}

/// <summary>
/// The list of projects. The list lives in a small database, and each project folder also carries
/// its own details, so a lost or damaged database is rebuilt from the folders.
/// </summary>
public sealed partial class ProjectLibrary
{
    private const string DetailsFile = "project.json";
    private const string UnfinishedPrefix = ".creating-";

    private string _projectsFolder;
    private readonly Database _database;

    private sealed record Details(string Id, string Name, DateTimeOffset CreatedAt, DateTimeOffset? ArchivedAt = null, bool Imported = false, bool Real = false,
        GitHubLink? GitHub = null);

    /// <summary>What DevHub remembers about each project.</summary>
    public ProjectMemory Memory { get; }

    public string ProjectsFolder => _projectsFolder;

    /// <param name="settingsFolder">Holds DevHub's own database.</param>
    /// <param name="projectsFolder">Holds one folder per project.</param>
    public ProjectLibrary(string settingsFolder, string projectsFolder)
    {
        _projectsFolder = Path.GetFullPath(projectsFolder);
        Directory.CreateDirectory(_projectsFolder);
        _database = new Database(settingsFolder);
        Memory = new ProjectMemory(_database);
        if (_database.WasRebuilt) Memory.Log(EventLevel.Warning, "DevHub", "The database was damaged. It was set aside, and the project list was rebuilt from your project folders.");
        AddMissingFromFolders();
    }

    /// <summary>All projects, archived ones included, most recently opened first.</summary>
    public IReadOnlyList<Project> All() => _database.Read(
        "SELECT id, name, folder, created_at, opened_at FROM projects ORDER BY opened_at DESC, name",
        r =>
        {
            // Some details are kept only in the project folder, so that they survive a lost database.
            var details = ReadDetails(r.GetString(2));
            return new Project(
                r.GetString(0), r.GetString(1), r.GetString(2),
                DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(3)),
                DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(4)),
                details?.ArchivedAt, details?.Imported ?? false, details?.Real ?? false, details?.GitHub);
        });

    /// <summary>Uses another folder for new projects. Projects that already exist stay where they are.</summary>
    public void UseFolder(string folder)
    {
        folder = Path.GetFullPath(folder);
        string[] system = [Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)];
        if (system.Any(s => s.Length > 0 && SafeFiles.IsInside(folder, s)) || Path.GetPathRoot(folder) == folder)
            throw new DevHubException("Projects can't be kept in this folder.", "Choose a folder of your own, such as one inside your user folder.");
        try
        {
            Directory.CreateDirectory(folder);
            var probe = Path.Combine(folder, $".devhub-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new DevHubException("DevHub can't save files in this folder.", "Choose another folder.", inner: e);
        }
        _projectsFolder = folder;
        AddMissingFromFolders();
    }

    /// <summary>Creates a project. The folder appears complete or not at all.</summary>
    public Project Create(string name)
    {
        var project = AddFolder(new Details(ProjectMemory.NewId(), CleanName(name), DateTimeOffset.UtcNow), ProjectHistory.Initialise);
        Memory.Log(EventLevel.Info, "Project", $"Created {project.Name}", project.Id);
        return project;
    }

    /// <summary>Adds one of the owner's GitHub apps, with a copy of its code and history. Nothing on GitHub changes.</summary>
    public Project BringIn(GitHubProject app, string branch, BackupPlace place, CancellationToken cancel)
    {
        if (All().FirstOrDefault(p => p.GitHub?.FullName == app.FullName) is { } known)
            throw new DevHubException($"This app is already in DevHub as \"{known.Name}\".", "Open it from the list on the left, or from the archive.");
        var details = new Details(ProjectMemory.NewId(), CleanName(Shorten(app.Name, 60)), DateTimeOffset.UtcNow, Real: true, GitHub: new GitHubLink(app.FullName, branch));
        var project = AddFolder(details, unfinished =>
        {
            ProjectHistory.Initialise(unfinished);
            GitHubCode.Get(Path.Combine(unfinished, GitHubCode.FolderName), branch, place, cancel);
        });
        Memory.Log(EventLevel.Info, "GitHub", $"Brought in {app.FullName}, branch {branch}", project.Id);
        return project;
    }

    /// <summary>Gets newer code of a GitHub app, or all of it when it is not on this PC. Returns how many changes arrived.</summary>
    public int GetNewest(Project project, BackupPlace place, CancellationToken cancel)
    {
        NeedFolder(project);
        var link = project.GitHub ?? throw new ArgumentException("This project is not a GitHub app.", nameof(project));
        var count = GitHubCode.Get(GitHubCode.FolderOf(project), link.Branch, place, cancel);
        Memory.Log(EventLevel.Info, "GitHub", $"Got {count} new changes from {link.FullName}, branch {link.Branch}", project.Id);
        return count;
    }

    /// <summary>Fills a new project folder and adds it to the list. The folder appears complete or not at all.</summary>
    private Project AddFolder(Details details, Action<string> fill)
    {
        var unfinished = Path.Combine(_projectsFolder, UnfinishedPrefix + details.Id);
        string folder;
        try
        {
            Directory.CreateDirectory(unfinished);
            fill(unfinished);
            SafeFiles.WriteAllTextAtomic(Path.Combine(unfinished, DetailsFile), JsonSerializer.Serialize(details));
            folder = FreeFolder(details.Name);
            Directory.Move(unfinished, folder);
        }
        catch (Exception e) when (e is DevHubException or OperationCanceledException)
        {
            TryDelete(unfinished);
            throw;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            TryDelete(unfinished);
            throw new DevHubException(
                "The project folder couldn't be created.",
                "Check that the disk has free space and that you can save files in your projects folder.",
                inner: e);
        }

        var project = new Project(details.Id, details.Name, folder, details.CreatedAt, details.CreatedAt, Imported: details.Imported, Real: details.Real, GitHub: details.GitHub);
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
        project = SaveDetails(project with { ArchivedAt = archived ? DateTimeOffset.UtcNow : null });
        Memory.Log(EventLevel.Info, "Project", archived ? "Moved to the archive" : "Brought back from the archive", project.Id);
        return project;
    }

    /// <summary>Marks a project as one the owner depends on, or as a test.</summary>
    public Project SetReal(Project project, bool real)
    {
        project = SaveDetails(project with { Real = real });
        Memory.Log(EventLevel.Info, "Project", real ? "Marked as a real project" : "Marked as a test project", project.Id);
        return project;
    }

    private static Project SaveDetails(Project project)
    {
        NeedFolder(project);
        try
        {
            SafeFiles.WriteAllTextAtomic(Path.Combine(project.Folder, DetailsFile),
                JsonSerializer.Serialize(new Details(project.Id, project.Name, project.CreatedAt, project.ArchivedAt, project.Imported, project.Real, project.GitHub)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new DevHubException(
                "The project's details couldn't be saved.",
                "Check that the disk has free space, then try again.",
                inner: e);
        }
        return project;
    }

    /// <summary>Writes what DevHub remembers into the project folder too, in case the database is lost.</summary>
    public void Remember(Project project)
    {
        try { Memory.SaveTo(project.Id, project.Folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Copies a project, and what DevHub remembers about it, to a backup.</summary>
    internal void BackUp(Project project, BackupPlace place, CancellationToken cancel)
    {
        Memory.SaveTo(project.Id, project.Folder);
        ProjectHistory.Open(project.Folder).BackUp(project.Id, place, cancel);
    }

    /// <summary>Adds a project from a backup. The folder appears complete or not at all.</summary>
    /// <param name="imported">True when the backup didn't come from the owner's own account.</param>
    /// <param name="asCopy">Gives it a new identity, because the project is already on this PC.</param>
    internal Project BringBack(string id, BackupPlace place, CancellationToken cancel, bool imported = false, bool asCopy = false)
    {
        var unfinished = Path.Combine(_projectsFolder, UnfinishedPrefix + id);
        try
        {
            SafeFiles.DeleteFolder(unfinished);
            Directory.CreateDirectory(unfinished);
            ProjectHistory.BringBack(unfinished, id, place, cancel);
            if (ReadDetails(unfinished) is not { Name: not null } details || details.Id != id)
                throw new DevHubException("This project's backup can't be read.", "Back it up again on the PC that has it.");
            if (asCopy) details = details with { Id = ProjectMemory.NewId(), Name = Shorten(details.Name, 53) + " (copy)", ArchivedAt = null };
            details = details with { Name = CleanName(details.Name), Imported = details.Imported || imported };
            SafeFiles.WriteAllTextAtomic(Path.Combine(unfinished, DetailsFile), JsonSerializer.Serialize(details));
            var folder = FreeFolder(details.Name);
            Directory.Move(unfinished, folder);
            var project = new Project(details.Id, details.Name, folder, details.CreatedAt, details.CreatedAt, details.ArchivedAt, details.Imported, details.Real, details.GitHub);
            Save(project);
            Memory.LoadFrom(project.Id, folder);
            return project;
        }
        catch
        {
            TryDelete(unfinished);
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
                Memory.LoadFrom(project.Id, folder);
                known.Add(project.Id, project);
            }
        }
    }

    private void Save(Project project) => _database.Execute(
        """
        INSERT INTO projects (id, name, folder, created_at, opened_at) VALUES ($id, $name, $folder, $created, $opened)
        ON CONFLICT (id) DO UPDATE SET name = $name, folder = $folder, opened_at = $opened
        """,
        ("$id", project.Id), ("$name", project.Name), ("$folder", project.Folder),
        ("$created", project.CreatedAt.ToUnixTimeMilliseconds()), ("$opened", project.OpenedAt.ToUnixTimeMilliseconds()));

    private static string Shorten(string text, int length) => text.Length <= length ? text : text[..length];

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
