namespace DevHub.Core;

/// <summary>
/// A problem the owner can act on. <see cref="Exception.Message"/> says what happened,
/// <see cref="WorkIsSafe"/> says whether saved work was affected, and <see cref="NextStep"/>
/// gives the one thing to do next. All of it is written to be shown on screen.
/// </summary>
public sealed class DevHubException(string whatHappened, string nextStep, bool workIsSafe = true, Exception? inner = null)
    : Exception(whatHappened, inner)
{
    public string NextStep { get; } = nextStep;
    public bool WorkIsSafe { get; } = workIsSafe;
}
