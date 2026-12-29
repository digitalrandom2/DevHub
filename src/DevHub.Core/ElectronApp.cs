using System.Text.Json;
using System.Text.RegularExpressions;

namespace DevHub.Core;

/// <summary>
/// What DevHub knows about apps made with Electron. Node.js installs their packages, runs their tests and builds them.
/// Such an app always opens with practice data in the project's own folder, so the owner's real data and accounts are not used.
/// </summary>
internal static partial class ElectronApp
{
    public const string ProjectFile = "package.json", LockFile = "package-lock.json", BuildScript = "build:win";
    private const int OldestNode = 22;

    /// <summary>The app and its tests, or null when this folder is not an Electron app.</summary>
    public static AppParts? Read(string folder)
    {
        var file = Path.Combine(folder, ProjectFile);
        if (!File.Exists(file)) return null;
        try
        {
            using var project = JsonDocument.Parse(File.ReadAllText(file));
            if (!Has("dependencies", "electron") && !Has("devDependencies", "electron")) return null;
            // Exact package versions are needed, so that a build is the same everywhere.
            if (!File.Exists(Path.Combine(folder, LockFile))) return new AppParts(null, [], true);
            // Only Node's own test runner writes results that DevHub can count.
            var tested = Has("scripts", "test") && NodeTest().IsMatch(project.RootElement.GetProperty("scripts").GetProperty("test").ToString());
            return new AppParts(Has("scripts", BuildScript) ? ProjectFile : null, tested ? [ProjectFile] : [], true);

            bool Has(string part, string name) => project.RootElement.ValueKind == JsonValueKind.Object
                && project.RootElement.TryGetProperty(part, out var all) && all.ValueKind == JsonValueKind.Object && all.TryGetProperty(name, out _);
        }
        catch (JsonException) { return null; }
    }

    [GeneratedRegex(@"^node(\.exe)?\s(.*\s)?--test(\s|$)")]
    private static partial Regex NodeTest();

    /// <summary>
    /// The files of the app's online service, and the app's files that the service uses too. A change in them would do nothing
    /// or fail until somebody updates the live service, so DevHub's AI leaves them alone. Folders end with a slash.
    /// </summary>
    public static IReadOnlyList<string> OnlineService(string folder, IReadOnlyList<string> files)
    {
        var services = SafeFiles.ListFiles(folder).Where(f => Path.GetFileName(f) is "wrangler.toml" or "wrangler.json" or "wrangler.jsonc")
            .Select(f => f[..(f.LastIndexOf('/') + 1)]).Where(f => f.Length > 0).ToList();
        var found = new HashSet<string>();
        var open = new Queue<string>(files.Where(f => services.Any(s => f.StartsWith(s, StringComparison.Ordinal))));
        while (open.TryDequeue(out var file))
        {
            if (!IsScript(file)) continue;
            foreach (Match used in Import().Matches(SourceFiles.Read(Path.Combine(folder, file))?.Text ?? ""))
            {
                var path = Path.GetRelativePath(folder, Path.GetFullPath(Path.Combine(folder, Path.GetDirectoryName(file)!, used.Groups[1].Value))).Replace('\\', '/');
                if (files.Contains(path) && !services.Any(s => path.StartsWith(s, StringComparison.Ordinal)) && found.Add(path)) open.Enqueue(path);
            }
        }
        return [.. services, .. found.Order(StringComparer.Ordinal)];
    }

    [GeneratedRegex(@"(?:from|import|require)\s*\(?\s*['""](\.{1,2}/[^'""\r\n]+)['""]")]
    private static partial Regex Import();

    public static bool IsScript(string file) => Path.GetExtension(file).ToLowerInvariant() is ".js" or ".mjs" or ".cjs";

    /// <summary>True for a finished Electron app, which holds its code in "resources".</summary>
    public static bool IsBuilt(string folder) =>
        File.Exists(Path.Combine(folder, "resources", "app.asar")) || Directory.Exists(Path.Combine(folder, "resources", "app"));

