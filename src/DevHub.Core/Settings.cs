using System.Text.Json;

namespace DevHub.Core;

/// <summary>The owner's choices for DevHub itself, in one small file.</summary>
public sealed class Settings(string file)
{
    private sealed record Values(bool UseCodex = false);

    /// <summary>Whether Codex reviews finished apps. Off until the owner turns it on, because it sends code to OpenAI.</summary>
    public bool UseCodex
    {
        get
        {
            try { return JsonSerializer.Deserialize<Values>(File.ReadAllText(file))?.UseCodex ?? false; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return false; }
        }
        set => SafeFiles.WriteAllTextAtomic(file, JsonSerializer.Serialize(new Values(value)));
    }
}
