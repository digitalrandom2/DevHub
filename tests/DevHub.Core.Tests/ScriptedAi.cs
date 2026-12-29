namespace DevHub.Core.Tests;

/// <summary>Stands in for the AI in tests only. Gives prepared answers in order and records what it was asked.</summary>
public sealed class ScriptedAi(params string[] answers) : IReviewEngine
{
    /// <summary>Stands for an answer that was cut off.</summary>
    public const string TooLong = "too long";

    private readonly Queue<string> _answers = new(answers);
    public List<string> Requests { get; } = [];

    /// <summary>Why it can't be used, if it can't.</summary>
    public DevHubException? NotReady { get; set; }

    public Task EnsureReadyAsync(CancellationToken cancel) => NotReady is null ? Task.CompletedTask : Task.FromException(NotReady);

    public Task<string> AskAsync(string instructions, string request, IProgress<int>? progress, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        Requests.Add(request);
        var answer = _answers.Dequeue();
        return answer == TooLong ? throw new AnswerTooLongException("test") : Task.FromResult(answer);
    }
}

/// <summary>A small stock app, as a good AI would write it.</summary>
public static class StockApp
{
    public const string Plan = """
        Here is the plan:
        {"name": "ស្តុកទំនិញ", "summary": "Keeps a list of goods.", "screen": "A list and an add button.",
         "promises": ["Adding 10 cups shows 10 cups", "Selling 3 of 10 cups leaves 7", "Goods are still there after a restart"]}
        """;

    public static string File(string path, string content) => $"FILE: {path}\n```csharp\n{content}\n```\n";

    public static readonly string EmptyLogic = File("Logic/AppLogic.cs", """
        namespace MyApp;
        public sealed class AppLogic
        {
            public AppLogic() { }
            public void Add(string name, int count) => throw new NotImplementedException();
            public void Sell(string name, int count) => throw new NotImplementedException();
            public int CountOf(string name) => throw new NotImplementedException();
        }
        """);

    public const string ChecksCode = """
        using MyApp;
        namespace MyApp.Checks;
        public static class AllChecks
        {
            [Promise(1)] public static void Adds() { var a = new AppLogic(); a.Add("cups", 10); Expect.Equal(10, a.CountOf("cups")); }
            [Promise(2)] public static void Sells() { var a = new AppLogic(); a.Add("cups", 10); a.Sell("cups", 3); Expect.Equal(7, a.CountOf("cups")); }
            [Promise(3)] public static void Remembers() { new AppLogic().Add("cups", 10); Expect.Equal(10, new AppLogic().CountOf("cups")); }
        }
        """;

    public static readonly string Checks = File("Checks/Checks.cs", ChecksCode);

    public static string Logic(string sell = "-") => File("Logic/AppLogic.cs", $$"""
        namespace MyApp;
        public sealed class AppLogic
        {
            private readonly Dictionary<string, int> _stock;
            public AppLogic() => _stock = Storage.Load<Dictionary<string, int>>("stock");
            public void Add(string name, int count) { _stock[name] = CountOf(name) + count; Storage.Save("stock", _stock); }
            public void Sell(string name, int count) { _stock[name] = CountOf(name) {{sell}} count; Storage.Save("stock", _stock); }
            public int CountOf(string name) => _stock.GetValueOrDefault(name);
        }
        """);

    public static string Window(string title = "ស្តុកទំនិញ", string handler = "Add_Click") =>
        File("App/MainWindow.xaml", $"""
            <Window x:Class="MyApp.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Title="{title}" Width="900" Height="640" FontSize="15">
                <StackPanel Margin="16">
                    <TextBlock x:Name="Total" />
                    <Button Content="+1" Click="{handler}" />
                </StackPanel>
            </Window>
            """) +
        File("App/MainWindow.xaml.cs", """
            using System.Windows;
            namespace MyApp;
            public partial class MainWindow : Window
            {
                private readonly AppLogic _logic = new();
                public MainWindow() { InitializeComponent(); Show(0); }
                private void Show(int _) => Total.Text = _logic.CountOf("cups").ToString();
                private void Add_Click(object sender, RoutedEventArgs e) { _logic.Add("cups", 1); Show(0); }
            }
            """);
}

/// <summary>A change to the made-up shop app of <see cref="FolderRepository"/>, as Codex would write it.</summary>
public static class ShopChange
{
    public const string Good = """
        EDIT: Shop/Stock.cs
        <<<<<<< FIND
        public static int Add(int a, int b) => a + b;
        =======
        public static int Add(int a, int b) => checked(a + b);
        >>>>>>> REPLACE
        NEW: Shop/Names.cs
        <<<<<<< FIND
        =======
        public static class Names { public const string Title = "ហាង"; }
        >>>>>>> REPLACE
        SUMMARY: Very large numbers are refused.
        """;
}
