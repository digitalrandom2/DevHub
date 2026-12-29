namespace DevHub.Core.Tests;

/// <summary>
/// Builds real apps with the real .NET SDK. Only the AI's answers are prepared.
/// The tests are in several classes because xUnit runs classes side by side.
/// </summary>
public abstract class AppBuilderTestBase : IDisposable
{
    private readonly TempFolder _temp = new();
    protected readonly string _draft;
    protected readonly List<string> _progress = [];

    protected AppBuilderTestBase() => _draft = Directory.CreateDirectory(Path.Combine(_temp.Path, "draft")).FullName;

    public void Dispose() => _temp.Dispose();

    /// <summary>Windows opens the real window. Other systems can build the app but not open it.</summary>
    protected sealed class Tools : AppToolchain
    {
        public override Task<StepResult> OpenOnceAsync(string folder, CancellationToken cancel) =>
            OperatingSystem.IsWindows() ? base.OpenOnceAsync(folder, cancel) : Task.FromResult(new StepResult(true, ""));
    }

    private sealed class Log(List<string> lines) : IProgress<string>
    {
        public void Report(string value) => lines.Add(value);
    }

    protected static readonly AppPlan Plan = new("Stock", "Keeps a list of goods.", "A list.", ["Adding works", "Selling works", "Data is kept"]);

    protected readonly List<JobResult> _jobs = [];

    private sealed class JobLog(List<JobResult> jobs) : IProgress<JobResult>
    {
        public void Report(JobResult value) => jobs.Add(value);
    }

    protected Task<BuildReport> Build(ScriptedAi ai, ScriptedAi? reviewer = null) => Build(Magnitude(ai, reviewer));

    protected static AiTeam Magnitude(ScriptedAi ai, ScriptedAi? reviewer = null) => AiTeam.Of(Agents.Magnitude, ai, reviewer);

    protected Task<BuildReport> Build(AiTeam team, BuildRecord? record = null) => new AppBuilder(team, new Tools()) { Jobs = new JobLog(_jobs), Record = record }.BuildAsync(_draft, new Log(_progress), default);

    protected string Read(string path) => File.ReadAllText(Path.Combine(_draft, path));
}

public sealed class AppPlanTests : AppBuilderTestBase
{
    [Fact]
    public async Task A_plan_is_read_from_the_answer()
    {
        var plan = await new AppBuilder(Magnitude(new(StockApp.Plan)), new Tools()).PlanAsync("កម្មវិធីគ្រប់គ្រងស្តុក", null, default);
        Assert.Equal(("ស្តុកទំនិញ", 3), (plan.Name, plan.Promises.Count));
    }

    [Fact]
    public async Task A_bad_plan_is_asked_for_again_and_then_given_up()
    {
        var ai = new ScriptedAi("no plan", ScriptedAi.TooLong, "{ broken", "no");
        await Assert.ThrowsAsync<DevHubException>(() => new AppBuilder(Magnitude(ai), new Tools()).PlanAsync("A stock list", null, default));
        Assert.Equal(4, ai.Requests.Count);
    }
}

public sealed class AppBuildTests : AppBuilderTestBase
{
    [Fact]
    public async Task An_app_is_built_repaired_and_then_changed()
    {
        AppBuilder.Prepare(_draft, "A stock list", Plan);
        var ai = new ScriptedAi(
            StockApp.EmptyLogic + StockApp.Checks,
            StockApp.Logic(sell: "+"),            // wrong: selling adds stock
            StockApp.Logic(),
            StockApp.Window(handler: "Missing_Click"), // wrong: the handler does not exist
            StockApp.Window());
        var report = await Build(ai);

        Assert.Equal(2, report.Repairs);
        Assert.Equal([("writing checks", 0), ("writing logic", 1), ("building the window", 1)], _jobs.Select(j => (j.Job, j.Problems.Count)));
        Assert.Equal([1, 2, 3], report.Checks.Where(c => c.Passed).Select(c => c.Promise));
        Assert.Contains("expected 7 but got 13", ai.Requests[2]);
        Assert.Contains("Missing_Click", ai.Requests[4]);
        Assert.Equal(BuildStage.Finished, AppBuilder.LoadState(_draft)!.Stage);
        Assert.Equal("Your app is ready to try", _progress[^1]);

        // A change keeps the locked checks, and a change that breaks one is sent back.
        AppBuilder.PrepareChange(_draft, "Make the title bigger");
        var change = new ScriptedAi(StockApp.Checks, StockApp.Logic(sell: "+"), StockApp.Logic(), StockApp.Window(title: "New"));
        report = await Build(change);
        Assert.Equal(2, report.Repairs);
        Assert.Contains("You may not write Checks/Checks.cs", change.Requests[1]);
        Assert.Contains("Make the title bigger", change.Requests[0]);
        Assert.Equal(StockApp.ChecksCode.ReplaceLineEndings().Trim(), Read("Checks/Checks.cs").ReplaceLineEndings().Trim());
        Assert.Contains("Title=\"New\"", Read("App/MainWindow.xaml"));
    }
}

