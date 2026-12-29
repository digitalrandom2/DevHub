namespace DevHub.Core;

/// <summary>
/// A problem the owner can act on. <see cref="Exception.Message"/> says what happened,
/// <see cref="WorkIsSafe"/> says whether saved work was affected, and <see cref="NextStep"/>
/// gives the one thing to do next. All of it is written to be shown on screen.
/// </summary>
public class DevHubException(string whatHappened, string nextStep, bool workIsSafe = true, Exception? inner = null, string? link = null)
    : Exception(whatHappened, inner)
{
    public string NextStep { get; } = nextStep;
    public bool WorkIsSafe { get; } = workIsSafe;

    /// <summary>A web page that helps with the next step, if there is one.</summary>
    public string? Link { get; } = link;
}
