using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DevHub.Core;

namespace DevHub.App.Tests;

/// <summary>Clicks through the real window. Runs on Windows only.</summary>
public sealed class MainWindowTests
{
    [Fact]
    public void The_owner_can_create_change_keep_and_go_back()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { ClickThrough(); }
            catch (Exception e) { failure = e; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(1)), "The window stopped responding.");
        if (failure is not null) throw new Xunit.Sdk.XunitException(failure.ToString());
    }

    private static void ClickThrough()
    {
        var temp = Directory.CreateTempSubdirectory("devhub-ui-").FullName;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        ProjectLibrary Library() => new(Path.Combine(temp, "settings"), Path.Combine(temp, "projects"));

        var window = new MainWindow(Library()) { Confirm = _ => true };
        window.Show();
        Settle(window);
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

        SaveChange(window, project, "one", "Added the first screen");
        Assert.Equal("Your app is saved.", Find<TextBlock>(window, "Status").Text);
        SaveChange(window, project, "two", "Made the buttons bigger");
        Screenshot(window, "2-versions");

        // The version below the current one.
        var versions = Find<ListBox>(window, "Versions");
        var row = (ListBoxItem)versions.ItemContainerGenerator.ContainerFromIndex(1);
        Press(window, Descendants(row).OfType<Button>().Single());
        Assert.Equal("one", File.ReadAllText(Path.Combine(project.Folder, "app", "main.txt")));
        Assert.Equal(4, versions.Items.Count);

        Click(window, "StartButton");
        Screenshot(window, "3-changing");
        Click(window, "DiscardButton");
        Assert.False(Directory.Exists(Path.Combine(project.Folder, "draft")));
        window.Close();

        // A new window shows the same project and versions.
        var again = new MainWindow(Library());
        again.Show();
        Settle(again);
        Assert.Equal(4, Find<ListBox>(again, "Versions").Items.Count);
        again.Close();
    }

    private static void SaveChange(MainWindow window, Project project, string text, string name)
    {
        Click(window, "StartButton");
        File.WriteAllText(Path.Combine(project.Folder, "draft", "main.txt"), text);
        Find<TextBox>(window, "VersionName").Text = name;
        Click(window, "KeepButton");
        Assert.Equal(text, File.ReadAllText(Path.Combine(project.Folder, "app", "main.txt")));
    }

    private static T Find<T>(MainWindow window, string name) where T : class => (T)window.FindName(name);

    private static void Click(MainWindow window, string name) => Press(window, Find<Button>(window, name));

    private static void Press(MainWindow window, Button button)
    {
        Assert.True(button.IsVisible && button.IsEnabled, $"\"{button.Content}\" can't be clicked.");
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Settle(window);
    }

    /// <summary>Lets the window work until it is ready for the next click.</summary>
    private static void Settle(MainWindow window)
    {
        var root = Find<Grid>(window, "Root");
        do
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Thread.Sleep(10);
        }
        while (!root.IsEnabled);
        window.UpdateLayout();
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
