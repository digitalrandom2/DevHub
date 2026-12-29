using System.IO.Compression;

namespace DevHub.Core;

/// <summary>Reads and writes ZIP files. A ZIP comes from anywhere, so every name and size in it is checked before anything is written.</summary>
internal static class Archive
{
    public const int MaxFiles = 20_000;
    public const long MaxFile = 200L * 1024 * 1024;
    public const long MaxTotal = 1024L * 1024 * 1024;

    /// <summary>Unpacks into an empty folder. Nothing from the ZIP is run.</summary>
    public static void Extract(string zip, string folder, CancellationToken cancel, long maxFile = MaxFile, long maxTotal = MaxTotal)
    {
        try
        {
            using var archive = ZipFile.OpenRead(zip);
            if (archive.Entries.Count > MaxFiles) throw TooBig();
            var files = archive.Entries.Where(e => !e.FullName.EndsWith('/') && !e.FullName.EndsWith('\\')).ToList();
            foreach (var entry in archive.Entries)
            {
                // The upper half holds Unix file types. 0xA000 is a link, which could point anywhere.
                if ((entry.ExternalAttributes >> 16 & 0xF000) == 0xA000 || !IsSafeName(entry.FullName))
                    throw new DevHubException($"This ZIP has an unsafe file name: \"{Shorten(entry.FullName)}\".", "Nothing was imported. Only use ZIP files from people you trust.");
            }
            if (files.GroupBy(e => e.FullName.Replace('\\', '/'), StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
                throw new DevHubException("This ZIP has two files with the same name.", "Nothing was imported. Make the ZIP again, then try again.");

            long total = 0;
            var buffer = new byte[81920];
            foreach (var entry in files)
            {
                cancel.ThrowIfCancellationRequested();
                var target = Path.Combine(folder, entry.FullName.Replace('\\', '/'));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using var source = entry.Open();
                using var file = new FileStream(target, FileMode.CreateNew);
                long size = 0;
                // Count what really comes out, because a ZIP can lie about its sizes.
                for (int read; (read = source.Read(buffer)) > 0;)
                {
                    size += read;
                    total += read;
                    if (size > maxFile || total > maxTotal) throw TooBig();
                    file.Write(buffer, 0, read);
                }
            }
        }
        catch (InvalidDataException e)
        {
            throw new DevHubException("This file isn't a ZIP that DevHub can read. It may be damaged.", "Nothing was imported. Download or make the ZIP again.", inner: e);
        }
    }

    public static void Create(string zip, string folder, IEnumerable<string> paths, CancellationToken cancel)
    {
        var temp = zip + ".tmp";
        try
        {
            using (var archive = new ZipArchive(new FileStream(temp, FileMode.Create), ZipArchiveMode.Create))
            {
                foreach (var path in paths)
                {
                    cancel.ThrowIfCancellationRequested();
                    archive.CreateEntryFromFile(Path.Combine(folder, path), path);
                }
            }
            File.Move(temp, zip, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>True when Windows accepts the name and it stays inside the folder.</summary>
    internal static bool IsSafeName(string name)
    {
        name = name.Replace('\\', '/').TrimEnd('/');
        if (name.Length is 0 or > 400 || name.StartsWith('/')) return false;
        string[] devices = ["CON", "PRN", "AUX", "NUL"];
        return name.Split('/').All(part =>
        {
            var stem = part.Split('.')[0].TrimEnd().ToUpperInvariant();
            return part.Length > 0 && part is not "." and not ".." && !part.EndsWith('.') && !part.EndsWith(' ')
                && !part.Any(c => c < 32 || "<>:\"|?*".Contains(c))
                && !devices.Contains(stem)
                && !(stem.Length == 4 && char.IsDigit(stem[3]) && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)));
        });
    }

    private static string Shorten(string text) => text.Length <= 80 ? text : text[..80] + "...";

    internal static DevHubException TooBig() =>
        new("This project is too big to import.", $"DevHub can import up to {MaxFiles:N0} files, {MaxFile / 1024 / 1024} MB a file and 1 GB in all.");
}
