namespace DevHub.Core.Tests;

/// <summary>Uses a small script in place of Claude Code, so these tests never contact Anthropic. The script needs a Unix shell.</summary>
public sealed class ClaudeEngineTests : IDisposable
{
    private const string SignedIn = """{"loggedIn": true, "authMethod": "claude.ai"}""";
    private readonly TempFolder _temp = new();
    public void Dispose() => _temp.Dispose();

    private string Seen(string name) => File.ReadAllText(Path.Combine(_temp.Path, name));

    private ClaudeEngine Claude(string status, string answer, int exit = 0)
    {
        Directory.CreateDirectory(_temp.Path);
        var script = Path.Combine(_temp.Path, "claude");
        File.WriteAllText(Path.Combine(_temp.Path, "status"), status);
        File.WriteAllText(Path.Combine(_temp.Path, "answer"), answer);
        File.WriteAllText(script, $$"""
            #!/bin/sh
            if [ "$1" = auth ]; then cat "{{_temp.Path}}/status"; exit 0; fi
            cat > "{{_temp.Path}}/question"
            for a in "$@"; do echo "[$a]"; done > "{{_temp.Path}}/arguments"
            echo "key:$ANTHROPIC_API_KEY" > "{{_temp.Path}}/key"
            echo "a warning" >&2
            cat "{{_temp.Path}}/answer"
            exit {{exit}}
            """.ReplaceLineEndings("\n"));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        return new ClaudeEngine(script);
    }

    [Fact]
    public async Task The_question_is_sent_without_tools_or_an_API_key()
    {
        if (OperatingSystem.IsWindows()) return;
        Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", "secret");
        try
        {
            var claude = Claude(SignedIn, """{"type":"result","is_error":false,"stop_reason":"end_turn","result":"ចម្លើយ {x}"}""");
            Assert.Equal("ចម្លើយ {x}", await claude.AskAsync("Rules", "សំណួរ", null, default));
        }
        finally
        {
            Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", null);
        }
        Assert.Equal("Rules\n\nសំណួរ", Seen("question"));
        Assert.Contains("[--tools]\n[]\n", Seen("arguments"));
        Assert.Equal("key:\n", Seen("key"));
    }

    [Theory]
    [InlineData("""{"loggedIn": false, "authMethod": "none"}""", "", 0, "isn't signed in with your Claude account")]
    [InlineData("""{"loggedIn": true, "authMethod": "api_key"}""", "", 0, "isn't signed in with your Claude account")]
    [InlineData("error: unknown command", "", 0, "isn't signed in with your Claude account")]
    [InlineData(SignedIn, """{"is_error":true,"result":"You've hit your session limit · resets 3pm"}""", 1, "reached the limit")]
    [InlineData(SignedIn, """{"is_error":true,"result":"Something else"}""", 0, "didn't answer. Something else")]
    [InlineData(SignedIn, """{"is_error":false,"stop_reason":"max_tokens","result":"half"}""", 0, "too long")]
    [InlineData(SignedIn, "error: unknown option '--safe-mode'", 1, "didn't answer")]
    public async Task Problems_are_explained(string status, string answer, int exit, string expected)
    {
        if (OperatingSystem.IsWindows()) return;
        Assert.Contains(expected, (await Assert.ThrowsAnyAsync<DevHubException>(() => Claude(status, answer, exit).AskAsync("Rules", "Question", null, default))).Message);
    }

    [Fact]
    public async Task A_PC_without_Claude_Code_is_told_what_to_install()
    {
        var problem = await Assert.ThrowsAsync<DevHubException>(() => new ClaudeEngine(Path.Combine(_temp.Path, "missing")).EnsureReadyAsync(default));
        Assert.Contains("install.ps1", problem.NextStep);
        Assert.StartsWith("https://", problem.Link);
    }
}
