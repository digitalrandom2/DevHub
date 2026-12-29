using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DevHub.Core;

namespace DevHub.App.Pages;

/// <summary>The first page: where things stand, and every way to start a project.</summary>
public partial class HomePage : UserControl
{
    private readonly MainWindow _shell;

    public HomePage(MainWindow shell)
    {
        InitializeComponent();
        _shell = shell;
        var projects = shell.Services.Library.All();
        var real = projects.Count(p => p.Real && p.ArchivedAt is null);
        var archived = projects.Count(p => p.ArchivedAt is not null);
        Summary.Text = Texts.Get("Real projects: {0}. Test projects: {1}. In the archive: {2}.", real, projects.Count - real - archived, archived)
            + "\n" + (shell.Services.Settings.LastBackup is { } date
                ? Texts.Get("Last full backup: {0}", date.LocalDateTime.ToString("f", Texts.Culture))
                : Texts.Get("Nothing is backed up from this PC yet."));
        Recent.ItemsSource = shell.Services.Memory.Events(limit: 6).Select(e => new EventRow(e, null)).ToList();
    }

    private void ProjectName_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Create_Click(sender, e);
    }

    private void Create_Click(object sender, RoutedEventArgs e)
    {
        var name = ProjectName.Text;
        _shell.Run(_ => Task.FromResult(_shell.Services.Library.Create(name)), project => _shell.ShowProjects(project.Id));
    }

    private void Sample_Click(object sender, RoutedEventArgs e)
    {
        var name = Texts.Get("Sample shopping list");
        _shell.Run(_ =>
        {
            var project = _shell.Services.Library.Create(name);
            var history = _shell.Services.Library.Open(project);
            history.StartDraft();
            AppBuilder.PrepareSample(history.DraftFolder);
            return Task.FromResult(project);
        }, project => _shell.ShowProjects(project.Id));
    }

    private void ImportFolder_Click(object sender, RoutedEventArgs e) => Import(_shell.PickFolder());

    private void ImportZip_Click(object sender, RoutedEventArgs e) => Import(_shell.PickZip());

    private void Import(string? source)
    {
        if (source is null) return;
        _shell.Run(cancel => Task.FromResult(_shell.Services.Library.Import(source, cancel)), report =>
        {
            _shell.ShowProjects(report.Project.Id);
            if (report.LeftOut.Count > 0)
            {
                _shell.AfterOpening = Texts.Get("Imported {0} files. {1} were left out:", report.Found.Files, report.LeftOut.Count)
                    + string.Concat(report.LeftOut.Take(5).Select(l => $"\n{l}"))
                    + (report.LeftOut.Count > 5 ? "\n" + Texts.Get("The full list is in Activity.") : "");
            }
        });
    }
}
