using System.Windows;
using System.Windows.Threading;

namespace MyApp;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // DevHub opens the app once to confirm that it starts. It then closes by itself.
        var testing = Environment.GetEnvironmentVariable("DEVHUB_OPEN_ONCE") == "1";
        DispatcherUnhandledException += (_, problem) =>
        {
            problem.Handled = true;
            if (testing) Fail(problem.Exception);
            else MessageBox.Show(problem.Exception.Message, MainWindow?.Title ?? "", MessageBoxButton.OK, MessageBoxImage.Warning);
        };

        try
        {
            var window = new MainWindow();
            MainWindow = window;
            window.Show();
            if (testing) Dispatcher.BeginInvoke(() => Shutdown(0), DispatcherPriority.ApplicationIdle);
        }
        catch (Exception problem) when (testing)
        {
            Fail(problem);
        }
    }

    private static void Fail(Exception problem)
    {
        Console.Error.WriteLine((problem.InnerException ?? problem).ToString());
        Environment.Exit(1);
    }
}
