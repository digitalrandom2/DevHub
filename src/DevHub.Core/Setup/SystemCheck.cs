using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DevHub.Core;

public enum FactState { Good, Missing, Optional, Unknown }

/// <summary>One thing DevHub looked for on this PC, and what it really found.</summary>
/// <param name="Next">What the owner can do about it, if anything.</param>
public sealed record SystemFact(string Id, string Name, FactState State, string Found, string? Next = null, string? Link = null);

/// <summary>Looks at this PC. It only reads: it installs and changes nothing.</summary>
public sealed class SystemCheck(IAiEngine ai, IReviewEngine codex, IReviewEngine claude, AppToolchain tools, CommandService commands, ICredentialStore passwords, string projectsFolder)
{
    private const long SpaceWanted = 5L * 1024 * 1024 * 1024;

    public async Task<IReadOnlyList<SystemFact>> RunAsync(IProgress<string>? progress, CancellationToken cancel)
    {
        progress?.Report("Looking at this PC");
        var facts = new List<SystemFact> { Windows(), Processor(), Memory(), Graphics(), Disk(), Passwords() };
        progress?.Report("Looking for the app builder");
        facts.Add(await TryAsync("sdk", "App builder (.NET 10 SDK)", FactState.Missing, "Installed", () => tools.EnsureReadyAsync(cancel), cancel));
        progress?.Report("Looking for Magnitude");
        facts.Add(await MagnitudeAsync(cancel));
        progress?.Report("Looking for Git");
        facts.Add(await GitAsync(cancel));
        progress?.Report("Looking for Node.js");
        facts.Add(await TryAsync("node", "Node.js (only for Electron apps)", FactState.Optional, "Installed", () => ElectronApp.FindAsync(commands, cancel), cancel));
        progress?.Report("Looking for Codex");
        facts.Add(await CodexAsync(cancel));
        progress?.Report("Looking for Claude Code");
        facts.Add(await ClaudeAsync(cancel));
        return facts;
    }

    public async Task<SystemFact> MagnitudeAsync(CancellationToken cancel)
    {
        var model = "a model";
        var fact = await TryAsync("magnitude", "Free AI (Magnitude)", FactState.Missing, "", async () =>
        {
            if (ai is LocalAiEngine local) model = await local.FindModelAsync(cancel, again: true);
        }, cancel);
        return fact.State == FactState.Good ? fact with { Found = $"Running, with {model}" } : fact;
    }

    public Task<SystemFact> CodexAsync(CancellationToken cancel) =>
        TryAsync("codex", "Codex", FactState.Optional, "Signed in with your ChatGPT account", () => codex.EnsureReadyAsync(cancel), cancel);

    public Task<SystemFact> ClaudeAsync(CancellationToken cancel) =>
        TryAsync("claude", "Claude Code", FactState.Optional, "Signed in with your Claude account", () => claude.EnsureReadyAsync(cancel), cancel);

    private static async Task<SystemFact> TryAsync(string id, string name, FactState otherwise, string good, Func<Task> check, CancellationToken cancel)
    {
        try
        {
            await check();
            return new SystemFact(id, name, FactState.Good, good);
        }
        catch (DevHubException e)
        {
            cancel.ThrowIfCancellationRequested();
            return new SystemFact(id, name, otherwise, e.Message, e.NextStep, e.Link);
        }
    }

    private async Task<SystemFact> GitAsync(CancellationToken cancel)
    {
        const string name = "Git (only for GitHub backup)";
        try
        {
            var folder = Path.GetTempPath();
            var (exit, output) = await commands.RunAsync(new(CommandService.CheckGit, GitHubAccount.Git, ["--version"], folder, folder), cancel);
            if (exit == 0) return new SystemFact("git", name, FactState.Good, output.Trim());
        }
        catch (Exception e) when (e is Win32Exception or TimeoutException) { }
        return new SystemFact("git", name, FactState.Optional, "Not found", "Install Git for Windows to back up to GitHub. It is free.", "https://git-scm.com/download/win");
    }

    /// <summary>Saves, reads and deletes a made-up value, to know that Windows' password store works.</summary>
    private SystemFact Passwords()
    {
        const string name = "Safe place for passwords", probe = "check";
        if (!passwords.IsAvailable) return new SystemFact("passwords", name, FactState.Unknown, "Only available on Windows");
        try
        {
            var value = ProjectMemory.NewId();
            passwords.Write(probe, value);
            var works = passwords.Read(probe) == value;
            passwords.Delete(probe);
            if (works) return new SystemFact("passwords", name, FactState.Good, "Windows Credential Manager");
        }
        catch (DevHubException) { }
        return new SystemFact("passwords", name, FactState.Missing, "Windows Credential Manager doesn't answer", "Restart the PC, then check again.");
    }

    private static SystemFact Windows()
    {
        var good = OperatingSystem.IsWindowsVersionAtLeast(10) && RuntimeInformation.OSArchitecture == Architecture.X64;
        return new SystemFact("windows", "Windows", good ? FactState.Good : FactState.Missing, $"{RuntimeInformation.OSDescription}, {RuntimeInformation.OSArchitecture}",
            good ? null : "DevHub needs 64-bit Windows 10 or 11.");
    }

    private static SystemFact Processor()
    {
        var name = OperatingSystem.IsWindows()
            ? Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", null) as string
            : null;
        return new SystemFact("cpu", "Processor", name is null ? FactState.Unknown : FactState.Good, $"{name?.Trim() ?? "Name unknown"}, {Environment.ProcessorCount} threads");
    }

    private static SystemFact Memory()
    {
        var size = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        return new SystemFact("memory", "Memory", size > 0 ? FactState.Good : FactState.Unknown, size > 0 ? $"{Gigabytes(size)} GB" : "Unknown");
    }

    private static SystemFact Graphics()
    {
        var found = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            using var cards = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            foreach (var key in cards?.GetSubKeyNames().Where(n => n.All(char.IsAsciiDigit)) ?? [])
            {
                using var card = cards!.OpenSubKey(key);
                if (card?.GetValue("DriverDesc") is not string name) continue;
                found.Add(card.GetValue("HardwareInformation.qwMemorySize") is long memory and > 0 ? $"{name}, {Gigabytes(memory)} GB" : $"{name}, memory unknown");
            }
        }
        return new SystemFact("gpu", "Graphics card", found.Count > 0 ? FactState.Good : FactState.Unknown, found.Count > 0 ? string.Join("; ", found.Distinct()) : "Unknown");
    }

    private SystemFact Disk()
    {
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(projectsFolder))!);
            var enough = drive.AvailableFreeSpace >= SpaceWanted;
            return new SystemFact("disk", "Free disk space", enough ? FactState.Good : FactState.Missing,
                $"{Gigabytes(drive.AvailableFreeSpace)} GB free on {drive.Name}", enough ? null : "Free at least 5 GB on this disk.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new SystemFact("disk", "Free disk space", FactState.Unknown, "Unknown");
        }
    }

    private static long Gigabytes(long bytes) => (long)Math.Round(bytes / 1024.0 / 1024 / 1024);
}
