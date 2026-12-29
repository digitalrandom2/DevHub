using LibGit2Sharp;

namespace DevHub.Core;

/// <summary>One saved version of an app.</summary>
public sealed record AppVersion(string Id, string Name, DateTimeOffset SavedAt, bool IsCurrent);

/// <summary>
/// The saved versions of one project and the folders built from them.
///
/// Layout inside the project folder:
///   history.git  every saved version; the only source of truth
///   app          files of the current version; can always be rebuilt from history
///   draft        the copy being changed; the app folder is not touched until it is kept
///   data         what the owner typed into their app; never part of a version
///   current.txt  the version the app folder holds; anything else means a swap was interrupted
///
/// Versions are only ever added. Going back adds a new version with the old content.
/// </summary>
public sealed class ProjectHistory
{
    private const string Branch = "refs/heads/main";
    private const string Changing = "changing";

    private readonly string _history;
    private readonly string _marker;
    private readonly string _lock;
    private readonly string _root;

    private ProjectHistory(string root)
    {
        _root = Path.GetFullPath(root);
        _history = Path.Combine(_root, "history.git");
        _marker = Path.Combine(_root, "current.txt");
        _lock = Path.Combine(_root, ".lock");
        AppFolder = Path.Combine(_root, "app");
        DraftFolder = Path.Combine(_root, "draft");
        DataFolder = Path.Combine(_root, "data");
    }

    public string AppFolder { get; }
    public string DraftFolder { get; }
    public string DataFolder { get; }
    public bool HasDraft => Directory.Exists(DraftFolder);

    /// <summary>Starts a history in a folder that does not have one, with an empty first version.</summary>
    internal static void Initialise(string root)
    {
        var history = new ProjectHistory(root);
        Directory.CreateDirectory(history.AppFolder);
        Directory.CreateDirectory(history.DataFolder);
        Repository.Init(history._history, isBare: true);
        using var repo = new Repository(history._history);
        var commit = Commit(repo, repo.ObjectDatabase.CreateTree(new TreeDefinition()), "Empty project");
        MoveBranch(repo, commit);
        SafeFiles.WriteAllTextAtomic(history._marker, commit.Sha);
    }

    /// <summary>Opens a project's history and finishes or undoes anything a crash interrupted.</summary>
    public static ProjectHistory Open(string root)
    {
        var history = new ProjectHistory(root);
        if (!Repository.IsValid(history._history))
        {
            throw new DevHubException(
                "The saved versions of this project can't be read.",
                "Restore the project folder from a backup. DevHub has not changed anything in it.",
                workIsSafe: false);
        }

        using (history.Lock()) history.Recover();
        return history;
    }

    /// <summary>All versions, newest first.</summary>
    public IReadOnlyList<AppVersion> Versions()
    {
        using var repo = new Repository(_history);
        var versions = new List<AppVersion>();
        for (var commit = Head(repo); commit is not null; commit = commit.Parents.FirstOrDefault())
        {
            versions.Add(new AppVersion(commit.Sha, commit.Message.TrimEnd(), commit.Author.When, versions.Count == 0));
        }
        return versions;
    }

    /// <summary>Makes a separate copy of the current version to change.</summary>
    public void StartDraft()
    {
        using var _ = Lock();
        if (HasDraft)
        {
            throw new DevHubException(
                "There is already an unfinished change.",
                "Keep it or throw it away before starting another.");
        }

        using var repo = new Repository(_history);
        var staging = Path.Combine(_root, "draft.new");
        WriteFiles(Head(repo).Tree, staging);
        Directory.Move(staging, DraftFolder);
    }

