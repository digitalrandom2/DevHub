using System.Reflection;
using System.Text;

namespace DevHub.Core;

/// <summary>A text file the owner can send when they need help. It holds no code, app data, passwords or user name.</summary>
public static class Diagnostics
{
    public static string Version { get; } =
        typeof(Diagnostics).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "unknown";

    public static string Write(IReadOnlyList<SystemFact> facts, ProjectMemory memory)
    {
        var text = new StringBuilder($"Digital Random | DevHub {Version}\nMade {DateTimeOffset.Now:u}\n\nThis PC\n");
        foreach (var fact in facts) text.Append($"[{fact.State}] {fact.Name}: {fact.Found}\n");
        text.Append("\nLast events, newest first\n");
        foreach (var e in memory.Events(limit: 200)) text.Append($"{e.At:u} [{e.Level}] {e.Kind}: {e.Text.ReplaceLineEndings("\n    ")}\n");
        return Clean(text.ToString());
    }

    internal static string Clean(string text)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length > 3) text = text.Replace(home, "[your folder]", StringComparison.OrdinalIgnoreCase);
        return ProjectMemory.Redact(text);
    }
}
