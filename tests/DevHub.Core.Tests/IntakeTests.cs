using System.IO.Compression;

namespace DevHub.Core.Tests;

public sealed class IntakeTests : IDisposable
{
    private readonly TempFolder _temp = new();
    public void Dispose() => _temp.Dispose();

    private ProjectLibrary Library(string pc = "pc") => new(Path.Combine(_temp.Path, pc, "settings"), Path.Combine(_temp.Path, pc, "projects"));

    private string Source(params (string Path, string Text)[] files)
    {
        var root = Path.Combine(_temp.Path, "My website");
        foreach (var (path, text) in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, path))!);
            File.WriteAllText(Path.Combine(root, path), text);
        }
        return root;
    }

    private string Zip(params (string Name, string Text)[] files)
    {
        var file = Path.Combine(_temp.Path, $"{Guid.NewGuid():N}.zip");
        using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
        foreach (var (name, text) in files)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(text);
        }
        return file;
    }

    [Fact]
    public void A_folder_is_copied_without_passwords_or_build_output_and_stays_as_it_was()
    {
        var source = Source(("package.json", "{}"), ("src/index.ts", "1"), (".env", "KEY=1"), (".env.example", "KEY="), ("node_modules/x/a.js", "x"), (".git/config", "y"));
        var library = Library();
        var report = library.Import(source, default);
        Assert.Equal(("My website", "JavaScript (Node.js)", 3, false), (report.Project.Name, report.Found.Kind, report.Found.Files, report.Found.CanBuild));
        Assert.True(report.Project is { Imported: true, Real: true });
        Assert.Equal(3, report.LeftOut.Count);
        Assert.False(File.Exists(Path.Combine(report.Project.Folder, "app", ".env")));
        Assert.True(File.Exists(Path.Combine(source, ".env")));
        Assert.Equal(["Imported", "Empty project"], library.Open(report.Project).Versions().Select(v => v.Name));
        Assert.True(Library().All().Single() is { Imported: true, Real: true });
    }

    [Fact]
    public void A_link_in_a_folder_is_not_followed()
    {
        if (OperatingSystem.IsWindows()) return; // links need special rights there
        var source = Source(("index.html", "1"));
        File.CreateSymbolicLink(Path.Combine(source, "outside"), "/etc/passwd");
        var report = Library().Import(source, default);
        Assert.Equal(1, report.Found.Files);
        Assert.Contains("outside", Assert.Single(report.LeftOut));
    }

    [Fact]
    public void A_ZIP_with_one_folder_inside_is_opened_up()
    {
        var report = Library().Import(Zip(("site-main/index.html", "1"), ("site-main/css/a.css", "2")), default);
        Assert.Equal("Website", report.Found.Kind);
        Assert.True(File.Exists(Path.Combine(report.Project.Folder, "app", "css", "a.css")));
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("a/../../evil.txt")]
    [InlineData("..\\evil.txt")]
    [InlineData("/evil.txt")]
    [InlineData("C:/evil.txt")]
    [InlineData("a/CON.txt")]
    [InlineData("a.txt:hidden")]
    public void An_unsafe_name_in_a_ZIP_is_refused_and_leaves_nothing_behind(string name)
    {
        var library = Library();
        Assert.Contains("unsafe file name", Assert.Throws<DevHubException>(() => library.Import(Zip(("ok.txt", "1"), (name, "2")), default)).Message);
        Assert.Empty(library.All());
        Assert.Empty(Directory.GetFileSystemEntries(library.ProjectsFolder));
        Assert.Empty(Directory.GetFiles(_temp.Path, "evil*", SearchOption.AllDirectories));
    }

    [Fact]
    public void A_ZIP_that_unpacks_to_too_much_is_stopped()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_temp.Path, "out")).FullName;
        var zip = Zip(("big.txt", new string('0', 100_000)));
        Assert.Contains("too big", Assert.Throws<DevHubException>(() => Archive.Extract(zip, folder, default, maxFile: 50_000)).Message);
        Assert.Contains("too big", Assert.Throws<DevHubException>(() => Archive.Extract(Zip(("a", new string('0', 60_000)), ("b", new string('0', 60_000))), folder, default, maxTotal: 100_000)).Message);
    }

    [Fact]
    public void A_damaged_ZIP_and_an_empty_folder_are_explained()
    {
        var file = Path.Combine(_temp.Path, "bad.zip");
        File.WriteAllText(file, "not a zip");
        Assert.Contains("damaged", Assert.Throws<DevHubException>(() => Library().Import(file, default)).Message);
        Assert.Contains("no files", Assert.Throws<DevHubException>(() => Library().Import(Directory.CreateDirectory(Path.Combine(_temp.Path, "empty")).FullName, default)).Message);
        Assert.Contains("own projects folder", Assert.Throws<DevHubException>(() => Library().Import(_temp.Path, default)).Message);
    }

    [Fact]
    public void An_exported_project_comes_back_with_versions_data_and_memory()
    {
        var library = Library();
        var project = library.SetReal(library.Create("ហាងកាហ្វេ"), true);
        var history = library.Open(project);
        history.StartDraft();
        File.WriteAllText(Path.Combine(history.DraftFolder, "a.txt"), "one");
        history.KeepDraft("First");
        File.WriteAllText(Path.Combine(history.DataFolder, "sales.json"), "[5000]");
        library.Memory.SetFeatures(project.Id, ["Counts sales"], FeatureStatus.Accepted);
        library.Memory.AddTasks(project.Id, [new("t", "run", "Build", [], "DevHub", TaskState.Done)]);

        var zip = Path.Combine(_temp.Path, "shop.zip");
        var made = library.ExportZip(project, zip, default);
        Assert.Equal(new FileInfo(zip).Length, made.Size);
        Assert.Equal(made.Sha256, library.Memory.Artifacts(project.Id).Single().Sha256);

        foreach (var (pc, name) in new[] { ("new", "ហាងកាហ្វេ"), ("pc", "ហាងកាហ្វេ (copy)") })
        {
            var other = Library(pc);
            var copy = other.Import(zip, default).Project;
            Assert.Equal((name, true, true), (copy.Name, copy.Real, copy.Imported));
            var restored = other.Open(copy);
            Assert.Equal(["First", "Empty project"], restored.Versions().Select(v => v.Name));
            Assert.Equal("[5000]", File.ReadAllText(Path.Combine(restored.DataFolder, "sales.json")));
            Assert.Equal(FeatureStatus.Accepted, other.Memory.Features(copy.Id).Single().Status);
            Assert.Equal("Build", other.Memory.Tasks(copy.Id).Single().Title);
        }
        Assert.Equal(2, Library().All().Select(p => p.Id).Distinct().Count());
        Assert.Single(library.Memory.Tasks(project.Id));
    }
}
