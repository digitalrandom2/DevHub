using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace DevHub.Core;

/// <summary>A change that is built and tested, and waits for the owner to try it.</summary>
/// <param name="Base">The saved version it starts from.</param>
/// <param name="Summary">What the AI says it did.</param>
/// <param name="Tests">The result of the app's own tests, or null when it has none.</param>
/// <param name="Tried">True after the owner opened the changed app.</param>
/// <param name="By">The AI that made it. Older changes don't say it, and are from Codex.</param>
public sealed record AppChange(string Request, string Base, string Summary, IReadOnlyList<string> Files, string Program, TestReport? Tests, string Branch, bool Tried = false, string? By = null);

/// <summary>A change that is on GitHub as a pull request and waits to be merged.</summary>
/// <param name="Url">The page of its pull request.</param>
/// <param name="Version">Exactly what was sent. Anything else is not merged.</param>
public sealed record SentChange(string Title, string Url, string Branch, string Into, string Version);

/// <summary>
/// Changes a GitHub app on a separate copy in the project's "change" folder. The owner tries it there. Only when they agree
/// is it sent, on a new branch with a pull request. A branch of the app changes only when the owner merges that pull request.
/// </summary>
public sealed class GitHubAppChange(GitHubAppWork work, IReviewEngine ai, IGitHubProjects github, ProjectMemory memory, Agent? maker = null)
{
    private readonly string _name = (maker ?? Agents.Codex).Name;
    public const string FolderName = "change";
    private const string ChangeFile = "change.json", SentFile = "sent.json";
    private const int MaxRepairs = 3, MaxFiles = 15, SmallApp = 120_000, MaxText = 600_000;

    private static string Root(Project project) => Path.Combine(project.Folder, FolderName);

