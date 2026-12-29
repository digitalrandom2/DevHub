using System.Windows;
using System.Windows.Controls;
using DevHub.Core;

namespace DevHub.App.Pages;

/// <summary>Lets the owner choose the AI that works for them. Every place that shows it changes the same setting.</summary>
public partial class LeaderChoice : UserControl
{
    /// <summary>True for GitHub apps, which are too large for the free AI.</summary>
    public bool ForGitHub { get; set; }

    private bool _showing;

    public LeaderChoice()
    {
        InitializeComponent();
        // The choice may have changed in another place since it was last on the screen.
        IsVisibleChanged += (_, _) => { if (IsVisible) Display(); };
    }

    private MainWindow? Shell => Window.GetWindow(this) as MainWindow;

    private void Display()
    {
        if (Shell is not { } shell) return;
        var leader = shell.Services.Settings.Leader;
        if (ForGitHub && leader == Leader.Magnitude) leader = Leader.Codex;
        MagnitudeLeads.Visibility = ForGitHub ? Visibility.Collapsed : Visibility.Visible;
        _showing = true;
        ClaudeLeads.IsChecked = leader == Leader.Claude;
        CodexLeads.IsChecked = leader == Leader.Codex;
        MagnitudeLeads.IsChecked = leader == Leader.Magnitude;
        _showing = false;
        About.Text = Texts.Get((leader, ForGitHub) switch
        {
            (Leader.Claude, false) => "Claude plans, decides which AI does each job, and checks the result. It uses your Claude plan and sends the description and code of the app to Anthropic.",
            (Leader.Claude, true) => "Claude makes the change, using your Claude plan.",
            (Leader.Codex, false) => "Codex plans and builds. It uses your ChatGPT plan and sends the description and code of the app to OpenAI.",
            (Leader.Codex, true) => "Codex makes the change, using your ChatGPT plan.",
            _ => "Magnitude plans and builds for free on this PC. It makes more mistakes than Claude and Codex.",
        });
    }

    /// <remarks>Not the Click event: a screen reader and the arrow keys choose without a click.</remarks>
    private void Leader_Checked(object sender, RoutedEventArgs e)
    {
        if (_showing || Shell is not { } shell) return;
        var chosen = sender == ClaudeLeads ? Leader.Claude : sender == CodexLeads ? Leader.Codex : Leader.Magnitude;
        Display(); // until it is known to work
        var services = shell.Services;
        shell.Run(async cancel =>
        {
            if (chosen == Leader.Claude) await services.Claude.EnsureReadyAsync(cancel);
            if (chosen == Leader.Codex) await services.Codex.EnsureReadyAsync(cancel);
            services.Settings.Leader = chosen;
            services.Memory.Log(EventLevel.Info, "AI", $"{chosen} was chosen to do the work");
            return true;
        }, _ => { }, finished: Display);
    }
}
