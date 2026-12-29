using System.Text;

namespace DevHub.Core;

/// <summary>What an AI wants to change in existing code. It names small pieces to replace, so large files never have to be written again.</summary>
/// <param name="Need">Files it asks to see first.</param>
internal sealed record CodeEdits(IReadOnlyList<(string Path, string Find, string Replace)> Edits, IReadOnlyDictionary<string, string> New, IReadOnlyList<string> Need, string Summary)
{
    private const string Find = "<<<<<<< FIND", Middle = "=======", End = ">>>>>>> REPLACE";

    public static CodeEdits Read(string answer)
    {
        var (edits, created, need, summary) = (new List<(string, string, string)>(), new Dictionary<string, string>(), new List<string>(), "");
        var lines = answer.ReplaceLineEndings("\n").Split('\n');
        string? path = null;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd();
            string? After(string word) => line.StartsWith(word, StringComparison.Ordinal) ? line[word.Length..].Trim().Trim('`', '*') : null;
            string Until(string mark)
            {
                var from = ++i;
                while (i < lines.Length && lines[i].TrimEnd() != mark) i++;
                // An answer that was cut off must not be used in part.
                if (i == lines.Length) throw new FormatException($"A block has no line that says \"{mark}\".");
                return string.Join('\n', lines[from..i]);
            }

            if (After("SUMMARY:") is { } text) summary = text;
            else if (After("NEED:") is { } wanted) need.Add(Clean(wanted));
            else if (After("EDIT:") is { } changed) path = Clean(changed);
            else if (After("NEW:") is { } made)
            {
                if (++i == lines.Length || lines[i].TrimEnd() != Find) throw new FormatException($"After NEW: write \"{Find}\", an empty search part, \"{Middle}\" and the file.");
                if (Until(Middle).Trim().Length > 0) throw new FormatException("The search part of a new file must be empty.");
                created[Clean(made)] = Until(End) + "\n";
            }
            else if (line == Find)
            {
                if (path is null) throw new FormatException("Write \"EDIT: path\" before each search part.");
                var find = Until(Middle);
                edits.Add((path, find, Until(End)));
            }
        }
        return new CodeEdits(edits, created, need, summary);
    }

    private static string Clean(string path) => path.Trim().Replace('\\', '/');

    /// <summary>Changes the files, or none of them. Returns what is wrong, to tell the AI, or null.</summary>
    /// <param name="shown">The files the AI has seen. It can't change others.</param>
    /// <param name="kept">Files, and folders that end with a slash, that the AI may only read.</param>
    public string? Apply(string folder, IReadOnlyCollection<string> shown, out IReadOnlyList<string> changed, IReadOnlyList<string>? kept = null)
    {
        changed = [];
        if (Edits.Count + New.Count == 0) return "There was no change in the answer. Use the EDIT and NEW blocks exactly as described.";
        var texts = new Dictionary<string, (string Text, bool Mark, bool Windows)>();
        foreach (var path in Edits.Select(e => e.Path).Concat(New.Keys))
            if (kept?.Any(k => k.EndsWith('/') ? path.StartsWith(k, StringComparison.OrdinalIgnoreCase) : path.Equals(k, StringComparison.OrdinalIgnoreCase)) == true)
                return $"You may not change {path}.";
        foreach (var (path, find, replace) in Edits)
        {
            if (!shown.Contains(path)) return $"You have not seen {path}. Write \"NEED: {path}\" alone to see it, or change only the files you were given.";
            if (!SourceFiles.MayChange(path)) return $"You may not change {path}.";
            if (!texts.TryGetValue(path, out var file)) file = SourceFiles.Read(Path.Combine(folder, path)) ?? throw new IOException($"{path} can't be read.");
            var at = find.Length == 0 ? -1 : file.Text.IndexOf(find, StringComparison.Ordinal);
            if (at < 0) return $"This text is not in {path}. Copy it exactly, with its spaces:\n{find}";
            if (file.Text.IndexOf(find, at + 1, StringComparison.Ordinal) >= 0) return $"This text is in {path} more than once. Add more lines around it:\n{find}";
            texts[path] = file with { Text = file.Text[..at] + replace + file.Text[(at + find.Length)..] };
        }
        foreach (var (path, content) in New)
        {
            if (!SourceFiles.MayChange(path) || !SourceFiles.IsPlain(path)) return $"You may not create {path}.";
            if (Path.Exists(Path.Combine(folder, path))) return $"{path} already exists. Use EDIT to change it.";
            texts[path] = (content, false, false);
        }
        foreach (var (path, file) in texts)
        {
            var target = Path.Combine(folder, path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, file.Windows ? file.Text.Replace("\n", "\r\n") : file.Text, new UTF8Encoding(file.Mark));
        }
        changed = [.. texts.Keys];
        return null;
    }
}

/// <summary>Which files of an app an AI may see and change.</summary>
internal static class SourceFiles
{
    private const long MaxFile = 300_000;
    private static readonly string[] Endings =
        [".cs", ".xaml", ".csproj", ".props", ".targets", ".sln", ".slnx", ".json", ".xml", ".resx", ".config", ".manifest", ".md", ".txt", ".html", ".css", ".js", ".mjs", ".cjs", ".ts", ".sql", ".java", ".kt", ".py", ".bat", ".ps1", ".iss", ".editorconfig"];
    // These run outside the app, on this PC or on GitHub, before anybody tries the change.
    private static readonly string[] NotChanged = [".bat", ".ps1", ".iss", ".targets"];
    // They decide which commands run and what is downloaded.
    private static readonly string[] NotChangedNames = [ElectronApp.ProjectFile, ElectronApp.LockFile];

    public static IReadOnlyList<string> List(string folder) => SafeFiles.ListFiles(folder)
        .Where(p => IsPlain(p) && !SafeFiles.HoldsSecrets(Path.GetFileName(p)) && Endings.Any(e => p.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
        .Where(p => Path.GetFileName(p) is not (ElectronApp.LockFile or "packages.lock.json"))
        .Where(p => new FileInfo(Path.Combine(folder, p)).Length <= MaxFile).Order(StringComparer.Ordinal).ToList();

    public static bool MayChange(string path) => Endings.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase))
        && !NotChanged.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase))
        && !NotChangedNames.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase) && !SafeFiles.HoldsSecrets(Path.GetFileName(path));

    /// <summary>True for a path below the app's folder that is not hidden, such as ".github".</summary>
    public static bool IsPlain(string path) => path.Length is > 0 and < 200 && !path.Any(c => char.IsControl(c) || "<>:\"|?*\\".Contains(c))
        && path.Split('/').All(part => part.Length > 0 && !part.StartsWith('.') && !part.EndsWith('.') && !part.EndsWith(' ')
            && !part.Equals("bin", StringComparison.OrdinalIgnoreCase) && !part.Equals("obj", StringComparison.OrdinalIgnoreCase));

    /// <summary>The text with simple line ends, and how the file was written, or null when it is not UTF-8.</summary>
    public static (string Text, bool Mark, bool Windows)? Read(string file)
    {
        var bytes = File.ReadAllBytes(file);
        var mark = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        try
        {
            var text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes.AsSpan(mark ? 3 : 0));
            return text.Contains('\0') ? null : (text.Replace("\r\n", "\n"), mark, text.Contains("\r\n"));
        }
        catch (DecoderFallbackException) { return null; }
    }
}
