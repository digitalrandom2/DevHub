using System.IO;
using LibGit2Sharp;

namespace DevHub.Core.Tests;

/// <summary>Uses a folder in place of the repository on GitHub.</summary>
public sealed class FolderAccount(string folder) : IBackupAccount
{
    public Task<BackupPlace?> FindAsync(bool create, CancellationToken cancel)
    {
        if (!Directory.Exists(folder))
        {
            if (!create) return Task.FromResult<BackupPlace?>(null);
            Repository.Init(folder, isBare: true);
        }
        return Task.FromResult<BackupPlace?>(new BackupPlace(folder, "sam/DevHub-Backup"));
    }
}
