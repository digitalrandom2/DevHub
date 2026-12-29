using System.Net;
using System.Text;

namespace DevHub.Core.Tests;

public sealed class BackupTests : IDisposable
{
    private readonly TempFolder _temp = new();
    public void Dispose() => _temp.Dispose();

    /// <summary>A PC with its own DevHub. All PCs share one backup.</summary>
    private (ProjectLibrary Library, Backup Backup) Pc(string name)
    {
        var library = new ProjectLibrary(Path.Combine(_temp.Path, name, "settings"), Path.Combine(_temp.Path, name, "projects"));
        var settings = new Settings(Path.Combine(_temp.Path, name, "settings", "settings.json"));
        return (library, new Backup(library, settings, new FolderAccount(Path.Combine(_temp.Path, "github"))));
    }

    private static void Keep(ProjectHistory history, string text, string version)
    {
        history.StartDraft();
        File.WriteAllText(Path.Combine(history.DraftFolder, "a.txt"), text);
        history.KeepDraft(version);
    }

    [Fact]
    public async Task Everything_comes_back_on_a_new_PC()
    {
        var (library, backup) = Pc("old");
        var shop = library.Create("ហាងកាហ្វេ");
        var history = library.Open(shop);
        Keep(history, "one", "First");
        Keep(history, "two", "Second");
        File.WriteAllText(Path.Combine(history.DataFolder, "sales.json"), "[5000]");
        history.StartDraft();
        File.WriteAllText(Path.Combine(history.DraftFolder, "a.txt"), "unfinished");
        library.SetArchived(library.Create("Old idea"), true);

        Assert.Null(backup.LastBackup);
        var sent = await backup.BackUpAsync(null, default);
        Assert.Equal((2, 0), (sent.Done, sent.Problems.Count));
        Assert.NotNull(backup.LastBackup);

        var (newLibrary, newBackup) = Pc("new");
        var received = await newBackup.BringBackAsync(null, default);
        Assert.Equal((2, 0), (received.Done, received.Problems.Count));

        Assert.NotNull(newLibrary.All().Single(p => p.Name == "Old idea").ArchivedAt);
        var copy = newLibrary.All().Single(p => p.Id == shop.Id);
        Assert.Equal(("ហាងកាហ្វេ", "ហាងកាហ្វេ"), (copy.Name, Path.GetFileName(copy.Folder)));
        var restored = newLibrary.Open(copy);
        Assert.Equal(["Second", "First", "Empty project"], restored.Versions().Select(v => v.Name));
        Assert.Equal("two", File.ReadAllText(Path.Combine(restored.AppFolder, "a.txt")));
        Assert.Equal("unfinished", File.ReadAllText(Path.Combine(restored.DraftFolder, "a.txt")));
        Assert.Equal("[5000]", File.ReadAllText(Path.Combine(restored.DataFolder, "sales.json")));

        // Work goes on from there, and a second restore adds nothing.
        restored.DiscardDraft();
        Keep(restored, "three", "Third");
        Assert.Equal(2, (await newBackup.BackUpAsync(null, default)).Done);
        Assert.Equal(0, (await newBackup.BringBackAsync(null, default)).Done);
    }

    [Fact]
    public async Task A_project_changed_on_two_PCs_is_never_overwritten()
    {
        var (library, backup) = Pc("old");
        var project = library.Create("Shop");
        library.Create("Other");
        await backup.BackUpAsync(null, default);
        var (newLibrary, newBackup) = Pc("new");
        await newBackup.BringBackAsync(null, default);
        Keep(newLibrary.Open(newLibrary.All().Single(p => p.Id == project.Id)), "new", "From the new PC");
        await newBackup.BackUpAsync(null, default);

        Keep(library.Open(project), "old", "From the old PC");
        var before = backup.LastBackup;
        var report = await backup.BackUpAsync(null, default);
        Assert.Equal(1, report.Done);
        Assert.Contains("Shop: This project was also changed on another PC", Assert.Single(report.Problems));
        Assert.Equal(before, backup.LastBackup);

        var (thirdLibrary, thirdBackup) = Pc("third");
        await thirdBackup.BringBackAsync(null, default);
        Assert.Contains(thirdLibrary.Open(thirdLibrary.All().Single(p => p.Id == project.Id)).Versions(), v => v.Name == "From the new PC");
    }

