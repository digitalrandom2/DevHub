using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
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
    private ProjectHistory? _history;
    private bool _refreshing;

    /// <summary>Asks before work is thrown away. Tests replace it.</summary>
    public Func<string, bool> Confirm { get; set; }

    public MainWindow(ProjectLibrary library)
    {
        InitializeComponent();
        _library = library;
        Confirm = question =>
            MessageBox.Show(this, question, "DevHub", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
        ShowProjects(null);
        if (Projects.Items.Count > 0) Projects.SelectedIndex = 0;
    }

    /// <summary>What happened, whether the work is safe, and what to do next.</summary>
    public static string Explain(Exception problem) => problem is DevHubException known
        ? $"{known.Message} {(known.WorkIsSafe ? "Your saved work is safe." : "Your saved work may be affected.")} {known.NextStep}"
        : $"Something unexpected went wrong. Close DevHub and open it again. Details: {problem.Message}";

    private void Create_Click(object sender, RoutedEventArgs e)
    {
        var name = ProjectName.Text;
        Run(() => _library.Create(name), project =>
        {
            ProjectName.Clear();
            ShowProjects(project.Id);
        });
    }

    private void Projects_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || Projects.SelectedItem is not Project project) return;
        _history = null;
        Details.Visibility = Visibility.Collapsed;
        Run(() => _library.Open(project), history =>
        {
            _history = history;
            Heading.Text = project.Name;
            VersionName.Clear();
            ShowProject();
        });
    }

    private void Start_Click(object sender, RoutedEventArgs e) => Change(history => history.StartDraft());

    private void Keep_Click(object sender, RoutedEventArgs e)
    {
        var name = VersionName.Text;
        Change(history => history.KeepDraft(name), VersionName.Clear);
    }

    private void Discard_Click(object sender, RoutedEventArgs e)
    {
        if (Confirm("Throw this change away? It can't be brought back. Your working app stays as it is."))
            Change(history => history.DiscardDraft(), VersionName.Clear);
    }

    private void GoBack_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is VersionRow row) Change(history => history.GoBackTo(row.Version.Id));
    }

    private void OpenApp_Click(object sender, RoutedEventArgs e) => OpenFolder(_history?.AppFolder);
    private void OpenDraft_Click(object sender, RoutedEventArgs e) => OpenFolder(_history?.DraftFolder);

    private void OpenFolder(string? folder)
    {
        if (folder is not null) Run(() => Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true }), _ => { });
    }

    private void Change(Action<ProjectHistory> action, Action? then = null)
    {
        if (_history is not { } history) return;
        Run(() => { action(history); return true; }, _ => { then?.Invoke(); ShowProject(); });
    }

    /// <summary>Runs work off the screen's thread, so the window never freezes, and explains any problem.</summary>
    private async void Run<T>(Func<T> work, Action<T> show)
    {
        Notice.Visibility = Visibility.Collapsed;
        Root.IsEnabled = false;
        try
        {
            show(await Task.Run(work));
        }
        catch (Exception problem)
        {
            NoticeText.Text = Explain(problem);
            Notice.Visibility = Visibility.Visible;
        }
        finally
        {
            Root.IsEnabled = true;
        }
    }

    private void ShowProjects(string? select)
    {
        var projects = _library.All();
        _refreshing = true;
        Projects.ItemsSource = projects;
        _refreshing = false;
        Welcome.Visibility = projects.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (select is not null) Projects.SelectedItem = projects.First(p => p.Id == select);
    }

    private void ShowProject()
    {
        if (_history is not { } history) return;
        var draft = history.HasDraft;
        Status.Text = draft
            ? "You have an unfinished change. Your working app stays as it is until you keep it."
            : Directory.EnumerateFileSystemEntries(history.AppFolder).Any()
                ? "Your app is saved."
                : "This project is empty. There is no app in it yet.";
        ReadyPanel.Visibility = draft ? Visibility.Collapsed : Visibility.Visible;
        DraftPanel.Visibility = draft ? Visibility.Visible : Visibility.Collapsed;
        Versions.ItemsSource = history.Versions().Select(v => new VersionRow(v, !v.IsCurrent && !draft)).ToList();
        Details.Visibility = Visibility.Visible;
    }
}
