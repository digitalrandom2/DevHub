using LibGit2Sharp;

namespace DevHub.Core;

/// <summary>Which GitHub app a project is, and the branch the owner works on.</summary>
public sealed record GitHubLink(string FullName, string Branch);

/// <summary>
/// The code of a GitHub app on this PC, in its own repository with its own history. DevHub gets newer code, and never replaces
/// changes that are only on this PC. A change the owner agreed to is sent to a new branch, never to an existing one.
/// </summary>
public static class GitHubCode
{
    public const string FolderName = "repo";
    private const string Origin = "origin";

    public static string FolderOf(Project project) => Path.Combine(project.Folder, FolderName);

    /// <summary>Copies the code, or brings an earlier copy up to date. Returns how many new changes arrived.</summary>
    internal static int Get(string folder, string branch, BackupPlace place, CancellationToken cancel)
    {
        try
        {
            return Directory.Exists(folder) ? Update(folder, branch, place, cancel) : Copy(folder, branch, place, cancel);
        }
        catch (LibGit2SharpException) when (cancel.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancel);
        }
        catch (LibGit2SharpException e)
        {
            throw new DevHubException($"The code couldn't be copied from GitHub: {e.Message}", "Check your internet connection and the disk's free space, then try again.", inner: e);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new DevHubException("A file of this app is in use.", "Close programs that have it open, then try again.", inner: e);
        }
    }

    private static int Copy(string folder, string branch, BackupPlace place, CancellationToken cancel)
    {
        // The copy appears complete or not at all.
        var unfinished = folder + ".new";
        SafeFiles.DeleteFolder(unfinished);
        try
        {
            Repository.Clone(place.Url, unfinished, new CloneOptions(Options(place, cancel)) { BranchName = branch, RecurseSubmodules = false });
            int count;
            using (var repo = new Repository(unfinished)) count = repo.Commits.Count();
            Directory.Move(unfinished, folder);
            return count;
        }
        finally
        {
            try { SafeFiles.DeleteFolder(unfinished); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private static int Update(string folder, string branch, BackupPlace place, CancellationToken cancel)
    {
        using var repo = new Repository(folder);
        if (repo.RetrieveStatus(new StatusOptions { IncludeIgnored = false }).IsDirty)
        {
            throw new DevHubException(
                "Some files of this app were changed on this PC, and the changes are not on GitHub.",
                "Save them to GitHub with the tool you made them with, then try again. DevHub changed nothing.");
        }

        repo.Network.Remotes.Update(Origin, r => r.Url = place.Url);
        Commands.Fetch(repo, Origin, [$"+refs/heads/{branch}:refs/remotes/{Origin}/{branch}"], Options(place, cancel), null);
        var newest = repo.Branches[$"{Origin}/{branch}"].Tip;
        var local = repo.Branches[branch] ?? repo.CreateBranch(branch, newest);
        // Changes on this PC that GitHub doesn't have must not be lost.
        var apart = repo.ObjectDatabase.CalculateHistoryDivergence(newest, local.Tip);
        if (apart.BehindBy is null or > 0)
        {
            throw new DevHubException(
                "This PC has saved changes of this app that are not on GitHub.",
                "Send them to GitHub with the tool you made them with, then try again. DevHub changed nothing.");
        }
        if (!local.IsCurrentRepositoryHead) Commands.Checkout(repo, local);
        if (local.Tip != newest) repo.Reset(ResetMode.Hard, newest); // only moves forward: checked above
        return apart.AheadBy ?? 0;
    }

    /// <summary>The saved version the app is at. Refuses when files were changed since, because a change must start from a known version.</summary>
    internal static string CleanVersion(string folder)
    {
        if (!Repository.IsValid(folder)) throw new DevHubException("The code of this app is not on this PC yet.", "Click Get the code first.");
        using var repo = new Repository(folder);
        return repo.RetrieveStatus(new StatusOptions { IncludeIgnored = false }).IsDirty
            ? throw new DevHubException("Some files of this app were changed on this PC, and the changes are not on GitHub.", "Save them to GitHub with the tool you made them with, then try again.")
            : repo.Head.Tip.Sha;
    }

    /// <summary>
    /// The only place that sends code to an app's repository. It makes one new commit without touching the files on this PC,
    /// and sends it to a new branch whose name starts with "devhub/". It never forces, so nothing on GitHub can be replaced.
    /// Returns the new version.
    /// </summary>
    internal static string Send(string folder, string changedCode, AppChange change, string title, BackupPlace place, CancellationToken cancel)
    {
        if (!change.Branch.StartsWith("devhub/", StringComparison.Ordinal)) throw new ArgumentException("A change goes to a branch of its own.", nameof(change));
        try
        {
            using var repo = new Repository(folder);
            var saved = $"refs/{change.Branch}";
            // After a failed try the same commit is sent again.
            if (repo.Refs[saved] is null)
            {
                var start = repo.Lookup<Commit>(change.Base) ?? throw new DevHubException("The version this change started from is gone.", "Throw the change away and make it again.");
                var tree = TreeDefinition.From(start.Tree);
                foreach (var file in change.Files)
                {
                    using var content = File.OpenRead(Path.Combine(changedCode, file));
                    // The name lets Git store line ends the way this repository does.
                    tree.Add(file, repo.ObjectDatabase.CreateBlob(content, file), start.Tree[file]?.Mode ?? Mode.NonExecutableFile);
                }
                var name = place.Name.Split('/')[0];
                var who = new Signature(name, $"{name}@users.noreply.github.com", DateTimeOffset.Now);
                repo.Refs.Add(saved, repo.ObjectDatabase.CreateCommit(who, who, $"{title}\n\nMade with DevHub.", repo.ObjectDatabase.CreateTree(tree), [start], false).Id);
            }
            repo.Network.Remotes.Update(Origin, r => r.Url = place.Url);
            string? refused = null;
            repo.Network.Push(repo.Network.Remotes[Origin], $"{saved}:refs/heads/{change.Branch}", new PushOptions
            {
                CredentialsProvider = place.Credentials,
                OnPushTransferProgress = (_, _, _) => !cancel.IsCancellationRequested,
                OnPushStatusError = error => refused = error.Message,
            });
            if (refused is not null) throw new DevHubException($"GitHub refused the change: {refused}", "The change is still here. Try again later.");
            return repo.Refs[saved].TargetIdentifier;
        }
        catch (LibGit2SharpException) when (cancel.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancel);
        }
        catch (LibGit2SharpException e)
        {
            throw new DevHubException($"The change couldn't be sent: {e.Message}", "It is still here. Check your internet connection, then try again.", inner: e);
        }
    }

    /// <summary>True when the code on this PC already includes this version.</summary>
    internal static bool Includes(string folder, string version)
    {
        if (!Repository.IsValid(folder)) return false;
        using var repo = new Repository(folder);
        return repo.Lookup<Commit>(version) is { } commit && repo.ObjectDatabase.CalculateHistoryDivergence(repo.Head.Tip, commit).BehindBy == 0;
    }

    private static FetchOptions Options(BackupPlace place, CancellationToken cancel) => new()
    {
        CredentialsProvider = place.Credentials,
        TagFetchMode = TagFetchMode.Auto,
        OnTransferProgress = _ => !cancel.IsCancellationRequested,
    };

    /// <summary>The newest changes, newest first, or nothing when the code is not on this PC.</summary>
    public static IReadOnlyList<AppVersion> Changes(string folder, int limit = 50)
    {
        if (!Repository.IsValid(folder)) return [];
        using var repo = new Repository(folder);
        return repo.Commits.Take(limit).Select((c, i) => new AppVersion(c.Sha, c.MessageShort, c.Committer.When, i == 0)).ToList();
    }
}
