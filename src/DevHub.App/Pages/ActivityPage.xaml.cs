using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DevHub.Core;

namespace DevHub.App.Pages;

/// <summary>One line of activity or one search result.</summary>
public sealed record EventRow(string When, string Level, string? Project, string Text, string? ProjectId)
{
    public EventRow(AuditEvent e, string? project) : this(
        e.At.LocalDateTime.ToString("g", Texts.Culture),
        e.Level == EventLevel.Info ? "" : Texts.Get(e.Level == EventLevel.Error ? "Problem" : "Notice"), project, e.Text, e.ProjectId) { }

    public string FirstLine => Text.Split('\n')[0];

    /// <summary>What a screen reader says for this line.</summary>
    public override string ToString() => string.Join(", ", new[] { When, Level, Project, FirstLine }.Where(part => part is { Length: > 0 }));
}

/// <summary>The log, with search.</summary>
public partial class ActivityPage : UserControl
{
    private readonly MainWindow _shell;

    public ActivityPage(MainWindow shell)
    {
        InitializeComponent();
        _shell = shell;
        Fill();
    }

    private void Fill()
    {
        var names = _shell.Services.Library.All().ToDictionary(p => p.Id, p => p.Name);
        string? Name(string? id) => id is not null && names.TryGetValue(id, out var name) ? name : null;
        ProblemsOnly.IsEnabled = Words.Text.Trim().Length == 0;
        var rows = Words.Text.Trim().Length > 0
            ? _shell.Services.Memory.Search(Words.Text).Select(h => new EventRow(Texts.Get(h.Where), "", Name(h.ProjectId), h.Text, h.ProjectId)).ToList()
            : _shell.Services.Memory.Events(problemsOnly: ProblemsOnly.IsChecked == true).Select(e => new EventRow(e, Name(e.ProjectId))).ToList();
        Lines.ItemsSource = rows;
        Nothing.Text = Texts.Get(Words.Text.Trim().Length > 0 ? "Nothing was found." : "Nothing here.");
        Nothing.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Changed_Click(object sender, RoutedEventArgs e) => Fill();

    private void Words_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Fill();
    }

    private void Lines_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var row = Lines.SelectedItem as EventRow;
        DetailsBox.Visibility = row is null ? Visibility.Collapsed : Visibility.Visible;
        Full.Text = row?.Text ?? "";
        OpenProjectButton.Visibility = row?.Project is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (Lines.SelectedItem is EventRow { ProjectId: { } id }) _shell.ShowProjects(id);
    }
}
