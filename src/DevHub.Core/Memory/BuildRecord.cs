namespace DevHub.Core;

/// <summary>Writes one build into the project's memory: its steps in order, who did them, and what the checks proved.</summary>
public sealed class BuildRecord(ProjectMemory memory, string projectId)
{
    public const string Checks = "checks", Logic = "logic", Window = "window", Review = "review", Proof = "proof";

    private readonly Dictionary<string, string> _ids = [];

    /// <param name="finished">Steps that an earlier try already finished.</param>
    internal void Begin(BuildState state, bool reviewed, IReadOnlyCollection<string> finished)
    {
        memory.SetFeatures(projectId, state.Plan.Promises);
        memory.SetStatus(projectId, FeatureStatus.InDevelopment);
        (string Key, string Title, string Agent, string[] Needs)[] steps =
        [
            (Checks, "Write the checks", Agents.Magnitude.Name, []),
            (Logic, "Build how the app works", Agents.Magnitude.Name, [Checks]),
            (Window, "Build the window", Agents.Magnitude.Name, [Logic]),
            (Review, "Review and fix", Agents.Codex.Name, [Window]),
            (Proof, "Run every check on the finished app", Agents.DevHub.Name, [Window, Review]),
        ];
        _ids.Clear();
        foreach (var step in steps) _ids[step.Key] = ProjectMemory.NewId();
        var run = ProjectMemory.NewId();
        memory.AddTasks(projectId, steps.Select(s => new ProjectTask(
            _ids[s.Key], run, s.Title, s.Needs.Select(n => _ids[n]).ToList(), s.Agent,
            finished.Contains(s.Key) || (s.Key == Review && !reviewed) ? TaskState.Skipped : TaskState.Waiting,
            Problem: finished.Contains(s.Key) ? "Already finished." : s.Key == Review && !reviewed ? "Not needed, or Codex is turned off." : null)).ToList());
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
    public static readonly Agent Magnitude = new("magnitude", "Magnitude", "Plans and builds apps", SendsDataOut: false);
    public static readonly Agent Codex = new("codex", "Codex", "Reviews and fixes finished apps", SendsDataOut: true);
}