    [Fact]
    public async Task An_account_without_a_backup_is_explained() =>
        Assert.Contains("no DevHub backup", (await Assert.ThrowsAsync<DevHubException>(() => Pc("new").Backup.BringBackAsync(null, default))).Message);

    /// <summary>Stands in for GitHub's web service.</summary>
    private sealed class FakeGitHub(Func<HttpRequestMessage, (HttpStatusCode, string)> answer) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        public string? Scopes { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            Requests.Add($"{request.Method} {request.RequestUri!.AbsolutePath} {(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancel))}".Trim());
            var (status, body) = answer(request);
            var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            if (Scopes is not null) response.Headers.Add("X-OAuth-Scopes", Scopes);
            return response;
        }
    }

    private static Task<string> SignIn(string action, string input, CancellationToken cancel) => Task.FromResult("username=sam\npassword=secret\n");

    [Fact]
    public async Task A_missing_repository_is_made_private_and_the_token_is_never_shown()
    {
        var github = new FakeGitHub(r => r.RequestUri!.AbsolutePath == "/user" ? (HttpStatusCode.OK, """{"login":"sam"}""")
            : r.Method == HttpMethod.Get ? (HttpStatusCode.NotFound, "{}") : (HttpStatusCode.Created, """{"private":true}"""));
        var account = new GitHubAccount(github, SignIn);
        Assert.Null(await account.FindAsync(create: false, default));
        var place = await account.FindAsync(create: true, default);
        Assert.Equal("https://github.com/sam/DevHub-Backup.git", place!.Url);
        Assert.Contains("\"private\":true", github.Requests[^1]);
        Assert.DoesNotContain("secret", place.ToString());
    }

    [Fact]
    public async Task A_public_repository_is_refused()
    {
        var github = new FakeGitHub(r => (HttpStatusCode.OK, """{"login":"sam","private":false}"""));
        Assert.Contains("Nothing was sent", (await Assert.ThrowsAsync<DevHubException>(() => new GitHubAccount(github, SignIn).FindAsync(true, default))).Message);
    }

    /// <summary>Records what was asked of the sign-in program, and gives the next prepared token each time.</summary>
    private static async Task<List<string>> SignInWith(FakeGitHub github, params string[] tokens)
    {
        var actions = new List<string>();
        var next = new Queue<string>(tokens);
        Assert.NotNull(await new GitHubAccount(github, (action, _, _) =>
        {
            actions.Add(action);
            return Task.FromResult(action is "saved" or "fill" && next.Dequeue() is { Length: > 0 } token ? $"password={token}\n" : "");
        }).FindAsync(false, default));
        return actions;
    }

    private static FakeGitHub Accepts(string token, string? scopes = null) => new(r =>
        r.Headers.Authorization!.Parameter == token ? (HttpStatusCode.OK, """{"login":"sam","private":true}""") : (HttpStatusCode.Unauthorized, "{}")) { Scopes = scopes };

    [Fact]
    public async Task A_sign_in_that_Git_already_has_is_used_without_asking_or_changing_it() =>
        Assert.Equal(["saved"], await SignInWith(Accepts("mine", "gist, read:org, repo"), "mine"));

    [Fact]
    public async Task A_missing_or_old_sign_in_is_asked_for()
    {
        Assert.Equal(["saved", "fill", "approve"], await SignInWith(Accepts("new"), "", "new"));
        Assert.Equal(["saved", "fill", "approve"], await SignInWith(Accepts("new"), "old", "new"));
        Assert.Equal(["saved", "fill", "reject", "fill", "approve"], await SignInWith(Accepts("new"), "old", "old", "new"));
    }

    [Fact]
    public async Task A_sign_in_without_private_repositories_is_not_mistaken_for_a_missing_backup() =>
        Assert.Contains("private repositories", (await Assert.ThrowsAnyAsync<DevHubException>(
            () => SignInWith(Accepts("weak", "gist"), "weak", "weak", "weak"))).Message);
}
