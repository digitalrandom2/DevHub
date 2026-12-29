using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace DevHub.Core;

/// <summary>A change that is built and tested, and waits for the owner to try it.</summary>
/// <param name="Base">The saved version it starts from.</param>
/// <param name="Summary">What the AI says it did.</param>
/// <param name="Tests">The result of the app's own tests, or null when it has none.</param>
public sealed record AppChange(string Request, string Base, string Summary, IReadOnlyList<string> Files, string Program, TestReport? Tests, string Branch);

/// <summary>
/// Changes a GitHub app on a separate copy in the project's "change" folder. The owner tries it there. Only when they agree
/// is it sent, on a new branch with a pull request. The app's own code on this PC and its branches on GitHub are never changed.
/// </summary>
public sealed class GitHubAppChange(GitHubAppWork work, IReviewEngine ai, IGitHubProjects github, ProjectMemory memory)
{
    public const string FolderName = "change";
    private const string ChangeFile = "change.json";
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
        return work.RecordAsync(project, "Change the app", Agents.Codex.Name, async () =>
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
            progress?.Report("Codex is reading the app");
            var shown = await ChooseAsync(code, all, request, cancel);
            var changed = new HashSet<string>();
            string? problem = null;
            var summary = "";
            for (var attempt = 0; attempt <= MaxRepairs; attempt++)
            {
                progress?.Report(attempt == 0 ? "Codex is making the change" : "Codex is fixing a problem in the change");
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
                var change = new AppChange(request, start, summary, different, program, after, $"devhub/{DateTime.Now:yyyyMMdd-HHmmss}");
                SafeFiles.WriteAllTextAtomic(Path.Combine(Root(project), ChangeFile), JsonSerializer.Serialize(change));
                return change;
            }
            memory.Log(EventLevel.Warning, "Change", $"The change didn't work. Last problem:\n{problem}", project.Id);
            throw new DevHubException("Codex tried several times, but the change didn't work.", "Describe a smaller change, or say it in another way. Your app was not changed.");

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
        return chosen.Count > 0 ? chosen : throw new DevHubException("Codex couldn't find the part of the app to change.", "Say which page or button you mean, then try again.");
    }

    private static string Show(string code, string file, int limit = int.MaxValue)
    {
        var text = SourceFiles.Read(Path.Combine(code, file))?.Text;
        return text is null ? "" : $"\n\n===== {file} =====\n{(text.Length > limit ? text[..limit] : text)}\n===== end of {file} =====";
    }

    /// <summary>Opens the changed app, so the owner can try it.</summary>
    public void Try(Project project)
    {
        if (Waiting(project) is { } change) work.Start(project, Path.Combine(Root(project), "trial"), change.Program);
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
        GitHubCode.Send(GitHubCode.FolderOf(project), Path.Combine(Root(project), "code"), change, title, place, cancel);
        var tests = change.Tests is not { } t ? "This app has no tests that DevHub can run." : $"The app's own tests: {t.Passed} passed, {t.Failed} failed, {t.Skipped} skipped.";
        var url = await github.ProposeAsync(link.FullName, change.Branch, link.Branch, title,
            $"{change.Request}\n\n**What changed:** {change.Summary}\n\n{string.Concat(change.Files.Select(f => $"- `{f}`\n"))}\nIt builds. {tests}\n\nMade with DevHub and OpenAI's Codex. The owner could try it before it was sent. Nobody has read the code.", cancel);
        memory.Log(EventLevel.Info, "Change", $"Sent to GitHub: {url}", project.Id);
        try { SafeFiles.DeleteFolder(Root(project)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { File.Delete(Path.Combine(Root(project), ChangeFile)); } // The rest goes with the next change.
        return url;
    }
}

/// <summary>Carries the compiler's own words, for the AI that has to fix them.</summary>
internal sealed class BuildFailedException(string errors) : Exception(errors);
