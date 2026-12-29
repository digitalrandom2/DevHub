using System.Text.Json;
using LibGit2Sharp;

namespace DevHub.Core;

/// <param name="Found">What kind of project it is.</param>
/// <param name="LeftOut">Files that were not copied, with the reason for each.</param>
public sealed record ImportReport(Project Project, Inventory Found, IReadOnlyList<string> LeftOut);

// Bringing projects in from outside, and taking them out as one ZIP file.
public sealed partial class ProjectLibrary
{
    private const string ExportFile = "devhub-export.json";
    private const string ExportHistory = "project.git";
    private const int ExportSchema = 1;

    private sealed record Export(int Schema, string Id, string Name, DateTimeOffset ExportedAt);

    /// <summary>
    /// Copies a folder or a ZIP file into a new project. The original is only read, and nothing in it is run.
    /// A ZIP that <see cref="ExportZip"/> made comes back with all its versions and data.
    /// </summary>
    public ImportReport Import(string source, CancellationToken cancel)
    {
        source = Path.GetFullPath(source);
        var temp = Directory.CreateTempSubdirectory("devhub-import-").FullName;
        try
        {
            if (Directory.Exists(source))
            {
                if (SafeFiles.IsInside(_projectsFolder, source))
                    throw new DevHubException("This folder contains DevHub's own projects folder.", "Choose the folder of one project.");
                return ImportFiles(source, Path.GetFileName(source), cancel);
            }
            if (!File.Exists(source) || !source.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                throw new DevHubException("DevHub can import a folder or a ZIP file.", "Choose one of those, then try again.");

            Archive.Extract(source, temp, cancel);
            if (File.Exists(Path.Combine(temp, ExportFile))) return ImportExport(temp, cancel);
            // Many ZIP files hold a single folder with everything in it.
            var root = temp;
            while (Directory.GetFiles(root).Length == 0 && Directory.GetDirectories(root) is [var only]) root = only;
            return ImportFiles(root, Path.GetFileNameWithoutExtension(source), cancel);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new DevHubException("This project couldn't be copied.", "Check that the disk has free space and that you can open its files, then try again.", inner: e);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    private ImportReport ImportFiles(string source, string name, CancellationToken cancel)
    {
        if (Directory.Exists(Path.Combine(source, "history.git")) && File.Exists(Path.Combine(source, DetailsFile)))
            throw new DevHubException("This is already a DevHub project folder.", $"Copy it into {_projectsFolder}, then open DevHub again.");

        var (files, leftOut) = SafeFiles.ListToImport(source, Archive.MaxFiles, Archive.MaxFile, Archive.MaxTotal, cancel);
        if (files.Count == 0) throw new DevHubException("There are no files to import here.", "Choose the folder that holds the project's files.");

        name = string.Join(' ', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var details = new Details(ProjectMemory.NewId(), CleanName(name.Length switch { 0 => "Imported project", > 60 => name[..60], _ => name }), DateTimeOffset.UtcNow, Imported: true, Real: true);
        var project = AddFolder(details, unfinished =>
        {
            ProjectHistory.Initialise(unfinished);
            var history = ProjectHistory.Open(unfinished);
            history.StartDraft();
            foreach (var path in files)
            {
                cancel.ThrowIfCancellationRequested();
                var target = Path.Combine(history.DraftFolder, path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(Path.Combine(source, path), target);
            }
            history.KeepDraft("Imported");
        });
        var found = Inventory.Of(Path.Combine(project.Folder, "app"));
        Memory.Log(EventLevel.Info, "Import", $"Imported {found.Files} files. Kind: {found.Kind}.{string.Concat(leftOut.Select(l => $"\nLeft out: {l}"))}", project.Id);
        return new ImportReport(project, found, leftOut);
    }

    /// <summary>Saves a project with every version, its data and what DevHub remembers about it as one ZIP file.</summary>
    public Artifact ExportZip(Project project, string zip, CancellationToken cancel)
    {
        NeedFolder(project);
        var temp = Directory.CreateTempSubdirectory("devhub-export-").FullName;
        try
        {
            // The same steps as a backup, to a repository in a folder instead of on GitHub.
            var repository = Path.Combine(temp, ExportHistory);
            Repository.Init(repository, isBare: true);
            BackUp(project, new BackupPlace(repository, "ZIP file"), cancel);
            File.WriteAllText(Path.Combine(temp, ExportFile), JsonSerializer.Serialize(new Export(ExportSchema, project.Id, project.Name, DateTimeOffset.UtcNow)));
            var paths = Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(temp, f).Replace('\\', '/'))
                .Where(p => !p.StartsWith(ExportHistory + "/hooks/", StringComparison.Ordinal));
            Archive.Create(zip, temp, paths, cancel);
            var artifact = Memory.AddArtifact(project.Id, "Project ZIP", zip);
            Memory.Log(EventLevel.Info, "Export", $"Saved the project as {Path.GetFileName(zip)}", project.Id);
            return artifact;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new DevHubException("The ZIP file couldn't be saved.", "Choose another folder, or free some disk space, then try again.", inner: e);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    private ImportReport ImportExport(string folder, CancellationToken cancel)
    {
        Export? export;
        try { export = JsonSerializer.Deserialize<Export>(File.ReadAllText(Path.Combine(folder, ExportFile))); }
        catch (JsonException) { export = null; }
        if (export is { Schema: > ExportSchema }) throw new DevHubException("This ZIP was made by a newer version of DevHub.", "Install the newest version of DevHub, then try again.");
        var repository = Path.Combine(folder, ExportHistory);
        // Git needs these two folders, and a ZIP doesn't keep empty ones.
        Directory.CreateDirectory(Path.Combine(repository, "refs"));
        Directory.CreateDirectory(Path.Combine(repository, "objects"));
        if (export?.Id is not { Length: 32 } id || !id.All(char.IsAsciiHexDigitLower) || !Repository.IsValid(repository))
            throw new DevHubException("This DevHub ZIP is damaged.", "Nothing was imported. Use another copy of it.");

        Project project;
        try
        {
            project = BringBack(id, new BackupPlace(repository, "ZIP file"), cancel, imported: true, asCopy: All().Any(p => p.Id == id));
        }
        catch (LibGit2SharpException e)
        {
            throw new DevHubException("This DevHub ZIP is damaged.", "Nothing was imported. Use another copy of it.", inner: e);
        }
        ProjectHistory.Open(project.Folder); // makes the app folder from the versions
        Memory.Log(EventLevel.Info, "Import", "Brought back from a DevHub ZIP file", project.Id);
        return new ImportReport(project, Inventory.Of(Path.Combine(project.Folder, "app")), []);
    }

    private static void TryDelete(string folder)
    {
        try { SafeFiles.DeleteFolder(folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
