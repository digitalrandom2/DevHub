using System.IO;
using DevHub.Core;

namespace DevHub.App;

/// <summary>Everything the screens need. The app makes the real ones, and tests can replace any of them.</summary>
public sealed record Services(
    ProjectLibrary Library, IAiEngine Ai, AppToolchain Tools, IReviewEngine Codex, IReviewEngine Claude, Settings Settings, IBackupAccount Account, IGitHubProjects GitHub, ICredentialStore Passwords)
{
    public ProjectMemory Memory => Library.Memory;
    public CommandService Commands => Tools.Commands;
    public GitHubAppWork GitHubApps => new(Tools, Memory);
    public GitHubAppChange Changes => Settings.Leader == Leader.Claude
        ? new(GitHubApps, Claude, GitHub, Memory, Agents.Claude) : new(GitHubApps, Codex, GitHub, Memory, Agents.Codex);
    public SystemCheck Check => new(Ai, Codex, Claude, Tools, Commands, Passwords, Library.ProjectsFolder);

    /// <summary>The AIs that work on the next job, as the owner chose. Explains what is missing when the leader can't work.</summary>
    public async Task<AiTeam> TeamAsync(CancellationToken cancel)
    {
        switch (Settings.Leader)
        {
            case Leader.Claude:
                await Claude.EnsureReadyAsync(cancel);
                var helpers = new List<Worker>();
                // Code goes to OpenAI only when the owner agreed to that.
                if (Settings.UseCodex && (await Check.CodexAsync(cancel)).State == FactState.Good) helpers.Add(new(Agents.Codex, Codex));
                if (Settings.UseMagnitude && (await Check.MagnitudeAsync(cancel)).State == FactState.Good) helpers.Add(new(Agents.Magnitude, Ai));
                return new AiTeam(new(Agents.Claude, Claude), helpers);
            case Leader.Codex:
                await Codex.EnsureReadyAsync(cancel);
                return AiTeam.Of(Agents.Codex, Codex);
            default:
                return AiTeam.Of(Agents.Magnitude, Ai, Settings.UseCodex ? Codex : null);
        }
    }

    /// <param name="home">Holds DevHub's own files.</param>
    /// <param name="projects">The usual folder for projects, unless the owner chose another one.</param>
    public static Services Create(string home, string projects, IAiEngine? ai = null, IReviewEngine? codex = null, IBackupAccount? account = null, IGitHubProjects? github = null, IReviewEngine? claude = null)
    {
        var settings = new Settings(Path.Combine(home, "settings.json"));
        var library = new ProjectLibrary(home, settings.ProjectsFolder ?? projects);
        library.Memory.StopInterrupted();
        var signIn = new GitHubAccount();
        return new Services(library, ai ?? new LocalAiEngine(), new AppToolchain { Commands = new CommandService(library.Memory) },
            codex ?? new CodexEngine(), claude ?? new ClaudeEngine(), settings, account ?? signIn, github ?? signIn, new WindowsCredentialStore());
    }
}
