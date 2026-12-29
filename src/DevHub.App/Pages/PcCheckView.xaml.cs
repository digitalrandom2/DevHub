using System.Windows;
using System.Windows.Controls;
using DevHub.Core;

namespace DevHub.App.Pages;

/// <summary>One line of the PC check.</summary>
public sealed record FactRow(SystemFact Fact)
{
    public string State => Texts.Get(Fact.State switch
    {
        FactState.Good => "✓ Ready",
        FactState.Missing => "✕ Needed",
        FactState.Optional => "Optional",
        _ => "? Unknown",
    });
    public string Name => Texts.Get(Fact.Name);
    public string Details => Fact.Next is null ? Fact.Found : $"{Fact.Found} {Fact.Next}";
    public Visibility LinkVisibility => Fact.Link is null ? Visibility.Collapsed : Visibility.Visible;
}

/// <summary>Shows what is really on this PC.</summary>
public partial class PcCheckView : UserControl
{
    private readonly MainWindow _shell;

    /// <summary>The last results, also used in the diagnostics file.</summary>
    public IReadOnlyList<SystemFact> Results { get; private set; } = [];

    public PcCheckView(MainWindow shell)
    {
        InitializeComponent();
        _shell = shell;
    }

    private void Check_Click(object sender, RoutedEventArgs e)
    {
        var progress = new Progress<string>(step => Step.Text = Texts.Get(step));
        _shell.Run(cancel => _shell.Services.Check.RunAsync(progress, cancel), facts =>
        {
            Results = facts;
            Facts.ItemsSource = facts.Select(f => new FactRow(f)).ToList();
        }, finished: () => Dispatcher.BeginInvoke(() => Step.Text = ""));
    }

    private void Link_Click(object sender, RoutedEventArgs e) => MainWindow.OpenLink(((FactRow)((FrameworkElement)sender).DataContext).Fact.Link);
}
