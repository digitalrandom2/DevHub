using System.Diagnostics;

namespace DevHub.Core.Tests;

public sealed class SampleTests : AppBuilderTestBase
{
    [Fact]
    public async Task The_sample_app_is_built_checked_and_recorded_without_an_AI()
    {
        using var temp = new TempFolder();
        var library = new ProjectLibrary(Path.Combine(temp.Path, "s"), Path.Combine(temp.Path, "p"));
        var project = library.Create("Sample");
        var history = library.Open(project);
        history.StartDraft();
        AppBuilder.PrepareSample(history.DraftFolder);
        var builder = new AppBuilder(AiTeam.Of(Agents.Magnitude, new ScriptedAi()), new Tools { Commands = new CommandService(library.Memory) { CurrentProject = project.Id } })
            { Record = new BuildRecord(library.Memory, project.Id) };
        var report = await builder.BuildAsync(history.DraftFolder, null, default);

        Assert.Equal(4, report.Checks.Count);
        Assert.All(report.Checks, c => Assert.True(c.Passed, c.Problem));
        Assert.All(library.Memory.Features(project.Id), f => Assert.Equal(FeatureStatus.TestPassed, f.Status));
        Assert.Equal([TaskState.Skipped, TaskState.Skipped, TaskState.Skipped, TaskState.Skipped, TaskState.Done], library.Memory.Tasks(project.Id).Select(t => t.State));
        var commands = library.Memory.Events(project.Id).Where(e => e.Kind == "Command").ToList();
        Assert.Contains(commands, e => e.Text.StartsWith("build: ", StringComparison.Ordinal) && e.Text.Contains("ended with 0"));
        Assert.Contains(commands, e => e.Text.StartsWith("checks: ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_failed_step_is_recorded_with_its_reason()
    {
        using var temp = new TempFolder();
        var library = new ProjectLibrary(Path.Combine(temp.Path, "s"), Path.Combine(temp.Path, "p"));
        AppBuilder.Prepare(_draft, "A stock list", Plan);
        var builder = new AppBuilder(AiTeam.Of(Agents.Magnitude, new ScriptedAi("no", "no", "no", "no")), new Tools()) { Record = new BuildRecord(library.Memory, "p") };
        await Assert.ThrowsAnyAsync<DevHubException>(() => builder.BuildAsync(_draft, null, default));
        var steps = library.Memory.Tasks("p");
        Assert.Equal(TaskState.Failed, steps[0].State);
        Assert.NotNull(steps[0].Problem);
        Assert.Equal(TaskState.Waiting, steps[1].State);
    }
}

public sealed class CommandServiceTests : AppBuilderTestBase
{
    private readonly TempFolder _other = new();
    private readonly ProjectMemory _memory;
    private readonly CommandService _commands;

    public CommandServiceTests()
    {
        _memory = new ProjectMemory(new Database(Path.Combine(_other.Path, "settings")));
        _commands = new CommandService(_memory);
    }

    private static readonly string[] Arguments = ["build", "App/App.csproj"];

    [Fact]
    public async Task Only_known_commands_with_known_arguments_inside_the_project_may_run()
    {
        var made = new AllowedCommand("shell", "Anything", TimeSpan.FromMinutes(1), _ => true);
        CommandRequest[] refused =
        [
            new(made, "cmd.exe", ["/c", "dir"], _draft, _draft),
            new(CommandService.Build, "dotnet", ["build", "../Other.csproj"], _draft, _draft),
            new(CommandService.Build, "dotnet", [.. Arguments, "-p:PostBuildEvent=calc"], _draft, _draft),
            new(CommandService.Build, "dotnet", [.. Arguments, "&& calc"], _draft, _draft),
            new(CommandService.Build, "dotnet", Arguments, _other.Path, _draft),
            new(CommandService.Build, "dotnet", Arguments, Path.Combine(_draft, ".."), _draft),
            new(CommandService.Build, "dotnet", Arguments, _draft, _draft, Limit: TimeSpan.FromHours(1)),
            new(CommandService.OpenApp, Path.Combine(_other.Path, "app.exe"), [], _draft, _draft),
            new(CommandService.RunChecks, "dotnet", [Path.Combine(_other.Path, "Checks.dll")], _draft, _draft),
        ];
        foreach (var request in refused)
            Assert.Contains("refused", (await Assert.ThrowsAsync<DevHubException>(() => _commands.RunAsync(request, default))).Message);
        Assert.Equal(refused.Length, _memory.Events(problemsOnly: true).Count);
    }

    [Fact]
    public async Task A_command_that_is_turned_off_does_not_run_after_a_restart_either()
    {
        _commands.SetPermission("sdk-check", false);
        var again = new CommandService(new ProjectMemory(new Database(Path.Combine(_other.Path, "settings"))));
        var tools = new AppToolchain { Commands = again };
        Assert.Contains("turned off", (await Assert.ThrowsAsync<DevHubException>(() => tools.EnsureReadyAsync(default))).Message);
        again.SetPermission("sdk-check", true);
        await tools.EnsureReadyAsync(default);
        Assert.Contains("ended with 0", _memory.Events()[0].Text);
    }

    [Fact]
    public async Task A_long_command_stops_when_asked()
    {
        AppBuilder.PrepareSample(_draft);
        File.WriteAllText(Path.Combine(_draft, "Checks", "Checks.cs"), """
            namespace MyApp.Checks;
            public static class Slow { [Promise(1)] public static void Waits() => Thread.Sleep(TimeSpan.FromMinutes(5)); }
            """);
        var tools = new AppToolchain { Commands = _commands };
        // Build first, so that only the long command is stopped.
        Assert.True((await tools.BuildAppAsync(_draft, default)).Passed);
        using var cancel = new CancellationTokenSource();
        _memory.Changed += () => { if (_memory.Events(limit: 1)[0].Text.Contains("Checks/Checks.csproj")) cancel.CancelAfter(TimeSpan.FromSeconds(2)); };
        var watch = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tools.CheckAsync(_draft, cancel.Token));
        Assert.True(watch.Elapsed < TimeSpan.FromMinutes(1));
        Assert.Contains("stopped by you", _memory.Events()[0].Text);
    }
}
