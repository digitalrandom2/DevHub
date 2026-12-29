using System.Net;
using System.Net.Sockets;
using System.Text;

namespace DevHub.Core.Tests;

public sealed class LocalAiEngineTests
{
    /// <summary>A tiny engine on this PC that sends the given lines and then hangs up.</summary>
    private sealed class FakeServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        public string Address { get; }
        public string LastRequest { get; private set; } = "";

        public FakeServer(int status, params string[] lines)
        {
            using (var probe = new TcpListener(IPAddress.Loopback, 0))
            {
                probe.Start();
                Address = $"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}/v1";
            }
            _listener.Prefixes.Add(Address + "/");
            _listener.Start();
            _ = Task.Run(async () =>
            {
                while (_listener.IsListening)
                {
                    var context = await _listener.GetContextAsync();
                    using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
                    var isModels = context.Request.Url!.AbsolutePath.EndsWith("/models", StringComparison.Ordinal);
                    if (!isModels) LastRequest = await reader.ReadToEndAsync();
                    context.Response.StatusCode = isModels ? 200 : status;
                    var text = isModels ? """{"data":[{"id":"small:4b"},{"id":"hf:x/Inkling-2-Mini.gguf"}]}""" : string.Join("\n\n", lines) + "\n\n";
                    await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(text));
                    context.Response.Close();
                }
            });
        }

        public void Dispose() => _listener.Close();
    }

    private static string Part(string content, string finish = "null") =>
        $$"""data: {"choices":[{"delta":{"content":"{{content}}"},"finish_reason":{{finish}}}]}""";

    private static async Task<string> Ask(FakeServer server)
    {
        using var ai = new LocalAiEngine(server.Address);
        return await ai.AskAsync("rules", "request", null, default);
    }

    [Fact]
    public async Task The_streamed_answer_is_joined_and_the_tested_model_is_preferred()
    {
        using var server = new FakeServer(200,
            """data: {"choices":[{"delta":{"reasoning_content":"hmm"}}]}""", ": keep-alive", Part("សួស្តី"), Part("!", "\"stop\""), "data: [DONE]");
        Assert.Equal("សួស្តី!", await Ask(server));
        Assert.Contains("Inkling-2-Mini", server.LastRequest);
    }

    [Fact]
    public async Task An_answer_that_was_cut_off_is_not_used()
    {
        using var tooLong = new FakeServer(200, Part("half", "\"length\""), "data: [DONE]");
        Assert.Contains("4 of answer, ending with: half", (await Assert.ThrowsAsync<AnswerTooLongException>(() => Ask(tooLong))).Details);
        using var hungUp = new FakeServer(200, Part("half"));
        Assert.Contains("before it finished", (await Assert.ThrowsAsync<DevHubException>(() => Ask(hungUp))).Message);
    }

    [Fact]
    public async Task Problems_are_explained()
    {
        using var refused = new FakeServer(500, "out of memory");
        Assert.Contains("out of memory", (await Assert.ThrowsAsync<DevHubException>(() => Ask(refused))).Message);
        using var nobody = new LocalAiEngine("http://127.0.0.1:9/v1");
        Assert.Contains("Open Magnitude", (await Assert.ThrowsAsync<DevHubException>(() => nobody.FindModelAsync(default))).NextStep);
    }

    [Theory]
    [InlineData("http://example.com/v1")]
    [InlineData("http://192.168.1.5:10100/v1")]
    [InlineData("not an address")]
    public void Only_this_PC_is_accepted(string address) =>
        Assert.Throws<DevHubException>(() => new LocalAiEngine(address));
}
