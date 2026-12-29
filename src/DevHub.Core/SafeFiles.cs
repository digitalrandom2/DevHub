namespace DevHub.Core;

/// <summary>File operations that survive a crash part-way and never follow links out of a project.</summary>
internal static class SafeFiles
{
    /// <summary>Build output that can always be recreated, so it is not saved in versions.</summary>
    private static readonly HashSet<string> SkippedFolders =
        new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", ".vs", ".git", "node_modules" };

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

    /// <summary>True when a path is the folder itself or below it, and no link on the way could lead out of it.</summary>
    public static bool IsInside(string path, string folder)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var same = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        while (!full.Equals(root, same))
        {
            FileSystemInfo entry = Directory.Exists(full) ? new DirectoryInfo(full) : new FileInfo(full);
            if (entry.LinkTarget is not null || (entry.Exists && entry.Attributes.HasFlag(FileAttributes.ReparsePoint))) return false;
            if (Path.GetDirectoryName(full) is not { } parent || parent.Length < root.Length) return false;
            full = parent;
        }
        return true;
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

    /// <summary>
    /// Lists the files of a project from outside. Links, build output and files that usually hold passwords are left out.
    /// </summary>
    public static (List<string> Files, List<string> LeftOut) ListToImport(string root, int maxFiles, long maxFile, long maxTotal, CancellationToken cancel)
    {
        var (files, leftOut, total) = (new List<string>(), new List<string>(), 0L);
        var pending = new Stack<string>([root]);
        while (pending.TryPop(out var folder))
        {
            foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
            {
                cancel.ThrowIfCancellationRequested();
                var path = Path.GetRelativePath(root, entry.FullName).Replace('\\', '/');
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint) || entry.LinkTarget is not null)
                {
                    leftOut.Add($"{path} (a link to another place)");
                }
                else if (entry is DirectoryInfo)
                {
                    if (SkippedFolders.Contains(entry.Name)) leftOut.Add($"{path} (can be made again, or belongs to another tool)");
                    else pending.Push(entry.FullName);
                }
                else if (HoldsSecrets(entry.Name))
                {
                    leftOut.Add($"{path} (may hold passwords)");
                }
                else
                {
                    var size = ((FileInfo)entry).Length;
                    total += size;
                    files.Add(path);
                    if (size > maxFile || total > maxTotal || files.Count > maxFiles) throw Archive.TooBig();
                }
            }
        }
        return (files, leftOut);
    }

    internal static bool HoldsSecrets(string name)
    {
        name = name.ToLowerInvariant();
        string[] endings = [".pfx", ".p12", ".pem", ".key", ".jks", ".keystore", ".snk"];
        string[] names = [".env", ".npmrc", ".pypirc", ".netrc", ".git-credentials", ".dev.vars", "id_rsa", "id_ed25519", "id_ecdsa", "credentials.json", "google-services.json"];
        return names.Contains(name) || endings.Any(name.EndsWith)
            || (name.StartsWith(".env.", StringComparison.Ordinal) && !name.EndsWith("example", StringComparison.Ordinal) && !name.EndsWith("sample", StringComparison.Ordinal));
    }

    /// <summary>Deletes a folder, including read-only files. Links are removed, never followed.</summary>
    public static void DeleteFolder(string path)
    {
        var folder = new DirectoryInfo(path);
        if (!folder.Exists) return;
        Prepare(folder);
        folder.Delete(recursive: true);
    }

    /// <summary>Clears what would stop a folder from being deleted: read-only marks and links.</summary>
    private static void Prepare(DirectoryInfo folder)
    {
        foreach (var entry in folder.GetFileSystemInfos())
        {
            if (entry.LinkTarget is not null)
            {
                // Windows can't delete npm's folder links together with the folder around them.
                if (OperatingSystem.IsWindows() && entry is DirectoryInfo) entry.Delete();
                continue;
            }
            if (entry is DirectoryInfo child) Prepare(child);
            else if (entry.Attributes.HasFlag(FileAttributes.ReadOnly)) entry.Attributes &= ~FileAttributes.ReadOnly;
        }
    }
}
