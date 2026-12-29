using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace DevHub.Core;

/// <summary>
/// The owner's GitHub account. Uses the sign-in that Git on this PC already has. If there is none, the program that
/// comes with Git for Windows asks for it and keeps it in Windows' own password store. DevHub never writes it to a file.
/// </summary>
public sealed partial class GitHubAccount : IBackupAccount
{
    public const string RepositoryName = "DevHub-Backup";
    private static readonly TimeSpan SignInLimit = TimeSpan.FromMinutes(5);

    private readonly HttpClient _http;
    private readonly Func<string, string, CancellationToken, Task<string>> _signIn;

    public GitHubAccount() : this(new HttpClientHandler { AllowAutoRedirect = false }, CredentialAsync) { }

    /// <param name="signIn">Runs one action of Git's credential program ("saved", "fill", "approve" or "reject") and returns its answer.</param>
    internal GitHubAccount(HttpMessageHandler handler, Func<string, string, CancellationToken, Task<string>> signIn)
    {
        _http = new HttpClient(handler) { BaseAddress = new Uri("https://api.github.com/"), Timeout = TimeSpan.FromSeconds(30) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("DevHub");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        _signIn = signIn;
    }

    public Task<BackupPlace?> FindAsync(bool create, CancellationToken cancel) => SignedInAsync(token => UseAsync(token, create, cancel), cancel);

    /// <summary>Does something with a sign-in that GitHub accepts, and asks for a new one if needed.</summary>
    private async Task<T> SignedInAsync<T>(Func<string, Task<T>> use, CancellationToken cancel)
    {
        try
        {
            // A sign-in that Git on this PC already uses needs no questions. It belongs to the owner's other
            // programs too, so it is never changed here.
            if (Value(await _signIn("saved", Host, cancel), "password") is { } saved)
            {
                try { return await use(saved); }
                catch (RefusedException) { } // It is old, or may not reach private repositories. Ask for a new one.
            }

            for (var attempt = 0; ; attempt++)
            {
                var credential = await _signIn("fill", Host, cancel);
                var token = Value(credential, "password")
                    ?? throw new DevHubException("The GitHub sign-in didn't finish.", "Try again, and follow the sign-in window.");
                try
                {
                    var result = await use(token);
                    await _signIn("approve", credential, cancel);
                    return result;
                }
                catch (RefusedException) when (attempt == 0)
                {
                    await _signIn("reject", credential, cancel);
                }
            }
        }
        catch (Exception e) when (e is HttpRequestException || (e is OperationCanceledException && !cancel.IsCancellationRequested))
        {
            throw new DevHubException("DevHub can't reach GitHub.", "Check your internet connection, then try again.", inner: e);
        }
    }

    private const string Host = "protocol=https\nhost=github.com\n\n";

    /// <summary>GitHub did not accept this sign-in for what DevHub needs.</summary>
    private sealed class RefusedException(string reason) : DevHubException(
        $"GitHub refused the request ({reason}).", "Check on github.com that your account can create private repositories, then try again.");

    private async Task<string> LoginAsync(string token, CancellationToken cancel)
    {
        using var user = await SendAsync(HttpMethod.Get, "user", token, null, cancel);
        var login = (await ReadAsync(user, cancel)).GetProperty("login").GetString()!;
        // Without this permission GitHub hides private repositories, and they would seem to be missing.
        if (user.Headers.TryGetValues("X-OAuth-Scopes", out var scopes)
            && !string.Join(',', scopes).Split(',', StringSplitOptions.TrimEntries).Contains("repo"))
            throw new RefusedException("the sign-in can't use private repositories");
        return login;
    }

    private async Task<BackupPlace?> UseAsync(string token, bool create, CancellationToken cancel)
    {
        var login = await LoginAsync(token, cancel);

        JsonElement repository;
        using (var found = await SendAsync(HttpMethod.Get, $"repos/{login}/{RepositoryName}", token, null, cancel))
        {
            if (found.StatusCode == HttpStatusCode.NotFound)
            {
                if (!create) return null;
                using var made = await SendAsync(HttpMethod.Post, "user/repos", token, new Dictionary<string, object>
                {
                    ["name"] = RepositoryName,
                    ["private"] = true,
                    ["auto_init"] = true,
                    ["description"] = "Private backup made by DevHub. Do not make it public: it holds what you typed into your apps.",
                }, cancel);
                repository = await ReadAsync(made, cancel);
            }
            else
            {
                repository = await ReadAsync(found, cancel);
            }
        }

        // The backup holds what the owner typed into their apps, so this is checked every time.
        if (!repository.GetProperty("private").GetBoolean())
        {
            throw new DevHubException(
                $"{RepositoryName} on GitHub is public, so anyone could read your backup. Nothing was sent.",
                "Click Open page, then make it private under Danger Zone.",
                link: $"https://github.com/{login}/{RepositoryName}/settings");
        }
        return new BackupPlace($"https://github.com/{login}/{RepositoryName}.git", $"{login}/{RepositoryName}", login, token);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string token, object? body, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await _http.SendAsync(request, cancel);
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response, CancellationToken cancel) =>
        response.IsSuccessStatusCode
            ? await response.Content.ReadFromJsonAsync<JsonElement>(cancel)
            : (int)response.StatusCode >= 500
                ? throw new DevHubException($"GitHub has a problem right now ({(int)response.StatusCode}).", "Try again later.")
                : throw new RefusedException($"{(int)response.StatusCode}");

    private static string? Value(string credential, string key) =>
        credential.Split('\n').Select(line => line.TrimEnd('\r').Split('=', 2)).FirstOrDefault(p => p.Length == 2 && p[0] == key)?[1];

    private static async Task<string> CredentialAsync(string action, string input, CancellationToken cancel)
    {
        var started = DateTime.Now;
        try
        {
            var (exit, output) = action == "saved"
                // Whatever this PC's Git is set up to use, such as GitHub's own command line program.
                ? await Programs.RunAsync(Git, ["credential", "fill"], Path.GetTempPath(), TimeSpan.FromSeconds(30),
                    new Dictionary<string, string?> { ["GIT_TERMINAL_PROMPT"] = "0", ["GCM_INTERACTIVE"] = "0", ["GIT_ASKPASS"] = "", ["SSH_ASKPASS"] = "" }, cancel, input)
                // Signing in with a code. The browser way froze on the owner's PC after GitHub had accepted it.
                : await Programs.RunAsync(Git, ["-c", "credential.helper=", "-c", "credential.helper=manager", "credential", action],
                    Path.GetTempPath(), SignInLimit, new Dictionary<string, string?> { ["GIT_TERMINAL_PROMPT"] = "0", ["GCM_GITHUB_AUTHMODES"] = "device" },
                    cancel, input, keepChildren: true);
            // Only the parts that Git understands, without any messages the program wrote.
            string[] keys = ["protocol", "host", "username", "password"];
            return exit == 0
                ? string.Concat(keys.Select(key => Value(output, key) is { } value ? $"{key}={value}\n" : "")) + "\n"
                : "";
        }
        catch (TimeoutException)
        {
            EndHelper(started);
            return "";
        }
        catch (OperationCanceledException)
        {
            EndHelper(started);
            throw;
        }
        catch (Win32Exception e)
        {
            throw new DevHubException("This PC is missing Git for Windows, which DevHub uses to sign in to GitHub. It is free.",
                "Click Open page, install Git with its normal choices, then try again.", inner: e, link: "https://git-scm.com/download/win");
        }
    }

    /// <summary>
    /// Ends the sign-in helper that DevHub started. Ending everything below it could also close the owner's browser.
    /// </summary>
    private static void EndHelper(DateTime started)
    {
        foreach (var helper in Process.GetProcessesByName("git-credential-manager"))
        {
            using (helper)
            {
                try { if (helper.StartTime >= started) helper.Kill(); }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException) { } // It has ended, or isn't the owner's.
            }
        }
    }

    internal static string Git
    {
        get
        {
            string[] places =
            [
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "cmd", "git.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Git", "cmd", "git.exe"),
            ];
            return Array.Find(places, File.Exists) ?? "git";
        }
    }
}
