using System.Text.Json;
using System.Text.Json.Serialization;

namespace DevHub.Core;

public enum Look { System, Light, Dark }

public enum Language { English, Khmer }

/// <summary>The AI that plans and builds apps. Claude can also give jobs to the others.</summary>
public enum Leader { Magnitude, Codex, Claude }

/// <summary>The owner's choices for DevHub itself, in one small file.</summary>
public sealed class Settings(string file)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    /// <remarks>Add new choices at the end, each with a default, so that older files still work.</remarks>
    private sealed record Values(
        bool UseCodex = false, DateTimeOffset? LastBackup = null,
        bool SetupDone = false, Look Look = Look.System, Language Language = Language.English, string? ProjectsFolder = null,
        Leader Leader = Leader.Magnitude, bool UseMagnitude = false);

    /// <summary>Whether Codex helps when another AI leads. Off until the owner turns it on, because it sends code to OpenAI.</summary>
    public bool UseCodex
    {
        get => Read().UseCodex;
        set => Write(Read() with { UseCodex = value });
    }

    /// <summary>Whether Claude may give jobs to Magnitude. Off until the owner turns it on, because it makes more mistakes.</summary>
    public bool UseMagnitude
    {
        get => Read().UseMagnitude;
        set => Write(Read() with { UseMagnitude = value });
    }

    /// <summary>Who plans and builds. The free AI until the owner chooses another, because the others send code to their makers.</summary>
    public Leader Leader
    {
        get => Read().Leader;
        set => Write(Read() with { Leader = value });
    }

    /// <summary>When everything was last backed up without a problem.</summary>
    public DateTimeOffset? LastBackup
    {
        get => Read().LastBackup;
        set => Write(Read() with { LastBackup = value });
    }

    /// <summary>Whether the owner has been through the first start.</summary>
    public bool SetupDone
    {
        get => Read().SetupDone;
        set => Write(Read() with { SetupDone = value });
    }

    public Look Look
    {
        get => Read().Look;
        set => Write(Read() with { Look = value });
    }

    public Language Language
    {
        get => Read().Language;
        set => Write(Read() with { Language = value });
    }

    /// <summary>Where new projects go, or null for the usual folder.</summary>
    public string? ProjectsFolder
    {
        get => Read().ProjectsFolder;
        set => Write(Read() with { ProjectsFolder = value });
    }

    private Values Read()
    {
        try { return JsonSerializer.Deserialize<Values>(File.ReadAllText(file), Json) ?? new Values(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new Values(); }
    }

    private void Write(Values values)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        SafeFiles.WriteAllTextAtomic(file, JsonSerializer.Serialize(values, Json));
    }
}
