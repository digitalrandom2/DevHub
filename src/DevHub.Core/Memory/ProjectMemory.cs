using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace DevHub.Core;

/// <summary>What was found, and the project it belongs to, if any.</summary>
public sealed record SearchHit(string? ProjectId, string Where, string Text);

/// <summary>Remembers features, build steps, test evidence, made files and events across restarts.</summary>
public sealed partial class ProjectMemory(Database database)
{
    public const string FileName = "memory.json";
    private const int FileSchema = 1;
    private const int EventsKept = 20_000;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    private sealed record Saved(
        int Schema, IReadOnlyList<Feature> Features, IReadOnlyList<ProjectTask> Tasks, IReadOnlyList<Evidence> Evidence, IReadOnlyList<AuditEvent> Events);

    // ---- Events

    public event Action? Changed;

    public void Log(EventLevel level, string kind, string text, string? projectId = null)
    {
        text = Redact(text);
        database.Together(
            (InsertEvent, [("$p", projectId), ("$at", Now), ("$level", level.ToString()), ("$kind", kind), ("$text", text.Length <= 4000 ? text : text[..4000])]),
            ($"DELETE FROM events WHERE id <= (SELECT MAX(id) FROM events) - {EventsKept}", []));
        Changed?.Invoke();
    }

    private const string InsertEvent = "INSERT INTO events (project_id, at, level, kind, text) VALUES ($p, $at, $level, $kind, $text)";

    /// <summary>Newest first. Without a project, everything.</summary>
    public IReadOnlyList<AuditEvent> Events(string? projectId = null, bool problemsOnly = false, int limit = 200) => database.Read(
        "SELECT at, level, kind, text, project_id FROM events WHERE ($p IS NULL OR project_id = $p) AND ($all OR level <> 'Info') ORDER BY id DESC LIMIT $limit",
        r => new AuditEvent(Time(r, 0), Enum.Parse<EventLevel>(r.GetString(1)), r.GetString(2), r.GetString(3), Text(r, 4)),
        ("$p", projectId), ("$all", !problemsOnly), ("$limit", limit));

    /// <summary>Removes anything that looks like a password or key before it is stored or shown.</summary>
    public static string Redact(string text) => Secret().Replace(text, m => m.Groups["name"].Success ? $"{m.Groups["name"].Value}[hidden]" : "[hidden]");

    [GeneratedRegex(@"\bgh[pousr]_\w{20,}|\bgithub_pat_\w{20,}|\bsk-[\w-]{16,}|\bAKIA[0-9A-Z]{16}\b|\bBearer\s+[\w.~+/-]{16,}=*|(?<name>\b(?:password|passwd|secret|token|api[_-]?key)\b[""']?\s*[=:]\s*)[^\s,;]+", RegexOptions.IgnoreCase)]
    private static partial Regex Secret();

    // ---- Features and evidence

    public IReadOnlyList<Feature> Features(string projectId) => database.Read(
        "SELECT number, text, status, updated_at FROM features WHERE project_id = $p ORDER BY number",
        r => new Feature(r.GetInt32(0), r.GetString(1), Enum.Parse<FeatureStatus>(r.GetString(2)), Time(r, 3)), ("$p", projectId));

    /// <summary>Records the promises of an approved plan. A feature that already exists keeps its status, unless one is given.</summary>
    public void SetFeatures(string projectId, IReadOnlyList<string> promises, FeatureStatus? status = null)
    {
        database.Together(promises.Select((text, i) => (
            """
            INSERT INTO features (project_id, number, text, status, updated_at) VALUES ($p, $n, $text, 'Planned', $at)
            ON CONFLICT (project_id, number) DO UPDATE SET text = $text, status = CASE WHEN text = $text THEN status ELSE 'Planned' END, updated_at = $at
            """,
            new (string, object?)[] { ("$p", projectId), ("$n", i + 1), ("$text", text), ("$at", Now) }))
            .Append(("DELETE FROM features WHERE project_id = $p AND number > $n", [("$p", projectId), ("$n", promises.Count)])));
        if (status is { } value) SetStatus(projectId, value);
        else Changed?.Invoke();
    }

