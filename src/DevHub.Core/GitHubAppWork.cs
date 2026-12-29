using System.Diagnostics;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace DevHub.Core;

/// <summary>What DevHub can work with in the code of a GitHub app, found by reading its project files.</summary>
/// <param name="App">The project that makes the app, or null.</param>
/// <param name="Tests">The projects that test it.</param>
/// <param name="Electron">True for an app made with Electron, false for .NET.</param>
public sealed record AppParts(string? App, IReadOnlyList<string> Tests, bool Electron = false)
{
    public static AppParts Of(string folder)
    {
        if (ElectronApp.Read(folder) is { } electron) return electron;
        var (apps, tests) = (new List<(string Path, bool Window)>(), new List<string>());
        foreach (var path in SafeFiles.ListFiles(folder).Where(p => p.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal))
        {
            XElement root;
            try
            {
                using var reader = XmlReader.Create(Path.Combine(folder, path));
                root = XElement.Load(reader);
            }
            catch (XmlException) { continue; }
            if (root.Attribute("Sdk")?.Value.StartsWith("Microsoft.NET.Sdk", StringComparison.OrdinalIgnoreCase) != true) continue;
            string? Setting(string name) => root.Descendants().LastOrDefault(e => e.Name.LocalName == name)?.Value.Trim();
            var uses = root.Descendants().Where(e => e.Name.LocalName == "PackageReference").Select(e => e.Attribute("Include")?.Value);
            if (uses.Contains("Microsoft.NET.Test.Sdk", StringComparer.OrdinalIgnoreCase) || "true".Equals(Setting("IsTestProject"), StringComparison.OrdinalIgnoreCase)) tests.Add(path);
            else if (Setting("OutputType")?.ToLowerInvariant() is ("winexe" or "exe") and var type) apps.Add((path, type == "winexe"));
        }
        // An app with a window comes before a tool, and a project near the top before one deep inside.
        return new AppParts(apps.OrderByDescending(a => a.Window).ThenBy(a => a.Path.Count(c => c == '/')).Select(a => a.Path).FirstOrDefault(), tests);
    }
}

/// <param name="Problems">The first tests that failed, with what they said.</param>
/// <param name="Reasons">Why tests were skipped, each reason once.</param>
public sealed record TestReport(int Passed, int Failed, int Skipped, IReadOnlyList<string> Problems, IReadOnlyList<string> Reasons);

/// <param name="Program">The file to open, inside the project's "build/app" folder.</param>
/// <param name="Version">The saved change it was built from.</param>
public sealed record AppBuild(string Program, string Version, DateTimeOffset At);

/// <summary>
/// Tests and builds the owner's GitHub apps. All work happens on a copy in the project's "build" folder,
/// so the app's own repository stays exactly as it was.
/// </summary>
public sealed class GitHubAppWork(AppToolchain tools, ProjectMemory memory)
{
    public const string FolderName = "build";
    private const string BuildFile = "build.json";
    internal const string NeedsApp = "DevHub can build .NET apps for Windows, and Electron apps that have a \"build:win\" script.";

    private static string Root(Project project) => Path.Combine(project.Folder, FolderName);

    /// <summary>Runs every test project of the app. Failed tests are a result, not an error.</summary>
    public Task<TestReport> TestAsync(Project project, IProgress<string>? progress, CancellationToken cancel) => RecordAsync(project, "Run the app's own tests", Agents.DevHub.Name, async () =>
    {
        var (_, parts) = await PrepareAsync(project, Root(project), progress, cancel);
        if (parts.Tests.Count == 0) throw new DevHubException("This app has no tests that DevHub can run.", "DevHub can run the tests of .NET apps, and of Electron apps that use Node's own test runner.");
        progress?.Report("Running the app's own tests");
        var report = await RunTestsAsync(project, Root(project), parts, cancel);
        memory.AddEvidence(project.Id, "The app's own tests", report.Failed == 0, string.Join('\n', report.Problems.Concat(report.Reasons)));
        return report;
    }, report => report.Failed == 0 ? null : $"{report.Failed} tests failed.\n{string.Join('\n', report.Problems)}");

