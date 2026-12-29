namespace DevHub.Core.Tests;

public sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("devhub-test-").FullName;
    public ProjectLibrary Library() => new(System.IO.Path.Combine(Path, "settings"), System.IO.Path.Combine(Path, "projects"));

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(Path, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(Path, recursive: true);
    }
}
