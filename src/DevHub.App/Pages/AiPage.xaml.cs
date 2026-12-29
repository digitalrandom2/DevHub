using System.Windows;
using System.Windows.Controls;
using DevHub.Core;

namespace DevHub.App.Pages;

/// <summary>Which AIs can help, what each may do, and whether they really work now.</summary>
public partial class AiPage : UserControl
{
    private readonly MainWindow _shell;
    private bool _showing;

    public AiPage(MainWindow shell)
    {
        InitializeComponent();
        _shell = shell;
        ShowChoices();
        ShowStates();
    }

    private void ShowChoices()
    {
        _showing = true;
        CodexChoice.IsChecked = _shell.Services.Settings.UseCodex;
        MagnitudeChoice.IsChecked = _shell.Services.Settings.UseMagnitude;
        _showing = false;
    }

    private void ShowStates()
    {
        var found = _shell.AisChecked;
        MagnitudeState.Text = Line(found?.Magnitude);
        CodexState.Text = Line(found?.Codex);
        ClaudeState.Text = Line(found?.Claude);
        CheckedAt.Text = found is { } f ? Texts.Get("Checked at {0}.", f.At.ToString("t", Texts.Culture)) : "";
    }

    /// <remarks>Not the Click event: a screen reader changes the box without a click.</remarks>
    private void Help_Changed(object sender, RoutedEventArgs e)
    {
        if (_showing) return;
        var on = ((CheckBox)sender).IsChecked == true;
        var codex = sender == CodexChoice;
        ShowChoices(); // until it is known to work
        var services = _shell.Services;
        _shell.Run(async cancel =>
        {
            if (codex && on) await services.Codex.EnsureReadyAsync(cancel);
            if (codex) services.Settings.UseCodex = on;
            else services.Settings.UseMagnitude = on;
            services.Memory.Log(EventLevel.Info, "AI", $"Help from {(codex ? "Codex" : "Magnitude")} was turned {(on ? "on" : "off")}");
            return true;
        }, _ => { }, finished: ShowChoices);
    }

    private void Check_Click(object sender, RoutedEventArgs e)
    {
        MagnitudeState.Text = CodexState.Text = ClaudeState.Text = Texts.Get("Checking");
        CheckedAt.Text = "";
        var check = _shell.Services.Check;
        _shell.Run(async cancel => (DateTime.Now, await check.MagnitudeAsync(cancel), await check.CodexAsync(cancel), await check.ClaudeAsync(cancel)),
            found => _shell.AisChecked = found, finished: ShowStates);
    }

    private static string Line(SystemFact? fact)
    {
        if (fact is null) return Texts.Get("Not checked yet.");
        var row = new FactRow(fact);
        return $"{row.State}. {row.Details}";
    }
}