public sealed class LockedCheckTests : AppBuilderTestBase
{
    [Fact]
    public async Task Checks_that_prove_nothing_are_refused()
    {
        AppBuilder.Prepare(_draft, "A stock list", Plan);
        var hollow = StockApp.ChecksCode.Replace("Expect.Equal(7, a.CountOf(\"cups\"));", "").Replace("a.Add(\"cups\", 10); a.Sell(\"cups\", 3);", "");
        var missing = StockApp.ChecksCode.Replace("[Promise(3)]", "[Promise(2)]");
        var ai = new ScriptedAi(
            StockApp.EmptyLogic + StockApp.File("Checks/Checks.cs", hollow),
            StockApp.EmptyLogic + StockApp.File("Checks/Checks.cs", missing),
            StockApp.EmptyLogic,
            "Sorry, I can't.");
        await Assert.ThrowsAnyAsync<DevHubException>(() => Build(ai));
        Assert.Contains("Sells", ai.Requests[1]);
        Assert.Contains("No check covers promise 3", ai.Requests[2]);
        Assert.Equal(BuildStage.Planned, AppBuilder.LoadState(_draft)!.Stage);
    }
}

public sealed class InterruptedBuildTests : AppBuilderTestBase
{
    [Fact]
    public async Task An_answer_that_was_cut_off_is_asked_for_again()
    {
        AppBuilder.Prepare(_draft, "A stock list", Plan);
        var ai = new ScriptedAi(StockApp.EmptyLogic + StockApp.Checks, ScriptedAi.TooLong, StockApp.Logic(), StockApp.Window());
        Assert.Equal(1, (await Build(ai)).Repairs);
        Assert.Contains("far too long", ai.Requests[2]);
    }

    [Fact]
    public async Task Work_continues_after_a_restart_and_wrong_checks_are_written_again()
    {
        AppBuilder.Prepare(_draft, "A stock list", Plan);
        // The AI stops answering after the checks are locked.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Build(new ScriptedAi(StockApp.EmptyLogic + StockApp.Checks)));
        Assert.Equal(BuildStage.ChecksLocked, AppBuilder.LoadState(_draft)!.Stage);

        var wrong = StockApp.Logic(sell: "+");
        await Assert.ThrowsAnyAsync<DevHubException>(() => Build(new ScriptedAi(wrong, wrong, wrong, wrong)));
        Assert.Equal(BuildStage.Planned, AppBuilder.LoadState(_draft)!.Stage);
    }
}

public sealed class AiAnswerTests : AppBuilderTestBase
{
    [Theory]
    [InlineData("System.IO.File.Delete(\"x\");")]
    [InlineData("new System.Net.Http.HttpClient();")]
    [InlineData("System.Diagnostics.Process.Start(\"cmd\");")]
    [InlineData("Storage.Folder = \"C:/\";")]
    public void Code_that_reaches_outside_the_app_is_refused(string code) =>
        Assert.Contains("not allowed", AppBuilder.Refuse(new() { ["Logic/AppLogic.cs"] = code }, ["Logic/AppLogic.cs"], true));

    [Theory]
    [InlineData("../../evil.cs")]
    [InlineData("Checks/Program.cs")]
    [InlineData("C:/Windows/x.cs")]
    public void Only_the_files_of_the_current_step_can_be_written(string path) =>
        Assert.Contains("You may not write", AppBuilder.Refuse(new() { [path] = "x" }, ["Logic/AppLogic.cs"], false));

    [Theory]
    [InlineData("FILE: a.cs\n```csharp\nx\n```")]
    [InlineData("**FILE: `a.cs`**\n\n```\nx\n```\nDone.")]
    [InlineData("### FILE: a.cs\r\n```cs\r\nx\r\n```\r\n")]
    [InlineData("FILE: a.cs (corrected)\n```\nx\n```\n")]
    public void Files_are_found_in_the_usual_ways_an_AI_writes_them(string answer) =>
        Assert.Equal("x\n", AppBuilder.ReadFiles(answer)["a.cs"]);
}

public abstract class ReviewTestBase : AppBuilderTestBase
{
    protected Task<BuildReport> BuildAndReview(params string[] review)
    {
        AppBuilder.Prepare(_draft, "A stock list", Plan);
        return Build(new ScriptedAi(StockApp.EmptyLogic + StockApp.Checks, StockApp.Logic(), StockApp.Window()), new ScriptedAi(review));
    }
}

