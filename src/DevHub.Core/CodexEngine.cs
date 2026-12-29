using System.ComponentModel;
using Microsoft.Win32;

namespace DevHub.Core;

/// <summary>An AI that reviews finished apps. Unlike the free AI, it may work over the internet, so the owner turns it on.</summary>
public interface IReviewEngine : IAiEngine
{
    /// <summary>Explains what is missing when it can't be used.</summary>
    Task EnsureReadyAsync(CancellationToken cancel);
}

/// <summary>
/// OpenAI's own Codex program, which comes with the ChatGPT app, using the owner's existing sign-in and plan.
/// DevHub never sees the sign-in. Files travel inside the question, so Codex needs no access to the PC.
/// </summary>
/// <param name="program">Where Codex is. Found automatically when left out.</param>
public sealed class CodexEngine(string? program = null) : IReviewEngine
{
    private static readonly TimeSpan AnswerLimit = TimeSpan.FromMinutes(15);

    // With one of these set, Codex could bill by use instead of using the owner's plan.
    private static readonly Dictionary<string, string?> NoKeys = new() { ["OPENAI_API_KEY"] = null, ["CODEX_API_KEY"] = null };

    public async Task EnsureReadyAsync(CancellationToken cancel)
    {
        var (exit, output) = await RunAsync(["login", "status"], Path.GetTempPath(), TimeSpan.FromSeconds(30), null, cancel);
        if (exit != 0 || !output.Contains("ChatGPT", StringComparison.OrdinalIgnoreCase))
        {
            throw new DevHubException(
                "Codex isn't signed in with a ChatGPT account.",
                "Open the ChatGPT app, sign in, then try again.");
        }
    }

    public async Task<string> AskAsync(string instructions, string request, IProgress<int>? progress, CancellationToken cancel)
    {
        // Checked each time, so that a sign-in with an API key is never billed by use.
        await EnsureReadyAsync(cancel);

        var folder = Directory.CreateTempSubdirectory("devhub-codex-").FullName;
        try
        {
            var answer = Path.Combine(folder, "answer.txt");
            var (exit, output) = await RunAsync(
                ["exec", "--sandbox", "read-only", "--skip-git-repo-check", "--ephemeral", "--ignore-user-config", "--no-subagents",
                    "-C", folder, "-o", answer, "-"],
                folder, AnswerLimit, $"{instructions}\n\nEverything you need is below. Do not run commands or read files.\n\n{request}", cancel);
            var text = exit == 0 && File.Exists(answer) ? await File.ReadAllTextAsync(answer, cancel) : "";
            if (!string.IsNullOrWhiteSpace(text)) return text;

            output = output.Trim();
            throw output.Contains("usage limit", StringComparison.OrdinalIgnoreCase)
                ? new DevHubException("Codex has reached the limit of your ChatGPT plan.", "Wait until the limit resets, or turn Codex off. DevHub never buys more.")
                : new DevHubException($"Codex didn't answer. {output[^Math.Min(output.Length, 300)..]}".TrimEnd(), "Check your internet connection, then try again.");
        }
        finally
        {
            SafeFiles.DeleteFolder(folder);
        }
    }

    private async Task<(int Exit, string Output)> RunAsync(string[] arguments, string folder, TimeSpan limit, string? input, CancellationToken cancel)
    {
        try
        {
            var codex = program ?? Find();
            if (codex is not null) return await Programs.RunAsync(codex, arguments, folder, limit, NoKeys, cancel, input);
        }
        catch (Win32Exception)
        {
            // It was there, but Windows couldn't start it.
        }
        catch (TimeoutException e)
        {
            throw new DevHubException("Codex took too long.", "Try again later.", inner: e);
        }
        throw new DevHubException("DevHub can't find Codex on this PC.", "Install the ChatGPT app from the Microsoft Store and sign in, then try again.");
    }

    /// <summary>Looks each time, because the path changes when the ChatGPT app updates.</summary>
    private static string? Find()
    {
        if (!OperatingSystem.IsWindows()) return null;

        // The installed ChatGPT app.
        using var packages = Registry.CurrentUser.OpenSubKey(
            @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
        foreach (var name in packages?.GetSubKeyNames().Where(n => n.StartsWith("OpenAI.Codex_", StringComparison.Ordinal)).OrderDescending() ?? Enumerable.Empty<string>())
        {
            using var package = packages!.OpenSubKey(name);
            if (package?.GetValue("PackageRootFolder") is string root)
            {
                var installed = Path.Combine(root, "app", "resources", "codex.exe");
                if (File.Exists(installed)) return installed;
            }
        }

        // The copy that the app keeps for the user.
        var copies = new DirectoryInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenAI", "Codex", "bin"));
        return copies.Exists
            ? copies.EnumerateFiles("codex.exe", SearchOption.AllDirectories).MaxBy(f => f.LastWriteTimeUtc)?.FullName
            : null;
    }
}
