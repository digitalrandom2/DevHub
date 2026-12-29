using LibGit2Sharp;
using LibGit2Sharp.Handlers;

namespace DevHub.Core;

/// <summary>The private repository that holds the backup.</summary>
/// <param name="Name">What the owner sees, such as "sam/DevHub-Backup".</param>
public sealed record BackupPlace(string Url, string Name, string? User = null, string? Token = null)
{
    // One repository holds everything, so that a new PC only has to look in one place.
    private const string Versions = "refs/heads/versions/";
    private const string Contents = "refs/heads/contents/";

    internal static string VersionsBranch(string id) => Versions + id;
    internal static string ContentsBranch(string id) => Contents + id;

    internal CredentialsHandler? Credentials =>
        Token is null ? null : (_, _, _) => new UsernamePasswordCredentials { Username = User ?? "x-access-token", Password = Token };

    /// <summary>The projects in the backup.</summary>
    internal IReadOnlyList<string> Projects() =>
        Repository.ListRemoteReferences(Url, Credentials)
            .Where(r => r.CanonicalName.StartsWith(Versions, StringComparison.Ordinal))
            .Select(r => r.CanonicalName[Versions.Length..])
            .Where(id => id.Length == 32 && id.All(char.IsAsciiHexDigitLower))
            .ToList();

    // The token must never reach a log or an error message.
    public override string ToString() => Name;
}

/// <summary>Finds the backup in the owner's account.</summary>
public interface IBackupAccount
{
    /// <summary>Signs in if needed. Returns null when there is no backup yet and <paramref name="create"/> is false.</summary>
    Task<BackupPlace?> FindAsync(bool create, CancellationToken cancel);
}

/// <param name="Place">Where the backup is.</param>
/// <param name="Done">How many projects were copied.</param>
/// <param name="Problems">One sentence for each project that couldn't be copied.</param>
public sealed record BackupReport(string Place, int Done, IReadOnlyList<string> Problems);

/// <summary>Copies every project to the owner's private repository, and back again on another PC.</summary>
public sealed class Backup(ProjectLibrary library, Settings settings, IBackupAccount account)
{
    public DateTimeOffset? LastBackup => settings.LastBackup;

    public async Task<BackupReport> BackUpAsync(IProgress<string>? progress, CancellationToken cancel)
    {
        progress?.Report("Signing in to GitHub. If a sign-in window opens, follow its steps.");
        var place = (await account.FindAsync(create: true, cancel))!;
        var report = Each(library.All(), p => p.Name, "Backing up", p => library.BackUp(p, place, cancel), place, progress, cancel);
        if (report.Problems.Count == 0) settings.LastBackup = DateTimeOffset.Now;
        library.Memory.Log(report.Problems.Count == 0 ? EventLevel.Info : EventLevel.Warning, "Backup", $"Backed up {report.Done} projects to {report.Place}{string.Concat(report.Problems.Select(p => $"\n{p}"))}");
        return report;
    }

    /// <summary>Adds the projects that are in the backup but not on this PC. Projects already here are not touched.</summary>
    public async Task<BackupReport> BringBackAsync(IProgress<string>? progress, CancellationToken cancel)
    {
        progress?.Report("Signing in to GitHub. If a sign-in window opens, follow its steps.");
        var place = await account.FindAsync(create: false, cancel)
            ?? throw new DevHubException("There is no DevHub backup in this GitHub account.", "Click Back up now on the PC that has your projects, or sign in to the right account.");
        var here = library.All().Select(p => p.Id).ToHashSet();
        List<string> missing;
        try { missing = place.Projects().Where(id => !here.Contains(id)).ToList(); }
        catch (LibGit2SharpException e) { throw NotReached(e); }
        return Each(missing, _ => null, "Bringing back", id => library.BringBack(id, place, cancel), place, progress, cancel);
    }

    /// <summary>One project with a problem doesn't stop the others.</summary>
    private static BackupReport Each<T>(
        IReadOnlyList<T> items, Func<T, string?> name, string doing, Action<T> work, BackupPlace place, IProgress<string>? progress, CancellationToken cancel)
    {
        var problems = new List<string>();
        for (var i = 0; i < items.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var label = name(items[i]);
            progress?.Report($"{doing} project {i + 1} of {items.Count}{(label is null ? "" : $": {label}")}");
            try
            {
                work(items[i]);
            }
            catch (LibGit2SharpException) when (cancel.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancel);
            }
            catch (Exception e) when (e is DevHubException or LibGit2SharpException or IOException or UnauthorizedAccessException)
            {
                var problem = e as DevHubException ?? NotReached(e);
                problems.Add($"{label ?? "A project"}: {problem.Message} {problem.NextStep}");
            }
        }
        return new BackupReport(place.Name, items.Count - problems.Count, problems);
    }

    private static DevHubException NotReached(Exception e) =>
        new($"The copy with GitHub stopped: {e.Message}", "Check your internet connection, then try again.", inner: e);
}
