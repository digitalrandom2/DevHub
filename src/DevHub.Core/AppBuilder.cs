using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DevHub.Core;

/// <summary>What the owner approves before anything is built.</summary>
/// <param name="Promises">What the finished app must do. Each one gets at least one check.</param>
public sealed record AppPlan(string Name, string Summary, string Screen, IReadOnlyList<string> Promises);

public enum BuildStage { Planned, ChecksLocked, LogicPasses, Finished }

/// <summary>The build's progress, saved in the draft so that it continues after a restart.</summary>
/// <param name="Change">The latest change the owner asked for, or nothing for a new app.</param>
public sealed record BuildState(string Idea, AppPlan Plan, BuildStage Stage, string? Change = null);

/// <summary>How well the AI did one kind of job, so that a job it is weak at can be given to another AI.</summary>
/// <param name="Problems">What was wrong with each answer that was refused.</param>
public sealed record JobResult(string Job, bool Passed, TimeSpan Time, IReadOnlyList<string> Problems);

/// <param name="Repairs">How many times the AI had to fix its own work.</param>
public sealed record BuildReport(int Repairs, IReadOnlyList<CheckResult> Checks);

/// <summary>
/// Turns an approved plan into an app, one step at a time:
///
///   1. The AI writes empty logic and the checks. The checks must build, cover every promise, and
///      fail, because a check that passes with no code behind it proves nothing. Then they are locked.
///   2. The AI writes the logic until every check passes.
///   3. The AI writes the window until it builds and opens.
///
/// The AI only returns file contents. This class decides which files it may change in each step.
/// </summary>
public sealed partial class AppBuilder(IAiEngine ai, AppToolchain tools)
{
    private const int MaxRepairs = 3;

