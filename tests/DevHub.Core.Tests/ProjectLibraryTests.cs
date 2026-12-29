namespace DevHub.Core.Tests;

public sealed class ProjectLibraryTests : IDisposable
{
    private readonly TempFolder _temp = new();
    public void Dispose() => _temp.Dispose();

    private string Database => Path.Combine(_temp.Path, "settings", "devhub.db");

    [Fact]
    public void Projects_are_still_there_after_a_restart()
    {
        var created = _temp.Library().Create("Shop list");
        var found = Assert.Single(_temp.Library().All());
        Assert.Equal((created.Id, "Shop list", created.Folder), (found.Id, found.Name, found.Folder));
    }

    [Fact]
    public void The_most_recently_opened_project_comes_first()
    {
        var library = _temp.Library();
        var first = library.Create("First");
        Thread.Sleep(5);
        library.Create("Second");
        Thread.Sleep(5);
        library.Open(first);
        Assert.Equal(["First", "Second"], library.All().Select(p => p.Name));
    }

    [Fact]
    public void A_lost_database_is_rebuilt_from_the_project_folders()
    {
        var created = _temp.Library().Create("Shop list");
        File.Delete(Database);
        Assert.Equal(created.Id, Assert.Single(_temp.Library().All()).Id);
    }

    [Fact]
    public void A_damaged_database_is_set_aside_and_rebuilt()
    {
        var created = _temp.Library().Create("Shop list");
        File.WriteAllText(Database, new string('x', 5000));
        Assert.Equal(created.Id, Assert.Single(_temp.Library().All()).Id);
        Assert.Single(Directory.GetFiles(Path.Combine(_temp.Path, "settings"), "*.damaged-*"));
    }

    [Fact]
    public void A_renamed_project_folder_is_followed()
    {
        var created = _temp.Library().Create("Shop list");
        var moved = created.Folder + " moved";
        Directory.Move(created.Folder, moved);
        Assert.Equal(moved, Assert.Single(_temp.Library().All()).Folder);
    }

    [Fact]
    public void A_project_that_was_never_finished_being_created_is_ignored()
    {
        var created = _temp.Library().Create("Shop list");
        Directory.Move(created.Folder, Path.Combine(_temp.Path, "projects", ".creating-abc"));
        File.Delete(Database);
        Assert.Empty(_temp.Library().All());
    }

    [Theory]
    [InlineData("បញ្ជីទិញទំនិញ", "បញ្ជីទិញទំនិញ")]
    [InlineData("a/b\\c:d", "a-b-c-d")]
    [InlineData("..", "Project")]
    [InlineData("CON", "Project CON")]
    [InlineData("com1.txt", "Project com1.txt")]
    [InlineData("  My   app. ", "My app")]
    public void Folder_names_are_safe_on_Windows(string name, string folder)
    {
        var project = _temp.Library().Create(name);
        Assert.Equal(folder, Path.GetFileName(project.Folder));
        Assert.Equal(Path.Combine(_temp.Path, "projects"), Path.GetDirectoryName(project.Folder));
        Assert.True(Directory.Exists(project.Folder));
    }

    [Fact]
    public void Two_projects_can_share_a_name()
    {
        var library = _temp.Library();
        Assert.NotEqual(library.Create("App").Folder, library.Create("App").Folder);
        Assert.Equal(2, library.All().Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_project_needs_a_name(string name) =>
        Assert.Throws<DevHubException>(() => _temp.Library().Create(name));

    [Fact]
    public void An_archived_project_keeps_its_files_and_can_come_back()
    {
        var library = _temp.Library();
        var project = library.Create("Old shop");
        library.SetArchived(project, true);

        // The archive survives a lost database, and looking at a project doesn't take it out.
        File.Delete(Database);
        library = _temp.Library();
        var archived = Assert.Single(library.All());
        Assert.NotNull(archived.ArchivedAt);
        Assert.Single(library.Open(archived).Versions());
        Assert.NotNull(Assert.Single(library.All()).ArchivedAt);

        library.SetArchived(archived, false);
        var back = Assert.Single(_temp.Library().All());
        Assert.Null(back.ArchivedAt);
        Assert.Equal((project.Id, project.Name, project.Folder), (back.Id, back.Name, back.Folder));
    }

    [Fact]
    public void A_project_from_before_the_archive_existed_is_not_archived()
    {
        var project = _temp.Library().Create("App");
        File.WriteAllText(Path.Combine(project.Folder, "project.json"),
            $$"""{"Id":"{{project.Id}}","Name":"App","CreatedAt":"2026-12-01T00:00:00+00:00"}""");
        Assert.Null(Assert.Single(_temp.Library().All()).ArchivedAt);
    }

    [Fact]
    public void A_missing_project_folder_is_explained()
    {
        var library = _temp.Library();
        var project = library.Create("App");
        Directory.Move(project.Folder, Path.Combine(_temp.Path, "elsewhere"));
        var problem = Assert.Throws<DevHubException>(() => library.Open(project));
        Assert.Contains(project.Folder, problem.NextStep);
    }
}
