using LibGit2Sharp;

namespace DevHub.Core.Tests;

/// <summary>A made-up GitHub app in a folder.</summary>
public sealed class FolderRepository
{
    public string Folder { get; }
    public BackupPlace Place => new(Folder, "sam/shop");

    public FolderRepository(string folder)
    {
        Folder = folder;
        Repository.Init(folder);
        using var repo = new Repository(folder);
        repo.Refs.UpdateTarget("HEAD", "refs/heads/main");
        Commit("App.csproj", "1", "First");
        repo.CreateBranch("new-look");
        Commands.Checkout(repo, "new-look");
        Commit("Window.cs", "2", "New look");
    }

    public void Commit(string file, string text, string message)
    {
        using var repo = new Repository(Folder);
        System.IO.File.WriteAllText(System.IO.Path.Combine(Folder, file), text);
        Commands.Stage(repo, file);
        var who = new Signature("Sam", "sam@localhost", DateTimeOffset.Now);
        repo.Commit(message, who, who);
    }
}