    /// <summary>The change that waits for the owner, or null.</summary>
    public static AppChange? Waiting(Project project)
    {
        try
        {
            var change = JsonSerializer.Deserialize<AppChange>(File.ReadAllText(Path.Combine(Root(project), ChangeFile)));
            return change is { Request: not null, Files: not null, Program: not null, Branch: not null } ? change : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    public Task<AppChange> MakeAsync(Project project, string request, IProgress<string>? progress, CancellationToken cancel)
    {
        request = request.Trim();
        if (request.Length < 5) throw new DevHubException("DevHub needs to know what to change.", "Describe the change in a sentence or two.");
        if (Waiting(project) is not null) throw new DevHubException("Another change is still waiting.", "Send it to GitHub or throw it away first.");
        return work.RecordAsync(project, "Change the app", _name, async () =>
        {
            await ai.EnsureReadyAsync(cancel);
            var start = GitHubCode.CleanVersion(GitHubCode.FolderOf(project));
            var (code, parts) = await work.PrepareAsync(project, Root(project), progress, cancel);
            if (parts.App is null) throw new DevHubException("DevHub didn't find an app to build here.", GitHubAppWork.NeedsApp);
            // Tests that failed before are not the fault of this change.
            var before = parts.Tests.Count == 0 ? null : await TestAsync();

            var all = SourceFiles.List(code);
            // Scripts can build and publish, and may reach the live online service.
            IReadOnlyList<string> kept = parts.Electron ? ["scripts/", .. ElectronApp.OnlineService(code, all)] : [];
            progress?.Report($"{_name} is reading the app");
            var shown = await ChooseAsync(code, all, request, cancel);
            var changed = new HashSet<string>();
            string? problem = null;
            var summary = "";
            for (var attempt = 0; attempt <= MaxRepairs; attempt++)
            {
                progress?.Report(attempt == 0 ? $"{_name} is making the change" : $"{_name} is fixing a problem in the change");
                var question = new StringBuilder($"The owner asks for this change:\n{request}\n\nAll files of the app:\n{string.Join('\n', all)}");
                if (parts.Electron) question.Append($"\n\nYou may read these, but not change them: package.json, {string.Join(", ", kept)}. The live online service of the app is updated separately, so the app must keep working with it as it is.");
                foreach (var file in shown) question.Append(Show(code, file));
                if (problem is not null) question.Append($"\n\nYour last answer had this problem. The files above show how the code is now. Fix it:\n{problem}");
                CodeEdits edits;
                try { edits = CodeEdits.Read(await ai.AskAsync(Prompts.ChangeApp, question.ToString(), null, cancel)); }
                catch (FormatException e) { problem = e.Message; continue; }

                if (edits is { Edits.Count: 0, New.Count: 0, Need.Count: > 0 })
                {
                    shown = shown.Union(edits.Need.Where(all.Contains)).Take(MaxFiles * 2).ToList();
                    problem = "You have now been given the files you asked for that exist. Make the change.";
                    continue;
                }
                problem = edits.Apply(code, shown, out var files, kept);
                if (problem is not null) continue;
                changed.UnionWith(files);
                shown = shown.Union(files).ToList();
                if (edits.Summary.Length > 0) summary = edits.Summary;

                if (parts.Electron && await work.CheckScriptsAsync(project, code, files, cancel) is { } unreadable) { problem = unreadable; continue; }

                progress?.Report("Building the app");
                string program;
                try { program = await work.PublishAsync(project, Root(project), AppParts.Of(code), "trial", cancel); }
                catch (DevHubException e) when (e.InnerException is BuildFailedException failed) { problem = failed.Message; continue; }

                TestReport? after = null;
                if (parts.Tests.Count > 0)
                {
                    try { after = await TestAsync(); }
                    catch (DevHubException e) when (e.InnerException is BuildFailedException failed) { problem = failed.Message; continue; }
                    if (after.Failed > before!.Failed)
                    {
                        problem = $"{after.Failed} of the app's tests fail, and {before.Failed} did before your change:\n{string.Join('\n', after.Problems)}";
                        continue;
                    }
                    if (after.Passed + after.Failed < before.Passed + before.Failed)
                    {
                        problem = "Some of the app's tests are gone or no longer run. Keep every test.";
                        continue;
                    }
                }

                var original = GitHubCode.FolderOf(project);
                var different = changed.Where(f => !File.Exists(Path.Combine(original, f)) || !File.ReadAllBytes(Path.Combine(original, f)).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(code, f))))
                    .Order(StringComparer.Ordinal).ToList();
                if (different.Count == 0) { problem = "The code is the same as before. Make the change."; continue; }
                var change = new AppChange(request, start, summary, different, program, after, $"devhub/{DateTime.Now:yyyyMMdd-HHmmss}", By: _name);
                SafeFiles.WriteAllTextAtomic(Path.Combine(Root(project), ChangeFile), JsonSerializer.Serialize(change));
                return change;
            }
            memory.Log(EventLevel.Warning, "Change", $"The change didn't work. Last problem:\n{problem}", project.Id);
            throw new DevHubException($"{_name} tried several times, but the change didn't work.", "Describe a smaller change, or say it in another way. Your app was not changed.");

            async Task<TestReport> TestAsync()
            {
                progress?.Report("Running the app's own tests");
                return await work.RunTestsAsync(project, Root(project), AppParts.Of(code), cancel);
            }
        });
    }

    /// <summary>A small app is shown completely. In a larger one, the AI first chooses the files it needs, which saves the owner's plan.</summary>
    private async Task<IReadOnlyList<string>> ChooseAsync(string code, IReadOnlyList<string> all, string request, CancellationToken cancel)
    {
        var sizes = all.ToDictionary(f => f, f => new FileInfo(Path.Combine(code, f)).Length);
        if (sizes.Values.Sum() <= SmallApp) return all;
        var notes = all.Where(f => f is "DEVELOPMENT_HANDOFF.md" or "README.md").Take(1).Select(f => Show(code, f, 8000));
        var answer = await ai.AskAsync(Prompts.ChooseFiles,
            $"The owner asks for this change:\n{request}\n\nFiles, with their size in characters:\n{string.Join('\n', all.Select(f => $"{f} ({sizes[f]})"))}{string.Concat(notes)}", null, cancel);
        var room = (long)MaxText;
        var chosen = answer.ReplaceLineEndings("\n").Split('\n').Select(l => l.Trim(' ', '-', '*', '`', '\t').Replace('\\', '/')).Where(all.Contains).Distinct()
            .Take(MaxFiles).Where(f => (room -= sizes[f]) >= 0).ToList();
        return chosen.Count > 0 ? chosen : throw new DevHubException($"{_name} couldn't find the part of the app to change.", "Say which page or button you mean, then try again.");
    }

    private static string Show(string code, string file, int limit = int.MaxValue)
    {
        var text = SourceFiles.Read(Path.Combine(code, file))?.Text;
        return text is null ? "" : $"\n\n===== {file} =====\n{(text.Length > limit ? text[..limit] : text)}\n===== end of {file} =====";
    }