    /// <summary>Receives the result of each job when it ends, also when it fails.</summary>
    public IProgress<JobResult>? Jobs { get; init; }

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
        progress?.Report("Thinking about your idea. The first time can take a few minutes while the AI loads.");
        var problem = "";
        var problems = new List<string>();
        var watch = Stopwatch.StartNew();
        for (var attempt = 0; attempt <= MaxRepairs; attempt++)
        {
            try
            {
                var answer = await ai.AskAsync(Prompts.Plan, $"The owner's idea:\n{idea}{problem}", null, cancel);
                var (start, end) = (answer.IndexOf('{'), answer.LastIndexOf('}'));
                var plan = end > start && start >= 0 ? JsonSerializer.Deserialize<AppPlan>(answer[start..(end + 1)], Json) : null;
                if (plan is { Name.Length: > 0, Summary.Length: > 0, Screen.Length: > 0, Promises.Count: >= 2 and <= 6 }
                    && plan.Promises.All(p => !string.IsNullOrWhiteSpace(p)))
                {
                    Jobs?.Report(new JobResult("planning", true, watch.Elapsed, problems));
                    return plan;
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

    /// <summary>Asks for a change to a finished app. The existing checks stay locked.</summary>
    public static void PrepareChange(string draft, string change)
    {
        change = change.Trim();
        if (change.Length is < 3 or > 2000)
            throw new DevHubException("DevHub needs to know what to change.", "Write one sentence, such as \"Make the total bigger\".");
        var state = LoadState(draft) ?? throw new DevHubException("DevHub didn't make this app, so it can't change it.", "Create a new project and describe the app.");
        if (state.Stage != BuildStage.Finished) throw new DevHubException("The app isn't finished yet.", "Finish building it first.");
        SaveState(draft, state with { Stage = BuildStage.ChecksLocked, Change = change });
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
        var repairs = 0;
        IReadOnlyList<CheckResult> results = [];

        if (state.Stage == BuildStage.Planned)
        {
            progress?.Report("Writing the checks your app must pass");
            repairs += await WorkAsync("writing checks", draft, Prompts.Checks, Describe(state), [Logic, Checks], [], async () =>
            {
                var (build, checks) = await tools.CheckAsync(draft, cancel);
                if (!build.Passed) return build.Problems;
                var missing = Enumerable.Range(1, state.Plan.Promises.Count).Except(checks.Select(c => c.Promise)).ToList();
                if (missing.Count > 0) return $"No check covers promise {string.Join(", ", missing)}. Add a method marked [Promise(n)] for each.";
                var hollow = checks.Where(c => c.Passed).Select(c => c.Name).ToList();
                return hollow.Count > 0
                    ? $"These checks pass although the logic is still empty: {string.Join(", ", hollow)}. Every method in AppLogic must only throw NotImplementedException, and every check must call it."
                    : null;
            }, progress, cancel);
            SaveState(draft, state = state with { Stage = BuildStage.ChecksLocked });
        }

        if (state.Stage == BuildStage.ChecksLocked)
        {
            progress?.Report(state.Change is null ? "Building how your app works" : "Changing how your app works");
            try
            {
                repairs += await WorkAsync("writing logic", draft, Prompts.Logic, Describe(state), [Logic], [Checks], async () =>
                {
                    var (build, checks) = await tools.CheckAsync(draft, cancel);
                    results = checks;
                    if (!build.Passed) return build.Problems;
                    var failed = checks.Where(c => !c.Passed).ToList();
                    return failed.Count == 0 ? null : string.Join('\n', failed.Select(c =>
                        $"{c.Name} failed (promise {c.Promise}: {state.Plan.Promises.ElementAtOrDefault(c.Promise - 1)}): {c.Problem}"));
                }, progress, cancel);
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
            progress?.Report(state.Change is null ? "Building the window" : "Changing the window");
            repairs += await WorkAsync("building the window", draft, Prompts.Window, Describe(state), [WindowLayout, WindowCode], [Logic], async () =>
            {
                var build = await tools.BuildAppAsync(draft, cancel);
                if (!build.Passed) return build.Problems;
                progress?.Report("Opening your app to make sure it starts");
                var open = await tools.OpenOnceAsync(draft, cancel);
                return open.Passed ? null : open.Problems;
            }, progress, cancel);

            // The final word: the locked checks, on the files exactly as they will be kept.
            RestoreTemplate(draft);
            (_, results) = await tools.CheckAsync(draft, cancel);
            if (results.Count == 0 || results.Any(c => !c.Passed))
                throw new DevHubException("The finished app no longer passes its checks.", "Click Try again.");
            SaveState(draft, state with { Stage = BuildStage.Finished });
        }

        progress?.Report("Your app is ready to try");
        return new BuildReport(repairs, results);
    }

    private sealed class GaveUpException() : DevHubException(
        "The AI tried several times but couldn't finish this step.",
        "Click Try again. If it still fails, describe a simpler app.");

    /// <summary>
    /// Asks for files, tests them, and sends any problem back, up to three times.
    /// Returns how many repairs were needed.
    /// </summary>
    private async Task<int> WorkAsync(
        string job, string draft, string instructions, string task, string[] writable, string[] readable,
        Func<Task<string?>> test, IProgress<string>? progress, CancellationToken cancel)
    {
        string? problem = null;
        var problems = new List<string>();
        var watch = Stopwatch.StartNew();
        for (var repair = 0; repair <= MaxRepairs; repair++)
        {
            if (repair > 0) progress?.Report($"Fixing a problem (try {repair} of {MaxRepairs})");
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
                answer = await ai.AskAsync(instructions + Prompts.Format, request.ToString(), null, cancel);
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
    private static void RestoreTemplate(string draft)
    {
        var assembly = Assembly.GetExecutingAssembly();
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("Template/", StringComparison.Ordinal)))
        {
            var file = Path.Combine(draft, name["Template/".Length..]);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            SafeFiles.WriteAllTextAtomic(file, reader.ReadToEnd());
        }
    }
}
