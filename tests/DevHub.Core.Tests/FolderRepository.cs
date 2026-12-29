using LibGit2Sharp;

namespace DevHub.Core.Tests;

/// <summary>A made-up GitHub app. The owner works in <see cref="Folder"/>, and a second folder stands for GitHub.</summary>
public sealed class FolderRepository
{
    public string Folder { get; }
    public BackupPlace Place => new(Folder + ".git", "sam/shop");

    public FolderRepository(string folder)
    {
        Folder = folder;
        Repository.Init(folder);
        Repository.Init(Place.Url, isBare: true);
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
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.Combine(Folder, file))!);
        System.IO.File.WriteAllText(System.IO.Path.Combine(Folder, file), text);
        Commands.Stage(repo, file);
        var who = new Signature("Sam", "sam@localhost", DateTimeOffset.Now);
        repo.Commit(message, who, who);
        var github = repo.Network.Remotes["github"] ?? repo.Network.Remotes.Add("github", Place.Url);
        repo.Network.Push(github, repo.Branches.Where(b => !b.IsRemote).Select(b => $"{b.CanonicalName}:{b.CanonicalName}"));
    }

    /// <summary>Merges a sent change, as GitHub would, and gives the owner's folder the newest code.</summary>
    public void Merge(SentChange change)
    {
        using (var github = new Repository(Place.Url)) github.Refs.UpdateTarget($"refs/heads/{change.Into}", change.Version);
        using var repo = new Repository(Folder);
        Commands.Fetch(repo, "github", [$"+refs/heads/{change.Into}:refs/remotes/github/{change.Into}"], null, null);
        repo.Reset(ResetMode.Hard, repo.Lookup<Commit>(change.Version));
    }

    /// <summary>Adds a real small app with tests: two pass and one is skipped.</summary>
    public void AddShop()
    {
        Commit("Shop/Shop.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><OutputType>WinExe</OutputType><TargetFramework>net10.0</TargetFramework><SelfContained>false</SelfContained></PropertyGroup>
            </Project>
            """, "App");
        Commit("Shop/Program.cs", "return Stock.Add(0, 0);", "Start");
        Commit("Shop/Stock.cs", "public static class Stock { public static int Add(int a, int b) => a + b; }", "Stock");
        Commit("Tests/Shop.Tests.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.13.0" />
                <PackageReference Include="xunit" Version="2.9.3" />
                <PackageReference Include="xunit.runner.visualstudio" Version="3.1.5" />
                <Compile Include="../Shop/Stock.cs" />
              </ItemGroup>
            </Project>
            """, "Test project");
        Commit("Tests/StockTests.cs", """
            using Xunit;
            public class StockTests
            {
                [Fact] public void Adds() => Assert.Equal(5, Stock.Add(2, 3));
                [Fact] public void Keeps_nothing() => Assert.Equal(0, Stock.Add(0, 0));
                [Fact(Skip = "Later")] public void Later() { }
            }
            """, "Tests");
    }
}