public sealed class ReviewFixTests : ReviewTestBase
{
    [Fact]
    public async Task A_fault_is_fixed_only_by_a_version_that_still_passes_its_checks()
    {
        var report = await BuildAndReview("""{"faults": ["The title is wrong"]}""", StockApp.Logic(sell: "+"), StockApp.Logic() + StockApp.Window(title: "Fixed"));
        Assert.Contains("fixed them:\n- The title is wrong", report.Review);
        Assert.Contains("Fixed", Read("App/MainWindow.xaml"));
        Assert.Contains("CountOf(name) - count", Read("Logic/AppLogic.cs"));
        Assert.True(AppToolchain.IsBuilt(_draft) || !OperatingSystem.IsWindows());
        Assert.Equal((BuildStage.Finished, report.Review), (AppBuilder.LoadState(_draft)!.Stage, AppBuilder.LoadState(_draft)!.Review));
    }
}

public sealed class ReviewFailedFixTests : ReviewTestBase
{
    [Fact]
    public async Task A_fix_that_never_works_leaves_the_working_app_alone()
    {
        var bad = StockApp.Window(title: "Broken", handler: "Missing_Click");
        var report = await BuildAndReview("""{"faults": ["The title is wrong"]}""", bad, bad, bad, bad);
        Assert.Contains("couldn't fix", report.Review);
        Assert.DoesNotContain("Broken", Read("App/MainWindow.xaml"));
        Assert.Equal(3, report.Checks.Count);
    }
}

public sealed class ReviewAnswerTests : ReviewTestBase
{
    [Theory]
    [InlineData("{\"faults\": []}", "nothing to fix")]
    [InlineData("I can't do that.", "couldn't review")]
    [InlineData(ScriptedAi.TooLong, "couldn't review")]
    public async Task A_review_without_faults_or_that_fails_still_finishes_the_app(string answer, string expected)
    {
        Assert.Contains(expected, (await BuildAndReview(answer)).Review);
        Assert.Equal(BuildStage.Finished, AppBuilder.LoadState(_draft)!.Stage);
    }
}

public sealed class ToolchainLimitTests : AppBuilderTestBase
{
    [Fact]
    public async Task Built_apps_can_read_Khmer_digits()
    {
        AppBuilder.Prepare(_draft, "A stock list", Plan);
        File.WriteAllText(Path.Combine(_draft, "Logic", "AppLogic.cs"), "namespace MyApp; public class AppLogic { }");
        File.WriteAllText(Path.Combine(_draft, "Checks", "Checks.cs"), """
            using MyApp;
            namespace MyApp.Checks;
            public static class C
            {
                [Promise(1)] public static void Khmer() { Expect.True(Numbers.TryRead("១២៣", out int n), "not read"); Expect.Equal(123, n); }
                [Promise(1)] public static void Latin() { Expect.True(Numbers.TryRead("2.5", out decimal n), "not read"); Expect.Equal(2.5m, n); }
                [Promise(1)] public static void Words() => Expect.True(!Numbers.TryRead("ពីរ", out int _) && !Numbers.TryRead(null, out decimal _), "read");
            }
            """);
        var (build, checks) = await new AppToolchain().CheckAsync(_draft, default);
        Assert.True(build.Passed, build.Problems);
        Assert.Equal(3, checks.Count);
        Assert.All(checks, c => Assert.True(c.Passed, c.Problem));
    }

    [Fact]
    public async Task A_loop_that_never_ends_is_stopped()
    {
        AppBuilder.Prepare(_draft, "A stock list", Plan);
        File.WriteAllText(Path.Combine(_draft, "Logic", "AppLogic.cs"), "namespace MyApp; public class AppLogic { }");
        File.WriteAllText(Path.Combine(_draft, "Checks", "Checks.cs"),
            "namespace MyApp.Checks; public static class C { [Promise(1)] public static void Loop() { while (true) { } } }");
        var (build, _) = await new AppToolchain { RunLimit = TimeSpan.FromSeconds(2) }.CheckAsync(_draft, default);
        Assert.Contains("never finished", build.Problems);
    }

    [Fact]
    public async Task Stop_ends_the_work_within_five_seconds()
    {
        AppBuilder.Prepare(_draft, "A stock list", Plan);
        File.WriteAllText(Path.Combine(_draft, "Logic", "AppLogic.cs"), "namespace MyApp; public class AppLogic { }");
        File.WriteAllText(Path.Combine(_draft, "Checks", "Checks.cs"), "");
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(700));
        var watch = new System.Diagnostics.Stopwatch();
        stop.Token.Register(watch.Start);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new AppToolchain().CheckAsync(_draft, stop.Token));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"It took {watch.Elapsed}.");
    }
}
