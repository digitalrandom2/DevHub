namespace DevHub.Core;

/// <summary>File operations that survive a crash part-way and never follow links out of a project.</summary>
internal static class SafeFiles
{
    /// <summary>Build output that can always be recreated, so it is not saved in versions.</summary>
    private static readonly HashSet<string> SkippedFolders =
        new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", ".vs", ".git" };

    /// <summary>Writes the whole file or leaves the old one untouched.</summary>
    public static void WriteAllTextAtomic(string path, string text)
    {
        var temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(System.Text.Encoding.UTF8.GetBytes(text));
            stream.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Lists the files to save, as paths relative to <paramref name="root"/> with forward slashes.</summary>
    public static IEnumerable<string> ListFiles(string root)
    {
        var pending = new Stack<string>([root]);
        while (pending.TryPop(out var folder))
        {
            foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
            {
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint) || entry.LinkTarget is not null)
                {
                    throw new DevHubException(
                        $"\"{entry.Name}\" is a shortcut to somewhere outside this project, so it can't be saved.",
                        "Remove it from the project, then try again.");
                }

                if (entry is DirectoryInfo)
                {
                    if (!SkippedFolders.Contains(entry.Name)) pending.Push(entry.FullName);
                }
                else
                {
                    yield return Path.GetRelativePath(root, entry.FullName).Replace('\\', '/');
                }
            }
        }
    }

    /// <summary>Deletes a folder, including read-only files. Links are removed, never followed.</summary>
    public static void DeleteFolder(string path)
    {
        var folder = new DirectoryInfo(path);
        if (!folder.Exists) return;
        ClearReadOnly(folder);
        folder.Delete(recursive: true);
    }

    private static void ClearReadOnly(DirectoryInfo folder)
    {
        foreach (var entry in folder.EnumerateFileSystemInfos())
        {
            if (entry.LinkTarget is not null) continue;
            if (entry is DirectoryInfo child) ClearReadOnly(child);
            else if (entry.Attributes.HasFlag(FileAttributes.ReadOnly)) entry.Attributes &= ~FileAttributes.ReadOnly;
        }
    }
}
