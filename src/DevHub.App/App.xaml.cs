using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using DevHub.Core;

namespace DevHub.App;

public partial class App : Application
{
    private Mutex? _only;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // DEVHUB_HOME keeps a test run away from the owner's settings and projects.
        var other = Environment.GetEnvironmentVariable("DEVHUB_HOME");
        var home = other is { Length: > 0 } ? Path.Combine(other, "settings")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Digital Random", "DevHub");
        // Not in Documents, because OneDrive often syncs that folder and locks files while DevHub changes them.
        var projects = other is { Length: > 0 } ? Path.Combine(other, "projects")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "DevHub Projects");

        // Two DevHubs on the same files would each think that the other's work had stopped.
        _only = new Mutex(true, "DevHub-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(home.ToUpperInvariant())))[..16], out var first);
        if (!first)
        {
            MessageBox.Show("DevHub is already open.", "DevHub", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(0);
            return;
        }

        try
        {
            new MainWindow(Services.Create(home, projects)).Show();
        }
        catch (Exception problem)
        {
            MessageBox.Show(global::DevHub.App.MainWindow.Explain(problem), "DevHub can't start", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown(1);
        }
    }
}
