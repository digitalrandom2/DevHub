using System.Diagnostics;
using System.Text.RegularExpressions;

namespace DevHub.Core;

/// <param name="Passed">True when the step worked.</param>
/// <param name="Problems">What to tell the AI when it did not.</param>
public sealed record StepResult(bool Passed, string Problems);

/// <summary>The outcome of one check. <paramref name="Promise"/> is the number shown in the plan.</summary>
public sealed record CheckResult(int Promise, string Name, bool Passed, string Problem);

/// <summary>Builds and runs the apps that DevHub makes, using the .NET SDK on this PC. The AI never runs commands.</summary>
public partial class AppToolchain
{
    private static readonly CommandService Unlogged = new();

    /// <summary>Every program runs through this, which checks and logs it.</summary>
    public CommandService Commands { get; init; } = Unlogged;

    /// <summary>How long a finished app's checks, or its first opening, may take.</summary>
    public TimeSpan RunLimit { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>Explains what to install when apps can't be built on this PC.</summary>
    public async Task EnsureReadyAsync(CancellationToken cancel)
    {
        var (exit, output) = (-1, "");
        try { (exit, output) = await RunAsync(CommandService.CheckBuilder, DotNet, ["--list-sdks"], Path.GetTempPath(), DotNetSettings, RunLimit, cancel); }
        catch (System.ComponentModel.Win32Exception) { }
        if (exit != 0 || !output.Split('\n').Any(line => line.StartsWith("10.", StringComparison.Ordinal)))
        {
            throw new DevHubException(
                "This PC is missing Microsoft's free app builder, the .NET 10 SDK.",
                "Click Open page, download the SDK for Windows x64, install it, then try again.",
                link: "https://dotnet.microsoft.com/download/dotnet/10.0");
        }
    }

    /// <summary>Builds the logic and the checks, then runs the checks.</summary>
    public async Task<(StepResult Build, IReadOnlyList<CheckResult> Checks)> CheckAsync(string folder, CancellationToken cancel)
    {
        var build = await BuildAsync(folder, "Checks/Checks.csproj", cancel);
        if (!build.Passed) return (build, []);

        var program = Path.Combine(folder, "Checks", "bin", "Debug", "net10.0", "Checks.dll");
        try
        {
            var (_, output) = await RunAsync(CommandService.RunChecks, DotNet, [program], folder, DotNetSettings, RunLimit, cancel);
            var results = new List<CheckResult>();
            foreach (var line in output.Split('\n'))
            {
                var parts = line.TrimEnd('\r').Split('|', 4);
                if (parts is ["PASS" or "FAIL", var number, var name, var problem] && int.TryParse(number, out var promise))
                    results.Add(new CheckResult(promise, name, parts[0] == "PASS", problem));
            }
            return (results.Count > 0 ? build : new StepResult(false, "The checks stopped before any result:\n" + Shorten(output)), results);
        }
        catch (TimeoutException)
        {
            return (new StepResult(false, "The checks never finished. Look for a loop that does not end."), []);
        }
    }

    public Task<StepResult> BuildAppAsync(string folder, CancellationToken cancel) => BuildAsync(folder, "App/App.csproj", cancel);

    /// <summary>Opens the app once, with no saved data, to confirm that its window appears without an error.</summary>
    public virtual async Task<StepResult> OpenOnceAsync(string folder, CancellationToken cancel)
    {
        var data = Directory.CreateTempSubdirectory("devhub-open-").FullName;
        try
        {
            var (exit, output) = await RunAsync(CommandService.OpenApp, ProgramIn(folder), [], folder,
                new Dictionary<string, string?> { ["DEVHUB_OPEN_ONCE"] = "1", ["DEVHUB_DATA"] = data }, RunLimit, cancel);
            return new StepResult(exit == 0, exit == 0 ? "" : "The window did not open:\n" + Shorten(output));
        }
        catch (TimeoutException)
        {
            return new StepResult(false, "The window never finished opening.");
        }
        finally
        {
            SafeFiles.DeleteFolder(data);
        }
    }

    /// <summary>Opens the app for the owner.</summary>
    public virtual Process Open(string folder, string dataFolder)
    {
        Commands.Approve(new(CommandService.OpenApp, ProgramIn(folder), [], folder, folder));
        var start = new ProcessStartInfo(ProgramIn(folder)) { UseShellExecute = false, WorkingDirectory = folder };
        start.Environment["DEVHUB_DATA"] = dataFolder;
        return Process.Start(start)!;
    }

    private Task<(int Exit, string Output)> RunAsync(AllowedCommand command, string program, IReadOnlyList<string> arguments, string folder,
        IReadOnlyDictionary<string, string?> environment, TimeSpan? limit, CancellationToken cancel) =>
        Commands.RunAsync(new(command, program, arguments, folder, folder, Environment: environment, Limit: limit), cancel);

    public static bool IsBuilt(string folder) => File.Exists(ProgramIn(folder));

    private static string ProgramIn(string folder) => Path.Combine(folder, "App", "bin", "Debug", "net10.0-windows", "MyApp.exe");

    internal static readonly Dictionary<string, string?> DotNetSettings = new()
    {
        ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
        ["DOTNET_CLI_UI_LANGUAGE"] = "en",
        ["DOTNET_NOLOGO"] = "1",
    };

    internal static string DotNet
    {
        get
        {
            var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");
            return OperatingSystem.IsWindows() && File.Exists(installed) ? installed : "dotnet";
        }
    }

    private async Task<StepResult> BuildAsync(string folder, string project, CancellationToken cancel)
    {
        try
        {
            // No background build processes: they would keep files in use after the build.
            var (exit, output) = await RunAsync(CommandService.Build, DotNet, ["build", project, .. CommandService.BuildOptions], folder, DotNetSettings, null, cancel);
            return new StepResult(exit == 0, exit == 0 ? "" : Errors(output, folder));
        }
        catch (TimeoutException)
        {
            return new StepResult(false, "The build took too long.");
        }
    }

    internal static string Errors(string output, string folder)
    {
        var errors = output.Split('\n')
            .Where(line => line.Contains(": error ", StringComparison.Ordinal))
            .Select(line => ProjectSuffix().Replace(line.Trim(), "").Replace(folder + Path.DirectorySeparatorChar, "").Replace('\\', '/'))
            .Distinct()
            .Take(15)
            .ToList();
        return errors.Count > 0 ? string.Join('\n', errors) : Shorten(output);
    }

    [GeneratedRegex(@"\s*\[[^\]]*proj\]$")]
    private static partial Regex ProjectSuffix();

    private static string Shorten(string text) => text.Length <= 2000 ? text.Trim() : text[..2000].Trim();
}
