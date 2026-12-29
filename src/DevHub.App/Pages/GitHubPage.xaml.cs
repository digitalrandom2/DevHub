using System.Windows;
using System.Windows.Controls;
using DevHub.Core;

namespace DevHub.App.Pages;

public sealed record GitHubRow(GitHubProject Project)
{
    public string When => Project.ChangedAt.LocalDateTime.ToString("d", Texts.Culture);
    public string Kind => string.Join(", ", new[] { Project.Language, Texts.Get(Project.Private ? "Private" : "Public"), Project.Archived ? Texts.Get("Archive") : null }
        .Where(part => part is not null));

    /// <summary>What a screen reader says for this line.</summary>
    public override string ToString() => $"{Project.Name}, {Kind}, {When}";
}

/// <summary>Shows the owner's existing GitHub apps, without changing them.</summary>
public partial class GitHubPage : UserControl
{
    private readonly MainWindow _shell;
    private GitHubProject? _open;
    private bool _filling;

    public GitHubPage(MainWindow shell)
    {
        InitializeComponent();
        _shell = shell;
    }

    private void Show_Click(object sender, RoutedEventArgs e)
    {
        Step.Text = Texts.Get("Signing in to GitHub. If a sign-in window opens, follow its steps.");
        DetailsBox.Visibility = Visibility.Collapsed;
        _shell.Run(_shell.Services.GitHub.ListAsync, apps =>
        {
            Apps.ItemsSource = apps.Select(a => new GitHubRow(a)).ToList();
            Apps.Visibility = Visibility.Visible;
            Step.Text = Texts.Get(apps.Count > 0 ? "Choose an app to see more." : "There are no apps in this GitHub account.");
        }, finished: () =>
        {
            if (Apps.ItemsSource is null) Step.Text = "";
        });
    }

    private void Apps_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Apps.SelectedItem is not GitHubRow { Project: var app }) return;
        DetailsBox.Visibility = Visibility.Collapsed;
        Step.Text = Texts.Get("Looking at {0}", app.Name);
        var memory = _shell.Services.Memory;
        _shell.Run(async cancel =>
        {
            var details = await _shell.Services.GitHub.DetailsAsync(app, cancel);
            // The branch the owner chose, or else the one that changed last, because the newest code is often not on the main one.
            var chosen = memory.GitHubBranch(app.FullName);
            var branch = details.Branches.FirstOrDefault(b => b.Name == chosen) ?? details.Branches.FirstOrDefault();
            return (details, branch, state: branch is null ? null : await _shell.Services.GitHub.BranchAsync(app, branch.Name, cancel));
        }, found =>
        {
            _open = app;
            AppName.Text = app.Name;
            var about = new List<string>();
            if (app.Description is { Length: > 0 } description) about.Add(description);
            if (found.details.Languages.Count > 0) about.Add(Texts.Get("Languages: {0}.", string.Join(", ", found.details.Languages)));
            about.Add(found.details.Release is { } release
                ? Texts.Get("Last release: {0}, {1}.", release, found.details.ReleasedAt?.LocalDateTime.ToString("d", Texts.Culture) ?? "")
                : Texts.Get("No release yet."));
            about.Add(Texts.Get("Open pull requests: {0}.", found.details.OpenPullRequests));
            if (found.details.LeftOut > 0) about.Add(Texts.Get("Branches not shown: {0}.", found.details.LeftOut));
            About.Text = string.Join("\n", about);
            _filling = true;
            Branches.ItemsSource = found.details.Branches;
            Branches.SelectedItem = found.branch;
            _filling = false;
            ShowBranch(app, found.branch, found.state);
            DetailsBox.Visibility = Visibility.Visible;
            DetailsBox.UpdateLayout();
            DetailsBox.BringIntoView();
        }, finished: () => Step.Text = Texts.Get("Choose an app to see more."));
    }

    private void Branches_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || _open is not { } app || Branches.SelectedItem is not GitHubBranch branch) return;
        BranchFacts.Text = "";
        _shell.Run(async cancel =>
        {
            var state = await _shell.Services.GitHub.BranchAsync(app, branch.Name, cancel);
            _shell.Services.Memory.SetGitHubBranch(app.FullName, branch.Name);
            return state;
        }, state => ShowBranch(app, branch, state));
    }

    private void ShowBranch(GitHubProject app, GitHubBranch? branch, GitHubBranchState? state)
    {
        if (branch is null || state is null)
        {
            BranchFacts.Text = Texts.Get("There is no code in it yet.");
            BringInButton.IsEnabled = false;
            return;
        }
        BringInButton.IsEnabled = true;
        var facts = new List<string> { Texts.Get("Last change: {0}, {1}.", branch.LastChange, branch.ChangedAt.LocalDateTime.ToString("g", Texts.Culture)) };
        if (branch.Name == app.DefaultBranch) facts.Add(Texts.Get("This is the main branch."));
        else facts.Add(Texts.Get("Compared with the main branch ({0}): {1} newer changes, and {2} changes missing.", app.DefaultBranch, state.Ahead, state.Behind));
        facts.Add(state.LastRun is not { } run ? Texts.Get("No automatic tests or builds.")
            : Texts.Get("Last automatic test or build: {0}, {1}.", Texts.Get(run.Result switch
            {
                "success" => "✓ Passed",
                "failure" or "timed_out" or "startup_failure" => "✕ Failed",
                "cancelled" or "skipped" or "neutral" or "stale" => "Stopped",
                "action_required" => "Needs you on GitHub",
                _ => "► Working",
            }), run.At.LocalDateTime.ToString("g", Texts.Culture)));
        BranchFacts.Text = string.Join("\n", facts);
    }

    private void BringIn_Click(object sender, RoutedEventArgs e)
    {
        if (_open is not { } app || Branches.SelectedItem is not GitHubBranch branch) return;
        Step.Text = Texts.Get("Copying the code. A big app can take a few minutes.");
        _shell.Run(async cancel => _shell.Services.Library.BringIn(app, branch.Name, await _shell.Services.GitHub.PlaceAsync(app.FullName, cancel), cancel),
            project => _shell.ShowProjects(project.Id), finished: () => Step.Text = Texts.Get("Choose an app to see more."));
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (_open is { } app) MainWindow.OpenLink($"https://github.com/{app.FullName}");
    }
}
