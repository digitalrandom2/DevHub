using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DevHub.App.Pages;
using DevHub.Core;
using DevHub.Core.Tests;

namespace DevHub.App.Tests;

/// <summary>Stands in for the owner's GitHub account.</summary>
internal sealed class SampleGitHub(FolderRepository code) : IGitHubProjects
{
    public Task<BackupPlace> PlaceAsync(string fullName, CancellationToken cancel) => Task.FromResult(code.Place);

    public Task<string> ProposeAsync(string fullName, string branch, string into, string title, string text, CancellationToken cancel) =>
        Task.FromResult("https://github.com/sam/shop/pull/1");

    public Task<bool> MergeAsync(string fullName, SentChange change, CancellationToken cancel)
    {
        code.Merge(change);
        return Task.FromResult(true);
    }

    private static readonly DateTimeOffset Day = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    public Task<IReadOnlyList<GitHubProject>> ListAsync(CancellationToken cancel) => Task.FromResult<IReadOnlyList<GitHubProject>>(
        [new("sam/shop", "shop", true, false, "main", Day, "C#", "Counts what is in the shop"), new("sam/old", "old", false, true, "main", Day.AddYears(-1), null, null)]);

    public Task<GitHubDetails> DetailsAsync(GitHubProject project, CancellationToken cancel) => Task.FromResult(new GitHubDetails(
        [new("new-look", Day, "Change the colors"), new("main", Day.AddDays(-9), "First version")], 0, ["C#", "XAML"], "v1.0", Day.AddDays(-8), 1));

    public Task<GitHubBranchState> BranchAsync(GitHubProject project, string branch, CancellationToken cancel) => Task.FromResult(
        branch == "main" ? new GitHubBranchState(0, 0, null) : new GitHubBranchState(4, 0, new("Build", "failure", Day)));
}

/// <summary>Clicks through the real window. Runs on Windows only.</summary>
public sealed class MainWindowTests
{
    [Fact]
    public void The_owner_can_describe_build_try_keep_change_and_go_back() => OnScreen(ClickThrough);

    [Fact]
    public void The_first_start_sample_import_export_and_settings_work_in_both_languages() => OnScreen(Foundation);

