namespace DevHub.Core;

/// <summary>Writes one build into the project's memory: its steps in order, who did them, and what the checks proved.</summary>
public sealed class BuildRecord(ProjectMemory memory, string projectId)
{
    public const string Checks = "checks", Logic = "logic", Window = "window", Review = "review", Proof = "proof";

    private readonly Dictionary<string, string> _ids = [];

    /// <param name="team">Who does the steps.</param>
    /// <param name="reviewer">Who reviews, or null for no review.</param>
    /// <param name="finished">Steps that an earlier try already finished.</param>
    internal void Begin(BuildState state, AiTeam team, Worker? reviewer, IReadOnlyCollection<string> finished)
    {
        memory.SetFeatures(projectId, state.Plan.Promises);
        memory.SetStatus(projectId, FeatureStatus.InDevelopment);
        (string Key, string Title, string Agent, string[] Needs)[] steps =
        [
            (Checks, "Write the checks", team.For(Checks, state.Plan).Agent.Name, []),
            (Logic, "Build how the app works", team.For(Logic, state.Plan).Agent.Name, [Checks]),
            (Window, "Build the window", team.For(Window, state.Plan).Agent.Name, [Logic]),
            (Review, "Review and fix", (reviewer?.Agent ?? Agents.Codex).Name, [Window]),
            (Proof, "Run every check on the finished app", Agents.DevHub.Name, [Window, Review]),
        ];
        _ids.Clear();
        foreach (var step in steps) _ids[step.Key] = ProjectMemory.NewId();
        var run = ProjectMemory.NewId();
        memory.AddTasks(projectId, steps.Select(s => new ProjectTask(
            _ids[s.Key], run, s.Title, s.Needs.Select(n => _ids[n]).ToList(), s.Agent,
            finished.Contains(s.Key) || (s.Key == Review && reviewer is null) ? TaskState.Skipped : TaskState.Waiting,
            Problem: finished.Contains(s.Key) ? "Already finished." : s.Key == Review && reviewer is null ? "Not needed, or no second AI is turned on." : null)).ToList());
        memory.Log(EventLevel.Info, "Build", state.Change is null ? $"Started building {state.Plan.Name}" : $"Started a change: {state.Change}", projectId);
    }

    /// <summary>Runs one step and records how it really ended.</summary>
    internal async Task<T> StepAsync<T>(string key, Func<Task<T>> work)
    {
        memory.SetTask(_ids[key], TaskState.Running);
        try
        {
            var result = await work();
            memory.SetTask(_ids[key], TaskState.Done);
            return result;
        }
        catch (Exception e)
        {
            var stopped = e is OperationCanceledException;
            memory.SetTask(_ids[key], stopped ? TaskState.Stopped : TaskState.Failed, stopped ? null : e.Message);
            memory.Log(stopped ? EventLevel.Info : EventLevel.Error, "Build", stopped ? "The build was stopped" : e.Message, projectId);
            throw;
        }
    }

    /// <summary>The leader does a step that a helper couldn't finish.</summary>
    internal void TakeOver(string key, string helper, string leader, string problem)
    {
        memory.SetAgent(_ids[key], leader);
        memory.Log(EventLevel.Warning, "Build", $"{leader} took over from {helper}: {problem}", projectId);
    }

    internal void Prove(IReadOnlyList<CheckResult> results)
    {
        memory.AddChecks(projectId, results);
        memory.Log(EventLevel.Info, "Build", $"{results.Count(r => r.Passed)} of {results.Count} checks passed", projectId);
    }
}

/// <summary>The AIs and programs that DevHub can give work to.</summary>
public static class Agents
{
    public static readonly Agent DevHub = new("devhub", "DevHub", "Runs builds and checks", SendsDataOut: false, CanRunCommands: true);
    public static readonly Agent Magnitude = new("magnitude", "Magnitude", "Plans and builds small apps", SendsDataOut: false,
        Strengths: "a small free AI on this PC. It can write simple checks and simple logic. It is weak at windows and at anything with many rules.");
    public static readonly Agent Codex = new("codex", "Codex", "Builds, changes and reviews apps", SendsDataOut: true,
        Strengths: "a strong AI for all three jobs. It uses the owner's ChatGPT plan, which has its own limit.");
    public static readonly Agent Claude = new("claude", "Claude", "Plans, builds and changes apps, and leads the others", SendsDataOut: true);

    public static string NameOf(string id) => new[] { Magnitude, Codex, Claude }.FirstOrDefault(a => a.Id == id)?.Name ?? id;
}
