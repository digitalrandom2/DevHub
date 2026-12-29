using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using DevHub.Core;

namespace DevHub.App;

/// <summary>One line in the list of saved versions.</summary>
public sealed record VersionRow(AppVersion Version, bool CanGoBack)
{
    public string When => Version.SavedAt.LocalDateTime.ToString("f");
    public string GoBackLabel => $"Go back to {Version.Name}, saved {When}";
    public Visibility GoBackVisibility => CanGoBack ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CurrentVisibility => Version.IsCurrent ? Visibility.Visible : Visibility.Collapsed;
}

public partial class MainWindow : Window
{
    private readonly ProjectLibrary _library;
    private readonly AppToolchain _tools;
    private readonly AppBuilder _builder;
    private readonly IReviewEngine _codex;
    private readonly Settings _settings;
    private readonly Backup _backup;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Stopwatch _elapsed = new();
    private Project? _project;
    private ProjectHistory? _history;
    private AppPlan? _plan;
    private string _plannedIdea = "";
    private CancellationTokenSource? _work;
    private string? _link;
    private Process? _trying;
    private bool _refreshing;
    private bool _showArchive;
    private bool _closeWhenDone;

    /// <summary>Asks before work is thrown away. Tests replace it.</summary>
    public Func<string, bool> Confirm { get; set; }

    /// <summary>True while DevHub is doing something.</summary>
    public bool IsWorking => _work is not null;

