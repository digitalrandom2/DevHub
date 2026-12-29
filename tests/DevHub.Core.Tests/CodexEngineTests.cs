namespace DevHub.Core.Tests;

/// <summary>Uses a small script in place of Codex, so these tests never contact OpenAI. The script needs a Unix shell.</summary>
public sealed class CodexEngineTests : IDisposable
{
    private readonly TempFolder _temp = new();
    public void Dispose() => _temp.Dispose();

    private string Seen(string name) => File.ReadAllText(Path.Combine(_temp.Path, name));

    private CodexEngine Codex(string status, string exec)
    {
        Directory.CreateDirectory(_temp.Path);
        var script = Path.Combine(_temp.Path, "codex");
        File.WriteAllText(script, $$"""
            #!/bin/sh
            if [ "$1" = login ]; then echo "{{status}}" >&2; exit 0; fi
            cat > "{{_temp.Path}}/question"
            echo "$@" > "{{_temp.Path}}/arguments"
            echo "key:$OPENAI_API_KEY" > "{{_temp.Path}}/key"
            while [ $# -gt 0 ]; do if [ "$1" = -o ]; then answer="$2"; fi; shift; done
            {{exec}}
            """.ReplaceLineEndings("\n"));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        return new CodexEngine(script);
    }

    [Fact]
    public async Task The_question_is_sent_without_access_to_files_or_an_API_key()
    {
        if (OperatingSystem.IsWindows()) return;
        Environment.SetEnvironmentVariable("OPENAI_API_KEY", "secret");
        try
        {
            Assert.Equal("ចម្លើយ", await Codex("Logged in using ChatGPT", "printf 'ចម្លើយ' > \"$answer\"").AskAsync("Rules", "សំណួរ", null, default));
        }
        finally
        {
            Environment.SetEnvironmentVariable("OPENAI_API_KEY", null);
        }
        Assert.Contains("សំណួរ", Seen("question"));
        Assert.StartsWith("exec --sandbox read-only", Seen("arguments"));
        Assert.Equal("key:\n", Seen("key"));
    }

    [Theory]
    [InlineData("Logged in using an API key", "", "isn't signed in with a ChatGPT account")]
    [InlineData("Not logged in", "", "isn't signed in with a ChatGPT account")]
    [InlineData("Logged in using ChatGPT", "echo \"You've hit your usage limit.\" >&2; exit 1", "reached the limit")]
    [InlineData("Logged in using ChatGPT", "exit 0", "didn't answer")]
    public async Task Problems_are_explained(string status, string exec, string expected)
    {
        if (OperatingSystem.IsWindows()) return;
        Assert.Contains(expected, (await Assert.ThrowsAsync<DevHubException>(() => Codex(status, exec).AskAsync("Rules", "Question", null, default))).Message);
    }

    [Fact]
    public async Task A_PC_without_Codex_is_told_what_to_install() =>
        Assert.Contains("Install the ChatGPT app", (await Assert.ThrowsAsync<DevHubException>(
            () => new CodexEngine(Path.Combine(_temp.Path, "missing")).EnsureReadyAsync(default))).NextStep);

    [Fact]
    public void The_choice_is_off_at_first_and_is_remembered()
    {
        Directory.CreateDirectory(_temp.Path);
        var file = Path.Combine(_temp.Path, "settings.json");
        Assert.False(new Settings(file).UseCodex);
        new Settings(file).UseCodex = true;
        Assert.True(new Settings(file).UseCodex);
    }
}