    /// <summary>Opens the changed app, so the owner can try it.</summary>
    public void Try(Project project)
    {
        if (Waiting(project) is not { } change) return;
        work.Start(project, Path.Combine(Root(project), "trial"), change.Program);
        SafeFiles.WriteAllTextAtomic(Path.Combine(Root(project), ChangeFile), JsonSerializer.Serialize(change with { Tried = true }));
    }

    public void Discard(Project project)
    {
        try { SafeFiles.DeleteFolder(Root(project)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new DevHubException("The changed app is still open.", "Close it, then try again.", inner: e);
        }
        memory.Log(EventLevel.Info, "Change", "Threw a change away", project.Id);
    }

    /// <summary>Sends the change on a new branch and opens a pull request. Returns its address.</summary>
    public async Task<string> SendAsync(Project project, IProgress<string>? progress, CancellationToken cancel)
    {
        var (link, change) = (project.GitHub!, Waiting(project) ?? throw new DevHubException("There is no change to send.", "Describe a change first."));
        progress?.Report("Sending the change to GitHub");
        var title = change.Request.ReplaceLineEndings(" ");
        if (title.Length > 70) title = title[..67] + "...";
        var place = await github.PlaceAsync(link.FullName, cancel);
        var version = GitHubCode.Send(GitHubCode.FolderOf(project), Path.Combine(Root(project), "code"), change, title, place, cancel);
        var tests = change.Tests is not { } t ? "This app has no tests that DevHub can run." : $"The app's own tests: {t.Passed} passed, {t.Failed} failed, {t.Skipped} skipped.";
        var url = await github.ProposeAsync(link.FullName, change.Branch, link.Branch, title,
            $"{change.Request}\n\n**What changed:** {change.Summary}\n\n{string.Concat(change.Files.Select(f => $"- `{f}`\n"))}\nIt builds. {tests}\n\nMade with DevHub and {(change.By == Agents.Claude.Name ? "Anthropic's Claude" : "OpenAI's Codex")}. The owner could try it before it was sent. Nobody has read the code.", cancel);
        memory.Log(EventLevel.Info, "Change", $"Sent to GitHub: {url}", project.Id);
        Save(project, [.. Sent(project).Where(s => s.Url != url), new SentChange(title, url, change.Branch, link.Branch, version)]);
        try { SafeFiles.DeleteFolder(Root(project)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { File.Delete(Path.Combine(Root(project), ChangeFile)); } // The rest goes with the next change.
        return url;
    }

    /// <summary>The changes that were sent and not merged from here yet, oldest first.</summary>
    public static IReadOnlyList<SentChange> Sent(Project project)
    {
        try
        {
            return JsonSerializer.Deserialize<List<SentChange>>(File.ReadAllText(Path.Combine(project.Folder, SentFile)))?
                .Where(s => s is { Title: not null, Url: not null, Branch: not null, Into: not null, Version: not null }).ToList() ?? [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    private static void Save(Project project, IReadOnlyList<SentChange> sent) =>
        SafeFiles.WriteAllTextAtomic(Path.Combine(project.Folder, SentFile), JsonSerializer.Serialize(sent));

    /// <summary>Merges a sent change on GitHub. Returns false when it was closed there instead. Either way it no longer waits.</summary>
    public async Task<bool> MergeAsync(Project project, SentChange change, IProgress<string>? progress, CancellationToken cancel)
    {
        progress?.Report("Merging the change on GitHub");
        var merged = await github.MergeAsync(project.GitHub!.FullName, change, cancel);
        memory.Log(EventLevel.Info, "Change", $"{(merged ? "Merged" : "Closed on GitHub, not merged")}: {change.Url}", project.Id);
        Save(project, Sent(project).Where(s => s.Url != change.Url).ToList());
        return merged;
    }

    /// <summary>Forgets sent changes that the newest code already has, such as after a merge on GitHub's own page.</summary>
    public static void ForgetMerged(Project project)
    {
        var sent = Sent(project);
        var waiting = sent.Where(s => !GitHubCode.Includes(GitHubCode.FolderOf(project), s.Version)).ToList();
        if (waiting.Count < sent.Count) Save(project, waiting);
    }
}

/// <summary>Carries the compiler's own words, for the AI that has to fix them.</summary>
internal sealed class BuildFailedException(string errors) : Exception(errors);
