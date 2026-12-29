namespace DevHub.Core.Tests;

public sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("devhub-test-").FullName;
    public ProjectLibrary Library() => new(System.IO.Path.Combine(Path, "settings"), System.IO.Path.Combine(Path, "projects"));

    public void Dispose() => SafeFiles.DeleteFolder(Path);
}
