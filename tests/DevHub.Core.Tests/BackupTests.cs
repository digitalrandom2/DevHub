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

    [Fact]
    public async Task GitHub_apps_are_listed_and_looked_at_without_changing_anything()
    {
        const string repository = """{"name":"shop","full_name":"sam/shop","private":true,"archived":false,"default_branch":"main","pushed_at":"2026-12-01T09:00:00Z","language":"C#","description":null}""";
        static string Commit(string date, string text) => $$$"""[{"commit":{"committer":{"date":"{{{date}}}"},"message":"{{{text}}}\n\nmore"}}]""";
        var github = new FakeGitHub(r => r.RequestUri!.PathAndQuery switch
        {
            "/user" => (HttpStatusCode.OK, """{"login":"sam"}"""),
            var p when p.StartsWith("/user/repos?") && p.EndsWith("&page=1") => (HttpStatusCode.OK, $"[{repository},{repository.Replace("shop", "DevHub-Backup")}]"),
            var p when p.StartsWith("/repos/sam/shop/branches?") => (HttpStatusCode.OK, """[{"name":"main"},{"name":"fix/a&b"}]"""),
            "/repos/sam/shop/commits?per_page=1&sha=main" => (HttpStatusCode.OK, Commit("2026-11-01T09:00:00Z", "First")),
            "/repos/sam/shop/commits?per_page=1&sha=fix%2Fa%26b" => (HttpStatusCode.OK, Commit("2026-12-01T09:00:00Z", "Second")),
            "/repos/sam/shop/languages" => (HttpStatusCode.OK, """{"XAML":10,"C#":90}"""),
            var p when p.StartsWith("/repos/sam/shop/pulls?state=open") => (HttpStatusCode.OK, "[{}]"),
            "/repos/sam/shop/compare/main...fix%2Fa%26b?per_page=1" => (HttpStatusCode.OK, """{"ahead_by":3,"behind_by":1}"""),
            "/repos/sam/shop/actions/runs?per_page=1&branch=fix%2Fa%26b" => (HttpStatusCode.OK, """{"workflow_runs":[{"name":"Build","status":"completed","conclusion":"success","created_at":"2026-12-01T09:05:00Z"}]}"""),
            _ => (HttpStatusCode.NotFound, "{}"),
        });
        var account = new GitHubAccount(github, SignIn);
        var app = Assert.Single(await account.ListAsync(default));
        Assert.Equal(("sam/shop", true, "main"), (app.FullName, app.Private, app.DefaultBranch));
        var details = await account.DetailsAsync(app, default);
        Assert.Equal(["fix/a&b", "main"], details.Branches.Select(b => b.Name));
        Assert.Equal(("Second", 1, null), (details.Branches[0].LastChange, details.OpenPullRequests, details.Release));
        Assert.Equal(["C#", "XAML"], details.Languages);
        var state = await account.BranchAsync(app, "fix/a&b", default);
        Assert.Equal((3, 1, "success"), (state.Ahead, state.Behind, state.LastRun!.Result));
        Assert.Null((await account.BranchAsync(app, "main", default)).LastRun);
        Assert.All(github.Requests, r => Assert.StartsWith("GET ", r));
    }

    [Fact]
    public async Task A_pull_request_is_opened_once()
    {
        var open = false;
        var github = new FakeGitHub(r => r.RequestUri!.PathAndQuery == "/user" ? (HttpStatusCode.OK, """{"login":"sam"}""")
            : r.Method == HttpMethod.Post ? (HttpStatusCode.Created, """{"html_url":"https://github.com/sam/shop/pull/7"}""")
            : (HttpStatusCode.OK, open ? """[{"html_url":"https://github.com/sam/shop/pull/7"}]""" : "[]"));
        var account = new GitHubAccount(github, SignIn);
        Assert.EndsWith("/7", await account.ProposeAsync("sam/shop", "devhub/1", "main", "Title", "Text", default));
        Assert.Equal("""POST /repos/sam/shop/pulls {"title":"Title","head":"devhub/1","base":"main","body":"Text"}""", github.Requests[^1]);
        open = true;
        Assert.EndsWith("/7", await account.ProposeAsync("sam/shop", "devhub/1", "main", "Title", "Text", default));
        Assert.Single(github.Requests, r => r.StartsWith("POST", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("", "", true, "")]
    [InlineData("\"state\":\"closed\"", "", false, "")]
    [InlineData("\"merged\":true", "", true, "")]
    [InlineData("\"sha\":\"other\"", "", null, "different on GitHub")]
    [InlineData("\"mergeable\":false", "", null, "no longer fits")]
    [InlineData("\"mergeable\":null", "", null, "still looking")]
    [InlineData("\"mergeable_state\":\"unstable\"", "", null, "did not pass")]
    [InlineData("", """{"status":"completed","conclusion":"failure"}""", null, "did not pass")]
    [InlineData("", """{"status":"in_progress","conclusion":null}""", null, "still testing")]
    [InlineData("", """{"status":"completed","conclusion":"success"}""", true, "")]
    public async Task Only_a_change_that_is_as_it_was_sent_and_passed_its_tests_is_merged(string different, string check, bool? merged, string problem)
    {
        var pull = """{"state":"open","merged":false,"mergeable":true,"mergeable_state":"clean","head":{"sha":"abc","ref":"devhub/1"},"base":{"ref":"main"}}""";
        if (different.Length > 0)
        {
            var name = different.Split(':')[0];
            pull = System.Text.RegularExpressions.Regex.Replace(pull, name + ":(\"[^\"]*\"|true|false)", different);
        }
        var github = new FakeGitHub(r => r.RequestUri!.AbsolutePath switch
        {
            "/repos/sam/shop/pulls/7" => (HttpStatusCode.OK, pull),
            "/repos/sam/shop/commits/abc/check-runs" => (HttpStatusCode.OK, $$"""{"check_runs":[{{check}}]}"""),
            "/repos/sam/shop/pulls/7/merge" => (HttpStatusCode.OK, """{"merged":true}"""),
            _ => (HttpStatusCode.NotFound, "{}"),
        });
        var account = new GitHubAccount(github, SignIn) { MergeWait = TimeSpan.Zero };
        var change = new SentChange("Title", "https://github.com/sam/shop/pull/7", "devhub/1", "main", "abc");
        if (merged is { } result) Assert.Equal(result, await account.MergeAsync("sam/shop", change, default));
        else Assert.Contains(problem, (await Assert.ThrowsAsync<DevHubException>(() => account.MergeAsync("sam/shop", change, default))).Message);
        var sent = github.Requests.Where(r => !r.StartsWith("GET", StringComparison.Ordinal)).ToList();
        if (merged == true && !different.Contains("merged")) Assert.Equal("""PUT /repos/sam/shop/pulls/7/merge {"sha":"abc","merge_method":"merge"}""", Assert.Single(sent));
        else Assert.Empty(sent);
    }

    [Fact]
    public async Task Too_many_requests_are_not_mistaken_for_an_empty_app()
    {
        var github = new FakeGitHub(_ => (HttpStatusCode.TooManyRequests, "{}"));
        var app = new GitHubProject("sam/shop", "shop", true, false, "main", default, null, null);
        Assert.Contains("slow down", (await Assert.ThrowsAsync<DevHubException>(() => new GitHubAccount(github, SignIn).DetailsAsync(app, default))).Message);
    }
}
