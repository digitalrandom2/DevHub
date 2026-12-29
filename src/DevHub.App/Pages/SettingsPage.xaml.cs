using System.IO;
using System.Windows;
using System.Windows.Controls;
using DevHub.Core;

namespace DevHub.App.Pages;

public sealed record PermissionRow(string Command, string Label, bool Allowed);

/// <summary>The owner's choices. The first start shows the same page with an introduction.</summary>
public partial class SettingsPage : UserControl
{
    private readonly MainWindow _shell;
    private readonly PcCheckView _check;

    public SettingsPage(MainWindow shell, bool firstStart)
    {
        InitializeComponent();
        _shell = shell;
        Choices.Content = new ChoicesView(shell);
        PcCheck.Content = _check = new PcCheckView(shell);
        PageTitle.Text = Texts.Get(firstStart ? "Welcome to DevHub" : "Settings");
        Intro.Text = firstStart ? Texts.Get("Choose how DevHub looks, then check this PC. You can change everything later in Settings.") : "";
        Intro.Visibility = FirstStart.Visibility = firstStart ? Visibility.Visible : Visibility.Collapsed;
        Later.Visibility = firstStart ? Visibility.Collapsed : Visibility.Visible;
        About.Text = $"Digital Random | DevHub {Diagnostics.Version}";
        ShowPermissions();
    }

    private void ShowPermissions() => Permissions.ItemsSource =
        _shell.Services.Commands.Permissions().Select(p => new PermissionRow(p.Command, Texts.Get(p.Why), p.Allowed)).ToList();

    private void Permission_Click(object sender, RoutedEventArgs e)
    {
        var box = (CheckBox)sender;
        var (row, allowed) = ((PermissionRow)box.DataContext, box.IsChecked == true);
        _shell.Run(_ => { _shell.Services.Commands.SetPermission(row.Command, allowed); return Task.FromResult(true); }, _ => { }, finished: ShowPermissions);
    }

    private void Start_Click(object sender, RoutedEventArgs e) =>
        _shell.Run(_ => { _shell.Services.Settings.SetupDone = true; return Task.FromResult(true); }, _ => _shell.GoHome());

    private void Diagnostics_Click(object sender, RoutedEventArgs e)
    {
        if (_shell.PickSave($"DevHub help {DateTime.Now:yyyy-MM-dd}.txt") is not { } file) return;
        var known = _check.Results;
        _shell.Run(async cancel =>
        {
            var facts = known.Count > 0 ? known : await _shell.Services.Check.RunAsync(null, cancel);
            try { await File.WriteAllTextAsync(file, Diagnostics.Write(facts, _shell.Services.Memory), cancel); }
            catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
            {
                throw new DevHubException("The help file couldn't be saved.", "Choose another folder, then try again.", inner: problem);
            }
            return file;
        }, saved => Saved.Text = Texts.Get("Saved: {0}", saved));
    }
}