    public void SetStatus(string projectId, FeatureStatus status)
    {
        database.Execute("UPDATE features SET status = $s, updated_at = $at WHERE project_id = $p", ("$s", status.ToString()), ("$at", Now), ("$p", projectId));
        Changed?.Invoke();
    }

    /// <summary>Records the results of the real checks, and gives each feature the status they prove.</summary>
    public void AddChecks(string projectId, IReadOnlyList<CheckResult> checks)
    {
        database.Together(
            checks.Select(c => (InsertEvidence, new (string, object?)[]
                { ("$p", projectId), ("$f", c.Promise), ("$what", c.Name), ("$passed", c.Passed), ("$details", Redact(c.Problem)), ("$at", Now) }))
            .Concat(checks.GroupBy(c => c.Promise).Select(g => (
                "UPDATE features SET status = $s, updated_at = $at WHERE project_id = $p AND number = $n",
                new (string, object?)[] { ("$s", (g.All(c => c.Passed) ? FeatureStatus.TestPassed : FeatureStatus.TestFailed).ToString()), ("$at", Now), ("$p", projectId), ("$n", g.Key) }))));
        Changed?.Invoke();
    }

    /// <summary>Records the result of a real test of the whole app.</summary>
    public void AddEvidence(string projectId, string what, bool passed, string details)
    {
        database.Execute(InsertEvidence, ("$p", projectId), ("$f", null), ("$what", what), ("$passed", passed), ("$details", Redact(details)), ("$at", Now));
        Changed?.Invoke();
    }

    private const string InsertEvidence = "INSERT INTO evidence (project_id, feature, what, passed, details, at) VALUES ($p, $f, $what, $passed, $details, $at)";

    public IReadOnlyList<Evidence> Evidence(string projectId, int limit = 200) => database.Read(
        "SELECT feature, what, passed, details, at FROM evidence WHERE project_id = $p ORDER BY id DESC LIMIT $limit",
        r => new Evidence(r.IsDBNull(0) ? null : r.GetInt32(0), r.GetString(1), r.GetBoolean(2), r.GetString(3), Time(r, 4)), ("$p", projectId), ("$limit", limit));

    // ---- Tasks

    /// <summary>Saves the steps of a new build. Every step may only depend on steps before it, so there can be no circle.</summary>
    public void AddTasks(string projectId, IReadOnlyList<ProjectTask> tasks)
    {
        var known = new HashSet<string>();
        foreach (var task in tasks)
        {
            if (task.DependsOn.Any(d => !known.Contains(d))) throw new ArgumentException($"\"{task.Title}\" depends on a step that does not come before it.", nameof(tasks));
            if (!known.Add(task.Id)) throw new ArgumentException($"Two steps share the id {task.Id}.", nameof(tasks));
        }
        database.Together(tasks.Select((task, i) => InsertTask(projectId, task, i)));
        Changed?.Invoke();
    }

    private static (string, (string, object?)[]) InsertTask(string projectId, ProjectTask task, int position) => (
        """
        INSERT INTO tasks (id, project_id, run, position, title, depends_on, agent, state, started_at, ended_at, problem)
        VALUES ($id, $p, $run, $position, $title, $depends, $agent, $state, $started, $ended, $problem)
        """,
        [("$id", task.Id), ("$p", projectId), ("$run", task.Run), ("$position", position), ("$title", task.Title),
            ("$depends", JsonSerializer.Serialize(task.DependsOn)), ("$agent", task.Agent), ("$state", task.State.ToString()),
            ("$started", task.StartedAt?.ToUnixTimeMilliseconds()), ("$ended", task.EndedAt?.ToUnixTimeMilliseconds()), ("$problem", task.Problem)]);

