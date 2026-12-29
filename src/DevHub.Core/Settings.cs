using System.Text.Json;

namespace DevHub.Core;

/// <summary>The owner's choices for DevHub itself, in one small file.</summary>
public sealed class Settings(string file)
{
    private sealed record Values(bool UseCodex = false, DateTimeOffset? LastBackup = null);

    /// <summary>Whether Codex reviews finished apps. Off until the owner turns it on, because it sends code to OpenAI.</summary>
    public bool UseCodex
    {
        get => Read().UseCodex;
        set => Write(Read() with { UseCodex = value });
    }

    /// <summary>When everything was last backed up without a problem.</summary>
    public DateTimeOffset? LastBackup
    {
        get => Read().LastBackup;
        set => Write(Read() with { LastBackup = value });
    }

    private Values Read()
    {
        try { return JsonSerializer.Deserialize<Values>(File.ReadAllText(file)) ?? new Values(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new Values(); }
    }

    private void Write(Values values) => SafeFiles.WriteAllTextAtomic(file, JsonSerializer.Serialize(values));
}
