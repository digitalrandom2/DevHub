namespace DevHub.Core;

// The facts DevHub remembers about a project. They are stored in SQLite, and written to memory.json
// when a project is backed up or exported. Change ProjectMemory.FileSchema when a stored shape changes.

public enum FeatureStatus { Planned, InDevelopment, Untested, TestPassed, TestFailed, Blocked, Accepted }

/// <summary>One thing an app does, taken from the plan the owner approved.</summary>
public sealed record Feature(int Number, string Text, FeatureStatus Status, DateTimeOffset UpdatedAt);

public enum TaskState { Waiting, Running, Done, Failed, Stopped, Skipped }

/// <summary>One step of a build. It starts only after the steps in <paramref name="DependsOn"/> are done.</summary>
/// <param name="Run">The build this step belongs to.</param>
/// <param name="Agent">Who does it, such as "Magnitude" or "DevHub".</param>
public sealed record ProjectTask(
    string Id, string Run, string Title, IReadOnlyList<string> DependsOn, string Agent, TaskState State,
    DateTimeOffset? StartedAt = null, DateTimeOffset? EndedAt = null, string? Problem = null);

/// <summary>Proof that something was tested. It is only ever written from a real result.</summary>
/// <param name="Feature">The feature it proves, or null when it is about the whole app.</param>
public sealed record Evidence(int? Feature, string What, bool Passed, string Details, DateTimeOffset At);

/// <summary>A file that a build or an export made.</summary>
public sealed record Artifact(string Kind, string Path, long Size, string Sha256, DateTimeOffset At);

public enum EventLevel { Info, Warning, Error }

/// <summary>Something that happened. Events are only added, never changed.</summary>
public sealed record AuditEvent(DateTimeOffset At, EventLevel Level, string Kind, string Text, string? ProjectId = null);

/// <summary>An AI or program that can do work, and what it is able to do.</summary>
/// <param name="Strengths">What it is good and bad at, for the AI that shares out the work.</param>
/// <param name="SendsDataOut">True when a project's code leaves this PC.</param>
public sealed record Agent(string Id, string Name, string Job, bool SendsDataOut, bool CanRunCommands = false, string Strengths = "");

/// <summary>Whether DevHub may run one kind of command.</summary>
public sealed record ToolPermission(string Command, string Why, bool Allowed);
