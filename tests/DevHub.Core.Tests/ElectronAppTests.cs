using LibGit2Sharp;

namespace DevHub.Core.Tests;

/// <summary>Tests, builds and changes a small made-up Electron app with the real Node.js. Only the last test downloads Electron itself.</summary>
public sealed class ElectronAppTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly FolderRepository _github;
    private readonly ProjectLibrary _library;
    private readonly GitHubAppWork _work;
    private readonly Project _project;

    public ElectronAppTests()
    {
        _github = new FolderRepository(Path.Combine(_temp.Path, "github"));
        Add("package.json", """
            {"name":"till","version":"1.0.0","private":true,"type":"module","main":"app/main.js",
             "scripts":{"test":"node --test \"tests/*.test.mjs\"","build:win":"node scripts/build.mjs"},
             "devDependencies":{"electron":"file:stand-in"}}
            """);
        Add("stand-in/package.json", """{"name":"electron","version":"1.0.0"}""");
        Add("package-lock.json", """
            {"name":"till","version":"1.0.0","lockfileVersion":3,"requires":true,"packages":{
             "":{"name":"till","version":"1.0.0","devDependencies":{"electron":"file:stand-in"}},
             "node_modules/electron":{"resolved":"stand-in","link":true},
             "stand-in":{"name":"electron","version":"1.0.0","dev":true}}}
            """);
        Add("app/main.js", "export const greeting = 'Good evening';\n");
        Add("shared/fields.js", "export const fields = ['name'];\n");
        Add("service/wrangler.toml", "name = \"till\"\n");
        Add("service/src/worker.js", "import { fields } from '../../shared/fields.js';\nexport default fields;\n");
        // The stand-in for a build puts the app's code next to a program, as a real one does.
        Add("scripts/build.mjs", """
            import { cpSync, mkdirSync, writeFileSync } from 'node:fs';
            const to = 'releases/Till-win-x64';
            mkdirSync(to + '/resources/app', { recursive: true }); cpSync('app', to + '/resources/app', { recursive: true }); writeFileSync(to + '/Till.exe', 'program');
            """);
        Add("tests/till.test.mjs", """
            import test from 'node:test'; import assert from 'node:assert/strict'; import { homedir } from 'node:os'; import { greeting } from '../app/main.js';
            test('Greets', () => assert.match(greeting, /^Good/));
            test('Has a home of its own', () => { assert.match(homedir(), /home$/); assert.equal(process.env.CLOUDFLARE_API_TOKEN, undefined); });
            test('Prints', { skip: 'Needs a printer' }, () => {});
            """);
        _library = new(Path.Combine(_temp.Path, "settings"), Path.Combine(_temp.Path, "my projects"));
        _work = new GitHubAppWork(new AppToolchain { Commands = new CommandService(_library.Memory) }, _library.Memory);
        _project = _library.BringIn(new("sam/till", "till", true, false, "main", default, "JavaScript", null), "new-look", _github.Place, default);
    }

    public void Dispose() => _temp.Dispose();

    private void Add(string file, string text) => _github.Commit(file, text, "Add " + file);

    private void Get(string file, string text)
    {
        Add(file, text);
        _library.GetNewest(_project, _github.Place, default);
    }

    [Fact]
    public async Task The_apps_own_tests_are_counted_and_run_away_from_the_owners_data()
    {
        var report = await _work.TestAsync(_project, null, default);
        Assert.Equal((2, 0, 1), (report.Passed, report.Failed, report.Skipped));
        Assert.Equal(["Needs a printer"], report.Reasons);

        Get("app/main.js", "export const greeting = 'Hello';\n");
        report = await _work.TestAsync(_project, null, default);
        Assert.Equal((1, 1), (report.Passed, report.Failed));
        Assert.StartsWith("Greets: ", Assert.Single(report.Problems));

        // A file that can't be read is a failure, never "nothing failed".
        Get("app/main.js", "export const greeting = ;\n");
        report = await _work.TestAsync(_project, null, default);
        Assert.True(report.Failed > 0);
        using var repo = new Repository(GitHubCode.FolderOf(_project));
        Assert.False(repo.RetrieveStatus().IsDirty);
        Assert.Equal("Electron", Inventory.Of(GitHubCode.FolderOf(_project)).Kind);
    }

    [Fact]
    public async Task The_app_is_built_and_a_failed_build_keeps_the_last_that_worked()
    {
        var built = await _work.BuildAsync(_project, null, default);
        Assert.Equal("Till.exe", built.Program);
        Assert.Equal(built, GitHubAppWork.LastBuild(_project));
        Assert.True(ElectronApp.IsBuilt(Path.Combine(_project.Folder, "build", "app")));

        Get("scripts/build.mjs", "throw new Error('No disk space');\n");
        var problem = await Assert.ThrowsAsync<DevHubException>(() => _work.BuildAsync(_project, null, default));
        Assert.Contains("No disk space", problem.Message);
        Assert.Equal(built, GitHubAppWork.LastBuild(_project));
    }

    [Fact]
    public async Task A_change_can_not_touch_the_commands_or_the_online_service()
    {
        static string Edit(string file, string find, string to) => $"EDIT: {file}\n<<<<<<< FIND\n{find}\n=======\n{to}\n>>>>>>> REPLACE\n";
        var ai = new ScriptedAi(
            Edit("shared/fields.js", "'name'", "'name', 'tip'"),
            Edit("app/main.js", "'Good evening'", "'Good evening"),
            Edit("app/main.js", "'Good evening", "'Good night'") + "SUMMARY: It says good night.");
        var change = await new GitHubAppChange(_work, ai, new NoGitHub(), _library.Memory).MakeAsync(_project, "Say good night", null, default);
        Assert.Equal(["app/main.js"], change.Files);
        Assert.Equal((2, 0), (change.Tests!.Passed, change.Tests.Failed));
        Assert.Contains("package.json, scripts/, service/, shared/fields.js", ai.Requests[0]);
        Assert.Contains("may not change shared/fields.js", ai.Requests[1]);
        Assert.Contains("SyntaxError", ai.Requests[2]);
        Assert.Contains("good night", File.ReadAllText(Path.Combine(_project.Folder, "change", "trial", "resources", "app", "main.js")), StringComparison.OrdinalIgnoreCase);

        foreach (var file in new[] { "package.json", "package-lock.json" }) Assert.False(SourceFiles.MayChange(file));
        var folder = GitHubCode.FolderOf(_project);
        foreach (var file in new[] { "scripts/build.mjs", "service/src/worker.js" })
            Assert.Contains("may not change", CodeEdits.Read(Edit(file, "from", "")).Apply(folder, [file], out _, ["scripts/", "service/"]));
        Assert.Contains("may not change", CodeEdits.Read("NEW: Scripts/new.mjs\n<<<<<<< FIND\n=======\n1\n>>>>>>> REPLACE").Apply(folder, [], out _, ["scripts/"]));
    }

    [Fact]
    public void Only_apps_that_DevHub_can_handle_are_offered()
    {
        var folder = Path.Combine(_temp.Path, "look");
        Directory.CreateDirectory(folder);
        AppParts Of(string json)
        {
            File.WriteAllText(Path.Combine(folder, "package.json"), json);
            return AppParts.Of(folder);
        }
        const string electron = "\"devDependencies\":{\"electron\":\"1\"}";
        Assert.Equal((null, false), (Of("{" + electron + ",\"scripts\":{\"build:win\":\"x\"}}").App, Of("not json").Electron));
        File.WriteAllText(Path.Combine(folder, "package-lock.json"), "{}");
        Assert.False(Of("""{"scripts":{"build:win":"x"}}""").Electron);
        Assert.Empty(Of("{" + electron + ",\"scripts\":{\"test\":\"jest\"}}").Tests);
        Assert.NotNull(Of("{" + electron + ",\"scripts\":{\"build:win\":\"x\"}}").App);
    }

    [Fact]
    public void Npm_runs_only_the_known_steps()
    {
        var npm = Path.Combine(_temp.Path, "npm-cli.js");
        Assert.True(CommandService.GetPackages.Accepts([npm, .. CommandService.PackageOptions]));
        Assert.False(CommandService.GetPackages.Accepts([npm, "install", "left-pad"]));
        Assert.False(CommandService.GetPackages.Accepts([]));
        Assert.False(CommandService.BuildElectronApp.Accepts([npm, "run", "deploy"]));
        Assert.False(CommandService.TestElectronApp.Accepts(["npm-cli.js", "test"]));
        Assert.False(CommandService.TestElectronApp.Accepts([npm, "test", "--", "x"]));
        Assert.False(CommandService.CheckScript.Accepts(["--check", "../a.js"]));
        Assert.False(CommandService.OpenApp.Accepts(["--load-extension=x"]));
        var outside = new CommandRequest(CommandService.OpenApp, Path.Combine(_temp.Path, "a.exe"), [CommandService.PracticeData + Path.GetTempPath()], _temp.Path, _temp.Path);
        Assert.Contains("data folder", Assert.Throws<DevHubException>(() => new CommandService().Approve(outside)).Message);
    }

    /// <summary>With the real Electron, because this is what keeps the owner's real data safe.</summary>
    [Fact]
    public async Task A_real_Electron_app_opens_with_practice_data()
    {
        if (!OperatingSystem.IsWindows()) return;
        Add("package.json", """{"name":"till","version":"1.0.0","private":true,"main":"app/main.js","scripts":{"build:win":"node scripts/build.mjs"},"devDependencies":{"electron":"45.8.2"}}""");
        Add("package-lock.json", File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Electron", "real-package-lock.json")));
        Add("app/package.json", """{"name":"till","main":"main.js"}""");
        Add("app/main.js", "const { app } = require('electron'); app.whenReady().then(() => { require('fs').writeFileSync(require('path').join(app.getPath('userData'), 'opened.txt'), 'yes'); app.quit(); });\n");
        Get("scripts/build.mjs", """
            import { cpSync, mkdirSync, renameSync } from 'node:fs'; import { dirname } from 'node:path'; import program from 'electron';
            const to = 'releases/Till-win-x64';
            cpSync(dirname(program), to, { recursive: true }); renameSync(to + '/electron.exe', to + '/Till.exe'); mkdirSync(to + '/resources/app'); cpSync('app', to + '/resources/app', { recursive: true });
            """);
        await _work.BuildAsync(_project, null, default);
        _work.Open(_project);
        var opened = Path.Combine(_project.Folder, "build", "data", "opened.txt");
        for (var i = 0; i < 120 && !File.Exists(opened); i++) await Task.Delay(500);
        Assert.True(File.Exists(opened));
        await Task.Delay(3000); // It is closing.
    }

    private sealed class NoGitHub : IGitHubProjects
    {
        public Task<IReadOnlyList<GitHubProject>> ListAsync(CancellationToken cancel) => throw new NotSupportedException();
        public Task<GitHubDetails> DetailsAsync(GitHubProject project, CancellationToken cancel) => throw new NotSupportedException();
        public Task<GitHubBranchState> BranchAsync(GitHubProject project, string branch, CancellationToken cancel) => throw new NotSupportedException();
        public Task<BackupPlace> PlaceAsync(string fullName, CancellationToken cancel) => throw new NotSupportedException();
        public Task<string> ProposeAsync(string fullName, string branch, string into, string title, string text, CancellationToken cancel) => throw new NotSupportedException();
        public Task<bool> MergeAsync(string fullName, SentChange change, CancellationToken cancel) => throw new NotSupportedException();
    }
}
