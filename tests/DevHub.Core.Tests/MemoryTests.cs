using Microsoft.Data.Sqlite;

namespace DevHub.Core.Tests;

public sealed class MemoryTests : IDisposable
{
    private readonly TempFolder _temp = new();
    public void Dispose() => _temp.Dispose();

    private string Settings => Path.Combine(_temp.Path, "settings");
    private ProjectLibrary Library() => new(Settings, Path.Combine(_temp.Path, "projects"));

    private void Sql(string sql)
    {
        Directory.CreateDirectory(Settings);
        using var db = new SqliteConnection($"Data Source={Path.Combine(Settings, "devhub.db")};Pooling=False");
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [Fact]
    public void Everything_is_still_there_after_a_restart()
    {
        var library = Library();
        var project = library.Create("Shop");
        var memory = library.Memory;
        memory.SetFeatures(project.Id, ["Adding works", "Selling works"]);
        memory.AddChecks(project.Id, [new(1, "Adds", true, ""), new(2, "Sells", true, ""), new(2, "SellsNone", false, "expected 1")]);
        memory.AddTasks(project.Id, [new("a", "run", "First", [], "DevHub", TaskState.Waiting), new("b", "run", "Second", ["a"], "Codex", TaskState.Waiting)]);
        memory.SetTask("a", TaskState.Done);
        memory.SetTask("b", TaskState.Running);

        memory = Library().Memory;
        Assert.Equal([FeatureStatus.TestPassed, FeatureStatus.TestFailed], memory.Features(project.Id).Select(f => f.Status));
        Assert.Equal(3, memory.Evidence(project.Id).Count);
        Assert.Equal(1, memory.StopInterrupted());
        Assert.Equal([TaskState.Done, TaskState.Stopped], memory.Tasks(project.Id).Select(t => t.State));
        Assert.Equal(["a"], memory.Tasks(project.Id)[1].DependsOn);
        Assert.Contains(memory.Events(project.Id), e => e.Text == "Created Shop");
    }

    [Fact]
    public void An_older_database_is_copied_and_upgraded_with_its_projects()
    {
        var folder = Library().Create("Shop").Folder;
        File.Delete(Path.Combine(Settings, "devhub.db"));
        // The database exactly as version 0.1 made it.
        Sql($"""
            CREATE TABLE projects (id TEXT PRIMARY KEY, name TEXT NOT NULL, folder TEXT NOT NULL, created_at INTEGER NOT NULL, opened_at INTEGER NOT NULL);
            INSERT INTO projects VALUES ('old', 'Old shop', '{folder}', 1, 2);
            PRAGMA user_version = 1;
            """);
        var library = Library();
        Assert.Contains(library.All(), p => p.Id == "old");
        library.Memory.Log(EventLevel.Info, "Test", "works");
        Assert.True(File.Exists(Path.Combine(Settings, "devhub.db.before-3")));
    }

    [Fact]
    public void A_newer_database_is_left_alone()
    {
        Library();
        Sql("PRAGMA user_version = 99");
        Assert.Contains("newer version", Assert.Throws<DevHubException>(Library).Message);
    }

    [Fact]
    public void Steps_can_not_depend_on_each_other_in_a_circle()
    {
        var memory = Library().Memory;
        Assert.Throws<ArgumentException>(() => memory.AddTasks("p",
            [new("a", "run", "A", ["b"], "DevHub", TaskState.Waiting), new("b", "run", "B", ["a"], "DevHub", TaskState.Waiting)]));
        Assert.Empty(memory.Tasks("p"));
    }

    [Theory]
    [InlineData("token=abc123def", "abc123def")]
    [InlineData("password: hunter2", "hunter2")]
    [InlineData("used ghp_abcdefghijklmnopqrstuvwxyz0123 to sign in", "ghp_")]
    [InlineData("Authorization: Bearer abcdefghijklmnop1234", "abcdefghijklmnop")]
    public void Passwords_never_reach_the_log(string text, string secret)
    {
        var memory = Library().Memory;
        memory.Log(EventLevel.Info, "Test", text);
        Assert.DoesNotContain(secret, memory.Events()[0].Text);
    }

    [Fact]
    public void Search_finds_words_and_not_wildcards()
    {
        var library = Library();
        var project = library.Create("ហាងកាហ្វេ");
        library.Memory.SetFeatures(project.Id, ["Gives 10% off"]);
        Assert.Equal(project.Id, Assert.Single(library.Memory.Search("កាហ្វេ"), h => h.Where == "Name").ProjectId);
        Assert.Single(library.Memory.Search("10%"));
        Assert.Empty(library.Memory.Search("1%f"));
    }

    [Fact]
    public void Older_settings_keep_their_values_and_new_ones_are_saved()
    {
        var file = Path.Combine(_temp.Path, "settings.json");
        File.WriteAllText(file, """{"UseCodex":true,"LastBackup":null}""");
        var settings = new Settings(file) { Look = Look.Dark, Language = Language.Khmer };
        Assert.True(settings.UseCodex);
        Assert.Equal((Look.Dark, Language.Khmer, false), (new Settings(file).Look, new Settings(file).Language, settings.SetupDone));
    }

    [Fact]
    public void Diagnostics_leave_out_the_user_folder()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var library = Library();
        library.Memory.Log(EventLevel.Error, "Test", $"{Path.Combine(home, "x.txt")} is missing");
        var text = Diagnostics.Write([new("disk", "Disk", FactState.Good, "5 GB")], library.Memory);
        Assert.DoesNotContain(home, text);
        Assert.Contains("[your folder]", text);
        Assert.Contains("5 GB", text);
    }

    [Fact]
    public void Another_folder_can_be_used_for_new_projects()
    {
        var library = Library();
        var first = library.Create("First");
        var other = Path.Combine(_temp.Path, "other");
        library.UseFolder(other);
        Assert.StartsWith(other, library.Create("Second").Folder);
        Assert.Contains(library.All(), p => p.Folder == first.Folder);
        Assert.Throws<DevHubException>(() => library.UseFolder(Path.GetPathRoot(other)!));
    }

    [Fact]
    public void Windows_keeps_passwords_and_other_systems_say_they_can_not()
    {
        var store = new WindowsCredentialStore();
        var name = $"test-{Guid.NewGuid():N}";
        if (!OperatingSystem.IsWindows())
        {
            Assert.False(store.IsAvailable);
            Assert.Throws<PlatformNotSupportedException>(() => store.Read(name));
            return;
        }
        Assert.Null(store.Read(name));
        store.Write(name, "ពាក្យសម្ងាត់ 1");
        Assert.Equal("ពាក្យសម្ងាត់ 1", store.Read(name));
        store.Delete(name);
        store.Delete(name);
        Assert.Null(store.Read(name));
    }
}
