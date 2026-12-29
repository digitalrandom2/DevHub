using LibGit2Sharp;

namespace DevHub.Core.Tests;

/// <summary>Changes a small made-up GitHub app with prepared answers, the real .NET SDK and a folder in place of GitHub.</summary>
public sealed class GitHubAppChangeTests : IDisposable
{
    private const string BreaksTest = """
        EDIT: Shop/Stock.cs
        <<<<<<< FIND
        a + b
        =======
        a - b
        >>>>>>> REPLACE
        """;
    private const string Repair = """
        EDIT: Shop/Stock.cs
        <<<<<<< FIND
        a - b
        =======
        checked(a + b)
        >>>>>>> REPLACE
        SUMMARY: Fixed.
        """;

    private readonly TempFolder _temp = new();
    private readonly FolderRepository _github;
    private readonly ProjectLibrary _library;
    private readonly GitHubAppWork _work;
    private readonly Project _project;
    private readonly FolderProjects _account;

    public GitHubAppChangeTests()
    {
        _github = new FolderRepository(Path.Combine(_temp.Path, "github"));
        _github.AddShop();
        _account = new FolderProjects(_github);
        _library = new(Path.Combine(_temp.Path, "settings"), Path.Combine(_temp.Path, "projects"));
        _work = new GitHubAppWork(new AppToolchain { Commands = new CommandService(_library.Memory) }, _library.Memory);
        _project = _library.BringIn(new("sam/shop", "shop", true, false, "main", default, "C#", null), "new-look", _github.Place, default);
    }

    public void Dispose() => _temp.Dispose();

    private sealed class FolderProjects(FolderRepository code) : IGitHubProjects
    {
        public List<string> Proposed { get; } = [];
        public bool Offline { get; set; }
        public Task<IReadOnlyList<GitHubProject>> ListAsync(CancellationToken cancel) => throw new NotSupportedException();
        public Task<GitHubDetails> DetailsAsync(GitHubProject project, CancellationToken cancel) => throw new NotSupportedException();
        public Task<GitHubBranchState> BranchAsync(GitHubProject project, string branch, CancellationToken cancel) => throw new NotSupportedException();
        public Task<BackupPlace> PlaceAsync(string fullName, CancellationToken cancel) => Task.FromResult(code.Place);
        public Task<string> ProposeAsync(string fullName, string branch, string into, string title, string text, CancellationToken cancel)
        {
            if (Offline) throw new DevHubException("DevHub can't reach GitHub.", "Try again.");
            Proposed.Add($"{branch}|{into}|{title}|{text}");
            return Task.FromResult("https://github.com/sam/shop/pull/1");
        }
        public bool Closed { get; set; }
        public Task<bool> MergeAsync(string fullName, SentChange change, CancellationToken cancel)
        {
            if (Offline) throw new DevHubException("DevHub can't reach GitHub.", "Try again.");
            if (!Closed) code.Merge(change);
            return Task.FromResult(!Closed);
        }
    }

    private GitHubAppChange Changes(ScriptedAi ai) => new(_work, ai, _account, _library.Memory);

    private string RepoFile(string path) => File.ReadAllText(Path.Combine(GitHubCode.FolderOf(_project), path));

    [Fact]
    public async Task A_change_is_built_tested_and_sent_to_a_branch_of_its_own()
    {
        var before = RepoFile("Shop/Stock.cs");
        var ai = new ScriptedAi(ShopChange.Good);
        var changes = Changes(ai);
        var change = await changes.MakeAsync(_project, "Refuse very large numbers", null, default);
        Assert.Equal(["Shop/Names.cs", "Shop/Stock.cs"], change.Files);
        Assert.Equal((2, 0), (change.Tests!.Passed, change.Tests.Failed));
        Assert.Equal("Very large numbers are refused.", change.Summary);
        Assert.Equal("Shop.exe", GitHubAppChange.Waiting(_project)!.Program);
        Assert.Contains("Shop/Stock.cs", Assert.Single(ai.Requests));
        // Nothing has changed in the app itself, here or on GitHub.
        Assert.Equal(before, RepoFile("Shop/Stock.cs"));
        using var github = new Repository(_github.Place.Url);
        Assert.Equal(["main", "new-look"], github.Branches.Select(b => b.FriendlyName));
        var tip = github.Branches["new-look"].Tip.Sha;
        await Assert.ThrowsAsync<DevHubException>(() => changes.MakeAsync(_project, "Something else", null, default));

        // A pull request that fails can be tried again, without a second copy of the change.
        _account.Offline = true;
        await Assert.ThrowsAsync<DevHubException>(() => changes.SendAsync(_project, null, default));
        Assert.NotNull(GitHubAppChange.Waiting(_project));
        _account.Offline = false;
        Assert.Equal("https://github.com/sam/shop/pull/1", await changes.SendAsync(_project, null, default));
        Assert.StartsWith($"{change.Branch}|new-look|Refuse very large numbers|", Assert.Single(_account.Proposed));
        Assert.Equal(tip, github.Branches["new-look"].Tip.Sha);
        var sent = github.Branches[change.Branch].Tip;
        Assert.Equal(tip, Assert.Single(sent.Parents).Sha);
        Assert.Contains("checked(a + b)", ((Blob)sent["Shop/Stock.cs"].Target).GetContentText());
        Assert.Equal(2, github.Diff.Compare<TreeChanges>(github.Branches["new-look"].Tip.Tree, sent.Tree).Count);
        Assert.Null(GitHubAppChange.Waiting(_project));
        Assert.Equal(before, RepoFile("Shop/Stock.cs"));
        Assert.Equal(0, _library.GetNewest(_project, _github.Place, default));

        // It waits until it is merged, also when merging fails at first.
        GitHubAppChange.ForgetMerged(_project);
        var waiting = Assert.Single(GitHubAppChange.Sent(_project));
        Assert.Equal((sent.Sha, change.Branch, "new-look"), (waiting.Version, waiting.Branch, waiting.Into));
        _account.Offline = true;
        await Assert.ThrowsAsync<DevHubException>(() => changes.MergeAsync(_project, waiting, null, default));
        Assert.Single(GitHubAppChange.Sent(_project));
        _account.Offline = false;
        Assert.True(await changes.MergeAsync(_project, waiting, null, default));
        Assert.Empty(GitHubAppChange.Sent(_project));
        Assert.Equal(1, _library.GetNewest(_project, _github.Place, default));
        Assert.Contains("checked(a + b)", RepoFile("Shop/Stock.cs"));
    }

