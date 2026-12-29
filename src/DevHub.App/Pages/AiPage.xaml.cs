using System.Windows;
using System.Windows.Controls;
using DevHub.Core;

namespace DevHub.App.Pages;

/// <summary>Which AIs can help, what each may do, and whether they really work now.</summary>
public partial class AiPage : UserControl
{
    private readonly MainWindow _shell;

    public AiPage(MainWindow shell)
    {
        InitializeComponent();
        _shell = shell;
        CodexChoice.IsChecked = shell.Services.Settings.UseCodex;
        MagnitudeState.Text = CodexState.Text = ClaudeState.Text = Texts.Get("Not checked yet.");
    }

    private void CodexChoice_Click(object sender, RoutedEventArgs e)
    {
        var on = CodexChoice.IsChecked == true;
        var settings = _shell.Services.Settings;
        CodexChoice.IsChecked = settings.UseCodex; // until it is known to work
        _shell.Run(async cancel =>
        {
            if (on) await _shell.Services.Codex.EnsureReadyAsync(cancel);
            settings.UseCodex = on;
            _shell.Services.Memory.Log(EventLevel.Info, "AI", $"Help from Codex was turned {(on ? "on" : "off")}");
            return on;
        }, saved => CodexChoice.IsChecked = saved);
    }

    private void Check_Click(object sender, RoutedEventArgs e)
    {
        MagnitudeState.Text = CodexState.Text = ClaudeState.Text = Texts.Get("Checking");
        _shell.Run(async cancel => (await _shell.Services.Check.MagnitudeAsync(cancel), await _shell.Services.Check.CodexAsync(cancel), await _shell.Services.Check.ClaudeAsync(cancel)), found =>
        {
            MagnitudeState.Text = Line(found.Item1);
            CodexState.Text = Line(found.Item2);
            ClaudeState.Text = Line(found.Item3);
        });
    }

    private static string Line(SystemFact fact)
    {
        var row = new FactRow(fact);
        return $"{row.State}. {row.Details}";
    }
}