    /// <summary>Builds the app the way it is given to other people. An earlier build is replaced only when this one works.</summary>
    public Task<AppBuild> BuildAsync(Project project, IProgress<string>? progress, CancellationToken cancel) => RecordAsync(project, "Build the app", Agents.DevHub.Name, async () =>
    {
        var (_, parts) = await PrepareAsync(project, Root(project), progress, cancel);
        if (parts.App is null) throw new DevHubException("DevHub didn't find an app to build here.", NeedsApp);
        progress?.Report("Building the app");
        var version = GitHubCode.Changes(GitHubCode.FolderOf(project), 1).Select(v => v.Id).FirstOrDefault() ?? "";
        var build = new AppBuild(await PublishAsync(project, Root(project), parts, "app", cancel), version, DateTimeOffset.UtcNow);
        SafeFiles.WriteAllTextAtomic(Path.Combine(Root(project), BuildFile), JsonSerializer.Serialize(build));
        memory.AddArtifact(project.Id, "app", Path.Combine(Root(project), "app", build.Program));
        return build;
    });

    /// <summary>Runs the tests of the code in a work folder.</summary>
    internal async Task<TestReport> RunTestsAsync(Project project, string root, AppParts parts, CancellationToken cancel)
    {
        var (code, results) = (Path.Combine(root, "code"), Path.Combine(root, "results"));
        SafeFiles.DeleteFolder(results);
        if (parts.Electron) return await RunNodeTestsAsync(project, root, code, results, cancel);
        foreach (var test in parts.Tests)
        {
            var before = Results(results).Count();
            var (exit, output) = await RunAsync(project, CommandService.TestGitHubApp, ["test", test, .. CommandService.TestOptions], code, cancel);
            if (exit != 0 && Results(results).Count() == before) throw Broken("The app's tests couldn't be started.", output, code);
        }
        var report = Read(Results(results));
        return report.Passed + report.Failed > 0 ? report : throw NoTests();
    }

    private static DevHubException NoTests() => new("No test ran.", "The app has no tests in it, or all of them are skipped.");

    /// <summary>Builds the code in a work folder. The result replaces an earlier one only when it works. Returns the file that opens it.</summary>
    internal async Task<string> PublishAsync(Project project, string root, AppParts parts, string name, CancellationToken cancel)
    {
        var (code, made, app) = (Path.Combine(root, "code"), Path.Combine(root, "new"), Path.Combine(root, name));
        SafeFiles.DeleteFolder(made);
        if (parts.Electron)
        {
            // Left over from an earlier try of the same change.
            foreach (var old in new[] { "releases", "dist", "out" }.Where(f => !Directory.Exists(Path.Combine(GitHubCode.FolderOf(project), f)))) SafeFiles.DeleteFolder(Path.Combine(code, old));
            var (ended, said) = await RunNpmAsync(project, CommandService.BuildElectronApp, ["run", ElectronApp.BuildScript], code, ElectronApp.Settings, cancel);
            if (ended != 0) throw BrokenNode("The app couldn't be built.", said, code);
            Directory.Move(ElectronApp.BuiltFolder(code), made);
        }
        else
        {
            var (exit, output) = await RunAsync(project, CommandService.BuildGitHubApp, ["publish", parts.App!, .. CommandService.PublishOptions], code, cancel);
            if (exit != 0) throw Broken("The app couldn't be built.", output, code);
        }
        var program = ProgramIn(made, parts.App!);
        cancel.ThrowIfCancellationRequested();
        SafeFiles.DeleteFolder(app);
        Directory.Move(made, app);
        return program;
    }

