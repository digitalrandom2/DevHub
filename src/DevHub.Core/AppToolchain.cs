using System.Diagnostics;
using System.Text;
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
    private static readonly TimeSpan BuildLimit = TimeSpan.FromMinutes(5);

    /// <summary>How long a finished app's checks, or its first opening, may take.</summary>
    public TimeSpan RunLimit { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>Explains what to install when apps can't be built on this PC.</summary>
    public async Task EnsureReadyAsync(CancellationToken cancel)
    {
        var (exit, output) = (-1, "");
        try { (exit, output) = await RunAsync(DotNet, ["--list-sdks"], Path.GetTempPath(), RunLimit, null, cancel); }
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
            var (_, output) = await RunAsync(DotNet, [program], folder, RunLimit, null, cancel);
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
            var (exit, output) = await RunAsync(ProgramIn(folder), [], folder, RunLimit,
                new() { ["DEVHUB_OPEN_ONCE"] = "1", ["DEVHUB_DATA"] = data }, cancel);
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
        var start = new ProcessStartInfo(ProgramIn(folder)) { UseShellExecute = false, WorkingDirectory = folder };
        start.Environment["DEVHUB_DATA"] = dataFolder;
        return Process.Start(start)!;
    }

    public static bool IsBuilt(string folder) => File.Exists(ProgramIn(folder));

    private static string ProgramIn(string folder) => Path.Combine(folder, "App", "bin", "Debug", "net10.0-windows", "MyApp.exe");

    private static string DotNet
    {
        get
        {
            var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");
            return OperatingSystem.IsWindows() && File.Exists(installed) ? installed : "dotnet";
        }
    }

    private static async Task<StepResult> BuildAsync(string folder, string project, CancellationToken cancel)
    {
        try
        {
            // No background build processes: they would keep files in use after the build.
            var (exit, output) = await RunAsync(DotNet,
                ["build", project, "-nologo", "-v:q", "-nodeReuse:false", "-p:UseSharedCompilation=false", "-clp:NoSummary"],
                folder, BuildLimit, null, cancel);
            return new StepResult(exit == 0, exit == 0 ? "" : Errors(output, folder));
        }
        catch (TimeoutException)
        {
            return new StepResult(false, "The build took too long.");
        }
    }

    private static string Errors(string output, string folder)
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

    /// <summary>Runs a program and stops it, and everything it started, on a time limit or when the owner presses Stop.</summary>
    private static async Task<(int Exit, string Output)> RunAsync(
        string program, IEnumerable<string> arguments, string folder, TimeSpan limit, Dictionary<string, string>? environment, CancellationToken cancel)
    {
        var start = new ProcessStartInfo(program)
        {
            WorkingDirectory = folder,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";
        start.Environment["DOTNET_NOLOGO"] = "1";
        foreach (var (key, value) in environment ?? []) start.Environment[key] = value;

        using var process = Process.Start(start)!;
        using var group = new ProcessGroup(process);
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timer.CancelAfter(limit);
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timer.Token);
            var errors = process.StandardError.ReadToEndAsync(timer.Token);
            await process.WaitForExitAsync(timer.Token);
            return (process.ExitCode, await output + await errors);
        }
        catch (OperationCanceledException)
        {
            group.End();
            process.WaitForExit(2000);
            cancel.ThrowIfCancellationRequested();
            throw new TimeoutException();
        }
    }
}
