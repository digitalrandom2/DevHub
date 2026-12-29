using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DevHub.Core;

namespace DevHub.App.Pages;

/// <summary>One line in the list of saved versions.</summary>
public sealed record VersionRow(AppVersion Version, bool CanGoBack)
{
    public string When => Version.SavedAt.LocalDateTime.ToString("f", Texts.Culture);
    public string GoBackLabel => Texts.Get("Go back to {0}, saved {1}", Version.Name, When);
    public Visibility GoBackVisibility => CanGoBack ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CurrentVisibility => Version.IsCurrent ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>What a screen reader says for this line.</summary>
    public override string ToString() => Version.IsCurrent ? $"{Version.Name}, {When}, {Texts.Get("In use now")}" : $"{Version.Name}, {When}";
}

public sealed record FeatureRow(Feature Feature)
{
    /// <summary>What a screen reader says for this line.</summary>
    public override string ToString() => $"{Text}, {Status}";

    public string Text => $"{Feature.Number}. {Feature.Text}";
    public string Status => Texts.Get(Feature.Status switch
    {
        FeatureStatus.InDevelopment => "Being built",
        FeatureStatus.Untested => "Not tested",
        FeatureStatus.TestPassed => "✓ Test passed",
        FeatureStatus.TestFailed => "✕ Test failed",
        FeatureStatus.Blocked => "Stuck",
        FeatureStatus.Accepted => "✓ Tested and kept",
        _ => "Planned",
    });
}

/// <param name="First">True for the first step of a build.</param>
public sealed record StepRow(ProjectTask Task, bool First)
{
    public string RunTitle => Texts.Get("Started {0}", Task.StartedAt?.LocalDateTime.ToString("f", Texts.Culture) ?? "");
    public Visibility RunVisibility => First ? Visibility.Visible : Visibility.Collapsed;
    public string Title => Texts.Get(Task.Title);
    public string Agent => Task.Agent;
    public string? Problem => Task.Problem;
    public Visibility ProblemVisibility => Problem is null ? Visibility.Collapsed : Visibility.Visible;
    public string Time => Task is { StartedAt: { } start, EndedAt: { } end } ? $"{(int)(end - start).TotalMinutes}:{(end - start).Seconds:00}" : "";
    public string State => Texts.Get(Task.State switch
    {
        TaskState.Running => "► Working",
        TaskState.Done => "✓ Done",
        TaskState.Failed => "✕ Problem",
        TaskState.Stopped => "Stopped",
        TaskState.Skipped => "Skipped",
        _ => "Waiting",
    });
}

/// <summary>A project's versions, features, build steps, and its checks and files.</summary>
public partial class ProjectTabs : UserControl
{
    private readonly MainWindow _shell;
    private Project? _project;
    private bool _waiting;

    public ProjectTabs(MainWindow shell)
    {
        InitializeComponent();
        _shell = shell;
        shell.Services.Memory.Changed += Later;
        shell.Closed += (_, _) => shell.Services.Memory.Changed -= Later;
    }

    /// <summary>Shows changes made by a build that is running, but not more often than the screen can use.</summary>
    private void Later() => Dispatcher.BeginInvoke(() =>
    {
        if (_waiting) return;
        _waiting = true;
        Dispatcher.BeginInvoke(() => { _waiting = false; Fill(); }, DispatcherPriority.Background);
    });

    internal void Show(Project project, IReadOnlyList<VersionRow> versions, bool canCheck)
    {
        if (_project?.Id != project.Id)
        {
            CheckResult.Text = "";
            Tabs.SelectedIndex = 0;
        }
        _project = project;
        Versions.ItemsSource = versions;
        CheckAgainButton.Visibility = LastCheck.Visibility = canCheck ? Visibility.Visible : Visibility.Collapsed;
        // A ZIP would not hold the code of a GitHub app, so it isn't offered there.
        ExportButton.Visibility = ExportNote.Visibility = project.GitHub is null ? Visibility.Visible : Visibility.Collapsed;
        Fill();
    }

    /// <summary>Stops following a project that was closed.</summary>
    internal void Leave() => _project = null;

    internal void SetWorking(bool working) => Versions.IsEnabled = CheckAgainButton.IsEnabled = ExportButton.IsEnabled = !working;

    private void Fill()
    {
        if (_project is not { } project) return;
        var memory = _shell.Services.Memory;
        var features = memory.Features(project.Id);
        Features.ItemsSource = features.Select(f => new FeatureRow(f)).ToList();
        FeaturesNote.Text = Texts.Get(features.Count > 0
            ? "A test result only changes when DevHub really runs the test."
            : "There are no features yet. They come from the plan you agree to.");

        string? run = null;
        var steps = new List<StepRow>();
        foreach (var task in memory.Tasks(project.Id))
        {
            steps.Add(new StepRow(task, task.Run != run));
            run = task.Run;
        }
        // The first step may have been skipped, so give the title the first time that is known.
        Steps.ItemsSource = steps.Select(s => s.First
            ? s with { Task = s.Task with { StartedAt = s.Task.StartedAt ?? steps.Where(o => o.Task.Run == s.Task.Run).Min(o => o.Task.StartedAt) } } : s).ToList();
        StepsNote.Text = steps.Count > 0 ? "" : Texts.Get("Each build shows its steps here.");
        StepsNote.Visibility = steps.Count > 0 ? Visibility.Collapsed : Visibility.Visible;

        var last = memory.Evidence(project.Id).Select(e => (DateTimeOffset?)e.At).FirstOrDefault();
        LastCheck.Text = last is null ? Texts.Get("DevHub has no test results for this project yet.") : Texts.Get("Last tested: {0}", last.Value.LocalDateTime.ToString("f", Texts.Culture));
        Files.ItemsSource = memory.Artifacts(project.Id).Take(5)
            .Select(a => $"{a.At.LocalDateTime.ToString("g", Texts.Culture)}  {a.Path}  ({a.Size / 1024.0:N0} KB)\nSHA-256 {a.Sha256}").ToList();
    }

    private void GoBack_Click(object sender, RoutedEventArgs e) => _shell.GoBack(((VersionRow)((FrameworkElement)sender).DataContext).Version);

    private void CheckAgain_Click(object sender, RoutedEventArgs e)
    {
        CheckResult.Text = "";
        _shell.CheckAgain(results => CheckResult.Text = Texts.Get("{0} of {1} checks passed.", results.Count(r => r.Passed), results.Count)
            + string.Concat(results.Where(r => !r.Passed).Select(r => $"\n{r.Name}: {r.Problem}")));
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_project is not { } project || _shell.PickSave($"{project.Name} {DateTime.Now:yyyy-MM-dd}.zip") is not { } file) return;
        _shell.Run(cancel => Task.FromResult(_shell.Services.Library.ExportZip(project, file, cancel)), _ => { });
    }
}
