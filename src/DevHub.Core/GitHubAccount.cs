using System.ComponentModel;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace DevHub.Core;

/// <summary>
/// The owner's GitHub account, reached through the sign-in that comes with Git for Windows. That program opens the
/// browser and keeps the sign-in in Windows' own password store. DevHub never writes it to a file.
/// </summary>
public sealed class GitHubAccount : IBackupAccount
{
    public const string RepositoryName = "DevHub-Backup";
    private static readonly TimeSpan SignInLimit = TimeSpan.FromMinutes(5);

    private readonly HttpClient _http;
    private readonly Func<string, string, CancellationToken, Task<string>> _signIn;

    public GitHubAccount() : this(new HttpClientHandler { AllowAutoRedirect = false }, CredentialAsync) { }

    /// <param name="signIn">Runs one action of Git's credential program ("fill", "approve" or "reject") and returns its answer.</param>
    internal GitHubAccount(HttpMessageHandler handler, Func<string, string, CancellationToken, Task<string>> signIn)
    {
        _http = new HttpClient(handler) { BaseAddress = new Uri("https://api.github.com/"), Timeout = TimeSpan.FromSeconds(30) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("DevHub");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        _signIn = signIn;
    }

    public async Task<BackupPlace?> FindAsync(bool create, CancellationToken cancel)
    {
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                var credential = await _signIn("fill", "protocol=https\nhost=github.com\n\n", cancel);
                var token = Value(credential, "password")
                    ?? throw new DevHubException("The GitHub sign-in didn't finish.", "Try again, and sign in when your browser opens.");

                using var user = await SendAsync(HttpMethod.Get, "user", token, null, cancel);
                if (user.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
                {
                    // An old sign-in that no longer works. Forget it and ask once more.
                    await _signIn("reject", credential, cancel);
                    continue;
                }
                var login = (await ReadAsync(user, cancel)).GetProperty("login").GetString()!;
                await _signIn("approve", credential, cancel);
                return await FindRepositoryAsync(login, token, create, cancel);
            }
        }
        catch (Exception e) when (e is HttpRequestException || (e is OperationCanceledException && !cancel.IsCancellationRequested))
        {
            throw new DevHubException("DevHub can't reach GitHub.", "Check your internet connection, then try again.", inner: e);
        }
    }

    private async Task<BackupPlace?> FindRepositoryAsync(string login, string token, bool create, CancellationToken cancel)
    {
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
            : throw new DevHubException(
                $"GitHub refused the request ({(int)response.StatusCode}).",
                "Check on github.com that your account can create private repositories, then try again.");

    private static string? Value(string credential, string key) =>
        credential.Split('\n').Select(line => line.TrimEnd('\r').Split('=', 2)).FirstOrDefault(p => p.Length == 2 && p[0] == key)?[1];

    private static async Task<string> CredentialAsync(string action, string input, CancellationToken cancel)
    {
        try
        {
            var (exit, output) = await Programs.RunAsync(Git, ["-c", "credential.helper=", "-c", "credential.helper=manager", "credential", action],
                Path.GetTempPath(), SignInLimit, new Dictionary<string, string?> { ["GIT_TERMINAL_PROMPT"] = "0" }, cancel, input, keepChildren: true);
            // Only the parts that Git understands, without any messages the program wrote.
            string[] keys = ["protocol", "host", "username", "password"];
            return exit == 0
                ? string.Concat(keys.Select(key => Value(output, key) is { } value ? $"{key}={value}\n" : "")) + "\n"
                : "";
        }
        catch (TimeoutException)
        {
            return "";
        }
        catch (Win32Exception e)
        {
            throw new DevHubException("This PC is missing Git for Windows, which DevHub uses to sign in to GitHub. It is free.",
                "Click Open page, install Git with its normal choices, then try again.", inner: e, link: "https://git-scm.com/download/win");
        }
    }

    private static string Git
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
