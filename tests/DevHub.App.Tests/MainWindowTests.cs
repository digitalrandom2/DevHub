using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DevHub.Core;
using DevHub.Core.Tests;

namespace DevHub.App.Tests;

/// <summary>Clicks through the real window. Runs on Windows only.</summary>
public sealed class MainWindowTests
{
    [Fact]
    public void The_owner_can_describe_build_try_keep_change_and_go_back()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { ClickThrough(); }
            catch (Exception e) { failure = e; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(4)), "The window stopped responding.");
        if (failure is not null) throw new Xunit.Sdk.XunitException(failure.ToString());
    }

    private static void ClickThrough()
    {
        var temp = Directory.CreateTempSubdirectory("devhub-ui-").FullName;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        ProjectLibrary Library() => new(Path.Combine(temp, "settings"), Path.Combine(temp, "projects"));

        var ai = new ScriptedAi(
            StockApp.Plan,
            StockApp.EmptyLogic + StockApp.Checks, StockApp.Logic(), StockApp.Window(),
            StockApp.Logic(), StockApp.Window(title: "New title"));

        var codex = new ScriptedAi(
            """{"faults": ["The title is unclear"]}""", StockApp.Window(title: "Clear title"),
            """{"faults": []}""");
        var account = new FolderAccount(Path.Combine(temp, "github"));
        var settings = new Settings(Path.Combine(temp, "settings.json"));

        var window = new MainWindow(Library(), ai, new AppToolchain(), codex, settings, account) { Confirm = _ => true };
        window.Show();
        Settle(window);

        // Codex stays off when it can't be used, and turns on when it can.
        var choice = Find<CheckBox>(window, "CodexChoice");
        void Choose() { choice.IsChecked = choice.IsChecked != true; choice.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Settle(window); }
        codex.NotReady = new DevHubException("Codex isn't signed in.", "Sign in.");
        Choose();
        Assert.False(choice.IsChecked);
        Assert.Contains("isn't signed in", Find<TextBlock>(window, "NoticeText").Text);
        codex.NotReady = null;
        Choose();
        NoProblem(window);
        Assert.True(choice.IsChecked);
        Assert.True(settings.UseCodex);
        Screenshot(window, "1-welcome");

        // An empty name is explained instead of crashing.
        Click(window, "CreateButton");
        Assert.Equal(Visibility.Visible, Find<Border>(window, "Notice").Visibility);
        Assert.Contains("Your saved work is safe", Find<TextBlock>(window, "NoticeText").Text);

        Find<TextBox>(window, "ProjectName").Text = "បញ្ជីទិញទំនិញ";
        Click(window, "CreateButton");
        var project = Assert.Single(Library().All());
        Assert.Equal(project.Name, Find<TextBlock>(window, "Heading").Text);
        Assert.Contains("There is no app in it yet", Find<TextBlock>(window, "Status").Text);

        Find<TextBox>(window, "Idea").Text = "កម្មវិធីគ្រប់គ្រងសន្និធិទំនិញ";
        Screenshot(window, "2-describe");
        Click(window, "PlanButton");
        Screenshot(window, "3-plan");
        Click(window, "BuildButton", () => Screenshot(window, "4-building"));
        NoProblem(window);
        Assert.Contains("All 3 checks passed", Find<TextBlock>(window, "Proof").Text);
        Assert.Contains("fixed them:\n- The title is unclear", Find<TextBlock>(window, "Proof").Text);
        Screenshot(window, "5-ready");

        // Trying opens the real app. Keeping closes it first.
        Click(window, "TryButton");
        NoProblem(window);
        Click(window, "KeepButton");
        NoProblem(window);
        var layout = Path.Combine(project.Folder, "app", "App", "MainWindow.xaml");
        Assert.Contains("Clear title", File.ReadAllText(layout));
        Assert.False(Directory.Exists(Path.Combine(project.Folder, "draft")));

        Find<TextBox>(window, "ChangeText").Text = "Change the title";
        Screenshot(window, "6-kept");
        Click(window, "ChangeButton");
        NoProblem(window);
        Click(window, "KeepButton");
        NoProblem(window);
        Assert.Contains("New title", File.ReadAllText(layout));

        // The version below the current one.
        var versions = Find<ListBox>(window, "Versions");
        Assert.Equal(["Change the title", "First version", "Empty project"], versions.Items.Cast<VersionRow>().Select(v => v.Version.Name));
        var row = (ListBoxItem)versions.ItemContainerGenerator.ContainerFromIndex(1);
        Press(window, Descendants(row).OfType<Button>().Single());
        Assert.DoesNotContain("New title", File.ReadAllText(layout));
        Assert.Equal(4, versions.Items.Count);
        window.Close();

        // A new window shows the same project and versions.
        var again = new MainWindow(Library(), ai, new AppToolchain(), codex, settings, account);
        again.Show();
        Settle(again);
        Assert.Equal(4, Find<ListBox>(again, "Versions").Items.Count);

        // An archived project leaves the list, can be looked at but not changed, and comes back as it was.
        Click(again, "ArchiveButton");
        NoProblem(again);
        Assert.Empty(Find<ListBox>(again, "Projects").Items);
        Assert.Contains("Nothing was deleted", Find<TextBlock>(again, "Welcome").Text);
        Assert.Equal("Archive (1)", Find<Button>(again, "SwitchListButton").Content);
        Click(again, "SwitchListButton");
        Find<ListBox>(again, "Projects").SelectedIndex = 0;
        Settle(again);
        Assert.StartsWith("In the archive since", Find<TextBlock>(again, "Status").Text);
        Assert.True(Find<Button>(again, "OpenButton").IsVisible);
        Assert.False(Find<Button>(again, "ChangeButton").IsVisible);
        Assert.All(Find<ListBox>(again, "Versions").Items.Cast<VersionRow>(), v => Assert.False(v.CanGoBack));
        Screenshot(again, "7-archive");
        Click(again, "ArchiveButton");
        NoProblem(again);
        Assert.Equal(project.Name, Find<TextBlock>(again, "Heading").Text);
        Assert.True(Find<Button>(again, "ChangeButton").IsVisible);
        Assert.Equal(4, Find<ListBox>(again, "Versions").Items.Count);

        // Back up, then bring everything back on a "new PC" with its own empty DevHub.
        Click(again, "BackupButton");
        Click(again, "BackUpNowButton");
        NoProblem(again);
        Assert.StartsWith("Backed up 1 project.", Find<TextBlock>(again, "BackupResult").Text);
        Assert.StartsWith("Last full backup", Find<TextBlock>(again, "LastBackup").Text);
        Screenshot(again, "8-backup");
        again.Close();

        var newPc = Path.Combine(temp, "new-pc");
        var moved = new MainWindow(new ProjectLibrary(Path.Combine(newPc, "settings"), Path.Combine(newPc, "projects")), ai, new AppToolchain(),
            codex, new Settings(Path.Combine(newPc, "settings.json")), account);
        moved.Show();
        Settle(moved);
        Click(moved, "BackupButton");
        Click(moved, "BringBackButton");
        NoProblem(moved);
        Assert.StartsWith("Brought back 1 project.", Find<TextBlock>(moved, "BackupResult").Text);
        Find<ListBox>(moved, "Projects").SelectedIndex = 0;
        Settle(moved);
        Assert.Equal(project.Name, Find<TextBlock>(moved, "Heading").Text);
        Assert.Equal(Visibility.Collapsed, Find<StackPanel>(moved, "BackupPanel").Visibility);
        Assert.Equal(4, Find<ListBox>(moved, "Versions").Items.Count);
        // The app was not part of the backup's build files, so opening it builds it again.
        Click(moved, "OpenButton");
        NoProblem(moved);
        foreach (var opened in System.Diagnostics.Process.GetProcessesByName("MyApp").Where(p => p.MainModule!.FileName.StartsWith(newPc, StringComparison.OrdinalIgnoreCase)))
            opened.Kill();
        moved.Close();
    }

    private static void NoProblem(MainWindow window) =>
        Assert.True(Find<Border>(window, "Notice").Visibility == Visibility.Collapsed, Find<TextBlock>(window, "NoticeText").Text);

    private static T Find<T>(MainWindow window, string name) where T : class => (T)window.FindName(name);

    private static void Click(MainWindow window, string name, Action? meanwhile = null) => Press(window, Find<Button>(window, name), meanwhile);

    private static void Press(MainWindow window, Button button, Action? meanwhile = null)
    {
        Assert.True(button.IsVisible && button.IsEnabled, $"\"{button.Content}\" can't be clicked.");
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        if (meanwhile is not null)
        {
            Idle(window);
            meanwhile();
        }
        Settle(window);
    }

    /// <summary>Lets the window work until it is ready for the next click.</summary>
    private static void Settle(MainWindow window)
    {
        do Idle(window);
        while (window.IsWorking);
        // Opening a new project starts just after creating it ends.
        Idle(window);
        while (window.IsWorking) Idle(window);
        window.UpdateLayout();
    }

    private static void Idle(MainWindow window)
    {
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Thread.Sleep(10);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var deeper in Descendants(child)) yield return deeper;
        }
    }

    private static void Screenshot(MainWindow window, string name)
    {
        var folder = Environment.GetEnvironmentVariable("DEVHUB_SCREENSHOTS");
        if (string.IsNullOrEmpty(folder)) return;
        Directory.CreateDirectory(folder);
        var content = (FrameworkElement)window.Content;
        var width = content.ActualWidth + content.Margin.Left + content.Margin.Right;
        var height = content.ActualHeight + content.Margin.Top + content.Margin.Bottom;
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(window.Background, null, new Rect(0, 0, width, height));
            drawing.DrawRectangle(new VisualBrush(content) { Stretch = Stretch.None }, null,
                new Rect(content.Margin.Left, content.Margin.Top, content.ActualWidth, content.ActualHeight));
        }
        var image = new RenderTargetBitmap((int)width * 2, (int)height * 2, 192, 192, PixelFormats.Pbgra32);
        image.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(Path.Combine(folder, name + ".png"));
        encoder.Save(file);
    }
}
