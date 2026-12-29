using LibGit2Sharp;

namespace DevHub.Core.Tests;

public sealed class GitHubCodeTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly FolderRepository _github;
    private readonly ProjectLibrary _library;
    private static readonly GitHubProject App = new("sam/shop", "shop", true, false, "main", default, "C#", null);

    public GitHubCodeTests()
    {
        _github = new FolderRepository(Path.Combine(_temp.Path, "github"));
        _library = Library("pc");
    }

    public void Dispose() => _temp.Dispose();

    private ProjectLibrary Library(string pc) => new(Path.Combine(_temp.Path, pc, "settings"), Path.Combine(_temp.Path, pc, "projects"));

    private string[] Changes(Project project) => GitHubCode.Changes(GitHubCode.FolderOf(project)).Select(c => c.Name).ToArray();

    private string Head() { using var repo = new Repository(_github.Place.Url); return repo.Branches["new-look"].Tip.Sha; }

    [Fact]
    public void An_app_comes_in_with_its_own_history_and_gets_newer_code()
    {
        var before = Head();
        var project = _library.BringIn(App, "new-look", _github.Place, default);
        Assert.True(project is { Name: "shop", Real: true, Imported: false });
        Assert.Equal(["New look", "First"], Changes(project));
        Assert.Equal(new GitHubLink("sam/shop", "new-look"), Assert.Single(Library("pc").All()).GitHub);
        Assert.Equal(before, Head());

        Assert.Equal(0, _library.GetNewest(project, _github.Place, default));
        _github.Commit("Window.cs", "3", "Fix");
        Assert.Equal(1, _library.GetNewest(project, _github.Place, default));
        Assert.Equal("3", File.ReadAllText(Path.Combine(GitHubCode.FolderOf(project), "Window.cs")));

        Assert.Contains("already in DevHub", Assert.Throws<DevHubException>(() => _library.BringIn(App, "main", _github.Place, default)).Message);
    }

    [Fact]
    public void Changes_that_are_only_on_this_PC_are_never_replaced()
    {
        var project = _library.BringIn(App, "new-look", _github.Place, default);
        var file = Path.Combine(GitHubCode.FolderOf(project), "Window.cs");
        File.WriteAllText(file, "mine");
        _github.Commit("Window.cs", "3", "Fix");
        Assert.Contains("changed on this PC", Assert.Throws<DevHubException>(() => _library.GetNewest(project, _github.Place, default)).Message);
        Assert.Equal("mine", File.ReadAllText(file));

        using (var repo = new Repository(GitHubCode.FolderOf(project)))
        {
            Commands.Stage(repo, "Window.cs");
            var who = new Signature("Sam", "sam@localhost", DateTimeOffset.Now);
            repo.Commit("Mine", who, who);
        }
        Assert.Contains("not on GitHub", Assert.Throws<DevHubException>(() => _library.GetNewest(project, _github.Place, default)).Message);
        Assert.Equal("mine", File.ReadAllText(file));
    }

    [Fact]
    public void A_branch_that_is_gone_leaves_nothing_behind()
    {
        Assert.Throws<DevHubException>(() => _library.BringIn(App, "gone", _github.Place, default));
        Assert.Empty(_library.All());
        Assert.Empty(Directory.GetFileSystemEntries(_library.ProjectsFolder));
    }

    [Fact]
    public async Task The_backup_keeps_the_link_and_a_new_PC_gets_the_code_from_GitHub()
    {
        _library.BringIn(App, "new-look", _github.Place, default);
        var account = new FolderAccount(Path.Combine(_temp.Path, "backup"));
        await new Backup(_library, new Settings(Path.Combine(_temp.Path, "a.json")), account).BackUpAsync(null, default);
        var other = Library("new");
        await new Backup(other, new Settings(Path.Combine(_temp.Path, "b.json")), account).BringBackAsync(null, default);
        var project = Assert.Single(other.All());
        Assert.Equal("new-look", project.GitHub!.Branch);
        Assert.Empty(Changes(project));
        Assert.Equal(2, other.GetNewest(project, _github.Place, default));
        Assert.Equal(["New look", "First"], Changes(project));
    }
}