    /// <summary>The last build that worked, or null.</summary>
    public static AppBuild? LastBuild(Project project)
    {
        try
        {
            var build = JsonSerializer.Deserialize<AppBuild>(File.ReadAllText(Path.Combine(Root(project), BuildFile)));
            return build?.Program is not null && File.Exists(Path.Combine(Root(project), "app", build.Program)) ? build : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>Opens the last build for the owner. Windows asks first when the app needs administrator rights.</summary>
    public void Open(Project project) => Start(project, Path.Combine(Root(project), "app"),
        LastBuild(project)?.Program ?? throw new DevHubException("The app is not built yet.", "Click Build the app first."));

    internal void Start(Project project, string folder, string name)
    {
        var program = Path.Combine(folder, name);
        var start = new ProcessStartInfo(program) { UseShellExecute = true, WorkingDirectory = folder };
        // Practice data next to the build: a new version could change the owner's real data so that their usual app can't open it.
        if (ElectronApp.IsBuilt(folder)) start.ArgumentList.Add(CommandService.PracticeData + Path.Combine(Path.GetDirectoryName(folder)!, "data"));
        tools.Commands.Approve(new(CommandService.OpenApp, program, [.. start.ArgumentList], folder, Path.GetDirectoryName(folder)!, project.Id));
        try { Process.Start(start)?.Dispose(); }
        catch (System.ComponentModel.Win32Exception e)
        {
            throw new DevHubException("Windows didn't open the app.", "If Windows asked for permission, choose Yes next time.", inner: e);
        }
    }

    /// <summary>Makes a fresh copy of the code in a work folder.</summary>
    internal async Task<(string Code, AppParts Parts)> PrepareAsync(Project project, string root, IProgress<string>? progress, CancellationToken cancel)
    {
        var source = GitHubCode.FolderOf(project);
        if (!Directory.Exists(source)) throw new DevHubException("The code of this app is not on this PC yet.", "Click Get the code first.");
        var electron = AppParts.Of(source).Electron;
        if (electron) await ElectronApp.FindAsync(tools.Commands, cancel);
        else await tools.EnsureReadyAsync(cancel);
        progress?.Report("Copying the code to a work folder");
        var code = Path.Combine(root, "code");
        SafeFiles.DeleteFolder(code);
        foreach (var file in SafeFiles.ListFiles(source))
        {
            cancel.ThrowIfCancellationRequested();
            var target = Path.Combine(code, file);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(Path.Combine(source, file), target);
        }
        var parts = AppParts.Of(code);
        if (electron && (parts.App is not null || parts.Tests.Count > 0))
        {
            progress?.Report("Getting the packages this app needs");
            var (exit, output) = await RunNpmAsync(project, CommandService.GetPackages, CommandService.PackageOptions, code, ElectronApp.Settings, cancel);
            if (exit != 0) throw new DevHubException($"The packages of this app couldn't be installed.\n{Shorten(ElectronApp.Errors(output, code), 600)}", "Check your internet connection, then try again. Your code was not changed.");
        }
        return (code, parts);
    }

    private async Task<TestReport> RunNodeTestsAsync(Project project, string root, string code, string results, CancellationToken cancel)
    {
        var home = Path.Combine(root, "home");
        SafeFiles.DeleteFolder(home);
        Directory.CreateDirectory(home);
        Directory.CreateDirectory(results);
        var (exit, output) = await RunNpmAsync(project, CommandService.TestElectronApp, ["test"], code, node => ElectronApp.TestSettings(node, home), cancel);
        var file = Path.Combine(results, "node.xml");
        TestReport? report = null;
        try { if (File.Exists(file)) report = ReadNode(file); }
        catch (XmlException) { } // It stopped before the file was finished.
        if (report is null || (exit != 0 && report.Failed == 0)) throw BrokenNode("The app's tests couldn't be started or stopped early.", output, code);
        return report.Passed + report.Failed > 0 ? report : throw NoTests();
    }

    /// <summary>Finds mistakes that would stop these files from being read at all. Returns what is wrong, or null.</summary>
    internal async Task<string?> CheckScriptsAsync(Project project, string code, IEnumerable<string> files, CancellationToken cancel)
    {
        var (node, _) = await ElectronApp.FindAsync(tools.Commands, cancel);
        foreach (var file in files.Where(ElectronApp.IsScript))
        {
            var (exit, output) = await tools.Commands.RunAsync(new(CommandService.CheckScript, node, ["--check", file], code, project.Folder, project.Id, ElectronApp.Settings(node)), cancel);
            if (exit != 0) return ElectronApp.Errors(output, code);
        }
        return null;
    }

    private async Task<(int Exit, string Output)> RunNpmAsync(Project project, AllowedCommand command, string[] arguments, string code, Func<string, Dictionary<string, string?>> settings, CancellationToken cancel)
    {
        var (node, npm) = await ElectronApp.FindAsync(tools.Commands, cancel);
        return await tools.Commands.RunAsync(new(command, node, [npm, .. arguments], code, project.Folder, project.Id, settings(node)), cancel);
    }

    private Task<(int Exit, string Output)> RunAsync(Project project, AllowedCommand command, IReadOnlyList<string> arguments, string code, CancellationToken cancel) =>
        tools.Commands.RunAsync(new(command, AppToolchain.DotNet, arguments, code, project.Folder, project.Id, AppToolchain.DotNetSettings), cancel);

    /// <summary>Shows the work in the project's timeline, with how it really ended.</summary>
    /// <param name="problem">Says what is wrong with a result, or null when it is good.</param>
    internal async Task<T> RecordAsync<T>(Project project, string title, string agent, Func<Task<T>> work, Func<T, string?>? problem = null)
    {
        var id = ProjectMemory.NewId();
        memory.AddTasks(project.Id, [new ProjectTask(id, ProjectMemory.NewId(), title, [], agent, TaskState.Waiting)]);
        memory.SetTask(id, TaskState.Running);
        try
        {
            var result = await work();
            var wrong = problem?.Invoke(result);
            memory.SetTask(id, wrong is null ? TaskState.Done : TaskState.Failed, wrong);
            return result;
        }
        catch (OperationCanceledException)
        {
            memory.SetTask(id, TaskState.Stopped);
            throw;
        }
        catch (Exception e)
        {
            var known = e switch
            {
                TimeoutException => new DevHubException("This took too long, so DevHub stopped it.", "Try again. If it happens again, one of the app's tests may never end.", inner: e),
                IOException or UnauthorizedAccessException => new DevHubException("A file of this app is in use.", "Close the app if it is open, then try again.", inner: e),
                _ => e,
            };
            memory.SetTask(id, TaskState.Failed, known.Message);
            if (known != e) throw known;
            throw;
        }
    }

    private static DevHubException Broken(string message, string output, string code) =>
        new($"{message}\n{string.Join('\n', AppToolchain.Errors(output, code).Split('\n').Take(4).Select(l => Shorten(l, 200)))}",
            "Your code was not changed. Activity shows the details.", inner: new BuildFailedException(AppToolchain.Errors(output, code)));

    private static DevHubException BrokenNode(string message, string output, string code)
    {
        var errors = ElectronApp.Errors(output, code);
        return new($"{message}\n{Shorten(errors, 600)}", "Your code was not changed. Activity shows the details.", inner: new BuildFailedException(errors));
    }

    private static string ProgramIn(string folder, string project)
    {
        var expected = Path.GetFileNameWithoutExtension(project) + ".exe";
        if (File.Exists(Path.Combine(folder, expected))) return expected;
        // The app may have another name than its project. Windows apps can bring one helper of .NET itself along.
        var programs = Directory.GetFiles(folder, "*.exe").Select(p => Path.GetFileName(p)!).Where(n => n != "createdump.exe").ToList();
        return programs.Count == 1 ? programs[0]
            : throw new DevHubException("The app was built, but DevHub can't tell which file opens it.", "Your code was not changed.");
    }

    private static IEnumerable<string> Results(string folder) => Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*.trx") : [];

    /// <summary>Counts the results that the tests wrote, instead of trusting the words on the screen.</summary>
    internal static TestReport Read(IEnumerable<string> files)
    {
        var (passed, failed, skipped, problems, reasons) = (0, 0, 0, new List<string>(), new List<string>());
        foreach (var file in files.Order(StringComparer.Ordinal))
        {
            foreach (var result in XElement.Load(file).Descendants().Where(e => e.Name.LocalName == "UnitTestResult"))
            {
                var said = string.Join(' ', (result.Descendants().FirstOrDefault(e => e.Name.LocalName == "Message")
                    ?? result.Descendants().FirstOrDefault(e => e.Name.LocalName == "StdOut"))?.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) ?? []);
                switch (result.Attribute("outcome")?.Value)
                {
                    case "Passed": passed++; break;
                    case "NotExecuted" or "Inconclusive" or "Pending":
                        skipped++;
                        if (said.Length > 0 && reasons.Count < 3 && !reasons.Contains(Shorten(said, 160))) reasons.Add(Shorten(said, 160));
                        break;
                    default:
                        failed++;
                        if (problems.Count < 5) problems.Add(Shorten($"{result.Attribute("testName")?.Value}: {said}", 200));
                        break;
                }
            }
        }
        return new TestReport(passed, failed, skipped, problems, reasons);
    }

    /// <summary>Counts the results that Node's own test runner wrote.</summary>
    internal static TestReport ReadNode(string file)
    {
        var (passed, failed, skipped, problems, reasons) = (0, 0, 0, new List<string>(), new List<string>());
        // Node writes a skipped group of tests as a single test, and a group that ran as a list of its tests.
        foreach (var test in XElement.Load(file).Descendants("testcase"))
        {
            var name = test.Attribute("name")?.Value;
            if (test.Element("skipped") is { } skip)
            {
                skipped++;
                if (skip.Attribute("message")?.Value is { Length: > 0 } why && why != "true" && reasons.Count < 3 && !reasons.Contains(Shorten(why, 160))) reasons.Add(Shorten(why, 160));
            }
            else if (test.Element("failure") is { } failure)
            {
                failed++;
                var said = string.Join(' ', (failure.Attribute("message")?.Value ?? failure.Value).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                if (problems.Count < 5) problems.Add(Shorten($"{name}: {said}", 200));
            }
            else passed++;
        }
        return new TestReport(passed, failed, skipped, problems, reasons);
    }

    private static string Shorten(string text, int length) => text.Length <= length ? text : text[..(length - 3)] + "...";
}
