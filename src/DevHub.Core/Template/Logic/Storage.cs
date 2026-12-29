using System.Text.Json;

namespace MyApp;

/// <summary>Keeps the app's data in files, apart from its code. Each save replaces the whole file or nothing.</summary>
public static class Storage
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, IncludeFields = true };

    public static string Folder { get; set; } =
        Environment.GetEnvironmentVariable("DEVHUB_DATA") is { Length: > 0 } folder
            ? folder
            : System.IO.Path.Combine(AppContext.BaseDirectory, "data");

    /// <summary>Reads what was saved under a name, or returns a new empty value.</summary>
    public static T Load<T>(string name) where T : new()
    {
        var file = FileFor(name);
        if (!System.IO.File.Exists(file)) return new T();
        try
        {
            return JsonSerializer.Deserialize<T>(System.IO.File.ReadAllText(file), Options) ?? new T();
        }
        catch (JsonException)
        {
            // Never overwrite data that can't be read. Set it aside instead.
            System.IO.File.Move(file, $"{file}.damaged-{DateTime.UtcNow:yyyyMMddHHmmssfff}");
            return new T();
        }
    }

    public static void Save<T>(string name, T value)
    {
        System.IO.Directory.CreateDirectory(Folder);
        var file = FileFor(name);
        System.IO.File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(value, Options));
        System.IO.File.Move(file + ".tmp", file, overwrite: true);
    }

    private static string FileFor(string name) =>
        name.Length > 0 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            ? System.IO.Path.Combine(Folder, name + ".json")
            : throw new ArgumentException("A storage name may only use English letters, digits, - and _.", nameof(name));
}
