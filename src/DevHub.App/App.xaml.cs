using System.IO;
using System.Windows;
using DevHub.Core;

namespace DevHub.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var settings = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Digital Random", "DevHub");
        // Not in Documents, because OneDrive often syncs that folder and locks files while DevHub changes them.
        var projects = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "DevHub Projects");
        try
        {
            new MainWindow(new ProjectLibrary(settings, projects), new LocalAiEngine(), new AppToolchain(),
                new CodexEngine(), new Settings(Path.Combine(settings, "settings.json")), new GitHubAccount()).Show();
        }
        catch (Exception problem)
        {
            MessageBox.Show(global::DevHub.App.MainWindow.Explain(problem), "DevHub can't start", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown(1);
        }
    }
}
