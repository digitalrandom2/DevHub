using System.Globalization;
using System.Windows.Markup;
using DevHub.Core;

namespace DevHub.App;

/// <summary>
/// The words on the screens. The English text is also the key. A text without a translation stays in English,
/// which is how messages from the core show for now.
/// </summary>
public static partial class Texts
{
    public static Language Language { get; set; }

    /// <summary>Texts that were shown without a translation, for the tests.</summary>
    public static HashSet<string> Missing { get; } = [];

    /// <summary>For dates. English keeps the PC's own format.</summary>
    public static CultureInfo Culture => Language == Language.Khmer ? CultureInfo.GetCultureInfo("km-KH") : CultureInfo.CurrentCulture;

    public static string Get(string english, params object[] values)
    {
        var text = english;
        if (Language == Language.Khmer && !Khmer.TryGetValue(english, out text!))
        {
            Missing.Add(english);
            text = english;
        }
        return values.Length == 0 ? text : string.Format(Culture, text, values);
    }

    /// <summary>A step of the work. It can start with the AI that does it, such as "Codex: Building the window".</summary>
    public static string Step(string step)
    {
        var end = step.IndexOf(": ", StringComparison.Ordinal);
        return end > 0 && step[..end] is "Claude" or "Codex" or "Magnitude" ? $"{step[..end]}: {Get(step[(end + 2)..])}" : Get(step);
    }
}

/// <summary>Shows a text in the owner's language: Text="{l:T Home}".</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class T(string text) : MarkupExtension
{
    [ConstructorArgument("text")]
    public string Text { get; } = text;

    public override object ProvideValue(IServiceProvider serviceProvider) => Texts.Get(Text);
}