    public void SetTask(string id, TaskState state, string? problem = null)
    {
        database.Execute(
            """
            UPDATE tasks SET state = $s, problem = $problem,
                started_at = CASE WHEN $s = 'Running' THEN $at ELSE started_at END,
                ended_at = CASE WHEN $s IN ('Running', 'Waiting') THEN NULL ELSE $at END
            WHERE id = $id
            """,
            ("$s", state.ToString()), ("$problem", problem is null ? null : Redact(problem)), ("$at", Now), ("$id", id));
        Changed?.Invoke();
    }

    /// <summary>Changes who does a step.</summary>
    public void SetAgent(string id, string agent)
    {
        database.Execute("UPDATE tasks SET agent = $agent WHERE id = $id", ("$agent", agent), ("$id", id));
        Changed?.Invoke();
    }

    /// <summary>The steps of the newest builds, newest build first.</summary>
    public IReadOnlyList<ProjectTask> Tasks(string projectId, int limit = 100) => database.Read(
        """
        SELECT id, run, title, depends_on, agent, state, started_at, ended_at, problem FROM tasks t WHERE project_id = $p
        ORDER BY (SELECT MIN(rowid) FROM tasks r WHERE r.run = t.run) DESC, position LIMIT $limit
        """,
        r => new ProjectTask(r.GetString(0), r.GetString(1), r.GetString(2), JsonSerializer.Deserialize<string[]>(r.GetString(3))!, r.GetString(4),
            Enum.Parse<TaskState>(r.GetString(5)), OptionalTime(r, 6), OptionalTime(r, 7), Text(r, 8)),
        ("$p", projectId), ("$limit", limit));

    /// <summary>After a crash, no step is really running any more.</summary>
    public int StopInterrupted() => database.Execute(
        "UPDATE tasks SET state = 'Stopped', ended_at = $at, problem = 'DevHub closed before this step ended.' WHERE state = 'Running'", ("$at", Now));

    // ---- Artifacts

    /// <summary>Records a file that was really made, with its size and fingerprint.</summary>
    public Artifact AddArtifact(string projectId, string kind, string path)
    {
        using var stream = File.OpenRead(path);
        var artifact = new Artifact(kind, Path.GetFullPath(path), stream.Length, Convert.ToHexStringLower(SHA256.HashData(stream)), DateTimeOffset.UtcNow);
        database.Execute("INSERT INTO artifacts (project_id, kind, path, size, sha256, at) VALUES ($p, $kind, $path, $size, $sha, $at)",
            ("$p", projectId), ("$kind", kind), ("$path", artifact.Path), ("$size", artifact.Size), ("$sha", artifact.Sha256), ("$at", Now));
        Changed?.Invoke();
        return artifact;
    }

    public IReadOnlyList<Artifact> Artifacts(string projectId) => database.Read(
        "SELECT kind, path, size, sha256, at FROM artifacts WHERE project_id = $p ORDER BY id DESC LIMIT 100",
        r => new Artifact(r.GetString(0), r.GetString(1), r.GetInt64(2), r.GetString(3), Time(r, 4)), ("$p", projectId));

    // ---- Permissions

    internal bool? Permission(string command) =>
        database.Read("SELECT allowed FROM permissions WHERE command = $c", r => (bool?)r.GetBoolean(0), ("$c", command)).FirstOrDefault();

    internal void SetPermission(string command, bool allowed) => database.Execute(
        "INSERT INTO permissions (command, allowed) VALUES ($c, $a) ON CONFLICT (command) DO UPDATE SET allowed = $a", ("$c", command), ("$a", allowed));

    // ---- GitHub

    /// <summary>The branch the owner works on in a GitHub project, if they chose one.</summary>
    public string? GitHubBranch(string fullName) =>
        database.Read("SELECT branch FROM github_branches WHERE full_name = $n", r => r.GetString(0), ("$n", fullName)).FirstOrDefault();

    public void SetGitHubBranch(string fullName, string branch) => database.Execute(
        "INSERT INTO github_branches (full_name, branch) VALUES ($n, $b) ON CONFLICT (full_name) DO UPDATE SET branch = $b", ("$n", fullName), ("$b", branch));

