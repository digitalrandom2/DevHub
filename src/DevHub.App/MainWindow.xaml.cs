using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using DevHub.App.Pages;
using DevHub.Core;
using Microsoft.Win32;

namespace DevHub.App;

public partial class MainWindow : Window
{
    private readonly ProjectLibrary _library;
    private readonly AppToolchain _tools;
    private readonly AppBuilder _builder;
    private readonly Backup _backup;
    private readonly ProjectTabs _tabs;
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
    private Inventory? _found;
    private AppParts? _parts;
    private AppBuild? _built;
    private bool _openedBuild;
    private RoutedEventHandler? _next;

    public Services Services { get; }

    /// <summary>Asks before work is thrown away or a real project changes. Tests replace it, and the three below.</summary>
    public Func<string, bool> Confirm { get; set; }
    public Func<string?> PickFolder { get; set; }
    public Func<string?> PickZip { get; set; }

    /// <summary>Asks where to save a file. It gets the suggested name.</summary>
    public Func<string, string?> PickSave { get; set; }

    /// <summary>A message to show once the next project is open.</summary>
    internal string? AfterOpening { get; set; }

    /// <summary>The window that took this one's place after the language changed.</summary>
    public MainWindow? Next { get; private set; }

    /// <summary>What the last check of the AIs found, and when, so that it is still there after visiting another page.</summary>
    internal (DateTime At, SystemFact Magnitude, SystemFact Codex, SystemFact Claude)? AisChecked { get; set; }

    /// <summary>True while DevHub is doing something.</summary>
    public bool IsWorking => _work is not null;

    public MainWindow(Services services)
    {
        Texts.Language = services.Settings.Language;
        InitializeComponent();
        Title += $" {Diagnostics.Version}";
        Services = services;
        _library = services.Library;
        _tools = services.Tools;
        _builder = new AppBuilder(AiTeam.Of(Agents.Magnitude, services.Ai), services.Tools);
        _backup = new Backup(services.Library, services.Settings, services.Account);
        TabsHost.Content = _tabs = new ProjectTabs(this);
        // In a small window the panel scrolls, so the tabs below it stay on the screen. In a large one it gets what the tabs don't need.
        void Fit(object sender, SizeChangedEventArgs e) => GitHubPanel.MaxHeight = Math.Max(120, Math.Max(Details.ActualHeight * 0.45, Details.ActualHeight - 320) - NextPanel.ActualHeight);
        Details.SizeChanged += Fit;
        NextPanel.SizeChanged += Fit;
        Confirm = question =>
            MessageBox.Show(this, question, "DevHub", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
        PickFolder = () => new OpenFolderDialog() is var dialog && dialog.ShowDialog(this) == true ? dialog.FolderName : null;
        PickZip = () => new OpenFileDialog { Filter = "ZIP (*.zip)|*.zip" } is var dialog && dialog.ShowDialog(this) == true ? dialog.FileName : null;
        PickSave = name =>
        {
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '-');
            var end = Path.GetExtension(name);
            var dialog = new SaveFileDialog { FileName = name, DefaultExt = end, Filter = $"*{end}|*{end}" };
            return dialog.ShowDialog(this) == true ? dialog.FileName : null;
        };
        _clock.Tick += (_, _) => ShowElapsed();
        UseLook();
        ShowProjects(null);
        if (services.Settings.SetupDone) GoHome();
        else Go(new SettingsPage(this, firstStart: true));
    }

    /// <summary>Windows' own light and dark styles.</summary>
    internal void UseLook() => ThemeMode = Services.Settings.Look switch
    {
        Look.Light => ThemeMode.Light,
        Look.Dark => ThemeMode.Dark,
        _ => ThemeMode.System,
    };

    /// <summary>Opens the window again in the new language, on the same page.</summary>
    internal void Reopen()
    {
        Next = new MainWindow(Services) { AisChecked = AisChecked, Confirm = Confirm, PickFolder = PickFolder, PickZip = PickZip, PickSave = PickSave, Left = Left, Top = Top, WindowStartupLocation = WindowStartupLocation.Manual };
        if (Services.Settings.SetupDone) Next.Go(new SettingsPage(Next, firstStart: false));
        Next.Show();
        Dispatcher.BeginInvoke(Close);
    }

    // ---- Pages. A page fills the right side, and closes the open project.