    private static void OnScreen(Action test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { test(); }
            catch (Exception e) { failure = e; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(6)), "The window stopped responding.");
        if (failure is not null) throw new Xunit.Sdk.XunitException(failure.ToString());
    }

    private static void ClickThrough()
    {
        var temp = Directory.CreateTempSubdirectory("devhub-ui-").FullName;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var home = Path.Combine(temp, "settings");
        ProjectLibrary Library() => new(home, Path.Combine(temp, "projects"));

        var ai = new ScriptedAi(
            StockApp.Plan,
            StockApp.EmptyLogic + StockApp.Checks, StockApp.Logic(), StockApp.Window(),
            StockApp.Logic(), StockApp.Window(title: "New title"));

        var codex = new ScriptedAi(
            """{"faults": ["The title is unclear"]}""", StockApp.Window(title: "Clear title"),
            """{"faults": []}""");
        var account = new FolderAccount(Path.Combine(temp, "github"));
        var settings = new Settings(Path.Combine(home, "settings.json")) { SetupDone = true, Look = Look.Light };
        var claude = new ScriptedAi(StockApp.Plan.Replace("\"promises\"", "\"team\": {\"checks\": \"claude\", \"logic\": \"codex\", \"window\": \"codex\"}, \"promises\""));
        Services Start() => Services.Create(home, Path.Combine(temp, "projects"), ai, codex, account, claude: claude);

        var questions = new List<string>();
        var window = new MainWindow(Start()) { Confirm = q => { questions.Add(q); return true; } };
        window.Show();
        Settle(window);

        Screenshot(window, "1-home");
        // Codex stays off when it can't be used, and turns on when it can.
        Click(window, "AiButton");
        var choice = Find<CheckBox>(window, "CodexChoice");
        void Choose() { choice.IsChecked = choice.IsChecked != true; Settle(window); }
        codex.NotReady = new DevHubException("Codex isn't signed in.", "Sign in.");
        Choose();
        Assert.False(choice.IsChecked);
        Assert.Contains("isn't signed in", Find<TextBlock>(window, "NoticeText").Text);
        codex.NotReady = null;
        Choose();
        NoProblem(window);
        Assert.True(choice.IsChecked);
        Assert.True(settings.UseCodex);
        Click(window, "CheckAisButton");
        Assert.StartsWith("✓ Ready", Find<TextBlock>(window, "CodexState").Text);
        Assert.StartsWith("✓ Ready", Find<TextBlock>(window, "ClaudeState").Text);
        Screenshot(window, "1-ai");
        // The results are still there after another page. Magnitude helps Claude only when the owner turns that on.
        Click(window, "HomeButton");
        Click(window, "AiButton");
        Assert.StartsWith("✓ Ready", Find<TextBlock>(window, "ClaudeState").Text);
        Assert.StartsWith("Checked at", Find<TextBlock>(window, "CheckedAt").Text);
        choice = Find<CheckBox>(window, "MagnitudeChoice");
        Assert.False(choice.IsChecked);
        settings.Leader = Leader.Claude;
        string[] Helpers() => Task.Run(() => window.Services.TeamAsync(default)).GetAwaiter().GetResult().Helpers.Select(h => h.Agent.Name).ToArray();
        Assert.Equal(["Codex"], Helpers());
        Choose();
        NoProblem(window);
        Assert.True(choice.IsChecked);
        Assert.Equal(["Codex", "Magnitude"], Helpers());
        Choose();
        Assert.False(settings.UseMagnitude);
        settings.Leader = Leader.Magnitude;

        // An empty name is explained instead of crashing.
        Click(window, "HomeButton");
        Click(window, "CreateButton");
        Assert.Equal(Visibility.Visible, Find<Border>(window, "Notice").Visibility);
        Assert.Contains("Your saved work is safe", Find<TextBlock>(window, "NoticeText").Text);

        Find<TextBox>(window, "ProjectName").Text = "បញ្ជីទិញទំនិញ";
        Click(window, "CreateButton");
        var project = Assert.Single(Library().All());
        Assert.Equal(project.Name, Find<TextBlock>(window, "Heading").Text);
        Assert.Contains("There is no app in it yet", Find<TextBlock>(window, "Status").Text);

        Find<TextBox>(window, "Idea").Text = "កម្មវិធីគ្រប់គ្រងសន្និធិទំនិញ";
        // Claude can't be chosen while it isn't signed in. When it leads, the plan says who does each job.
        claude.NotReady = new DevHubException("Claude Code isn't signed in.", "Sign in.");
        ChooseLeader(window, "IdeaLeader", "ClaudeLeads");
        Assert.Contains("isn't signed in", Find<TextBlock>(window, "NoticeText").Text);
        Assert.Equal(Leader.Magnitude, settings.Leader);
        Assert.True(LeaderButton(window, "IdeaLeader", "MagnitudeLeads").IsChecked);
        claude.NotReady = null;
        ChooseLeader(window, "IdeaLeader", "ClaudeLeads");
        NoProblem(window);
        Assert.Equal(Leader.Claude, settings.Leader);
        Assert.NotEmpty(Find<TextBox>(window, "Idea").Text);
        Screenshot(window, "2-describe-claude");
        Click(window, "PlanButton");
        NoProblem(window);
        Assert.Equal("Claude shared out the work. Checks: Claude. How the app works: Codex. Window: Codex.", Find<TextBlock>(window, "TeamText").Text);
        Screenshot(window, "3-plan-claude");
        Click(window, "EditIdeaButton");
        ChooseLeader(window, "IdeaLeader", "MagnitudeLeads");
        Screenshot(window, "2-describe");
        Click(window, "PlanButton");
        Screenshot(window, "3-plan");
        Click(window, "BuildButton", () => Screenshot(window, "4-building"));
        NoProblem(window);
        Assert.Contains("Magnitude: Building the window", Find<ItemsControl>(window, "Steps").Items.Cast<TextBlock>().Select(t => t.Text));
        Assert.Contains("All 3 checks passed", Find<TextBlock>(window, "Proof").Text);
        Assert.Contains("fixed them:\n- The title is unclear", Find<TextBlock>(window, "Proof").Text);
        Tab(window, "StepsTab");
        var steps = Find<ItemsControl>(window, "Steps", inTabs: true).Items.Cast<StepRow>().ToList();
        Assert.Equal(5, steps.Count);
        Assert.All(steps, step => Assert.Equal(TaskState.Done, step.Task.State));
        Screenshot(window, "5-ready");

        // Trying opens the real app. Keeping closes it first.
        Click(window, "TryButton");
        NoProblem(window);
        Click(window, "KeepButton");
        NoProblem(window);
        var layout = Path.Combine(project.Folder, "app", "App", "MainWindow.xaml");
        Assert.Contains("Clear title", File.ReadAllText(layout));
        Tab(window, "FeaturesTab");
        Assert.All(Find<ItemsControl>(window, "Features").Items.Cast<FeatureRow>(), f => Assert.Equal(FeatureStatus.Accepted, f.Feature.Status));
        Screenshot(window, "6-features");
        Tab(window, "VersionsTab");
        Assert.False(Directory.Exists(Path.Combine(project.Folder, "draft")));

        Find<TextBox>(window, "ChangeText").Text = "Change the title";
        Screenshot(window, "6-kept");
        // DevHub asks before it changes a real project, and not before it changes a test.
        Assert.Empty(questions);
        Click(window, "RealButton");
        Assert.Equal("Real", Find<TextBlock>(window, "KindLabel").Text);
        Click(window, "ChangeButton");
        NoProblem(window);
        Click(window, "KeepButton");
        Assert.Contains("is a real project", Assert.Single(questions));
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
        var again = new MainWindow(Start());
        again.Show();
        Settle(again);
        Find<ListBox>(again, "Projects").SelectedIndex = 0;
        Settle(again);
        Assert.Equal(4, Find<ListBox>(again, "Versions").Items.Count);
        Assert.Equal("Real", Find<TextBlock>(again, "KindLabel").Text);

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
        Assert.StartsWith("Backed up projects: 1.", Find<TextBlock>(again, "BackupResult").Text);
        Assert.StartsWith("Last full backup", Find<TextBlock>(again, "LastBackup").Text);
        Screenshot(again, "8-backup");
        again.Close();

        var newPc = Path.Combine(temp, "new-pc");
        var movedHome = Path.Combine(newPc, "settings");
        _ = new Settings(Path.Combine(movedHome, "settings.json")) { SetupDone = true, Look = Look.Light };
        var moved = new MainWindow(Services.Create(movedHome, Path.Combine(newPc, "projects"), ai, codex, account));
        moved.Show();
        Settle(moved);
        Click(moved, "BackupButton");
        Click(moved, "BringBackButton");
        NoProblem(moved);
        Assert.StartsWith("Brought back projects: 1.", Find<TextBlock>(moved, "BackupResult").Text);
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

    /// <summary>Everything a new owner meets first, with the real app builder and no AI.</summary>
    private static void Foundation()
    {
        var temp = Directory.CreateTempSubdirectory("devhub-ui-").FullName;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var home = Path.Combine(temp, "settings");
        var github = new FolderRepository(Path.Combine(temp, "shop"));
        Services Start() => Services.Create(home, Path.Combine(temp, "projects"), new ScriptedAi(), new ScriptedAi(),
            new FolderAccount(Path.Combine(temp, "github")), new SampleGitHub(github), new ScriptedAi(ShopChange.Good));
        var window = new MainWindow(Start()) { Confirm = _ => true };
        window.Show();
        Settle(window);

        // The first start checks the real PC.
        Assert.Equal("Welcome to DevHub", Find<TextBlock>(window, "PageTitle").Text);
        Click(window, "CheckButton");
        NoProblem(window);
        var facts = Find<ItemsControl>(window, "Facts").Items.Cast<FactRow>().ToDictionary(f => f.Fact.Id, f => f.Fact);
        Assert.Equal(12, facts.Count);
        foreach (var id in new[] { "windows", "cpu", "memory", "passwords", "sdk", "git" }) Assert.True(facts[id].State == FactState.Good, $"{id}: {facts[id].Found}");
        Screenshot(window, "10-first-start");
        var other = Path.Combine(temp, "my apps");
        window.PickFolder = () => other;
        Click(window, "FolderButton");
        NoProblem(window);
        Assert.Equal(other, Find<TextBlock>(window, "Folder").Text);
        Click(window, "StartButton");
        NoProblem(window);

        // The sample goes from nothing to a checked app.
        Click(window, "SampleButton");
        NoProblem(window);
        Assert.StartsWith("The app is written", Find<TextBlock>(window, "Status").Text);
        Click(window, "ContinueButton");
        NoProblem(window);
        Assert.StartsWith("All 4 checks passed, and the window opened.", Find<TextBlock>(window, "Proof").Text);
        Click(window, "KeepButton");
        NoProblem(window);
        Tab(window, "ShareTab");
        Click(window, "CheckAgainButton");
        NoProblem(window);
        Assert.Equal("4 of 4 checks passed.", Find<TextBlock>(window, "CheckResult").Text);
        var zip = Path.Combine(temp, "sample.zip");
        window.PickSave = _ => zip;
        Click(window, "ExportButton");
        NoProblem(window);
        Assert.True(File.Exists(zip));
        Screenshot(window, "11-check-and-save");

        // The ZIP comes back as a second project with the same versions.
        Click(window, "HomeButton");
        window.PickZip = () => zip;
        Click(window, "ImportZipButton");
        NoProblem(window);
        Assert.Equal("Sample shopping list (copy)", Find<TextBlock>(window, "Heading").Text);
        Assert.Equal(2, Find<ListBox>(window, "Versions").Items.Count);

        // A folder made by another tool is kept, and DevHub says what it can't do.
        var site = Directory.CreateDirectory(Path.Combine(temp, "My website")).FullName;
        File.WriteAllText(Path.Combine(site, "index.html"), "<p>hello</p>");
        File.WriteAllText(Path.Combine(site, ".env"), "KEY=1");
        window.PickFolder = () => site;
        Click(window, "HomeButton");
        Click(window, "ImportFolderButton");
        Assert.Contains(".env", Find<TextBlock>(window, "NoticeText").Text);
        Assert.Contains("Kind: Website", Find<TextBlock>(window, "ImportedFacts").Text);
        Assert.True(Find<StackPanel>(window, "ImportedPanel").IsVisible);
        Screenshot(window, "12-imported");

        // Activity shows what really ran, and search finds projects.
        Click(window, "ActivityButton");
        var lines = Find<ListBox>(window, "Lines");
        Assert.Contains(lines.Items.Cast<EventRow>(), e => e.Text.StartsWith("build: ", StringComparison.Ordinal));
        lines.SelectedIndex = 0;
        Settle(window);
        Screenshot(window, "13-activity");
        Find<TextBox>(window, "Words").Text = "website";
        Click(window, "FindButton");
        Assert.Contains(lines.Items.Cast<EventRow>(), e => e.Project == "My website");

        // GitHub apps are shown with the newest branch first, and the owner's choice is remembered.
        Click(window, "GitHubButton");
        Click(window, "ShowButton");
        NoProblem(window);
        Find<ListBox>(window, "Apps").SelectedIndex = 0;
        Settle(window);
        NoProblem(window);
        var branches = Find<ComboBox>(window, "Branches");
        Assert.Equal("new-look", ((GitHubBranch)branches.SelectedItem).Name);
        Assert.Contains("✕ Failed", Find<TextBlock>(window, "BranchFacts").Text);
        Screenshot(window, "17-github");
        branches.SelectedIndex = 1;
        Settle(window);
        Assert.Contains("This is the main branch", Find<TextBlock>(window, "BranchFacts").Text);
        Assert.Equal("main", window.Services.Memory.GitHubBranch("sam/shop"));

        // Bringing one in copies its code and history, and newer code can follow.
        branches.SelectedIndex = 0;
        Settle(window);
        Click(window, "BringInButton");
        NoProblem(window);
        Assert.Equal(("shop", "Real"), (Find<TextBlock>(window, "Heading").Text, Find<TextBlock>(window, "KindLabel").Text));
        Assert.Equal(["New look", "First"], Find<ListBox>(window, "Versions").Items.Cast<VersionRow>().Select(v => v.Version.Name));
        github.Commit("Window.cs", "3", "Fix");
        Click(window, "GetNewestButton");
        NoProblem(window);
        Assert.Equal("New changes: 1.", Find<TextBlock>(window, "GitHubResult").Text);
        Assert.Equal(3, Find<ListBox>(window, "Versions").Items.Count);
        Screenshot(window, "18-github-app");
        Assert.Equal(Visibility.Collapsed, Find<WrapPanel>(window, "GitHubWork").Visibility);

        // A screen reader says the name of each line, not how DevHub stores it.
        foreach (var name in new[] { "Projects", "Versions" })
            Assert.All(Find<ListBox>(window, name).Items.Cast<object>(), line => Assert.DoesNotContain("{", line.ToString()));

        // An app with tests can be tested, built and opened, and a build says when it is out of date.
        github.AddShop();
        Click(window, "GetNewestButton");
        NoProblem(window);
        Assert.Equal(Visibility.Collapsed, Find<Button>(window, "OpenBuiltButton").Visibility);
        Click(window, "TestAppButton", () => Assert.True(Find<Button>(window, "StopButton").IsVisible));
        NoProblem(window);
        Assert.Equal("Tests passed: 2. Failed: 0. Skipped: 1.\nWhy tests were skipped: Later", Find<TextBlock>(window, "GitHubResult").Text);
        string Next() => $"{Find<TextBlock>(window, "NextText").Text} [{Find<Button>(window, "NextButton").Content}]";
        Assert.Contains("[Build the app]", Next());
        Click(window, "NextButton");
        NoProblem(window);
        Assert.Contains("[Open the app]", Next());
        Click(window, "OpenBuiltButton");
        NoProblem(window);
        Assert.Contains("[Describe a change]", Next());
        Screenshot(window, "19-github-app-built");
        Assert.Contains("Last test: passed", Find<TextBlock>(window, "LastBuild").Text);

        InPanel(window, "MakeChangeButton");
        // The free AI is too small for these apps, so Codex does the work unless the owner chooses Claude.
        Assert.True(LeaderButton(window, "GitHubLeader", "CodexLeads").IsChecked);
        Assert.False(LeaderButton(window, "GitHubLeader", "MagnitudeLeads").IsVisible);
        ChooseLeader(window, "GitHubLeader", "ClaudeLeads");
        NoProblem(window);

        // A change is made on a copy, can be tried, and goes to GitHub on a branch of its own.
        Find<TextBox>(window, "AppChangeText").Text = "Refuse very large numbers";
        Click(window, "MakeChangeButton");
        NoProblem(window);
        Assert.Contains("What changed: Very large numbers are refused.", Find<TextBlock>(window, "ChangeFacts").Text);
        InPanel(window, "TryChangeButton");
        Screenshot(window, "21-github-change");
        Assert.Contains("[Try the change]", Next());
        Click(window, "NextButton");
        NoProblem(window);
        Assert.Contains("[Send to GitHub]", Next());
        Click(window, "NextButton");
        Assert.Contains("as a pull request", Find<TextBlock>(window, "NoticeText").Text);
        Assert.Contains("[Merge it into my app]", Next());
        Screenshot(window, "22-github-sent");
        Click(window, "NextButton");
        NoProblem(window);
        Assert.Contains("is merged", Find<TextBlock>(window, "GitHubResult").Text);
        Assert.Equal(Visibility.Collapsed, Find<Border>(window, "SentBox").Visibility);
        Assert.Contains("[Build the app]", Next());
        Assert.Equal("Refuse very large numbers", Find<ListBox>(window, "Versions").Items.Cast<VersionRow>().First().Version.Name);
        Assert.Equal(Visibility.Collapsed, Find<Border>(window, "ChangeBox").Visibility);
        github.Commit("Shop/Stock.cs", "public static class Stock { public static int Add(int a, int b) => a - b; }", "Break it");
        Click(window, "GetNewestButton");
        NoProblem(window);
        Assert.Contains("The code is newer than this build.", Find<TextBlock>(window, "LastBuild").Text);
        Click(window, "TestAppButton");
        NoProblem(window);
        Assert.Contains("✕ StockTests.Adds", Find<TextBlock>(window, "GitHubResult").Text);
        Screenshot(window, "20-github-app-failed");

        // A command that is turned off is refused, and works again when it is on.
        Click(window, "SettingsButton");
        void Allow(bool allowed)
        {
            var box = Descendants(Find<ItemsControl>(window, "Permissions")).OfType<CheckBox>().Single(b => ((PermissionRow)b.DataContext).Command == "build");
            box.IsChecked = allowed;
            box.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Settle(window);
        }
        Allow(false);
        Assert.False(window.Services.Commands.Permissions().Single(p => p.Command == "build").Allowed);
        Allow(true);
        Assert.True(window.Services.Commands.Permissions().Single(p => p.Command == "build").Allowed);
        var help = Path.Combine(temp, "help.txt");
        window.PickSave = _ => help;
        Click(window, "DiagnosticsButton");
        NoProblem(window);
        Assert.Contains("Last events", File.ReadAllText(help));

        // Dark and Khmer, on every page.
        Choose(window, "DarkLook");
        Choose(window, "KhmerChoice");
        var khmer = window.Next!;
        Settle(khmer);
        Assert.False(window.IsVisible);
        Assert.Equal("ការកំណត់", Find<TextBlock>(khmer, "PageTitle").Text);
        Screenshot(khmer, "14-settings-khmer-dark");
        // The smallest window, where text is most likely to be cut off.
        (khmer.Width, khmer.Height) = (khmer.MinWidth, khmer.MinHeight);
        Settle(khmer);
        foreach (var page in new[] { "AiButton", "ActivityButton", "BackupButton", "HomeButton" })
        {
            Click(khmer, page);
            NoProblem(khmer);
            Screenshot(khmer, $"15-{page}-khmer-dark");
        }
        Click(khmer, "GitHubButton");
        Click(khmer, "ShowButton");
        Find<ListBox>(khmer, "Apps").SelectedIndex = 0;
        Settle(khmer);
        NoProblem(khmer);
        Assert.Equal("new-look", ((GitHubBranch)Find<ComboBox>(khmer, "Branches").SelectedItem).Name);
        Screenshot(khmer, "17-github-khmer-dark");
        var bringIn = Find<Button>(khmer, "BringInButton");
        bringIn.BringIntoView();
        Settle(khmer);
        Assert.False(IsScrolledAway(bringIn, (FrameworkElement)khmer.Content));
        Screenshot(khmer, "18-github-end-khmer-dark");
        var projects = Find<ListBox>(khmer, "Projects");
        for (var i = 0; i < projects.Items.Count; i++)
        {
            projects.SelectedIndex = i;
            Settle(khmer);
            foreach (var tab in new[] { "FeaturesTab", "StepsTab", "ShareTab", "VersionsTab" })
            {
                Tab(khmer, tab);
                Screenshot(khmer, $"16-{i}-{tab}-khmer-dark");
            }
        }
        Assert.Equal("Codex: កំពុងបង្កើតផ្ទាំងកម្មវិធី", Texts.Step("Codex: Building the window"));
        Assert.Empty(Texts.Missing);
        khmer.Close();

        // Everything is still there after a restart.
        var again = new MainWindow(Start());
        again.Show();
        Settle(again);
        Assert.Equal(4, Find<ListBox>(again, "Projects").Items.Count);
        Assert.Equal((Look.Dark, Language.Khmer, other), (again.Services.Settings.Look, again.Services.Settings.Language, again.Services.Library.ProjectsFolder));
        again.Close();
    }

    [Fact]
    public void Khmer_texts_keep_the_marks_of_the_English_ones()
    {
        foreach (var (english, khmer) in Texts.Khmer)
        {
            for (var i = 0; i < 4; i++) Assert.True(english.Contains($"{{{i}}}") == khmer.Contains($"{{{i}}}"), english);
            Assert.True(!english.StartsWith('_') || khmer.Contains('_'), english);
        }
    }

    private static void Choose(MainWindow window, string name)
    {
        var choice = Find<RadioButton>(window, name);
        choice.IsChecked = true;
        choice.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Settle(window);
    }

    private static RadioButton LeaderButton(MainWindow window, string place, string name) => (RadioButton)Find<LeaderChoice>(window, place).FindName(name);

    private static void ChooseLeader(MainWindow window, string place, string name)
    {
        var choice = LeaderButton(window, place, name);
        Assert.True(choice.IsVisible && choice.IsEnabled);
        choice.IsChecked = true; // without a click, as a screen reader does it
        Settle(window);
    }

    private static void Tab(MainWindow window, string name)
    {
        Find<TabItem>(window, name).IsSelected = true;
        Settle(window);
    }

    private static void NoProblem(MainWindow window) =>
        Assert.True(Find<Border>(window, "Notice").Visibility == Visibility.Collapsed, Find<TextBlock>(window, "NoticeText").Text);

    /// <param name="inTabs">Looks in the project's tabs first, because the window has a list with the same name.</param>
    private static T Find<T>(MainWindow window, string name, bool inTabs = false) where T : class
    {
        var pages = Pages(window).ToList();
        return (T)((inTabs ? null : window.FindName(name)) ?? pages.Select(p => p.FindName(name)).FirstOrDefault(found => found is not null)
            ?? throw new Xunit.Sdk.XunitException($"{name} is not on the screen."));
    }

    private static IEnumerable<UserControl> Pages(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            if (child is UserControl page) yield return page;
            foreach (var deeper in Pages(child)) yield return deeper;
        }
    }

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

    /// <summary>
    /// Checks what a person would see: no button or line of text is cut off at the side, and every text stands out from what is behind it.
    /// </summary>
    private static void CheckLook(MainWindow window, string name, RenderTargetBitmap image)
    {
        var content = (FrameworkElement)window.Content;
        var stride = image.PixelWidth * 4;
        var pixels = new byte[stride * image.PixelHeight];
        image.CopyPixels(pixels, stride, 0);
        var problems = new List<string>();
        // Single symbols, such as the hidden tick in an empty box, use letters from \uE000 to \uF8FF.
        foreach (var text in Descendants(content).OfType<TextBlock>().Where(t => t.IsVisible && t.ActualWidth > 0 && t.Text.Any(c => !char.IsWhiteSpace(c) && c is < '\uE000' or > '\uF8FF')))
        {
            var shown = $"\"{(text.Text.Length > 40 ? text.Text[..40] : text.Text)}\"";
            var box = text.TransformToAncestor(content).TransformBounds(new Rect(text.RenderSize));
            if (box.Right > content.ActualWidth + 1 || box.Left < -1) problems.Add($"{shown} is outside the window");
            // A button must show its whole label. Long names in lists may end in dots.
            if (text.TextTrimming == TextTrimming.None && text.TextWrapping == TextWrapping.NoWrap)
            {
                var needed = new FormattedText(text.Text, System.Globalization.CultureInfo.CurrentUICulture, text.FlowDirection,
                    new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch), text.FontSize, Brushes.Black, 1).Width;
                if (needed > text.ActualWidth + 2) problems.Add($"{shown} is cut off: it needs {needed:0} and has {text.ActualWidth:0}");
            }

            // Find the color behind the text, which is the most common one, and the color furthest from it, which is the text.
            var (left, top) = ((int)((box.Left + content.Margin.Left) * 2), (int)((box.Top + content.Margin.Top) * 2));
            var (right, bottom) = (Math.Min(left + (int)(box.Width * 2), image.PixelWidth), Math.Min(top + (int)(box.Height * 2), image.PixelHeight));
            if (!text.IsEnabled || left < 0 || top < 0 || right <= left || bottom <= top || IsScrolledAway(text, content)) continue;
            var colors = new Dictionary<int, int>();
            for (var y = top; y < bottom; y++)
                for (var x = left; x < right; x++)
                {
                    var i = y * stride + x * 4;
                    var color = pixels[i] | pixels[i + 1] << 8 | pixels[i + 2] << 16;
                    colors[color] = colors.GetValueOrDefault(color) + 1;
                }
            var behind = Brightness(colors.MaxBy(c => c.Value).Key);
            var contrast = colors.Keys.Max(c => (Math.Max(Brightness(c), behind) + 0.05) / (Math.Min(Brightness(c), behind) + 0.05));
            if (contrast < 4.5) problems.Add($"{shown} is hard to read: contrast {contrast:0.0}");
        }
        Assert.True(problems.Count == 0, $"{name}:\n{string.Join('\n', problems.Distinct())}");
    }

    /// <summary>The owner sees the whole button without scrolling.</summary>
    private static void InPanel(MainWindow window, string button)
    {
        window.UpdateLayout();
        var (panel, shown) = (Find<ScrollViewer>(window, "GitHubPanel"), Find<Button>(window, button));
        var box = shown.TransformToAncestor(panel).TransformBounds(new Rect(shown.RenderSize));
        Assert.True(box.Top >= -1 && box.Bottom <= panel.ActualHeight + 1, $"{button} is at {box.Top:0} to {box.Bottom:0}, and the panel shows {panel.ActualHeight:0}.");
    }

    private static bool IsScrolledAway(FrameworkElement element, FrameworkElement content)
    {
        for (DependencyObject? parent = element; parent is not null && parent != content; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is not ScrollContentPresenter area) continue;
            var box = element.TransformToAncestor(area).TransformBounds(new Rect(element.RenderSize));
            if (box.Top < 0 || box.Left < 0 || box.Bottom > area.ActualHeight || box.Right > area.ActualWidth) return true;
        }
        return false;
    }

    private static double Brightness(int color)
    {
        static double Part(int value) => value / 255.0 is var c && c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        return 0.2126 * Part(color >> 16 & 255) + 0.7152 * Part(color >> 8 & 255) + 0.0722 * Part(color & 255);
    }

    private static void Screenshot(MainWindow window, string name)
    {
        var content = (FrameworkElement)window.Content;
        var width = content.ActualWidth + content.Margin.Left + content.Margin.Right;
        var height = content.ActualHeight + content.Margin.Top + content.Margin.Bottom;
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle((Brush)window.FindResource("ApplicationBackgroundBrush"), null, new Rect(0, 0, width, height));
        }
        var image = new RenderTargetBitmap((int)width * 2, (int)height * 2, 192, 192, PixelFormats.Pbgra32);
        image.Render(visual);
        // Draws the content at its own place, so the margin around it is kept.
        image.Render(content);
        if (Environment.GetEnvironmentVariable("DEVHUB_SCREENSHOTS") is { Length: > 0 } folder) Save(image, folder, name);
        CheckLook(window, name, image);
    }

    private static void Save(RenderTargetBitmap image, string folder, string name)
    {
        Directory.CreateDirectory(folder);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(Path.Combine(folder, name + ".png"));
        encoder.Save(file);
    }
}
