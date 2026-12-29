using System.Net;
using System.Text.Json;

namespace DevHub.Core;

/// <summary>One of the owner's repositories.</summary>
/// <param name="FullName">Such as "sam/shop-app".</param>
public sealed record GitHubProject(
    string FullName, string Name, bool Private, bool Archived, string DefaultBranch, DateTimeOffset ChangedAt, string? Language, string? Description);

/// <param name="ChangedAt">The date of its newest commit.</param>
/// <param name="LastChange">The first line of its newest commit.</param>
public sealed record GitHubBranch(string Name, DateTimeOffset ChangedAt, string LastChange);

/// <param name="Branches">Newest change first.</param>
/// <param name="LeftOut">How many branches were not looked at, because there are so many.</param>
/// <param name="Release">The name of the newest release, or null when there is none.</param>
public sealed record GitHubDetails(IReadOnlyList<GitHubBranch> Branches, int LeftOut, IReadOnlyList<string> Languages, string? Release, DateTimeOffset? ReleasedAt, int OpenPullRequests);

/// <param name="Result">What GitHub calls it, such as "success", "failure" or "in_progress".</param>
public sealed record GitHubRun(string Name, string Result, DateTimeOffset At);

/// <param name="Ahead">Changes on this branch that the main one doesn't have.</param>
/// <param name="Behind">Changes on the main branch that this one doesn't have.</param>
/// <param name="LastRun">The newest automatic test or build, or null when there is none.</param>
public sealed record GitHubBranchState(int Ahead, int Behind, GitHubRun? LastRun);

/// <summary>Looks at the owner's repositories. Only <see cref="ProposeAsync"/> adds something: a pull request, which changes no code by itself.</summary>
public interface IGitHubProjects
{
    Task<IReadOnlyList<GitHubProject>> ListAsync(CancellationToken cancel);
    Task<GitHubDetails> DetailsAsync(GitHubProject project, CancellationToken cancel);
    Task<GitHubBranchState> BranchAsync(GitHubProject project, string branch, CancellationToken cancel);

    /// <summary>Where the code of an app can be copied from.</summary>
    Task<BackupPlace> PlaceAsync(string fullName, CancellationToken cancel);

    /// <summary>Opens a pull request from a branch that was sent, or finds the one that is already open. Returns its address.</summary>
    Task<string> ProposeAsync(string fullName, string branch, string into, string title, string text, CancellationToken cancel);
}

public sealed partial class GitHubAccount : IGitHubProjects
{
    private const int PageSize = 100, MaxPages = 10, MaxBranches = 20;

    public Task<IReadOnlyList<GitHubProject>> ListAsync(CancellationToken cancel) => SignedInAsync<IReadOnlyList<GitHubProject>>(async token =>
    {
        // Without this check, GitHub would leave the private ones out and the list would look complete.
        await LoginAsync(token, cancel);
        var projects = new List<GitHubProject>();
        await foreach (var r in PagesAsync("user/repos?affiliation=owner&sort=pushed", token, cancel))
        {
            var name = Text(r, "name")!;
            if (name == RepositoryName) continue; // DevHub's own backup
            projects.Add(new GitHubProject(Text(r, "full_name")!, name, r.GetProperty("private").GetBoolean(), r.GetProperty("archived").GetBoolean(),
                Text(r, "default_branch") ?? "main", Date(r, "pushed_at") ?? Date(r, "created_at") ?? default, Text(r, "language"), Text(r, "description")));
        }
        return projects.OrderByDescending(p => p.ChangedAt).ToList();
    }, cancel);

    public Task<GitHubDetails> DetailsAsync(GitHubProject project, CancellationToken cancel) => SignedInAsync(async token =>
    {
        var root = $"repos/{project.FullName}";
        var names = new List<string>();
        await foreach (var b in PagesAsync($"{root}/branches?", token, cancel)) names.Add(Text(b, "name")!);
        // The main branch is always looked at, even when there are too many others.
        var looked = names.OrderByDescending(n => n == project.DefaultBranch).Take(MaxBranches).ToList();

        var branches = await Task.WhenAll(looked.Select(async name =>
        {
            var commits = await OptionalAsync($"{root}/commits?per_page=1&sha={Uri.EscapeDataString(name)}", token, cancel);
            var commit = commits is { ValueKind: JsonValueKind.Array } list && list.GetArrayLength() > 0 ? list[0].GetProperty("commit") : (JsonElement?)null;
            return commit is not { } c ? null
                : new GitHubBranch(name, Date(c.GetProperty("committer"), "date") ?? default, Text(c, "message")!.Split('\n')[0].Trim());
        }));
        var languages = await OptionalAsync($"{root}/languages", token, cancel);
        var release = await OptionalAsync($"{root}/releases/latest", token, cancel);
        var open = 0;
        await foreach (var _ in PagesAsync($"{root}/pulls?state=open", token, cancel)) open++;
        return new GitHubDetails(
            branches.OfType<GitHubBranch>().OrderByDescending(b => b.ChangedAt).ToList(), names.Count - looked.Count,
            languages is { ValueKind: JsonValueKind.Object } l ? l.EnumerateObject().OrderByDescending(p => p.Value.GetInt64()).Take(5).Select(p => p.Name).ToList() : [],
            release is { } r ? Text(r, "tag_name") : null, release is { } made ? Date(made, "published_at") : null, open);
    }, cancel);