    public MainWindow(ProjectLibrary library, IAiEngine ai, AppToolchain tools, IReviewEngine codex, Settings settings, IBackupAccount account)
    {
        InitializeComponent();
        _library = library;
        _tools = tools;
        _builder = new AppBuilder(ai, tools);
        _codex = codex;
        _settings = settings;
        _backup = new Backup(library, settings, account);
        CodexChoice.IsChecked = settings.UseCodex;
        Confirm = question =>
            MessageBox.Show(this, question, "DevHub", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
        _clock.Tick += (_, _) => ShowElapsed();
        ShowProjects(null);
        if (Projects.Items.Count > 0) Projects.SelectedIndex = 0;
    }

    /// <summary>What happened, whether the work is safe, and what to do next.</summary>
    public static string Explain(Exception problem) => problem is DevHubException known
        ? $"{known.Message} {(known.WorkIsSafe ? "Your saved work is safe." : "Your saved work may be affected.")} {known.NextStep}"
        : $"Something unexpected went wrong. Close DevHub and open it again. Details: {problem.Message}";

    protected override void OnClosing(CancelEventArgs e)
    {
        // Let the build stop cleanly first. It continues from the last finished step next time.
        if (_work is { } work)
        {
            e.Cancel = true;
            _closeWhenDone = true;
            work.Cancel();
        }
        else
        {
            CloseTrial();
        }
        base.OnClosing(e);
    }

    private void Create_Click(object sender, RoutedEventArgs e)
    {
        var name = ProjectName.Text;
        Run(_ => Task.FromResult(_library.Create(name)), project =>
        {
            ProjectName.Clear();
            ShowProjects(project.Id);
        });
    }

    private void SwitchList_Click(object sender, RoutedEventArgs e)
    {
        CloseProject();
        _showArchive = !_showArchive;
        ShowProjects(null);
    }

    /// <summary>Archives the open project, or brings it back. Nothing is deleted, so it doesn't ask first.</summary>
    private void Archive_Click(object sender, RoutedEventArgs e)
    {
        if (_project is not { } project || IsWorking) return;
        CloseTrial();
        var archive = project.ArchivedAt is null;
        Run(_ => Task.FromResult(_library.SetArchived(project, archive)), _ =>
        {
            CloseProject();
            _showArchive = false;
            ShowProjects(archive ? null : project.Id, archive
                ? $"\"{project.Name}\" is in the archive. Nothing was deleted. Click Archive on the left to look at it or bring it back."
                : null);
        });
    }

    private void Backup_Click(object sender, RoutedEventArgs e)
    {
        CloseTrial();
        CloseProject();
        _refreshing = true;
        Projects.SelectedItem = null; // so that the same project can be opened again
        _refreshing = false;
        Welcome.Visibility = Notice.Visibility = Visibility.Collapsed;
        BackupResult.Text = "";
        ShowLastBackup();
        BackupPanel.Visibility = Visibility.Visible;
    }

    private void BackUpNow_Click(object sender, RoutedEventArgs e) =>
        CopyProjects(_backup.BackUpAsync, "Backed up", "Nothing to back up yet. Create a project first.");

    private void BringBack_Click(object sender, RoutedEventArgs e) =>
        CopyProjects(_backup.BringBackAsync, "Brought back", "Everything in your backup is already on this PC.");

    private void CopyProjects(Func<IProgress<string>, CancellationToken, Task<BackupReport>> copy, string done, string nothing)
    {
        if (IsWorking) return;
        BackupResult.Text = "";
        BackupChoices.Visibility = Visibility.Collapsed;
        BackupWork.Visibility = Visibility.Visible;
        BackupStep.Text = "";
        var progress = new Progress<string>(step => BackupStep.Text = step);
        Run(cancel => copy(progress, cancel), report =>
        {
            BackupResult.Text = (report.Done == 0 && report.Problems.Count == 0 ? nothing
                : $"{done} {report.Done} {(report.Done == 1 ? "project" : "projects")}. Your private copy is github.com/{report.Place}.")
                + string.Concat(report.Problems.Select(p => $"\n\n{p}"));
        }, finished: () =>
        {
            // Also after Stop or a problem, because some projects may already have arrived.
            BackupChoices.Visibility = Visibility.Visible;
            BackupWork.Visibility = Visibility.Collapsed;
            ShowLastBackup();
            ShowProjects(null);
            Welcome.Visibility = Visibility.Collapsed;
        });
    }

    private void ShowLastBackup() => LastBackup.Text = _backup.LastBackup is { } date
        ? $"Last full backup: {date.LocalDateTime:f}"
        : "Nothing is backed up from this PC yet.";

    private void CloseProject()
    {
        _project = null;
        _history = null;
        _plan = null;
        Details.Visibility = BackupPanel.Visibility = Visibility.Collapsed;
    }

    private void Projects_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_refreshing && Projects.SelectedItem is Project project) OpenProject(project);
    }

    private void OpenProject(Project project)
    {
        CloseProject();
        Welcome.Visibility = Visibility.Collapsed;
        Run(_ => Task.FromResult(_library.Open(project)), history =>
        {
            _project = project;
            _history = history;
            Heading.Text = project.Name;
            Idea.Clear();
            Proof.Text = "";
            ChangeText.Clear();
            Details.Visibility = Visibility.Visible;
        });
    }

    private void CodexChoice_Click(object sender, RoutedEventArgs e)
    {
        var on = CodexChoice.IsChecked == true;
        CodexChoice.IsChecked = _settings.UseCodex; // until it is known to work
        Run(async cancel =>
        {
            if (on) await _codex.EnsureReadyAsync(cancel);
            _settings.UseCodex = on;
            return on;
        }, saved => CodexChoice.IsChecked = saved);
    }

    private void Plan_Click(object sender, RoutedEventArgs e)
    {
        var idea = Idea.Text;
        var progress = Progress();
        Run(cancel => _builder.PlanAsync(idea, progress, cancel), plan =>
        {
            _plan = plan;
            _plannedIdea = idea;
        }, longWork: true);
    }

    private void EditIdea_Click(object sender, RoutedEventArgs e)
    {
        _plan = null;
        ShowProject();
        Idea.Focus();
    }

    private void Build_Click(object sender, RoutedEventArgs e)
    {
        if (_history is not { } history || _plan is not { } plan) return;
        var idea = _plannedIdea;
        Build(() =>
        {
            history.StartDraft();
            AppBuilder.Prepare(history.DraftFolder, idea, plan);
        }, () => _plan = null);
    }

    private void Change_Click(object sender, RoutedEventArgs e)
    {
        if (_history is not { } history) return;
        var change = ChangeText.Text;
        Build(() =>
        {
            history.StartDraft();
            try
            {
                AppBuilder.PrepareChange(history.DraftFolder, change);
            }
            catch
            {
                history.DiscardDraft();
                throw;
            }
        }, ChangeText.Clear);
    }

    private void Continue_Click(object sender, RoutedEventArgs e) => Build(() => { }, () => { });

    private void Build(Action prepare, Action prepared)
    {
        if (_history is not { } history) return;
        _builder.Reviewer = _settings.UseCodex ? _codex : null;
        var progress = Progress();
        var ready = new Progress<bool>(_ => prepared());
        Run(async cancel =>
        {
            prepare();
            ((IProgress<bool>)ready).Report(true);
            return await _builder.BuildAsync(history.DraftFolder, progress, cancel);
        }, report => Proof.Text = $"All {report.Checks.Count} checks passed, and the window opened. {TryingIsSafe}{ReviewText(report.Review)}", longWork: true);
    }

    private const string TryingIsSafe = "Trying it uses a copy of your data, so nothing you type is kept.";

    private static string ReviewText(string? review) => review is null ? "" : $"\n\n{review}";

    private void Stop_Click(object sender, RoutedEventArgs e) => _work?.Cancel();

    private void Try_Click(object sender, RoutedEventArgs e)
    {
        if (_history is not { } history) return;
        CloseTrial();
        Open(history.DraftFolder, history.CopyDataForTrying, process => _trying = process);
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (_history is { } history) Open(history.AppFolder, () => history.DataFolder, process => process.Dispose());
    }

    /// <summary>Closes the app being tried, because Windows can't move files that are in use.</summary>
    private void CloseTrial()
    {
        if (_trying is not { } process) return;
        _trying = null;
        using (process)
        {
            // It only holds a copy of the data, so nothing is lost if it has to be ended.
            if (process.HasExited || (process.CloseMainWindow() && process.WaitForExit(2000))) return;
            process.Kill(entireProcessTree: true);
            process.WaitForExit(2000);
        }
    }

    private void Open(string folder, Func<string> data, Action<Process> opened) => Run(async cancel =>
    {
        if (!AppToolchain.IsBuilt(folder))
        {
            await _tools.EnsureReadyAsync(cancel);
            var build = await _tools.BuildAppAsync(folder, cancel);
            if (!build.Passed)
                throw new DevHubException("Your app couldn't be prepared.", "Close it if it is open, then try again.");
        }
        return _tools.Open(folder, data());
    }, opened);

    private void Keep_Click(object sender, RoutedEventArgs e)
    {
        if (_history is not { } history) return;
        CloseTrial();
        var name = AppBuilder.LoadState(history.DraftFolder)?.Change ?? "First version";
        Run(_ => Task.FromResult(history.KeepDraft(name.Length <= 100 ? name : name[..97] + "...")), _ => { });
    }

    private void Discard_Click(object sender, RoutedEventArgs e)
    {
        if (_history is not { } history || !Confirm("Throw this away? It can't be brought back. Your saved versions stay as they are.")) return;
        CloseTrial();
        // Put the description back, so that the owner can improve it instead of typing it again.
        var idea = AppBuilder.LoadState(history.DraftFolder)?.Idea ?? "";
        Run(_ => { history.DiscardDraft(); return Task.FromResult(true); }, _ => Idea.Text = idea);
    }

    private void GoBack_Click(object sender, RoutedEventArgs e)
    {
        if (_history is { } history && ((FrameworkElement)sender).DataContext is VersionRow row)
            Run(_ => Task.FromResult(history.GoBackTo(row.Version.Id)), _ => { });
    }

    private void NoticeLink_Click(object sender, RoutedEventArgs e)
    {
        if (_link is not null) Process.Start(new ProcessStartInfo(_link) { UseShellExecute = true })?.Dispose();
    }

    /// <summary>Adds each step to the list as it starts. Call it on the screen's thread, outside <see cref="Run"/>.</summary>
    private Progress<string> Progress() => new(step => Steps.Items.Add(new TextBlock { Text = step, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) }));

    /// <summary>Runs work off the screen's thread, so the window never freezes, and explains any problem.</summary>
    private async void Run<T>(Func<CancellationToken, Task<T>> work, Action<T> done, bool longWork = false, Action? finished = null)
    {
        if (_work is not null) return;
        using var cancel = _work = new CancellationTokenSource();
        Notice.Visibility = Visibility.Collapsed;
        Sidebar.IsEnabled = false;
        if (longWork)
        {
            Steps.Items.Clear();
            Status.Text = "DevHub is working. You can use other programs while you wait.";
            Show(WorkPanel);
            Versions.IsEnabled = false;
            _elapsed.Restart();
            ShowElapsed();
            _clock.Start();
        }
        else
        {
            Details.IsEnabled = false;
        }

        try
        {
            done(await Task.Run(() => work(cancel.Token)));
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // The owner pressed Stop. The panel shows how to continue.
        }
        catch (Exception problem)
        {
            NoticeText.Text = Explain(problem);
            _link = (problem as DevHubException)?.Link;
            NoticeButton.Visibility = _link is null ? Visibility.Collapsed : Visibility.Visible;
            Notice.Visibility = Visibility.Visible;
        }
        finally
        {
            _clock.Stop();
            _work = null;
            Sidebar.IsEnabled = Details.IsEnabled = Versions.IsEnabled = true;
            finished?.Invoke();
        }

        if (_closeWhenDone) Close();
        else ShowProject();
    }

    private void ShowElapsed() => Elapsed.Text = $"{(int)_elapsed.Elapsed.TotalMinutes} min {_elapsed.Elapsed.Seconds} sec";

    /// <param name="message">Shown until a project is opened.</param>
    private void ShowProjects(string? select, string? message = null)
    {
        var all = _library.All();
        var projects = all.Where(p => p.ArchivedAt is not null == _showArchive).ToList();
        _refreshing = true;
        Projects.ItemsSource = projects;
        _refreshing = false;
        ListTitle.Text = _showArchive ? "Archive" : "My projects";
        AutomationProperties.SetName(Projects, ListTitle.Text);
        SwitchListButton.Content = _showArchive ? "Back to my projects" : $"Archive ({all.Count - projects.Count})";
        NewProject.Visibility = _showArchive ? Visibility.Collapsed : Visibility.Visible;
        Welcome.Text = message
            ?? (projects.Count > 0 ? "Choose a project on the left."
            : _showArchive ? "The archive is empty. To put a project here, open it and click Archive this project."
            : "Create a project. Type a name on the left, then click Create project.");
        Welcome.Visibility = select is null ? Visibility.Visible : Visibility.Collapsed;
        // Opening a project is work of its own, so it waits until the current work has ended.
        if (select is not null) Dispatcher.BeginInvoke(() => Projects.SelectedItem = projects.First(p => p.Id == select));
    }

    /// <summary>Shows one panel, or none.</summary>
    private void Show(FrameworkElement? panel)
    {
        ArchiveButton.IsEnabled = panel != WorkPanel;
        foreach (var each in new FrameworkElement[] { IdeaPanel, PlanPanel, WorkPanel, PausedPanel, TryPanel, AppPanel })
            each.Visibility = each == panel ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowProject()
    {
        if (_history is not { } history) return;
        var draft = history.HasDraft;
        var archivedAt = _project?.ArchivedAt;
        ArchiveButton.Content = archivedAt is null ? "Archive this project" : "Bring it back";
        ChangePart.Visibility = archivedAt is null ? Visibility.Visible : Visibility.Collapsed;
        if (archivedAt is { } date)
        {
            Status.Text = $"In the archive since {date.LocalDateTime:D}. You can look at it here. To change it, bring it back."
                + (draft ? " It has an unfinished change, which is kept." : "");
            Show(AppBuilder.LoadState(history.AppFolder) is null ? null : AppPanel);
        }
        else if (draft)
        {
            var state = AppBuilder.LoadState(history.DraftFolder);
            var finished = state?.Stage == BuildStage.Finished;
            ContinueButton.Visibility = state is null ? Visibility.Collapsed : Visibility.Visible;
            Status.Text = finished ? "Your app is ready to try. It is not kept yet."
                : state is null ? "There is an unfinished change that DevHub can't continue."
                : "Building stopped before it finished. DevHub can continue from the last finished step.";
            if (Proof.Text.Length == 0) Proof.Text = TryingIsSafe + ReviewText(state?.Review);
            Show(finished ? TryPanel : PausedPanel);
        }
        else if (_plan is not null)
        {
            Status.Text = "Read the plan. Nothing is built until you agree.";
            PlanPanel.DataContext = _plan;
            Show(PlanPanel);
        }
        else if (AppBuilder.LoadState(history.AppFolder) is not null)
        {
            Status.Text = "Your app is saved.";
            Show(AppPanel);
        }
        else
        {
            Status.Text = "This project is empty. There is no app in it yet.";
            Show(IdeaPanel);
        }

        Versions.ItemsSource = history.Versions().Select(v => new VersionRow(v, !v.IsCurrent && !draft && archivedAt is null)).ToList();
    }
}