    // ---- Search

    /// <summary>Finds words in project names, features and events.</summary>
    public IReadOnlyList<SearchHit> Search(string words)
    {
        words = words.Trim();
        if (words.Length == 0) return [];
        var pattern = "%" + words.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
        return database.Read(
            """
            SELECT id, 'Name', name FROM projects WHERE name LIKE $w ESCAPE '\'
            UNION ALL SELECT project_id, 'Feature', text FROM features WHERE text LIKE $w ESCAPE '\'
            UNION ALL SELECT * FROM (SELECT project_id, kind, text FROM events WHERE text LIKE $w ESCAPE '\' ORDER BY id DESC LIMIT 50)
            LIMIT 100
            """,
            r => new SearchHit(Text(r, 0), r.GetString(1), r.GetString(2)), ("$w", pattern));
    }

    // ---- Moving a project

    /// <summary>Writes what DevHub remembers into the project folder, so that a backup or export carries it.</summary>
    internal void SaveTo(string projectId, string folder)
    {
        var saved = new Saved(FileSchema, Features(projectId), Tasks(projectId, 500), Evidence(projectId, 500), Events(projectId, limit: 500));
        SafeFiles.WriteAllTextAtomic(Path.Combine(folder, FileName), JsonSerializer.Serialize(saved, Json));
    }

    /// <summary>Reads it back for a project that is new on this PC. Ignores a file from a newer DevHub or a damaged one.</summary>
    internal void LoadFrom(string projectId, string folder)
    {
        Saved? saved;
        try { saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(Path.Combine(folder, FileName)), Json); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return; }
        if (saved is not { Schema: FileSchema, Features: not null, Tasks: not null, Evidence: not null, Events: not null }) return;

        // New ids, because the same project may have been imported before.
        var ids = saved.Tasks.Select(t => t.Id).Distinct().ToDictionary(id => id, _ => NewId());
        var runs = saved.Tasks.Select(t => t.Run).Distinct().ToDictionary(run => run, _ => NewId());
        var tasks = saved.Tasks.Where(t => t.DependsOn.All(ids.ContainsKey)).DistinctBy(t => t.Id).GroupBy(t => t.Run).Reverse().SelectMany(run => run.Select((t, i) =>
            InsertTask(projectId, t with { Id = ids[t.Id], Run = runs[t.Run], DependsOn = t.DependsOn.Select(d => ids[d]).ToList() }, i)));
        database.Together(
            new[] { "features", "tasks", "evidence", "events" }.Select(table => ($"DELETE FROM {table} WHERE project_id = $p", new (string, object?)[] { ("$p", projectId) }))
            .Concat(saved.Features.DistinctBy(f => f.Number).Select(f => (
                "INSERT OR REPLACE INTO features (project_id, number, text, status, updated_at) VALUES ($p, $n, $text, $s, $at)",
                new (string, object?)[] { ("$p", projectId), ("$n", f.Number), ("$text", f.Text), ("$s", f.Status.ToString()), ("$at", f.UpdatedAt.ToUnixTimeMilliseconds()) })))
            .Concat(tasks)
            .Concat(saved.Evidence.Reverse().Select(e => (InsertEvidence, new (string, object?)[]
                { ("$p", projectId), ("$f", e.Feature), ("$what", e.What), ("$passed", e.Passed), ("$details", e.Details), ("$at", e.At.ToUnixTimeMilliseconds()) })))
            .Concat(saved.Events.Reverse().Select(e => (InsertEvent, new (string, object?)[]
                { ("$p", projectId), ("$at", e.At.ToUnixTimeMilliseconds()), ("$level", e.Level.ToString()), ("$kind", e.Kind), ("$text", e.Text) }))));
        Changed?.Invoke();
    }

    public static string NewId() => Guid.NewGuid().ToString("N");
    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private static DateTimeOffset Time(SqliteDataReader r, int i) => DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(i));
    private static DateTimeOffset? OptionalTime(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : Time(r, i);
    private static string? Text(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
}
