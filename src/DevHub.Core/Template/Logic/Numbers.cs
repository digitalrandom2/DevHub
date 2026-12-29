namespace MyApp;

/// <summary>Reads numbers as people type them, in 0-9 or in another script's digits, such as Khmer.</summary>
public static class Numbers
{
    public static bool TryRead(string? text, out int number) => int.TryParse(Plain(text), out number);

    public static bool TryRead(string? text, out decimal number) => decimal.TryParse(Plain(text), out number);

    private static string Plain(string? text) =>
        string.Concat((text ?? "").Select(c => char.IsDigit(c) ? (char)('0' + (int)char.GetNumericValue(c)) : c));
}
