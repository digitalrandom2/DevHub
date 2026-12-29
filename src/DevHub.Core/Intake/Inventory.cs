namespace DevHub.Core;

/// <summary>What DevHub can tell about a project by looking at its files. Nothing in it is run.</summary>
/// <param name="Kind">What it was made with, or "Unknown".</param>
/// <param name="CanBuild">True only for apps made from DevHub's own template.</param>
public sealed record Inventory(string Kind, int Files, long Size, IReadOnlyList<string> Languages, bool CanBuild)
{
    private static readonly (string Ending, string Name)[] KnownLanguages =
    [
        (".cs", "C#"), (".xaml", "XAML"), (".js", "JavaScript"), (".jsx", "JavaScript"), (".ts", "TypeScript"), (".tsx", "TypeScript"),
        (".py", "Python"), (".html", "HTML"), (".css", "CSS"), (".kt", "Kotlin"), (".java", "Java"), (".swift", "Swift"), (".dart", "Dart"),
        (".php", "PHP"), (".go", "Go"), (".rs", "Rust"), (".cpp", "C++"), (".c", "C"), (".sql", "SQL"), (".ps1", "PowerShell"), (".bat", "Batch"),
    ];

    public static Inventory Of(string folder)
    {
        var paths = SafeFiles.ListFiles(folder).ToList();
        bool Has(string name) => paths.Any(p => Path.GetFileName(p).Equals(name, StringComparison.OrdinalIgnoreCase));
        bool Ends(string ending) => paths.Any(p => p.EndsWith(ending, StringComparison.OrdinalIgnoreCase));

        var ours = AppBuilder.LoadState(folder) is not null;
        var kind = ours ? "DevHub app"
            : ElectronApp.Read(folder) is not null ? "Electron"
            : Has("pubspec.yaml") ? "Flutter"
            : Has("AndroidManifest.xml") ? "Android"
            : paths.Any(p => p.Contains(".xcodeproj/", StringComparison.OrdinalIgnoreCase)) ? "iPhone, iPad or Mac"
            : Has("wrangler.toml") || Has("wrangler.jsonc") || Has("wrangler.json") ? "Cloudflare website or service"
            : Has("manifest.json") && !Has("package.json") ? "Browser extension or web app"
            : Has("package.json") ? "JavaScript (Node.js)"
            : Ends(".csproj") || Ends(".sln") || Ends(".slnx") ? ".NET"
            : Has("pyproject.toml") || Has("requirements.txt") || Ends(".py") ? "Python"
            : Has("go.mod") ? "Go"
            : Has("Cargo.toml") ? "Rust"
            : Has("index.html") ? "Website"
            : "Unknown";
        var languages = paths.GroupBy(p => KnownLanguages.FirstOrDefault(l => p.EndsWith(l.Ending, StringComparison.OrdinalIgnoreCase)).Name)
            .Where(g => g.Key is not null).OrderByDescending(g => g.Count()).Select(g => g.Key!).Take(5).ToList();
        return new Inventory(kind, paths.Count, paths.Sum(p => new FileInfo(Path.Combine(folder, p)).Length), languages, ours);
    }
}
