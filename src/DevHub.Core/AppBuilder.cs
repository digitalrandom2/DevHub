using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DevHub.Core;

/// <summary>What the owner approves before anything is built.</summary>
/// <param name="Promises">What the finished app must do. Each one gets at least one check.</param>
/// <param name="Team">Which AI does each job, when the leader has helpers.</param>
public sealed record AppPlan(string Name, string Summary, string Screen, IReadOnlyList<string> Promises, IReadOnlyDictionary<string, string>? Team = null);

/// <remarks>The numbers are saved in projects, so new stages go at the end.</remarks>
public enum BuildStage { Planned, ChecksLocked, LogicPasses, Finished, WindowWorks }

/// <summary>The build's progress, saved in the draft so that it continues after a restart.</summary>
/// <param name="Change">The latest change the owner asked for, or nothing for a new app.</param>
/// <param name="Review">What the reviewer found, in words for the owner, or nothing when there was no review.</param>
/// <param name="Sample">True for the sample app, which needs no review until the owner changes it.</param>
public sealed record BuildState(string Idea, AppPlan Plan, BuildStage Stage, string? Change = null, string? Review = null, bool Sample = false);

/// <summary>How well the AI did one kind of job, so that a job it is weak at can be given to another AI.</summary>
/// <param name="Problems">What was wrong with each answer that was refused.</param>
public sealed record JobResult(string Job, bool Passed, TimeSpan Time, IReadOnlyList<string> Problems);

/// <param name="Repairs">How many times the AI had to fix its own work.</param>
public sealed record BuildReport(int Repairs, IReadOnlyList<CheckResult> Checks, string? Review = null);

/// <summary>
/// Turns an approved plan into an app, one step at a time:
///
///   1. The AI writes empty logic and the checks. The checks must build, cover every promise, and
///      fail, because a check that passes with no code behind it proves nothing. Then they are locked.
///   2. The AI writes the logic until every check passes.
///   3. The AI writes the window until it builds and opens.
///   4. If the team has a second AI, one of them reviews the app and fixes what it finds. The checks can't
///      see the window, so this catches mistakes such as a list that hides some items.
///
/// The team says who does each step. The AIs only return file contents. This class decides which files it may change in each step.
/// </summary>
public sealed partial class AppBuilder(AiTeam team, AppToolchain tools)
{
    private const int MaxRepairs = 3;

    /// <summary>Who does the work. The owner can choose another leader between two jobs.</summary>
    public AiTeam Team { get; set; } = team;

    /// <summary>Receives the result of each job when it ends, also when it fails.</summary>
    public IProgress<JobResult>? Jobs { get; init; }

    /// <summary>Writes each build into the project's memory, or null to record nothing.</summary>
    public BuildRecord? Record { get; set; }