    [Fact]
    public async Task A_change_that_was_merged_or_closed_on_GitHub_itself_no_longer_waits()
    {
        var changes = Changes(new ScriptedAi(ShopChange.Good));
        await changes.MakeAsync(_project, "Refuse very large numbers", null, default);
        await changes.SendAsync(_project, null, default);
        var sent = Assert.Single(GitHubAppChange.Sent(_project));
        _account.Closed = true;
        Assert.False(await changes.MergeAsync(_project, sent, null, default));
        Assert.Empty(GitHubAppChange.Sent(_project));

        File.WriteAllText(Path.Combine(_project.Folder, "sent.json"), System.Text.Json.JsonSerializer.Serialize(new[] { sent }));
        _github.Merge(sent);
        _library.GetNewest(_project, _github.Place, default);
        GitHubAppChange.ForgetMerged(_project);
        Assert.Empty(GitHubAppChange.Sent(_project));
    }

    [Fact]
    public async Task A_failed_test_goes_back_to_the_AI_and_giving_up_changes_nothing()
    {
        var ai = new ScriptedAi(BreaksTest, Repair);
        var changes = Changes(ai);
        var change = await changes.MakeAsync(_project, "Refuse very large numbers", null, default);
        Assert.Equal(0, change.Tests!.Failed);
        Assert.Contains("StockTests.Adds", ai.Requests[1]);
        changes.Discard(_project);
        Assert.Null(GitHubAppChange.Waiting(_project));

        changes = Changes(new ScriptedAi("I can't do that.", BreaksTest, "Sorry.", "Sorry."));
        Assert.Contains("didn't work", (await Assert.ThrowsAsync<DevHubException>(() => changes.MakeAsync(_project, "Refuse numbers", null, default))).Message);
        Assert.Null(GitHubAppChange.Waiting(_project));
        Assert.Equal(TaskState.Failed, _library.Memory.Tasks(_project.Id)[0].State);
        Assert.Empty(_account.Proposed);
    }

    [Fact]
    public void Edits_must_match_exactly_one_place_and_stay_inside_the_app()
    {
        var folder = Path.Combine(_temp.Path, "edit");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "a.cs");
        File.WriteAllText(file, "one\r\ntwo\r\ntwo\r\n");
        File.WriteAllText(Path.Combine(folder, "run.bat"), "one");
        string? Apply(string path, string find, string word = "EDIT") =>
            CodeEdits.Read($"{word}: {path}\n<<<<<<< FIND\n{find}\n=======\nnew\n>>>>>>> REPLACE").Apply(folder, ["a.cs", "run.bat"], out _);
        Assert.Contains("more than once", Apply("a.cs", "two"));
        Assert.Contains("is not in", Apply("a.cs", "three"));
        Assert.Contains("not seen", Apply("b.cs", "one"));
        Assert.Contains("may not change", Apply("run.bat", "one"));
        foreach (var bad in new[] { "../b.cs", "/b.cs", "C:/b.cs", ".github/b.json", "bin/b.cs", "b.exe", "b.ps1", ".env" })
            Assert.Contains("may not create", Apply(bad, "", "NEW"));
        Assert.Equal("one\r\ntwo\r\ntwo\r\n", File.ReadAllText(file));
        Assert.Null(Apply("a.cs", "one\ntwo"));
        Assert.Equal("new\r\ntwo\r\n", File.ReadAllText(file));
        Assert.Throws<FormatException>(() => CodeEdits.Read("EDIT: a.cs\n<<<<<<< FIND\ntwo\n======="));
    }

    [Fact]
    public async Task In_a_large_app_the_AI_reads_only_the_files_it_chooses()
    {
        _github.Commit("Shop/Big.cs", $"// {new string('x', 130_000)}", "Big");
        _github.Commit("Shop/appsettings.json", "{}", "Settings");
        _github.Commit(".env", "KEY=secret", "Key");
        _library.GetNewest(_project, _github.Place, default);
        var ai = new ScriptedAi("- Shop/Stock.cs\nnot/there.cs", "NEED: Shop/Program.cs", ShopChange.Good);
        await Changes(ai).MakeAsync(_project, "Refuse very large numbers", null, default);
        Assert.DoesNotContain(".env", ai.Requests[0]);
        Assert.DoesNotContain("===== Shop/Program.cs", ai.Requests[1]);
        Assert.Contains("===== Shop/Program.cs", ai.Requests[2]);
        Assert.All(ai.Requests, r => Assert.True(r.Length < 100_000));
    }
}