    public Task<GitHubBranchState> BranchAsync(GitHubProject project, string branch, CancellationToken cancel) => SignedInAsync(async token =>
    {
        var root = $"repos/{project.FullName}";
        var name = Uri.EscapeDataString(branch);
        var compared = branch == project.DefaultBranch ? null
            : await OptionalAsync($"{root}/compare/{Uri.EscapeDataString(project.DefaultBranch)}...{name}?per_page=1", token, cancel);
        var runs = await OptionalAsync($"{root}/actions/runs?per_page=1&branch={name}", token, cancel);
        var run = runs is { } found && found.GetProperty("workflow_runs") is var list && list.GetArrayLength() > 0 ? list[0] : (JsonElement?)null;
        return new GitHubBranchState(
            compared?.GetProperty("ahead_by").GetInt32() ?? 0, compared?.GetProperty("behind_by").GetInt32() ?? 0,
            run is { } last ? new GitHubRun(Text(last, "name") ?? "", Text(last, "conclusion") ?? Text(last, "status") ?? "", Date(last, "created_at") ?? default) : null);
    }, cancel);

    public Task<BackupPlace> PlaceAsync(string fullName, CancellationToken cancel) => SignedInAsync(async token =>
        new BackupPlace($"https://github.com/{fullName}.git", fullName, await LoginAsync(token, cancel), token), cancel);

    public Task<string> ProposeAsync(string fullName, string branch, string into, string title, string text, CancellationToken cancel) => SignedInAsync(async token =>
    {
        var path = $"repos/{fullName}/pulls";
        using var open = await SendAsync(HttpMethod.Get, $"{path}?state=open&head={Uri.EscapeDataString($"{fullName.Split('/')[0]}:{branch}")}", token, null, cancel);
        var known = await ReadAsync(open, cancel);
        if (known.GetArrayLength() > 0) return Text(known[0], "html_url")!;
        using var made = await SendAsync(HttpMethod.Post, path, token, new Dictionary<string, object> { ["title"] = title, ["head"] = branch, ["base"] = into, ["body"] = text }, cancel);
        if (made.StatusCode == HttpStatusCode.UnprocessableEntity)
            throw new DevHubException($"GitHub couldn't open a pull request into {into}.", "Check on GitHub that this branch still exists. The change is still here.");
        return Text(await ReadAsync(made, cancel), "html_url")!;
    }, cancel);

    /// <param name="path">Ends with "?" or a query.</param>
    private async IAsyncEnumerable<JsonElement> PagesAsync(string path, string token, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancel)
    {
        for (var page = 1; page <= MaxPages; page++)
        {
            using var response = await SendAsync(HttpMethod.Get, $"{path}&per_page={PageSize}&page={page}", token, null, cancel);
            NeedMoreTime(response);
            var items = await ReadAsync(response, cancel);
            foreach (var item in items.EnumerateArray()) yield return item;
            if (items.GetArrayLength() < PageSize) yield break;
        }
    }

    /// <summary>Returns null for something the repository doesn't have, such as a release or automatic tests.</summary>
    private async Task<JsonElement?> OptionalAsync(string path, string token, CancellationToken cancel)
    {
        using var response = await SendAsync(HttpMethod.Get, path, token, null, cancel);
        NeedMoreTime(response);
        return response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict or HttpStatusCode.Forbidden ? null : await ReadAsync(response, cancel);
    }

    private static void NeedMoreTime(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.TooManyRequests
            || (response.StatusCode == HttpStatusCode.Forbidden && response.Headers.TryGetValues("X-RateLimit-Remaining", out var left) && left.First() == "0"))
            throw new DevHubException("GitHub asks DevHub to slow down.", "Wait an hour, then try again.");
    }

    private static string? Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static DateTimeOffset? Date(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.TryGetDateTimeOffset(out var date) ? date : null;
}
