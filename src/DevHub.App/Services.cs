using System.IO;
using DevHub.Core;

namespace DevHub.App;

/// <summary>Everything the screens need. The app makes the real ones, and tests can replace any of them.</summary>
public sealed record Services(
    ProjectLibrary Library, IAiEngine Ai, AppToolchain Tools, IReviewEngine Codex, Settings Settings, IBackupAccount Account, IGitHubProjects GitHub, ICredentialStore Passwords)
{
    public ProjectMemory Memory => Library.Memory;
    public CommandService Commands => Tools.Commands;
    public GitHubAppWork GitHubApps => new(Tools, Memory);
    public GitHubAppChange Changes => new(GitHubApps, Codex, GitHub, Memory);
    public SystemCheck Check => new(Ai, Codex, Tools, Commands, Passwords, Library.ProjectsFolder);

    /// <param name="home">Holds DevHub's own files.</param>
    /// <param name="projects">The usual folder for projects, unless the owner chose another one.</param>
    public static Services Create(string home, string projects, IAiEngine? ai = null, IReviewEngine? codex = null, IBackupAccount? account = null, IGitHubProjects? github = null)
    {
        var settings = new Settings(Path.Combine(home, "settings.json"));
        var library = new ProjectLibrary(home, settings.ProjectsFolder ?? projects);
        library.Memory.StopInterrupted();
        var signIn = new GitHubAccount();
        return new Services(library, ai ?? new LocalAiEngine(), new AppToolchain { Commands = new CommandService(library.Memory) },
            codex ?? new CodexEngine(), settings, account ?? signIn, github ?? signIn, new WindowsCredentialStore());
    }
}
