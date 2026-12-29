namespace DevHub.Core.Tests;

public sealed class AiTeamTests : AppBuilderTestBase
{
    private static AiTeam Team(ScriptedAi claude, ScriptedAi codex) => new(new(Agents.Claude, claude), [new(Agents.Codex, codex)]);

    private static AppPlan Shared(string logic, string window) =>
        Plan with { Team = new Dictionary<string, string> { ["checks"] = "claude", ["logic"] = logic, ["window"] = window } };

    [Fact]
    public async Task Claude_shares_out_the_work_only_to_helpers_that_exist()
    {
        var claude = new ScriptedAi(StockApp.Plan.Replace("\"promises\"", "\"team\": {\"Checks\": \"magnitude\", \"logic\": \"Codex\", \"other\": \"codex\"}, \"promises\""));
        var plan = await new AppBuilder(Team(claude, new ScriptedAi()), new Tools()).PlanAsync("A stock list", null, default);
        Assert.Equal(new Dictionary<string, string> { ["checks"] = "claude", ["logic"] = "codex", ["window"] = "claude" }, plan.Team);
    }

    [Fact]
    public async Task Each_AI_does_its_own_job_and_Claude_takes_over_when_a_helper_fails()
    {
        using var temp = new TempFolder();
        var library = new ProjectLibrary(Path.Combine(temp.Path, "settings"), Path.Combine(temp.Path, "projects"));
        AppBuilder.Prepare(_draft, "A stock list", Shared("codex", "codex"));
        var codex = new ScriptedAi(StockApp.Logic(), "no", "no", "no", "no");
        var claude = new ScriptedAi(StockApp.EmptyLogic + StockApp.Checks, StockApp.Window(), """{"faults": []}""");

        var report = await Build(Team(claude, codex), new BuildRecord(library.Memory, "p"));

        Assert.Equal(5, codex.Requests.Count);
        Assert.Contains("Claude: Writing the checks your app must pass", _progress);
        Assert.Contains("Codex: Building how your app works", _progress);
        Assert.Contains("Codex: Fixing a problem (try 1 of 3)", _progress);
        Assert.Contains("Claude is taking over this step", _progress);
        Assert.Equal("Claude reviewed the app and found nothing to fix.", report.Review);
        Assert.Equal(["Claude", "Codex", "Claude", "Claude", "DevHub"], library.Memory.Tasks("p").Select(t => t.Agent));
        Assert.All(library.Memory.Tasks("p"), t => Assert.Equal(TaskState.Done, t.State));
    }

    [Fact]
    public void Codex_reviews_what_Claude_made_alone_and_missing_helpers_leave_the_work_to_the_leader()
    {
        var team = Team(new ScriptedAi(), new ScriptedAi());
        Assert.Equal("Codex", team.ReviewerFor(Shared("claude", "claude"))!.Agent.Name);
        Assert.Equal("Claude", team.ReviewerFor(Shared("codex", "claude"))!.Agent.Name);
        var alone = team with { Helpers = [] };
        Assert.Equal("Claude", alone.For("logic", Shared("codex", "codex")).Agent.Name);
        Assert.Null(alone.ReviewerFor(Shared("codex", "codex")));
    }

    [Fact]
    public void The_free_AI_leads_until_the_owner_chooses_another()
    {
        using var temp = new TempFolder();
        Directory.CreateDirectory(temp.Path);
        var file = Path.Combine(temp.Path, "settings.json");
        File.WriteAllText(file, """{"UseCodex":true}""");
        Assert.Equal(Leader.Magnitude, new Settings(file).Leader);
        Assert.False(new Settings(file).UseMagnitude);
        new Settings(file).Leader = Leader.Claude;
        Assert.Equal((Leader.Claude, true), (new Settings(file).Leader, new Settings(file).UseCodex));
    }
}