    /// <summary>
    /// Copies the app's data, so that trying a draft can't damage the real data.
    /// Returns the folder of the copy.
    /// </summary>
    public string CopyDataForTrying()
    {
        using var _ = Lock();
        var copy = Path.Combine(_root, "trial-data");
        Guard(() =>
        {
            SafeFiles.DeleteFolder(copy);
            Directory.CreateDirectory(copy);
            foreach (var path in SafeFiles.ListFiles(DataFolder))
            {
                var target = Path.Combine(copy, path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(Path.Combine(DataFolder, path), target);
            }
        });
        return copy;
    }

    /// <summary>Throws the draft away. The working app is not affected.</summary>
    public void DiscardDraft()
    {
        using var _ = Lock();
        if (HasDraft) Guard(RetireDraft);
    }

    /// <summary>Saves the draft as a new version and makes it the working app.</summary>
    public AppVersion KeepDraft(string name)
    {
        name = CleanName(name);
        using var _ = Lock();
        if (!HasDraft)
        {
            throw new DevHubException("There is no unfinished change to keep.", "Start a change first.");
        }

        using var repo = new Repository(_history);
        var tree = Guard(() => ReadFiles(repo, DraftFolder));
        var version = tree.Sha == Head(repo).Tree.Sha
            ? throw new DevHubException("Nothing has changed yet.", "Change something first, or throw the change away.")
            : MakeCurrent(repo, tree, name);

        // The version is saved. If a file is still open, the draft stays and the owner can throw it away later.
        try { RetireDraft(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return version;
    }

    /// <summary>Brings back an older version. Newer versions stay in the list, and the app's data is kept.</summary>
    public AppVersion GoBackTo(string versionId)
    {
        using var _ = Lock();
        if (HasDraft)
        {
            throw new DevHubException(
                "There is an unfinished change.",
                "Keep it or throw it away before going back to another version.");
        }

        using var repo = new Repository(_history);
        var head = Head(repo);
        for (var commit = head; commit is not null; commit = commit.Parents.FirstOrDefault())
        {
            if (commit.Sha != versionId) continue;
            if (commit.Tree.Sha == head.Tree.Sha)
            {
                throw new DevHubException("The app is already the same as that version.", "Choose a different version.");
            }

            const string prefix = "Went back to: ";
            var name = commit.Message.TrimEnd();
            return MakeCurrent(repo, commit.Tree, name.StartsWith(prefix, StringComparison.Ordinal) ? name : prefix + name);
        }

        throw new DevHubException("That version is not part of this project.", "Choose a version from the list.");
    }

    /// <summary>
    /// Swaps the app folder and then records the version. The marker says "changing" in between, so
    /// after a crash <see cref="Recover"/> rebuilds the app folder from whatever history says is current.
    /// </summary>
    private AppVersion MakeCurrent(Repository repo, Tree tree, string name)
    {
        var next = Path.Combine(_root, "app.new");
        var old = Path.Combine(_root, "app.old");
        var previous = Head(repo).Sha;
        var commit = Commit(repo, tree, name);
        Guard(() =>
        {
            WriteFiles(tree, next);
            SafeFiles.DeleteFolder(old);
        });

        SafeFiles.WriteAllTextAtomic(_marker, Changing);
        try
        {
            Directory.Move(AppFolder, old);
            Directory.Move(next, AppFolder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Windows refuses to move files that are in use. Put the working app back as it was.
            if (!Directory.Exists(AppFolder)) Directory.Move(old, AppFolder);
            SafeFiles.WriteAllTextAtomic(_marker, previous);
            SafeFiles.DeleteFolder(next);
            throw InUse(e);
        }

        MoveBranch(repo, commit);
        SafeFiles.WriteAllTextAtomic(_marker, commit.Sha);

        DeleteLater(old);
        return new AppVersion(commit.Sha, name, commit.Author.When, true);
    }

    private void Recover()
    {
        using var repo = new Repository(_history);
        var head = Head(repo);
        var next = Path.Combine(_root, "app.new");
        Guard(() =>
        {
            SafeFiles.DeleteFolder(Path.Combine(_root, "draft.new"));
            SafeFiles.DeleteFolder(next);
            Directory.CreateDirectory(DataFolder);

            var marker = File.Exists(_marker) ? File.ReadAllText(_marker) : "";
            if (marker != head.Sha || !Directory.Exists(AppFolder))
            {
                WriteFiles(head.Tree, next);
                SafeFiles.WriteAllTextAtomic(_marker, Changing);
                SafeFiles.DeleteFolder(AppFolder);
                Directory.Move(next, AppFolder);
                SafeFiles.WriteAllTextAtomic(_marker, head.Sha);
            }
        });

        DeleteLater(Path.Combine(_root, "app.old"));
        foreach (var trash in Directory.GetDirectories(_root, "draft.old-*")) DeleteLater(trash);
    }

    /// <summary>
    /// Moves the draft out of the way in one step, then deletes it. Deleting it in place could stop
    /// half-way and leave a draft with files missing that the owner might then keep.
    /// </summary>
    private void RetireDraft()
    {
        var trash = Path.Combine(_root, $"draft.old-{Guid.NewGuid():N}");
        Directory.Move(DraftFolder, trash);
        DeleteLater(trash);
    }

    /// <summary>Deletes now if possible. Anything still in use is deleted the next time the project opens.</summary>
    private static void DeleteLater(string folder)
    {
        try { SafeFiles.DeleteFolder(folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static Commit Head(Repository repo) =>
        repo.Refs[Branch]?.ResolveToDirectReference().Target as Commit
        ?? throw new DevHubException(
            "The saved versions of this project can't be read.",
            "Restore the project folder from a backup.",
            workIsSafe: false);

    private static Commit Commit(Repository repo, Tree tree, string name)
    {
        var who = new Signature("DevHub", "devhub@localhost", DateTimeOffset.Now);
        var parent = repo.Refs[Branch]?.ResolveToDirectReference().Target as Commit;
        return repo.ObjectDatabase.CreateCommit(who, who, name, tree, parent is null ? [] : [parent], prettifyMessage: false);
    }

    private static void MoveBranch(Repository repo, Commit commit) =>
        repo.Refs.Add(Branch, commit.Id, allowOverwrite: true);

    /// <summary>Stores files byte for byte, with no line-ending changes.</summary>
    private static Tree ReadFiles(Repository repo, string folder)
    {
        var definition = new TreeDefinition();
        foreach (var path in SafeFiles.ListFiles(folder))
        {
            using var stream = File.OpenRead(Path.Combine(folder, path));
            definition.Add(path, repo.ObjectDatabase.CreateBlob(stream), Mode.NonExecutableFile);
        }
        return repo.ObjectDatabase.CreateTree(definition);
    }

    private static void WriteFiles(Tree tree, string folder)
    {
        SafeFiles.DeleteFolder(folder);
        Directory.CreateDirectory(folder);
        foreach (var entry in tree)
        {
            var path = Path.Combine(folder, entry.Name);
            if (entry.Target is Tree child)
            {
                WriteFiles(child, path);
            }
            else if (entry.Target is Blob blob)
            {
                using var source = blob.GetContentStream();
                using var target = File.Create(path);
                source.CopyTo(target);
            }
        }
    }

    private static string CleanName(string name)
    {
        name = string.Join(' ', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return name.Length is > 0 and <= 100
            ? name
            : throw new DevHubException("A version needs a name of up to 100 letters.", "Type a short name, such as \"Added a total\".");
    }

    private FileStream Lock()
    {
        try
        {
            return new FileStream(_lock, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException e)
        {
            throw new DevHubException(
                "This project is busy in another DevHub window.",
                "Wait for it to finish, or close the other window.",
                inner: e);
        }
    }

    private static DevHubException InUse(Exception e) => new(
        "A file in this project is in use.",
        "Close the app you made and any open files from this project, then try again.",
        inner: e);

    private static void Guard(Action action) => Guard(() => { action(); return true; });

    private static T Guard<T>(Func<T> action)
    {
        try { return action(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw InUse(e); }
    }
}
