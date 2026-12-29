namespace DevHub.Core.Tests;

public sealed class ProjectHistoryTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly Project _project;
    private readonly ProjectHistory _history;

    public ProjectHistoryTests()
    {
        var library = _temp.Library();
        _project = library.Create("App");
        _history = library.Open(_project);
    }

    public void Dispose() => _temp.Dispose();

    private string App(string file) => Path.Combine(_history.AppFolder, file);
    private string Draft(string file) => Path.Combine(_history.DraftFolder, file);
    private string Marker => Path.Combine(_project.Folder, "current.txt");

    private AppVersion Save(string name, string text)
    {
        _history.StartDraft();
        File.WriteAllText(Draft("main.txt"), text);
        return _history.KeepDraft(name);
    }

    [Fact]
    public void Changing_the_draft_does_not_touch_the_working_app()
    {
        Save("One", "one");
        _history.StartDraft();
        File.WriteAllText(Draft("main.txt"), "broken");
        Assert.Equal("one", File.ReadAllText(App("main.txt")));

        _history.DiscardDraft();
        Assert.False(_history.HasDraft);
        Assert.Equal("one", File.ReadAllText(App("main.txt")));
        Assert.Equal(2, _history.Versions().Count);
    }

    [Fact]
    public void Going_back_restores_files_keeps_newer_versions_and_keeps_data()
    {
        var one = Save("One", "one");
        _history.StartDraft();
        File.WriteAllText(Draft("main.txt"), "two");
        Directory.CreateDirectory(Draft("extra"));
        File.WriteAllText(Draft("extra/new.txt"), "new");
        var two = _history.KeepDraft("Two");
        File.WriteAllText(Path.Combine(_history.DataFolder, "typed.txt"), "owner's data");

        _history.GoBackTo(one.Id);
        Assert.Equal("one", File.ReadAllText(App("main.txt")));
        Assert.False(Directory.Exists(App("extra")));
        Assert.Equal("owner's data", File.ReadAllText(Path.Combine(_history.DataFolder, "typed.txt")));
        Assert.Equal(["Went back to: One", "Two", "One", "Empty project"], _history.Versions().Select(v => v.Name));

        _history.GoBackTo(two.Id);
        Assert.Equal("new", File.ReadAllText(App("extra/new.txt")));
    }

    [Fact]
    public void Files_are_restored_byte_for_byte()
    {
        byte[] bytes = [0, 13, 10, 10, 13, 255, 0xEF, 0xBB, 0xBF, 26];
        _history.StartDraft();
        File.WriteAllBytes(Draft("រូបភាព.bin"), bytes);
        var saved = _history.KeepDraft("រក្សាទុក");
        Save("Later", "later");
        _history.GoBackTo(saved.Id);
        Assert.Equal(bytes, File.ReadAllBytes(App("រូបភាព.bin")));
        Assert.Contains(_history.Versions(), v => v.Name == "រក្សាទុក");
    }

    [Fact]
    public void Trying_a_change_uses_a_copy_of_the_data()
    {
        var real = Path.Combine(_history.DataFolder, "stock.json");
        File.WriteAllText(real, "real");
        var copy = Path.Combine(_history.CopyDataForTrying(), "stock.json");
        Assert.Equal("real", File.ReadAllText(copy));
        File.WriteAllText(copy, "tried");
        Assert.Equal("real", File.ReadAllText(real));
        Assert.Equal("real", File.ReadAllText(Path.Combine(_history.CopyDataForTrying(), "stock.json")));
    }

    [Fact]
    public void Build_output_is_not_saved()
    {
        _history.StartDraft();
        Directory.CreateDirectory(Draft("bin"));
        File.WriteAllText(Draft("bin/app.exe"), "x");
        File.WriteAllText(Draft("main.txt"), "one");
        _history.KeepDraft("One");
        Assert.True(File.Exists(App("main.txt")));
        Assert.False(Directory.Exists(App("bin")));
    }

    [Fact]
    public void Read_only_files_do_not_block_versions()
    {
        _history.StartDraft();
        File.WriteAllText(Draft("main.txt"), "one");
        File.SetAttributes(Draft("main.txt"), FileAttributes.ReadOnly);
        _history.KeepDraft("One");
        File.SetAttributes(App("main.txt"), FileAttributes.ReadOnly);
        Save("Two", "two");
        Assert.Equal("two", File.ReadAllText(App("main.txt")));
        Assert.False(_history.HasDraft);
    }

    [Fact]
    public void An_unfinished_change_survives_a_restart()
    {
        _history.StartDraft();
        File.WriteAllText(Draft("main.txt"), "half done");
        var reopened = _temp.Library().Open(_project);
        Assert.True(reopened.HasDraft);
        Assert.Equal("half done", File.ReadAllText(Draft("main.txt")));
    }

    // Each case leaves the folders as a power cut would at that point in the swap.
    [Theory]
    [InlineData("before the old app is moved")]
    [InlineData("after the old app is moved")]
    [InlineData("after the new app is in place")]
    public void A_crash_while_keeping_a_change_leaves_the_last_saved_version(string when)
    {
        Save("One", "one");
        _history.StartDraft();
        File.WriteAllText(Draft("main.txt"), "two");

        var next = Path.Combine(_project.Folder, "app.new");
        Directory.CreateDirectory(next);
        File.WriteAllText(Path.Combine(next, "main.txt"), "two");
        File.WriteAllText(Marker, "changing");
        if (when != "before the old app is moved") Directory.Move(_history.AppFolder, Path.Combine(_project.Folder, "app.old"));
        if (when == "after the new app is in place") Directory.Move(next, _history.AppFolder);

        var reopened = _temp.Library().Open(_project);
        Assert.Equal("one", File.ReadAllText(App("main.txt")));
        Assert.Equal("One", reopened.Versions()[0].Name);
        Assert.False(Directory.Exists(next));
        Assert.False(Directory.Exists(Path.Combine(_project.Folder, "app.old")));

        reopened.KeepDraft("Two");
        Assert.Equal("two", File.ReadAllText(App("main.txt")));
    }

    [Fact]
    public void A_crash_after_the_version_is_recorded_finishes_the_change()
    {
        Save("One", "one");
        File.WriteAllText(Marker, "changing");
        File.WriteAllText(App("main.txt"), "stale");
        _temp.Library().Open(_project);
        Assert.Equal("one", File.ReadAllText(App("main.txt")));
    }

    [Fact]
    public void Actions_that_would_lose_work_are_refused()
    {
        var one = Save("One", "one");
        Assert.Throws<DevHubException>(() => _history.GoBackTo(one.Id));
        Assert.Throws<DevHubException>(() => _history.GoBackTo("not-a-version"));
        Assert.Throws<DevHubException>(() => _history.KeepDraft("No draft"));
        _history.StartDraft();
        Assert.Throws<DevHubException>(() => _history.StartDraft());
        Assert.Throws<DevHubException>(() => _history.KeepDraft("Nothing changed"));
        Assert.Throws<DevHubException>(() => _history.GoBackTo(_history.Versions()[1].Id));
        Assert.Throws<DevHubException>(() => _history.KeepDraft("  "));
        Assert.True(_history.HasDraft);
    }

    [Fact]
    public void A_second_window_cannot_change_the_project_at_the_same_time()
    {
        using var other = new FileStream(Path.Combine(_project.Folder, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        Assert.Throws<DevHubException>(() => _history.StartDraft());
    }

    [Fact]
    public void Links_out_of_the_project_are_refused()
    {
        if (OperatingSystem.IsWindows()) return; // creating links needs extra rights on Windows
        _history.StartDraft();
        File.CreateSymbolicLink(Draft("outside"), "/etc/hostname");
        Assert.Throws<DevHubException>(() => _history.KeepDraft("Link"));
    }

    [Fact]
    public void A_file_in_use_leaves_the_working_app_as_it_was()
    {
        if (!OperatingSystem.IsWindows()) return; // only Windows refuses to move open files
        Save("One", "one");
        _history.StartDraft();
        File.WriteAllText(Draft("main.txt"), "two");
        using (File.Open(App("main.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Throws<DevHubException>(() => _history.KeepDraft("Two"));
        }
        Assert.Equal("one", File.ReadAllText(App("main.txt")));
        Assert.Equal("One", _history.Versions()[0].Name);
        _history.KeepDraft("Two");
        Assert.Equal("two", File.ReadAllText(App("main.txt")));
    }
}
