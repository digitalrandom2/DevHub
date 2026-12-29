using System.Windows;
using System.Windows.Controls;
using DevHub.Core;

namespace DevHub.App.Pages;

/// <summary>Language, colors and the projects folder. Shown at the first start and in Settings.</summary>
public partial class ChoicesView : UserControl
{
    private readonly MainWindow _shell;

    public ChoicesView(MainWindow shell)
    {
        InitializeComponent();
        _shell = shell;
        var settings = shell.Services.Settings;
        (settings.Language == Core.Language.Khmer ? KhmerChoice : EnglishChoice).IsChecked = true;
        (settings.Look switch { Look.Light => LightLook, Look.Dark => DarkLook, _ => SystemLook }).IsChecked = true;
        Folder.Text = shell.Services.Library.ProjectsFolder;
    }

    private void Language_Click(object sender, RoutedEventArgs e)
    {
        var language = KhmerChoice.IsChecked == true ? Core.Language.Khmer : Core.Language.English;
        if (language == _shell.Services.Settings.Language) return;
        _shell.Run(_ => { _shell.Services.Settings.Language = language; return Task.FromResult(true); }, _ => _shell.Reopen());
    }

    private void Look_Click(object sender, RoutedEventArgs e)
    {
        var look = LightLook.IsChecked == true ? Look.Light : DarkLook.IsChecked == true ? Look.Dark : Look.System;
        _shell.Run(_ => { _shell.Services.Settings.Look = look; return Task.FromResult(true); }, _ => _shell.UseLook());
    }

    private void Folder_Click(object sender, RoutedEventArgs e)
    {
        if (_shell.PickFolder() is not { } folder) return;
        _shell.Run(_ =>
        {
            _shell.Services.Library.UseFolder(folder);
            _shell.Services.Settings.ProjectsFolder = _shell.Services.Library.ProjectsFolder;
            return Task.FromResult(true);
        }, _ =>
        {
            Folder.Text = _shell.Services.Library.ProjectsFolder;
            _shell.ShowProjects(null);
        });
    }
}