    internal void GoHome() => Go(new HomePage(this));

    private void Go(UserControl page)
    {
        LeaveProject();
        PageHost.Content = page;
    }

    private void Home_Click(object sender, RoutedEventArgs e) => GoHome();
    private void Settings_Click(object sender, RoutedEventArgs e) => Go(new SettingsPage(this, firstStart: false));
    private void Activity_Click(object sender, RoutedEventArgs e) => Go(new ActivityPage(this));
    private void Ai_Click(object sender, RoutedEventArgs e) => Go(new AiPage(this));

    private void GitHub_Click(object sender, RoutedEventArgs e) => Go(new GitHubPage(this));

    private void LeaveProject()
    {
        CloseTrial();
        CloseProject();
        _refreshing = true;
        Projects.SelectedItem = null; // so that the same project can be opened again
        _refreshing = false;
        Welcome.Visibility = Notice.Visibility = Visibility.Collapsed;
    }

    /// <summary>What happened, whether the work is safe, and what to do next.</summary>
    public static string Explain(Exception problem) => problem is DevHubException known
        ? $"{known.Message} {Texts.Get(known.WorkIsSafe ? "Your saved work is safe." : "Your saved work may be affected.")} {known.NextStep}"
        : Texts.Get("Something unexpected went wrong. Close DevHub and open it again. Details: {0}", problem.Message);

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
                ? Texts.Get("\"{0}\" is in the archive. Nothing was deleted. Click Archive on the left to look at it or bring it back.", project.Name)
                : null);
        });
    }

    /// <summary>Says whether the owner depends on this project. DevHub asks before it changes a real one.</summary>
    private void Real_Click(object sender, RoutedEventArgs e)
    {
        if (_project is not { } project) return;
        Run(_ => Task.FromResult(_library.SetReal(project, !project.Real)), changed =>
        {
            _project = changed;
            Projects.ItemsSource = Projects.ItemsSource?.Cast<Project>().Select(p => p.Id == changed.Id ? changed : p).ToList();
        });
    }

    /// <summary>For a real project, asks before a step that changes the working app.</summary>
    private bool MayChange(string question) => _project is not { Real: true } project || Confirm(Texts.Get(question, project.Name));

    private void Backup_Click(object sender, RoutedEventArgs e)
    {
        LeaveProject();
        BackupResult.Text = "";
        ShowLastBackup();
        BackupPanel.Visibility = Visibility.Visible;
    }

    private void BackUpNow_Click(object sender, RoutedEventArgs e) =>
        CopyProjects(_backup.BackUpAsync, "Backed up projects: {0}. Your private copy is github.com/{1}.", "Nothing to back up yet. Create a project first.");

    private void BringBack_Click(object sender, RoutedEventArgs e) =>
        CopyProjects(_backup.BringBackAsync, "Brought back projects: {0}. Your private copy is github.com/{1}.", "Everything in your backup is already on this PC.");

    private void CopyProjects(Func<IProgress<string>, CancellationToken, Task<BackupReport>> copy, string done, string nothing)
    {
        if (IsWorking) return;
        BackupResult.Text = "";
        BackupChoices.Visibility = Visibility.Collapsed;
        BackupWork.Visibility = Visibility.Visible;
        BackupStep.Text = "";
        var progress = new Progress<string>(step => BackupStep.Text = Texts.Get(step));
        Run(cancel => copy(progress, cancel), report =>
        {
            BackupResult.Text = (report.Done == 0 && report.Problems.Count == 0 ? Texts.Get(nothing)
                : Texts.Get(done, report.Done, report.Place))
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
        ? Texts.Get("Last full backup: {0}", date.LocalDateTime.ToString("f", Texts.Culture))
        : Texts.Get("Nothing is backed up from this PC yet.");

    private void CloseProject()
    {
        _project = null;
        _history = null;
        _plan = null;
        _found = null;
        _parts = null;
        _built = null;
        _tabs.Leave();
        Services.Commands.CurrentProject = null;
        PageHost.Content = null;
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
        Run(_ =>
        {
            var history = _library.Open(project);
            if (Services.Memory.Features(project.Id).Count == 0) SyncFeatures(project, history);
            // An app that DevHub didn't make has files but no plan.
            if (project.GitHub is not null)
            {
                var (inventory, parts) = LookAt(project);
                return Task.FromResult((history, found: inventory, parts));
            }
            var found = history.HasDraft || AppBuilder.LoadState(history.AppFolder) is not null ? null : Inventory.Of(history.AppFolder);
            return Task.FromResult((history, found: found is { Files: > 0 } ? found : null, parts: (AppParts?)null));
        }, opened =>
        {
            _project = project;
            _history = opened.history;
            _found = opened.found;
            _parts = opened.parts;
            _built = project.GitHub is null ? null : GitHubAppWork.LastBuild(project);
            _openedBuild = true; // Only a build made now is new to the owner.
            Services.Commands.CurrentProject = project.Id;
            Heading.Text = project.Name;
            Idea.Clear();
            GitHubResult.Text = "";
            Proof.Text = "";
            ChangeText.Clear();
            Details.Visibility = Visibility.Visible;
            if (AfterOpening is { } message) ShowNotice(message);
        }, finished: () => AfterOpening = null);
    }

    /// <summary>Makes the feature list match the kept app, such as after a change was thrown away.</summary>
    private void SyncFeatures(Project project, ProjectHistory history)
    {
        if (AppBuilder.LoadState(history.AppFolder) is { } state) Services.Memory.SetFeatures(project.Id, state.Plan.Promises, FeatureStatus.Accepted);
        else if (!history.HasDraft) Services.Memory.SetFeatures(project.Id, []);
    }

    private void Plan_Click(object sender, RoutedEventArgs e)
    {
        var idea = Idea.Text;
        var progress = Progress();
        Run(async cancel =>
        {
            _builder.Team = await Services.TeamAsync(cancel);
            return await _builder.PlanAsync(idea, progress, cancel);
        }, plan =>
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
        if (_history is not { } history || _project is not { } project || !MayRun(history.DraftFolder)) return;
        _builder.Record = new BuildRecord(Services.Memory, project.Id);
        var progress = Progress();
        var ready = new Progress<bool>(_ => prepared());
        Run(async cancel =>
        {
            prepare();
            ((IProgress<bool>)ready).Report(true);
            // The sample is finished already, so it works without any AI.
            if (AppBuilder.LoadState(history.DraftFolder) is not { Sample: true, Change: null }) _builder.Team = await Services.TeamAsync(cancel);
            return await _builder.BuildAsync(history.DraftFolder, progress, cancel);
        }, report => Proof.Text = Texts.Get("All {0} checks passed, and the window opened.", report.Checks.Count) + $" {TryingIsSafe}{ReviewText(report.Review)}", longWork: true);
    }

    private static string TryingIsSafe => Texts.Get("Trying it uses a copy of your data, so nothing you type is kept.");

    /// <summary>Building code from outside also runs it, so the owner decides once for each copy.</summary>
    private bool MayRun(string folder) => _project is not { Imported: true } || AppToolchain.IsBuilt(folder)
        || Confirm(Texts.Get("This app came from outside your DevHub. Building and opening it runs its code on this PC. Only continue if you trust who made it. Continue?"));

    /// <summary>Builds the kept app again and runs its checks.</summary>
    internal void CheckAgain(Action<IReadOnlyList<CheckResult>> show)
    {
        if (_history is not { } history || _project is not { } project || !MayRun(history.AppFolder)) return;
        Run(async cancel =>
        {
            await _tools.EnsureReadyAsync(cancel);
            var (build, checks) = await _tools.CheckAsync(history.AppFolder, cancel);
            if (build.Passed) build = await _tools.BuildAppAsync(history.AppFolder, cancel);
            if (!build.Passed)
                throw new DevHubException("The app couldn't be built.", $"Close it if it is open, then try again. Details: {build.Problems}");
            Services.Memory.AddChecks(project.Id, checks);
            Services.Memory.Log(checks.All(c => c.Passed) ? EventLevel.Info : EventLevel.Warning, "Test", $"{checks.Count(c => c.Passed)} of {checks.Count} checks passed", project.Id);
            return checks;
        }, show);
    }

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
        if (_history is { } history && MayRun(history.AppFolder)) Open(history.AppFolder, () => history.DataFolder, process => process.Dispose());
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
        if (_history is not { } history || _project is not { } project
            || !MayChange("\"{0}\" is a real project. Keep this change and use it from now on? You can go back later.")) return;
        CloseTrial();
        var name = AppBuilder.LoadState(history.DraftFolder)?.Change ?? "First version";
        Run(_ =>
        {
            var version = history.KeepDraft(name.Length <= 100 ? name : name[..97] + "...");
            Services.Memory.SetStatus(project.Id, FeatureStatus.Accepted);
            Services.Memory.Log(EventLevel.Info, "Version", $"Kept: {version.Name}", project.Id);
            _library.Remember(project);
            return Task.FromResult(version);
        }, _ => { });
    }

    private void Discard_Click(object sender, RoutedEventArgs e)
    {
        if (_history is not { } history || _project is not { } project || !Confirm(Texts.Get("Throw this away? It can't be brought back. Your saved versions stay as they are."))) return;
        CloseTrial();
        // Put the description back, so that the owner can improve it instead of typing it again.
        var idea = AppBuilder.LoadState(history.DraftFolder)?.Idea ?? "";
        Run(_ =>
        {
            history.DiscardDraft();
            SyncFeatures(project, history);
            Services.Memory.Log(EventLevel.Info, "Version", "Threw an unfinished change away", project.Id);
            return Task.FromResult(true);
        }, _ => Idea.Text = idea);
    }

    internal void GoBack(AppVersion version)
    {
        if (_history is not { } history || _project is not { } project
            || !MayChange("\"{0}\" is a real project. Go back to this older version? The newer one stays in the list.")) return;
        Run(_ =>
        {
            var current = history.GoBackTo(version.Id);
            SyncFeatures(project, history);
            Services.Memory.Log(EventLevel.Info, "Version", current.Name, project.Id);
            return Task.FromResult(current);
        }, _ => { });
    }

    private void NoticeLink_Click(object sender, RoutedEventArgs e) => OpenLink(_link);

    internal static void OpenLink(string? link)
    {
        if (link?.StartsWith("https://", StringComparison.Ordinal) == true) Process.Start(new ProcessStartInfo(link) { UseShellExecute = true })?.Dispose();
    }

    private void ShowNotice(string text, string? link = null)
    {
        NoticeText.Text = text;
        _link = link;
        NoticeButton.Visibility = link is null ? Visibility.Collapsed : Visibility.Visible;
        Notice.Visibility = Visibility.Visible;
    }

    /// <summary>Adds each step to the list as it starts. Call it on the screen's thread, outside <see cref="Run"/>.</summary>
    private Progress<string> Progress() => new(step => Steps.Items.Add(new TextBlock { Text = Texts.Step(step), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) }));

    /// <summary>Runs work off the screen's thread, so the window never freezes, and explains any problem.</summary>
    internal async void Run<T>(Func<CancellationToken, Task<T>> work, Action<T> done, bool longWork = false, Action? finished = null)
    {
        if (_work is not null) return;
        using var cancel = _work = new CancellationTokenSource();
        Notice.Visibility = Visibility.Collapsed;
        Sidebar.IsEnabled = false;
        if (longWork)
        {
            Steps.Items.Clear();
            Status.Text = Texts.Get("DevHub is working. You can use other programs while you wait.");
            Show(WorkPanel);
            _tabs.SetWorking(true);
            _elapsed.Restart();
            ShowElapsed();
            _clock.Start();
        }
        else
        {
            Details.IsEnabled = PageHost.IsEnabled = false;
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
            ShowNotice(Explain(problem), (problem as DevHubException)?.Link);
            Services.Memory.Log(EventLevel.Error, "Problem", problem is DevHubException ? $"{problem.Message} {problem.InnerException?.Message}".TrimEnd() : problem.ToString(), _project?.Id);
        }
        finally
        {
            _clock.Stop();
            _work = null;
            Sidebar.IsEnabled = Details.IsEnabled = PageHost.IsEnabled = true;
            _tabs.SetWorking(false);
            finished?.Invoke();
        }

        if (_closeWhenDone) Close();
        else ShowProject();
    }

    private void ShowElapsed() => Elapsed.Text = Texts.Get("{0} min {1} sec", (int)_elapsed.Elapsed.TotalMinutes, _elapsed.Elapsed.Seconds);

    /// <summary>Fills the list on the left, and opens a project if one is given.</summary>
    /// <param name="message">Shown until a project or page is opened.</param>
    internal void ShowProjects(string? select, string? message = null)
    {
        var all = _library.All();
        if (select is not null) _showArchive = all.First(p => p.Id == select).ArchivedAt is not null;
        var projects = all.Where(p => p.ArchivedAt is not null == _showArchive).ToList();
        _refreshing = true;
        Projects.ItemsSource = projects;
        _refreshing = false;
        ListTitle.Text = Texts.Get(_showArchive ? "Archive" : "My projects");
        AutomationProperties.SetName(Projects, ListTitle.Text);
        SwitchListButton.Content = _showArchive ? Texts.Get("Back to my projects") : Texts.Get("Archive ({0})", all.Count - projects.Count);
        Welcome.Text = message
            ?? Texts.Get(projects.Count > 0 ? "Choose a project on the left."
            : _showArchive ? "The archive is empty. To put a project here, open it and click Archive this project."
            : "There are no projects yet. Click Home to create one.");
        Welcome.Visibility = select is null && PageHost.Content is null ? Visibility.Visible : Visibility.Collapsed;
        // Opening a project is work of its own, so it waits until the current work has ended.
        if (select is not null) Dispatcher.BeginInvoke(() => Projects.SelectedItem = projects.First(p => p.Id == select));
    }

    /// <summary>Shows one panel, or none.</summary>
    private void Show(FrameworkElement? panel)
    {
        ArchiveButton.IsEnabled = RealButton.IsEnabled = panel != WorkPanel;
        foreach (var each in new FrameworkElement[] { IdeaPanel, PlanPanel, WorkPanel, PausedPanel, TryPanel, ImportedPanel, GitHubPanel, AppPanel })
            each.Visibility = each == panel ? Visibility.Visible : Visibility.Collapsed;
        NextPanel.Visibility = panel == GitHubPanel && _next is not null ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string ImportedText(Inventory? found, string otherwise) => found is null ? otherwise
        : Texts.Get("Kind: {0}. Files: {1}. Size: {2} KB.", found.Kind, found.Files, (found.Size + 1023) / 1024)
            + (found.Languages.Count > 0 ? " " + Texts.Get("Languages: {0}.", string.Join(", ", found.Languages)) : "");

    private void GetNewest_Click(object sender, RoutedEventArgs e)
    {
        if (_project is not { GitHub: { } link } project) return;
        GitHubResult.Text = Texts.Get("Copying the code. A big app can take a few minutes.");
        var result = "";
        Run(async cancel =>
        {
            var count = _library.GetNewest(project, await Services.GitHub.PlaceAsync(link.FullName, cancel), cancel);
            GitHubAppChange.ForgetMerged(project);
            return (count, look: LookAt(project));
        }, got =>
        {
            (_found, _parts) = got.look;
            result = got.count == 0 ? Texts.Get("You already have the newest code.") : Texts.Get("New changes: {0}.", got.count);
        }, finished: () => GitHubResult.Text = result);
    }

    /// <summary>What the code of a GitHub app is, and what DevHub can do with it.</summary>
    private static (Inventory? Found, AppParts? Parts) LookAt(Project project)
    {
        var code = GitHubCode.FolderOf(project);
        return Directory.Exists(code) ? (Inventory.Of(code), AppParts.Of(code)) : (null, null);
    }

    private void TestApp_Click(object sender, RoutedEventArgs e)
    {
        if (_project is not { GitHub: not null } project) return;
        GitHubResult.Text = "";
        var progress = Progress();
        Run(cancel => Services.GitHubApps.TestAsync(project, progress, cancel), report => GitHubResult.Text =
            Texts.Get("Tests passed: {0}. Failed: {1}. Skipped: {2}.", report.Passed, report.Failed, report.Skipped)
            + string.Concat(report.Problems.Take(3).Select(p => "\n✕ " + p))
            + (report.Reasons.Count == 0 ? "" : "\n" + Texts.Get("Why tests were skipped: {0}", string.Join(" / ", report.Reasons))), longWork: true);
    }

    private void BuildApp_Click(object sender, RoutedEventArgs e)
    {
        if (_project is not { GitHub: not null } project) return;
        GitHubResult.Text = "";
        var progress = Progress();
        Run(cancel => Services.GitHubApps.BuildAsync(project, progress, cancel), built =>
        {
            _built = built;
            _openedBuild = false;
            GitHubResult.Text = Texts.Get("The app is built. Click Open the app to try it.");
        }, longWork: true);
    }

    private void OpenBuilt_Click(object sender, RoutedEventArgs e)
    {
        if (_project is not { GitHub: not null } project) return;
        Run(_ =>
        {
            Services.GitHubApps.Open(project);
            return Task.FromResult(true);
        }, _ => _openedBuild = true);
    }

    private void MakeChange_Click(object sender, RoutedEventArgs e)
    {
        if (_project is not { GitHub: not null } project || !Confirm(Texts.Get(Services.Settings.Leader == Leader.Claude
            ? "DevHub will send the parts of \"{0}\" that it needs to Anthropic's Claude, and use your Claude plan. Anthropic may train on them unless you turn that off in Claude, under Privacy. Continue?"
            : "DevHub will send the parts of \"{0}\" that it needs to OpenAI's Codex, and use your ChatGPT plan. OpenAI may train on them unless you turn that off in ChatGPT, under Data controls. Continue?", project.Name))) return;
        var request = AppChangeText.Text;
        GitHubResult.Text = "";
        var progress = Progress();
        Run(cancel => Services.Changes.MakeAsync(project, request, progress, cancel), _ =>
        {
            AppChangeText.Clear();
            // The buttons to try it must not stay hidden below the edge of the panel.
            Dispatcher.BeginInvoke(ChangeBox.BringIntoView, System.Windows.Threading.DispatcherPriority.Background);
        }, longWork: true);
    }

    private void TryChange_Click(object sender, RoutedEventArgs e)
    {
        if (_project is not { } project) return;
        Run(_ =>
        {
            Services.Changes.Try(project);
            return Task.FromResult(true);
        }, _ => { });
    }

    private void SendChange_Click(object sender, RoutedEventArgs e)
    {
        if (_project is not { GitHub: { } link } project || !Confirm(Texts.Get(
            "Send this change of \"{0}\" to GitHub? It goes to a place of its own as a pull request. The branch {1} stays as it is until you merge it.", project.Name, link.Branch))) return;
        var progress = Progress();
        string? sent = null;
        Run(cancel => Services.Changes.SendAsync(project, progress, cancel), url => sent = url, longWork: true, finished: () =>
        {
            if (sent is null) return;
            ShowNotice(Texts.Get("The change is on GitHub as a pull request. Your app stays as it is until you click Merge it into my app."), sent);
            Dispatcher.BeginInvoke(SentBox.BringIntoView, System.Windows.Threading.DispatcherPriority.Background);
        });
    }

    private void Merge_Click(object sender, RoutedEventArgs e)
    {
        if (_project is not { GitHub: { } link } project || GitHubAppChange.Sent(project).FirstOrDefault() is not { } change
            || !Confirm(Texts.Get("Merge \"{0}\" into the branch {1} of {2} on GitHub? DevHub then gets the newest code. Your users get the change only with a new release.", change.Title, change.Into, link.FullName))) return;
        GitHubResult.Text = "";
        var progress = Progress();
        var result = "";
        Run(async cancel =>
        {
            var merged = await Services.Changes.MergeAsync(project, change, progress, cancel);
            _library.GetNewest(project, await Services.GitHub.PlaceAsync(link.FullName, cancel), cancel);
            return (merged, look: LookAt(project));
        }, done =>
        {
            (_found, _parts) = done.look;
            result = Texts.Get(done.merged ? "The change is merged, and this PC has the newest code. Click Build the app to see it." : "This change was closed on GitHub, so it was not merged.");
        }, longWork: true, finished: () => GitHubResult.Text = result);
    }

    private void OpenSent_Click(object sender, RoutedEventArgs e)
    {
        if (_project is { } project && GitHubAppChange.Sent(project).FirstOrDefault() is { } change) OpenLink(change.Url);
    }

    private void DropChange_Click(object sender, RoutedEventArgs e)
    {
        if (_project is not { } project || GitHubAppChange.Waiting(project) is not { } change
            || !Confirm(Texts.Get("Throw this change away? It can't be brought back. Your app stays as it is."))) return;
        Run(_ =>
        {
            Services.Changes.Discard(project);
            return Task.FromResult(true);
        }, _ => AppChangeText.Text = change.Request);
    }

    private void Next_Click(object sender, RoutedEventArgs e) => _next?.Invoke(sender, e);

    private void Describe_Click(object sender, RoutedEventArgs e)
    {
        AskChange.BringIntoView();
        AppChangeText.Focus();
    }

    private void OpenGitHub_Click(object sender, RoutedEventArgs e)
    {
        if (_project?.GitHub is { } link) OpenLink($"https://github.com/{link.FullName}");
    }

    private void ShowProject()
    {
        if (_history is not { } history || _project is not { } project) return;
        var draft = history.HasDraft;
        var archivedAt = project.ArchivedAt;
        ArchiveButton.Content = Texts.Get(archivedAt is null ? "Archive this project" : "Bring it back");
        KindLabel.Text = Texts.Get(project.Real ? "Real" : "Test");
        RealButton.Content = Texts.Get(project.Real ? "Make it a test project" : "Make it a real project");
        RealButton.Visibility = archivedAt is null ? Visibility.Visible : Visibility.Collapsed;
        ImportedFacts.Text = ImportedText(_found, "");
        ChangePart.Visibility = archivedAt is null ? Visibility.Visible : Visibility.Collapsed;
        if (project.GitHub is { } link)
        {
            GitHubFacts.Text = ImportedText(_found, Texts.Get("The code is not on this PC yet."));
            GetNewestButton.Content = Texts.Get(_found is null ? "Get the code" : "Get the newest code");
            GetNewestButton.IsEnabled = archivedAt is null;
            Status.Text = archivedAt is { } since
                ? Texts.Get("In the archive since {0}. You can look at it here. To change it, bring it back.", since.LocalDateTime.ToString("D", Texts.Culture))
                : Texts.Get("GitHub app {0}, branch {1}.", link.FullName, link.Branch);
            var changes = GitHubCode.Changes(GitHubCode.FolderOf(project));
            var (canTest, canBuild) = (_parts is { Tests.Count: > 0 }, _parts?.App is not null);
            static Visibility If(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
            TestAppButton.Visibility = If(canTest);
            BuildAppButton.Visibility = If(canBuild);
            OpenBuiltButton.Visibility = LastBuild.Visibility = If(_built is not null);
            GitHubWork.Visibility = If(canTest || canBuild || _built is not null);
            TestAppButton.IsEnabled = BuildAppButton.IsEnabled = archivedAt is null;
            LastBuild.Text = _built is null ? "" : Texts.Get("Last build: {0}.", _built.At.LocalDateTime.ToString("g", Texts.Culture))
                + (_built.Version == changes.FirstOrDefault()?.Id ? "" : " " + Texts.Get("The code is newer than this build."));
            GitHubNote.Text = _found is null ? "" : Texts.Get(canTest || canBuild
                ? "DevHub works on a copy, so your code stays as it is. A change goes to GitHub only when you send it."
                : "DevHub can't test or build this kind of app yet. It can show it and get its newest code.")
                + (canBuild && _parts!.Electron ? " " + Texts.Get("When you open the app from here, it uses practice data of its own. Your real data is not touched.") : "");
            var tested = Services.Memory.Evidence(project.Id, 1).FirstOrDefault();
            if (tested is not null) LastBuild.Text = $"{Texts.Get(tested.Passed ? "Last test: passed, {0}." : "Last test: failed, {0}.", tested.At.LocalDateTime.ToString("g", Texts.Culture))} {LastBuild.Text}".TrimEnd();
            LastBuild.Visibility = If(LastBuild.Text.Length > 0);
            var change = GitHubAppChange.Waiting(project);
            AskChange.Visibility = If(canBuild && change is null && archivedAt is null);
            ChangeBox.Visibility = If(change is not null && archivedAt is null);
            var sent = GitHubAppChange.Sent(project);
            SentBox.Visibility = If(sent.Count > 0 && change is null && archivedAt is null);
            SentFacts.Text = sent.Count == 0 ? "" : Texts.Get("You asked: {0}", sent[0].Title) + (sent.Count == 1 ? "" : "\n" + Texts.Get("More changes waiting after this one: {0}.", sent.Count - 1));
            ChangeFacts.Text = change is null ? "" : string.Join("\n", new[]
            {
                Texts.Get("You asked: {0}", change.Request),
                change.Summary.Length > 0 ? Texts.Get("What changed: {0}", change.Summary) : "",
                Texts.Get("Changed files: {0}.", string.Join(", ", change.Files)),
                change.Tests is { } t ? Texts.Get("Tests passed: {0}. Failed: {1}. Skipped: {2}.", t.Passed, t.Failed, t.Skipped) : Texts.Get("This app has no tests, so try the change carefully."),
            }.Where(line => line.Length > 0));
            var (say, label, act) = archivedAt is not null ? ("", "", null)
                : _found is null ? ("Copy the code of this app to this PC.", "Get the code", GetNewest_Click)
                : change is { Tried: false } ? ("Your change is ready. Open the app with the change in it and look.", "Try the change", TryChange_Click)
                : change is not null ? ("Do you like the change? Send it to GitHub. If not, click Throw it away below.", "Send to GitHub", SendChange_Click)
                : sent.Count > 0 ? ("Your change waits on GitHub. Merge it to put it into your app.", "Merge it into my app", Merge_Click)
                : !canBuild ? ("", "", null)
                : _built is null ? ("Build the app once, so you can open it from here.", "Build the app", BuildApp_Click)
                : _built.Version != changes.FirstOrDefault()?.Id ? ("There is newer code than your last build. Build the app to see it.", "Build the app", BuildApp_Click)
                : !_openedBuild ? ("The app is built. Open it and look.", "Open the app", OpenBuilt_Click)
                : tested is { Passed: false } ? ("The last test failed. Describe below what to repair, or test again.", "Test the app", TestApp_Click)
                : ((string, string, RoutedEventHandler?))("Nothing is waiting. When you want something different, describe it and click Make this change.", "Describe a change", Describe_Click);
            _next = act;
            NextText.Text = say.Length == 0 ? "" : Texts.Get(say);
            NextButton.Content = label.Length == 0 ? "" : Texts.Get(label);
            Show(GitHubPanel);
            _tabs.Show(project, changes.Select(v => new VersionRow(v, false)).ToList(), canCheck: false);
            return;
        }

        if (archivedAt is { } date)
        {
            Status.Text = Texts.Get("In the archive since {0}. You can look at it here. To change it, bring it back.", date.LocalDateTime.ToString("D", Texts.Culture))
                + (draft ? " " + Texts.Get("It has an unfinished change, which is kept.") : "");
            Show(_found is not null ? ImportedPanel : AppBuilder.LoadState(history.AppFolder) is null ? null : AppPanel);
        }
        else if (draft)
        {
            var state = AppBuilder.LoadState(history.DraftFolder);
            var finished = state?.Stage == BuildStage.Finished;
            ContinueButton.Visibility = state is null ? Visibility.Collapsed : Visibility.Visible;
            Status.Text = Texts.Get(finished ? "Your app is ready to try. It is not kept yet."
                : state is null ? "There is an unfinished change that DevHub can't continue."
                : state.Stage == BuildStage.WindowWorks ? "The app is written. DevHub still has to build it and run its checks."
                : "Building stopped before it finished. DevHub can continue from the last finished step.");
            if (Proof.Text.Length == 0) Proof.Text = TryingIsSafe + ReviewText(state?.Review);
            Show(finished ? TryPanel : PausedPanel);
        }
        else if (_plan is not null)
        {
            Status.Text = Texts.Get("Read the plan. Nothing is built until you agree.");
            PlanPanel.DataContext = _plan;
            string Who(string job) => Agents.NameOf(_plan.Team!.GetValueOrDefault(job, Agents.Claude.Id));
            TeamText.Text = _plan.Team is null ? "" : Texts.Get("Claude shared out the work. Checks: {0}. How the app works: {1}. Window: {2}.",
                Who(BuildRecord.Checks), Who(BuildRecord.Logic), Who(BuildRecord.Window));
            TeamText.Visibility = _plan.Team is null ? Visibility.Collapsed : Visibility.Visible;
            Show(PlanPanel);
        }
        else if (AppBuilder.LoadState(history.AppFolder) is not null)
        {
            Status.Text = Texts.Get("Your app is saved.");
            Show(AppPanel);
        }
        else if (_found is not null)
        {
            Status.Text = Texts.Get("This project was made outside DevHub.");
            Show(ImportedPanel);
        }
        else
        {
            Status.Text = Texts.Get("This project is empty. There is no app in it yet.");
            Show(IdeaPanel);
        }

        _tabs.Show(project, history.Versions().Select(v => new VersionRow(v, !v.IsCurrent && !draft && archivedAt is null)).ToList(),
            canCheck: !draft && archivedAt is null && AppBuilder.LoadState(history.AppFolder) is not null);
    }
}
