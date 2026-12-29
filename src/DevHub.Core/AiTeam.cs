namespace DevHub.Core;

/// <summary>An AI, and how to ask it.</summary>
public sealed record Worker(Agent Agent, IAiEngine Engine);

/// <summary>
/// Who works on an app. The leader plans, and does every job that it didn't give to a helper. It also takes over when a helper fails.
/// </summary>
/// <param name="Helpers">The AIs that the leader may give jobs to. Only Claude leads others.</param>
/// <param name="Reviewer">Always reviews the finished app, or null to let the team decide.</param>
public sealed record AiTeam(Worker Leader, IReadOnlyList<Worker> Helpers, Worker? Reviewer = null)
{
    /// <summary>The jobs that a leader can give away.</summary>
    internal static readonly string[] Jobs = [BuildRecord.Checks, BuildRecord.Logic, BuildRecord.Window];

    /// <summary>One AI for every job.</summary>
    public static AiTeam Of(Agent agent, IAiEngine engine, IAiEngine? codex = null) =>
        new(new Worker(agent, engine), [], codex is null ? null : new Worker(Agents.Codex, codex));

    /// <summary>Who does a job. A helper that can't work now is not in the team, so its jobs go back to the leader.</summary>
    public Worker For(string job, AppPlan plan) =>
        plan.Team?.GetValueOrDefault(job) is { } id && Helpers.FirstOrDefault(h => h.Agent.Id == id) is { } helper ? helper : Leader;

    /// <summary>The leader checks the work of its helpers. When it did everything itself, Codex looks at it with fresh eyes.</summary>
    public Worker? ReviewerFor(AppPlan plan) => Reviewer
        ?? (Jobs.Any(job => For(job, plan) != Leader) ? Leader : Helpers.FirstOrDefault(h => h.Agent.Id == Agents.Codex.Id));

    /// <summary>Keeps only jobs and helpers that exist. Everything else is the leader's own work.</summary>
    internal AppPlan Accept(AppPlan plan)
    {
        var team = new Dictionary<string, string>();
        foreach (var job in Jobs)
        {
            var id = plan.Team?.FirstOrDefault(t => t.Key.Equals(job, StringComparison.OrdinalIgnoreCase)).Value?.Trim().ToLowerInvariant();
            team[job] = Helpers.Any(h => h.Agent.Id == id) ? id! : Leader.Agent.Id;
        }
        return plan with { Team = Helpers.Count == 0 ? null : team };
    }
}