    private const string StateFile = "devhub.json";
    private const string Logic = "Logic/AppLogic.cs";
    private const string Checks = "Checks/Checks.cs";
    private const string WindowLayout = "App/MainWindow.xaml";
    private const string WindowCode = "App/MainWindow.xaml.cs";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // keeps Khmer readable in the file
    };

    /// <summary>Asks for a plan. Nothing is written to disk.</summary>
    public async Task<AppPlan> PlanAsync(string idea, IProgress<string>? progress, CancellationToken cancel)
    {
        idea = idea.Trim();
        if (idea.Length is < 5 or > 4000)
            throw new DevHubException("DevHub needs a description of 5 to 4,000 letters.", "Write one or two sentences about what the app should do.");

        await tools.EnsureReadyAsync(cancel);
        progress?.Report($"{Team.Leader.Agent.Name}: Thinking about your idea. The first time can take a few minutes while the AI loads.");
        var problem = "";
        var instructions = Team.Helpers.Count == 0 ? Prompts.Plan
            : Prompts.Plan + Prompts.Lead + string.Concat(Team.Helpers.Select(h => $"\n- {h.Agent.Id}: {h.Agent.Strengths}"));
        var problems = new List<string>();
        var watch = Stopwatch.StartNew();
        for (var attempt = 0; attempt <= MaxRepairs; attempt++)
        {
            try
            {
                var answer = await Team.Leader.Engine.AskAsync(instructions, $"The owner's idea:\n{idea}{problem}", null, cancel);
                var (start, end) = (answer.IndexOf('{'), answer.LastIndexOf('}'));
                var plan = end > start && start >= 0 ? JsonSerializer.Deserialize<AppPlan>(answer[start..(end + 1)], Json) : null;
                if (plan is { Name.Length: > 0, Summary.Length: > 0, Screen.Length: > 0, Promises.Count: >= 2 and <= 6 }
                    && plan.Promises.All(p => !string.IsNullOrWhiteSpace(p)))
                {
                    Jobs?.Report(new JobResult("planning", true, watch.Elapsed, problems));
                    return Team.Accept(plan);
                }
                problem = "\n\nYour last answer was missing a part. Fill in name, summary, screen and 2 to 6 promises.";
            }
            catch (AnswerTooLongException e)
            {
                problem = $"\n\n{AnswerTooLongException.Advice}";
                problems.Add($"{e.Message} {e.Details}");
                continue;
            }
            catch (JsonException e)
            {
                problem = $"\n\nYour last answer was not valid JSON: {e.Message}";
            }
            problems.Add(problem.Trim());
        }
        Jobs?.Report(new JobResult("planning", false, watch.Elapsed, problems));
        throw new DevHubException("The AI couldn't turn this idea into a plan.", "Describe a smaller or simpler app, then try again.");
    }

    /// <summary>Puts the approved plan and the starting files into an empty draft.</summary>
    public static void Prepare(string draft, string idea, AppPlan plan)
    {
        RestoreTemplate(draft);
        SaveState(draft, new BuildState(idea, plan, BuildStage.Planned));
    }

    /// <summary>Puts the finished sample app into an empty draft. Building it only runs the checks, so it needs no AI.</summary>
    public static void PrepareSample(string draft)
    {
        RestoreTemplate(draft);
        WriteEmbedded("Sample/", draft);
    }

    /// <summary>Asks for a change to a finished app. The existing checks stay locked.</summary>
    public static void PrepareChange(string draft, string change)
    {
        change = change.Trim();
        if (change.Length is < 3 or > 2000)
            throw new DevHubException("DevHub needs to know what to change.", "Write one sentence, such as \"Make the total bigger\".");
        var state = LoadState(draft) ?? throw new DevHubException("DevHub didn't make this app, so it can't change it.", "Create a new project and describe the app.");
        if (state.Stage != BuildStage.Finished) throw new DevHubException("The app isn't finished yet.", "Finish building it first.");
        SaveState(draft, state with { Stage = BuildStage.ChecksLocked, Change = change, Review = null });
    }

    public static BuildState? LoadState(string folder)
    {
        var file = Path.Combine(folder, StateFile);
        if (!File.Exists(file)) return null;
        try { return JsonSerializer.Deserialize<BuildState>(File.ReadAllText(file), Json); }
        catch (JsonException) { return null; }
    }

    /// <summary>Builds until the draft is finished, continuing from the last finished step.</summary>
    public async Task<BuildReport> BuildAsync(string draft, IProgress<string>? progress, CancellationToken cancel)
    {
        var state = LoadState(draft) ?? throw new DevHubException("There is no plan to build.", "Describe your app first.");
        await tools.EnsureReadyAsync(cancel);
        RestoreTemplate(draft);
        string[] finished = state.Stage switch
        {
            BuildStage.ChecksLocked => [BuildRecord.Checks],
            BuildStage.LogicPasses => [BuildRecord.Checks, BuildRecord.Logic],
            BuildStage.WindowWorks => [BuildRecord.Checks, BuildRecord.Logic, BuildRecord.Window],
            _ => [],
        };
        var reviewer = state is { Sample: true, Change: null } ? null : Team.ReviewerFor(state.Plan);
        Record?.Begin(state, Team, reviewer, finished);
        Task<T> Step<T>(string key, Func<Task<T>> work) => Record is null ? work() : Record.StepAsync(key, work);
        // One job of the plan. The leader does it when the helper that got it can't.
        Task<int> Job(string key, string title, string name, string instructions, string[] writable, string[] readable, Func<Task<string?>> test) => Step(key, async () =>
        {
            var worker = Team.For(key, state.Plan);
            progress?.Report($"{worker.Agent.Name}: {title}");
            try { return await WorkAsync(worker, name, draft, instructions, Describe(state), writable, readable, test, progress, cancel); }
            catch (DevHubException e) when (worker != Team.Leader)
            {
                progress?.Report($"{Team.Leader.Agent.Name} is taking over this step");
                Record?.TakeOver(key, worker.Agent.Name, Team.Leader.Agent.Name, e.Message);
                return 1 + await WorkAsync(Team.Leader, name, draft, instructions, Describe(state), writable, readable, test, progress, cancel);
            }
        });
        var repairs = 0;
        IReadOnlyList<CheckResult> results = [];

        if (state.Stage == BuildStage.Planned)
        {
            repairs += await Job(BuildRecord.Checks, "Writing the checks your app must pass", "writing checks", Prompts.Checks, [Logic, Checks], [], async () =>
            {
                var (build, checks) = await tools.CheckAsync(draft, cancel);
                if (!build.Passed) return build.Problems;
                var missing = Enumerable.Range(1, state.Plan.Promises.Count).Except(checks.Select(c => c.Promise)).ToList();
                if (missing.Count > 0) return $"No check covers promise {string.Join(", ", missing)}. Add a method marked [Promise(n)] for each.";
                var hollow = checks.Where(c => c.Passed).Select(c => c.Name).ToList();
                return hollow.Count > 0
                    ? $"These checks pass although the logic is still empty: {string.Join(", ", hollow)}. Every method in AppLogic must only throw NotImplementedException, and every check must call it."
                    : null;
            });
            SaveState(draft, state = state with { Stage = BuildStage.ChecksLocked });
        }

        if (state.Stage == BuildStage.ChecksLocked)
        {
            try
            {
                repairs += await Job(BuildRecord.Logic, state.Change is null ? "Building how your app works" : "Changing how your app works", "writing logic", Prompts.Logic, [Logic], [Checks], async () =>
                {
                    var (build, checks) = await tools.CheckAsync(draft, cancel);
                    results = checks;
                    if (!build.Passed) return build.Problems;
                    var failed = checks.Where(c => !c.Passed).ToList();
                    return failed.Count == 0 ? null : string.Join('\n', failed.Select(c =>
                        $"{c.Name} failed (promise {c.Promise}: {state.Plan.Promises.ElementAtOrDefault(c.Promise - 1)}): {c.Problem}"));
                });
            }
            catch (GaveUpException) when (state.Change is null)
            {
                // The checks themselves may be wrong. The next try writes new ones.
                SaveState(draft, state with { Stage = BuildStage.Planned });
                throw;
            }
            SaveState(draft, state = state with { Stage = BuildStage.LogicPasses });
        }

        if (state.Stage == BuildStage.LogicPasses)
        {
            repairs += await Job(BuildRecord.Window, state.Change is null ? "Building the window" : "Changing the window", "building the window", Prompts.Window, [WindowLayout, WindowCode], [Logic], async () =>
            {
                var build = await tools.BuildAppAsync(draft, cancel);
                if (!build.Passed) return build.Problems;
                progress?.Report("Opening your app to make sure it starts");
                var open = await tools.OpenOnceAsync(draft, cancel);
                return open.Passed ? null : open.Problems;
            });
            SaveState(draft, state = state with { Stage = BuildStage.WindowWorks });
        }

        if (state.Stage == BuildStage.WindowWorks)
        {
            if (reviewer is not null) state = state with { Review = await Step(BuildRecord.Review, () => ReviewAsync(reviewer, draft, state, progress, cancel)) };

            // The final word: the locked checks, on the files exactly as they will be kept.
            RestoreTemplate(draft);
            progress?.Report("Running every check one last time");
            results = await Step(BuildRecord.Proof, () => ProveAsync(draft, state, cancel));
            SaveState(draft, state with { Stage = BuildStage.Finished });
        }

        progress?.Report("Your app is ready to try");
        return new BuildReport(repairs, results, state.Review);
    }

    private async Task<IReadOnlyList<CheckResult>> ProveAsync(string draft, BuildState state, CancellationToken cancel)
    {
        var (_, results) = await tools.CheckAsync(draft, cancel);
        Record?.Prove(results);
        if (results.Count > 0 && results.All(c => c.Passed) && (await tools.BuildAppAsync(draft, cancel)).Passed
            && (await tools.OpenOnceAsync(draft, cancel)).Passed) return results;
        SaveState(draft, state with { Stage = BuildStage.ChecksLocked, Review = null });
        throw new DevHubException("The finished app didn't pass its last test.", "Click Continue building.");
    }

    private sealed record Findings(IReadOnlyList<string>? Faults);

    /// <summary>
    /// Lets the reviewer look for faults and fix them in a copy. The working app changes only when the fixed copy
    /// passes everything, and a review that fails never stops an app that already works.
    /// </summary>
    private async Task<string> ReviewAsync(Worker reviewer, string draft, BuildState state, IProgress<string>? progress, CancellationToken cancel)
    {
        var name = reviewer.Agent.Name;
        string[] files = [Logic, WindowLayout, WindowCode];
        var watch = Stopwatch.StartNew();
        IReadOnlyList<string> faults;
        progress?.Report($"{name} is reviewing your app");
        try
        {
            var request = Describe(state) + string.Concat(files.Select(f => $"\n\nFILE: {f}\n```\n{File.ReadAllText(Path.Combine(draft, f))}\n```"));
            var answer = await reviewer.Engine.AskAsync(Prompts.Review, request, null, cancel);
            var (start, end) = (answer.IndexOf('{'), answer.LastIndexOf('}'));
            faults = (start >= 0 && end > start ? JsonSerializer.Deserialize<Findings>(answer[start..(end + 1)], Json)?.Faults : null)
                ?? throw new JsonException("no list of faults");
            faults = faults.Where(f => !string.IsNullOrWhiteSpace(f)).Take(5).ToList();
            Jobs?.Report(new JobResult("reviewing", true, watch.Elapsed, []));
        }
        catch (Exception e) when (e is DevHubException or JsonException)
        {
            Jobs?.Report(new JobResult("reviewing", false, watch.Elapsed, [e.Message]));
            return $"{name} couldn't review this app. {(e is DevHubException ? e.Message : "Its answer couldn't be read.")}";
        }
        if (faults.Count == 0) return $"{name} reviewed the app and found nothing to fix.";

        var list = string.Concat(faults.Select(f => $"\n- {f}"));
        progress?.Report(faults.Count == 1 ? $"{name} is fixing 1 problem it found" : $"{name} is fixing {faults.Count} problems it found");
        var copy = Directory.CreateTempSubdirectory("devhub-review-").FullName;
        try
        {
            RestoreTemplate(copy);
            foreach (var file in files.Append(Checks)) SafeFiles.WriteAllTextAtomic(Path.Combine(copy, file), File.ReadAllText(Path.Combine(draft, file)));
            await WorkAsync(reviewer, "fixing", copy, Prompts.Fix, $"{Describe(state)}\n\nA reviewer found these faults. Fix them, and change nothing else:{list}", files, [Checks], async () =>
            {
                var (build, checks) = await tools.CheckAsync(copy, cancel);
                if (!build.Passed) return build.Problems;
                var failed = checks.Where(c => !c.Passed).Select(c => $"{c.Name} failed: {c.Problem}").ToList();
                if (failed.Count > 0) return string.Join('\n', failed);
                build = await tools.BuildAppAsync(copy, cancel);
                if (!build.Passed) return build.Problems;
                var open = await tools.OpenOnceAsync(copy, cancel);
                return open.Passed ? null : open.Problems;
            }, progress, cancel);
            foreach (var file in files) SafeFiles.WriteAllTextAtomic(Path.Combine(draft, file), File.ReadAllText(Path.Combine(copy, file)));
            return $"{name} found these problems and has already fixed them:{list}";
        }
        catch (DevHubException e)
        {
            return $"{name} found these problems but couldn't fix them. {(e is GaveUpException ? "" : e.Message)}{list}";
        }
        finally
        {
            SafeFiles.DeleteFolder(copy);
        }
    }

    private sealed class GaveUpException() : DevHubException(
        "The AI tried several times but couldn't finish this step.",
        "Click Try again. If it still fails, describe a simpler app.");

    /// <summary>
    /// Asks for files, tests them, and sends any problem back, up to three times.
    /// Returns how many repairs were needed.
    /// </summary>
    private async Task<int> WorkAsync(
        Worker worker, string job, string draft, string instructions, string task, string[] writable, string[] readable,
        Func<Task<string?>> test, IProgress<string>? progress, CancellationToken cancel)
    {
        string? problem = null;
        var problems = new List<string>();
        var watch = Stopwatch.StartNew();
        for (var repair = 0; repair <= MaxRepairs; repair++)
        {
            if (repair > 0) progress?.Report($"{worker.Agent.Name}: Fixing a problem (try {repair} of {MaxRepairs})");
            var request = new StringBuilder(task);
            foreach (var path in readable.Concat(writable))
            {
                var file = Path.Combine(draft, path);
                if (File.Exists(file)) request.Append($"\n\nFILE: {path}{(readable.Contains(path) ? " (you can't change this file)" : "")}\n```\n{File.ReadAllText(file)}\n```");
            }
            if (problem is not null) request.Append($"\n\nYour last answer had this problem. Fix it:\n{problem}");
            request.Append($"\n\nNow write the complete contents of: {string.Join(" and ", writable)}");

            string answer;
            try
            {
                answer = await worker.Engine.AskAsync(instructions + Prompts.Format, request.ToString(), null, cancel);
            }
            catch (AnswerTooLongException e)
            {
                problem = AnswerTooLongException.Advice;
                problems.Add($"{e.Message} {e.Details}");
                continue;
            }
            var files = ReadFiles(answer);
            problem = Refuse(files, writable, needsAll: writable.Any(path => !File.Exists(Path.Combine(draft, path))));
            if (problem is not null)
            {
                problems.Add(problem);
                continue;
            }

            foreach (var (path, content) in files) SafeFiles.WriteAllTextAtomic(Path.Combine(draft, path), content);
            problem = await test();
            if (problem is null)
            {
                Jobs?.Report(new JobResult(job, true, watch.Elapsed, problems));
                return repair;
            }
            problems.Add(problem);
        }
        Jobs?.Report(new JobResult(job, false, watch.Elapsed, problems));
        throw new GaveUpException();
    }

    /// <summary>Reads "FILE: path" followed by a fenced block, as many times as they appear.</summary>
    internal static Dictionary<string, string> ReadFiles(string answer)
    {
        var files = new Dictionary<string, string>();
        foreach (Match match in FileBlock().Matches(answer.ReplaceLineEndings("\n")))
        {
            // The free AI sometimes adds a remark after the name, such as "(corrected)". No file here has a space in its name.
            var path = match.Groups["path"].Value.Trim().Split(' ')[0].Replace('\\', '/');
            files[path] = match.Groups["content"].Value;
        }
        return files;
    }

    [GeneratedRegex(@"^[ \t#*]*FILE:[ \t]*[`*]*(?<path>[^\n`*]+?)[`*]*[ \t]*\n+```[^\n]*\n(?<content>.*?)^```[ \t]*$", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex FileBlock();

    /// <summary>
    /// Refuses files outside the current step, and code that reaches past the app. The second part catches
    /// mistakes, not a determined attacker: finished apps run with the owner's normal permissions.
    /// </summary>
    internal static string? Refuse(Dictionary<string, string> files, string[] writable, bool needsAll)
    {
        if (files.Count == 0) return "No file was found in the answer. Write \"FILE: path\" on its own line, then the file in a ``` block.";
        var other = files.Keys.Except(writable).ToList();
        if (other.Count > 0) return $"You may not write {string.Join(", ", other)}. Only write {string.Join(" and ", writable)}.";
        if (needsAll && files.Count < writable.Length) return $"Write all of these files: {string.Join(", ", writable)}.";
        foreach (var (path, content) in files)
        {
            var match = Forbidden().Match(content);
            if (match.Success) return $"{path} uses \"{match.Value.Trim()}\", which is not allowed. Use Storage to keep data, and nothing else outside the app.";
        }
        return null;
    }

    [GeneratedRegex(@"\bSystem\.(IO|Net|Diagnostics|Reflection|Runtime\.InteropServices)\b|\bMicrosoft\.Win32\b|\b(DllImport|LibraryImport|unsafe|ObjectDataProvider|XamlReader|ProcessStartInfo)\b|\bStorage\.Folder\b|clr-namespace:System|\bEnvironment\.(Exit|SetEnvironmentVariable)\b")]
    private static partial Regex Forbidden();

    private static string Describe(BuildState state)
    {
        var text = new StringBuilder($"The owner's idea:\n{state.Idea}\n\nThe approved plan:\nName: {state.Plan.Name}\n{state.Plan.Summary}\nMain screen: {state.Plan.Screen}\nPromises:");
        for (var i = 0; i < state.Plan.Promises.Count; i++) text.Append($"\n{i + 1}. {state.Plan.Promises[i]}");
        if (state.Change is not null) text.Append($"\n\nThe app already works. Make only this change, and keep everything else as it is:\n{state.Change}");
        return text.ToString();
    }

    private static void SaveState(string folder, BuildState state) =>
        SafeFiles.WriteAllTextAtomic(Path.Combine(folder, StateFile), JsonSerializer.Serialize(state, Json));

    /// <summary>Writes the fixed files again, so nothing that ran in the draft can have changed them.</summary>
    private static void RestoreTemplate(string draft) => WriteEmbedded("Template/", draft);

    private static void WriteEmbedded(string prefix, string draft)
    {
        var assembly = Assembly.GetExecutingAssembly();
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith(prefix, StringComparison.Ordinal)))
        {
            var file = Path.Combine(draft, name[prefix.Length..]);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            SafeFiles.WriteAllTextAtomic(file, reader.ReadToEnd());
        }
    }
}
