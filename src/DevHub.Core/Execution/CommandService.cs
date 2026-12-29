using System.Diagnostics;

namespace DevHub.Core;

/// <param name="Id">The name used in permissions and logs.</param>
/// <param name="Why">Shown to the owner in Settings.</param>
/// <param name="Limit">The longest it may run.</param>
/// <param name="Accepts">Decides whether these arguments are the ones this command was made for.</param>
public sealed record AllowedCommand(string Id, string Why, TimeSpan Limit, Func<IReadOnlyList<string>, bool> Accepts);

/// <param name="Folder">Where it runs. It must be inside <paramref name="Root"/>, with no links on the way.</param>
public sealed record CommandRequest(
    AllowedCommand Command, string Program, IReadOnlyList<string> Arguments, string Folder, string Root,
    string? ProjectId = null, IReadOnlyDictionary<string, string?>? Environment = null, TimeSpan? Limit = null);

/// <summary>
/// The only place where DevHub runs a program for a project. There is no shell and no free text: each command is one
/// of a fixed list, with known arguments, a folder it can't leave and a time limit. Every run is logged.
/// It is not a sandbox: a built app still has the owner's normal Windows permissions.
/// </summary>
public sealed class CommandService(ProjectMemory? memory = null)
{
    internal static readonly string[] BuildOptions =
        ["-nologo", "-v:q", "-nodeReuse:false", "-p:UseSharedCompilation=false", "-clp:NoSummary"];

    public static readonly AllowedCommand CheckBuilder = new("sdk-check", "Look for Microsoft's app builder",
        TimeSpan.FromMinutes(1), a => a is ["--list-sdks"]);

    public static readonly AllowedCommand Build = new("build", "Turn a project's code into an app",
        TimeSpan.FromMinutes(5), a => a is ["build", "App/App.csproj" or "Checks/Checks.csproj", ..] && a.Skip(2).All(BuildOptions.Contains));

    public static readonly AllowedCommand RunChecks = new("checks", "Run a project's checks",
        TimeSpan.FromMinutes(1), a => a is [var program] && program.EndsWith("Checks.dll", StringComparison.Ordinal));

    public static readonly AllowedCommand OpenApp = new("open", "Open an app that DevHub built",
        TimeSpan.FromMinutes(1), a => a.Count == 0);

    public static readonly AllowedCommand CheckGit = new("git-check", "Look for Git",
        TimeSpan.FromSeconds(30), a => a is ["--version"]);

    /// <summary>The project that is open, for the log.</summary>
    public string? CurrentProject { get; set; }

    public static readonly IReadOnlyList<AllowedCommand> All = [CheckBuilder, Build, RunChecks, OpenApp, CheckGit];

    public IReadOnlyList<ToolPermission> Permissions() =>
        All.Select(c => new ToolPermission(c.Id, c.Why, memory?.Permission(c.Id) ?? true)).ToList();

    public void SetPermission(string command, bool allowed)
    {
        if (All.All(c => c.Id != command)) throw new ArgumentException("There is no such command.", nameof(command));
        memory?.SetPermission(command, allowed);
        memory?.Log(EventLevel.Info, "Permission", $"{command} was turned {(allowed ? "on" : "off")}");
    }

    /// <summary>Checks the request, then runs it. Stopping ends the program and everything it started.</summary>
    /// <exception cref="TimeoutException">It ran longer than its limit.</exception>
    public async Task<(int Exit, string Output)> RunAsync(CommandRequest request, CancellationToken cancel)
    {
        Validate(request);
        var line = $"{request.Command.Id}: {Path.GetFileName(request.Program)} {string.Join(' ', request.Arguments)}".TrimEnd();
        var watch = Stopwatch.StartNew();
        try
        {
            var (exit, output) = await Programs.RunAsync(
                request.Program, request.Arguments, request.Folder, request.Limit ?? request.Command.Limit, request.Environment, cancel);
            Log(exit == 0 ? EventLevel.Info : EventLevel.Warning, $"ended with {exit}{(exit == 0 ? "" : "\n" + output.Trim())}");
            return (exit, output);
        }
        catch (TimeoutException)
        {
            Log(EventLevel.Warning, "stopped, because it took too long");
            throw;
        }
        catch (OperationCanceledException)
        {
            Log(EventLevel.Info, "stopped by you");
            throw;
        }

        void Log(EventLevel level, string result) =>
            memory?.Log(level, "Command", $"{line}\n{watch.Elapsed.TotalSeconds:0.0} s, {result}", request.ProjectId ?? CurrentProject);
    }

    /// <summary>Checks a command that DevHub starts and leaves open, such as the owner's app.</summary>
    internal void Approve(CommandRequest request)
    {
        Validate(request);
        memory?.Log(EventLevel.Info, "Command", $"{request.Command.Id}: {Path.GetFileName(request.Program)} was opened", request.ProjectId ?? CurrentProject);
    }

    private void Validate(CommandRequest request)
    {
        if (!All.Contains(request.Command)) throw Refused(request, "it is not on DevHub's list");
        if (memory?.Permission(request.Command.Id) == false)
        {
            throw new DevHubException($"\"{request.Command.Why}\" is turned off.", "Turn it on in Settings, then try again.");
        }
        if (request.Arguments.Any(a => a.Any(char.IsControl)) || !request.Command.Accepts(request.Arguments))
            throw Refused(request, "its arguments are not the expected ones");
        if (request.Limit > request.Command.Limit) throw Refused(request, "its time limit is too long");
        if (!SafeFiles.IsInside(request.Folder, request.Root)) throw Refused(request, "its folder is outside the project");
        // A program that is a full path must be the project's own. Others, such as Git, are found by DevHub itself.
        if (request.Command == OpenApp && !SafeFiles.IsInside(request.Program, request.Root)) throw Refused(request, "the app is outside the project");
        if (request.Command == RunChecks && !SafeFiles.IsInside(request.Arguments[0], request.Root)) throw Refused(request, "the checks are outside the project");
    }

    private DevHubException Refused(CommandRequest request, string reason)
    {
        memory?.Log(EventLevel.Error, "Command", $"{request.Command.Id} was refused, because {reason}.", request.ProjectId ?? CurrentProject);
        return new DevHubException($"DevHub refused to run a command, because {reason}.", "Nothing was run. Open Activity to see the details.");
    }
}