    /// <summary>The folder that the app's build script made.</summary>
    public static string BuiltFolder(string code)
    {
        var made = SafeFiles.ListFiles(code).Where(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            .Select(f => Path.GetDirectoryName(Path.Combine(code, f))!).Distinct().Where(IsBuilt).ToList();
        return made.Count == 1 ? made[0] : throw new DevHubException("The app was built, but DevHub can't tell where.", "Your code was not changed.");
    }

    /// <summary>Finds Node.js and the npm that comes with it. DevHub starts npm through Node.js, so no command window or shell is needed.</summary>
    public static async Task<(string Node, string Npm)> FindAsync(CommandService commands, CancellationToken cancel)
    {
        var name = OperatingSystem.IsWindows() ? "node.exe" : "node";
        var folders = new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs") }
            .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        foreach (var folder in folders.Where(Path.IsPathFullyQualified))
        {
            var node = Path.Combine(folder, name);
            if (!File.Exists(node)) continue;
            var npm = new[] { folder, Path.Combine(folder, "..", "lib") }.Select(f => Path.GetFullPath(Path.Combine(f, "node_modules", "npm", "bin", "npm-cli.js"))).FirstOrDefault(File.Exists);
            if (npm is null) continue;
            var (exit, output) = await commands.RunAsync(new(CommandService.CheckNode, node, ["--version"], Path.GetTempPath(), Path.GetTempPath()), cancel);
            if (exit == 0 && int.TryParse(output.TrimStart('v').Split('.')[0], out var version) && version >= OldestNode) return (node, npm);
        }
        throw new DevHubException("This app needs Node.js, a free program, in version 22 or newer.",
            "Click Open page, download the LTS version for Windows, install it, then try again.", link: "https://nodejs.org/en/download");
    }

    /// <summary>Settings for every step: the right Node.js first, and no sign-in that a script could use to change a live service.</summary>
    public static Dictionary<string, string?> Settings(string node) => new()
    {
        ["PATH"] = Path.GetDirectoryName(node) + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"),
        ["CLOUDFLARE_API_TOKEN"] = null, ["CLOUDFLARE_API_KEY"] = null, ["CF_API_TOKEN"] = null, ["CF_API_KEY"] = null,
        ["NODE_OPTIONS"] = null, ["NO_COLOR"] = "1", ["NPM_CONFIG_UPDATE_NOTIFIER"] = "false",
    };

    /// <summary>For tests: also an empty home folder, away from the owner's data and sign-ins, and a results file that can be counted.</summary>
    public static Dictionary<string, string?> TestSettings(string node, string home)
    {
        var settings = Settings(node);
        foreach (var name in new[] { "USERPROFILE", "HOME", "APPDATA", "LOCALAPPDATA", "XDG_CONFIG_HOME" }) settings[name] = home;
        settings["NODE_OPTIONS"] = "--test-reporter=junit --test-reporter-destination=../results/node.xml";
        return settings;
    }

    /// <summary>The part of the output that says what went wrong. npm adds many lines of its own.</summary>
    public static string Errors(string output, string code)
    {
        var lines = output.Split('\n').Select(l => l.Trim().Replace(code + Path.DirectorySeparatorChar, "").Replace('\\', '/'))
            .Where(l => l.Length > 0 && !l.StartsWith("npm ", StringComparison.Ordinal) && !l.StartsWith('>') && !l.StartsWith("at ", StringComparison.Ordinal)).ToList();
        var from = lines.FindIndex(l => l.Contains("Error", StringComparison.Ordinal));
        var told = from < 0 ? lines.TakeLast(10) : lines.Skip(Math.Max(0, from - 3)).Take(10);
        var text = string.Join('\n', told);
        return text.Length > 0 ? text : string.Join('\n', output.Trim().Split('\n').TakeLast(4));
    }
}
