using System.ComponentModel;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DevHub.Core;

/// <summary>
/// Anthropic's own Claude Code program, using the owner's existing sign-in and plan. DevHub never sees the sign-in, and the
/// owner signs in with Claude Code itself. Files travel inside the question, so Claude gets no tools and no access to the PC.
/// </summary>
/// <param name="program">Where Claude Code is. Found automatically when left out.</param>
public sealed partial class ClaudeEngine(string? program = null) : IReviewEngine
{
    private const string Setup = "https://code.claude.com/docs/en/setup";
    private static readonly TimeSpan AnswerLimit = TimeSpan.FromMinutes(15);

    // With one of these set, Claude Code could bill by use, or send the work to another company, instead of using the owner's plan.
    private static readonly Dictionary<string, string?> NoKeys = new[]
    {
        "ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN", "ANTHROPIC_BASE_URL", "CLAUDE_CODE_USE_BEDROCK", "CLAUDE_CODE_USE_VERTEX", "CLAUDE_CODE_USE_FOUNDRY",
    }.ToDictionary(name => name, _ => (string?)null);

    // No tools, no connected services, and none of the owner's own Claude Code settings, notes or add-ons.
    private static readonly string[] Ask =
    [
        "-p", "--output-format", "json", "--tools", "", "--strict-mcp-config", "--setting-sources", "", "--safe-mode", "--no-session-persistence",
        "--system-prompt", "You help DevHub, a Windows app that builds small apps for its owner. You have no tools. Everything you need is in the message. Answer exactly in the form it asks for.",
    ];

    public async Task EnsureReadyAsync(CancellationToken cancel)
    {
        var (_, output) = await RunAsync(["auth", "status"], Path.GetTempPath(), TimeSpan.FromSeconds(30), null, cancel);
        using var status = ReadJson(output);
        if (status?.RootElement is { } found && Text(found, "authMethod") is "claude.ai" or "oauth_token"
            && found.TryGetProperty("loggedIn", out var loggedIn) && loggedIn.ValueKind == JsonValueKind.True) return;
        throw new DevHubException(
            "Claude Code isn't signed in with your Claude account.",
            "Open PowerShell, type claude auth login, press Enter and sign in with the browser. Then try again.");
    }

    public async Task<string> AskAsync(string instructions, string request, IProgress<int>? progress, CancellationToken cancel)
    {
        // Checked each time, so that a sign-in with an API key is never billed by use.
        await EnsureReadyAsync(cancel);

        var folder = Directory.CreateTempSubdirectory("devhub-claude-").FullName;
        try
        {
            var (exit, output) = await RunAsync(Ask, folder, AnswerLimit, $"{instructions}\n\n{request}", cancel);
            using var answer = ReadJson(output);
            var text = answer is null ? null : Text(answer.RootElement, "result");
            var failed = exit != 0 || (answer is not null && answer.RootElement.TryGetProperty("is_error", out var error) && error.ValueKind == JsonValueKind.True);
            if (answer is not null && Text(answer.RootElement, "stop_reason") == "max_tokens") throw new AnswerTooLongException($"{text?.Length ?? 0} characters of answer");
            if (!failed && !string.IsNullOrWhiteSpace(text)) return text;

            text = (string.IsNullOrWhiteSpace(text) ? output : text).Trim();
            throw LimitReached().IsMatch(text)
                ? new DevHubException("Claude has reached the limit of your Claude plan.", "Wait until the limit resets, or choose Codex. DevHub never buys more.")
                : new DevHubException($"Claude didn't answer. {text[^Math.Min(text.Length, 300)..]}".TrimEnd(), "Check your internet connection and update Claude Code, then try again.");
        }
        finally
        {
            SafeFiles.DeleteFolder(folder);
        }
    }

    [GeneratedRegex(@"\b(usage|session|weekly|5-hour|Opus|Sonnet) limit|limit reached|hit your [\w -]*limit", RegexOptions.IgnoreCase)]
    private static partial Regex LimitReached();

    private static string? Text(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>Reads the first JSON object. Warnings may stand before or after it.</summary>
    private static JsonDocument? ReadJson(string output)
    {
        var start = output.IndexOf('{');
        if (start < 0) return null;
        try
        {
            var reader = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(output[start..]));
            return JsonDocument.TryParseValue(ref reader, out var json) ? json : null;
        }
        catch (JsonException) { return null; }
    }

    private async Task<(int Exit, string Output)> RunAsync(string[] arguments, string folder, TimeSpan limit, string? input, CancellationToken cancel)
    {
        try
        {
            var claude = program ?? Find();
            if (claude is not null) return await Programs.RunAsync(claude, arguments, folder, limit, NoKeys, cancel, input);
        }
        catch (Win32Exception)
        {
            // It was there, but Windows couldn't start it.
        }
        catch (TimeoutException e)
        {
            throw new DevHubException("Claude took too long.", "Try again later.", inner: e);
        }
        throw new DevHubException("DevHub can't find Claude Code on this PC.",
            "Open PowerShell, type irm https://claude.ai/install.ps1 | iex and press Enter. When it is done, open PowerShell again, type claude auth login and sign in.", link: Setup);
    }

    /// <summary>Looks where Anthropic's installer and WinGet put it, then in the folders that Windows searches.</summary>
    private static string? Find()
    {
        if (!OperatingSystem.IsWindows()) return null;
        static string In(Environment.SpecialFolder folder, params string[] path) => Path.Combine([Environment.GetFolderPath(folder), .. path]);
        return new[]
        {
            In(Environment.SpecialFolder.UserProfile, ".local", "bin", "claude.exe"),
            In(Environment.SpecialFolder.LocalApplicationData, "Microsoft", "WinGet", "Links", "claude.exe"),
        }
            .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).Where(Path.IsPathFullyQualified).Select(p => Path.Combine(p, "claude.exe")))
            .FirstOrDefault(File.Exists);
    }
}
