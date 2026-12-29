using LibGit2Sharp;

namespace DevHub.Core;

/// <summary>Which GitHub app a project is, and the branch the owner works on.</summary>
public sealed record GitHubLink(string FullName, string Branch);

/// <summary>
/// The code of a GitHub app on this PC, in its own repository with its own history. DevHub only ever gets newer code.
/// It never sends anything, and never replaces changes that are only on this PC.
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
