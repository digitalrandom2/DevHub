using LibGit2Sharp;

namespace DevHub.Core.Tests;

/// <summary>Tests and builds a small made-up GitHub app with the real .NET SDK.</summary>
public sealed class GitHubAppWorkTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly FolderRepository _github;
    private readonly ProjectLibrary _library;
    private readonly GitHubAppWork _work;
    private readonly Project _project;

    public GitHubAppWorkTests()
    {
        _github = new FolderRepository(Path.Combine(_temp.Path, "github"));
        _github.AddShop();
        _library = new(Path.Combine(_temp.Path, "settings"), Path.Combine(_temp.Path, "projects"));
        _work = new GitHubAppWork(new AppToolchain { Commands = new CommandService(_library.Memory) }, _library.Memory);
        _project = _library.BringIn(new("sam/shop", "shop", true, false, "main", default, "C#", null), "new-look", _github.Place, default);
    }

    public void Dispose() => _temp.Dispose();

    private void Get(string file, string text)
    {
        _github.Commit(file, text, "Change");
        _library.GetNewest(_project, _github.Place, default);
    }

    private ProjectTask LastStep() => _library.Memory.Tasks(_project.Id)[0];

    [Fact]
    public async Task The_apps_own_tests_run_and_a_failure_is_shown_as_it_is()
    {
        var report = await _work.TestAsync(_project, null, default);
        Assert.Equal((2, 0, 1), (report.Passed, report.Failed, report.Skipped));
        Assert.Equal(["Later"], report.Reasons);
        Assert.Equal(TaskState.Done, LastStep().State);
        Assert.True(_library.Memory.Evidence(_project.Id)[0].Passed);

        Get("Shop/Stock.cs", "public static class Stock { public static int Add(int a, int b) => a - b; }");
        report = await _work.TestAsync(_project, null, default);
        Assert.Equal((1, 1), (report.Passed, report.Failed));
        Assert.Contains("Adds", Assert.Single(report.Problems));
        Assert.Equal(TaskState.Failed, LastStep().State);
        Assert.False(_library.Memory.Evidence(_project.Id)[0].Passed);

        // The app's own repository is untouched, so newer code can still come in.
        using var repo = new Repository(GitHubCode.FolderOf(_project));
        Assert.False(repo.RetrieveStatus().IsDirty);
    }

    [Fact]
    public async Task A_build_can_be_opened_and_a_broken_one_keeps_the_last_that_worked()
    {
        Assert.Null(GitHubAppWork.LastBuild(_project));
        var built = await _work.BuildAsync(_project, null, default);
        Assert.Equal("Shop.exe", built.Program);
        Assert.Equal(GitHubCode.Changes(GitHubCode.FolderOf(_project), 1)[0].Id, built.Version);
        Assert.Equal(built, GitHubAppWork.LastBuild(_project));
        Assert.EndsWith("Shop.exe", _library.Memory.Artifacts(_project.Id)[0].Path);

        Get("Shop/Stock.cs", "public static class Stock { oops }");
        var problem = await Assert.ThrowsAsync<DevHubException>(() => _work.BuildAsync(_project, null, default));
        Assert.Contains("Stock.cs", problem.Message);
        Assert.Equal(TaskState.Failed, LastStep().State);
        Assert.Equal(built, GitHubAppWork.LastBuild(_project));
        problem = await Assert.ThrowsAsync<DevHubException>(() => _work.TestAsync(_project, null, default));
        Assert.Contains("couldn't be started", problem.Message);
    }

    [Fact]
    public async Task Stopping_and_turned_off_commands_are_recorded()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _work.BuildAsync(_project, null, stop.Token));
        Assert.Equal(TaskState.Stopped, LastStep().State);

        new CommandService(_library.Memory).SetPermission("github-test", false);
        Assert.Contains("turned off", (await Assert.ThrowsAsync<DevHubException>(() => _work.TestAsync(_project, null, default))).Message);
    }

    [Fact]
    public void Only_a_project_file_of_the_app_can_be_named()
    {
        string[] options = CommandService.TestOptions;
        Assert.True(CommandService.TestGitHubApp.Accepts(["test", "Tests/My Shop.Tests.csproj", .. options]));
        foreach (var bad in new[] { "../Other.csproj", "a/../../Other.csproj", "/etc/Other.csproj", "C:/Other.csproj", @"..\Other.csproj", "-p:X=1.csproj", "@args.csproj", "Shop.sln" })
            Assert.False(CommandService.TestGitHubApp.Accepts(["test", bad, .. options]), bad);
        Assert.False(CommandService.TestGitHubApp.Accepts(["test", "Shop.csproj", .. options, "-p:PostBuildEvent=calc"]));
        Assert.False(CommandService.BuildGitHubApp.Accepts(["publish", "Shop.csproj", "-o", "../repo"]));
    }

    [Fact]
    public void The_app_and_its_tests_are_found_by_reading_the_project_files()
    {
        var folder = Path.Combine(_temp.Path, "look");
        void Add(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, path))!);
            File.WriteAllText(Path.Combine(folder, path), text);
        }
        Add("Readme.md", "");
        Assert.Equal((null, 0), (AppParts.Of(folder).App, AppParts.Of(folder).Tests.Count));
        Add("A/Tool.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType></PropertyGroup></Project>""");
        Add("Z/Window.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>WinExe</OutputType></PropertyGroup></Project>""");
        Add("Library/Library.csproj", """<Project Sdk="Microsoft.NET.Sdk" />""");
        Add("Broken/Broken.csproj", "not a project");
        Assert.Equal("Z/Window.csproj", AppParts.Of(folder).App);
        Assert.Empty(AppParts.Of(folder).Tests);
    }
}
