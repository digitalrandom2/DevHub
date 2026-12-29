using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace DevHub.Core;

/// <summary>The AI wrote until it hit its limit. Small models sometimes think too long or repeat themselves.</summary>
/// <param name="details">For the trial report: how much was thinking, and how the answer ended.</param>
public sealed class AnswerTooLongException(string details) : DevHubException(
    "The free AI's answer was too long, so it was cut off.", "Try again. If it keeps happening, describe a smaller app.")
{
    public const string Advice = "Your last answer was cut off because it was far too long. Think briefly, keep the answer short, and do not repeat anything.";
    public string Details { get; } = details;
}

/// <summary>An AI that answers one request at a time. It only returns text and cannot touch any files.</summary>
public interface IAiEngine
{
    /// <param name="progress">Receives the number of characters written so far.</param>
    Task<string> AskAsync(string instructions, string request, IProgress<int>? progress, CancellationToken cancel);
}

/// <summary>
/// An AI engine that speaks OpenAI's chat format on this PC, such as Magnitude, Ollama or LM Studio.
/// Only addresses on this PC are accepted, so a project can't leave it by accident.
/// </summary>
public sealed class LocalAiEngine : IAiEngine, IDisposable
{
    public const string MagnitudeAddress = "http://127.0.0.1:10100/inference/v1";
    private const string PreferredModel = "Inkling-2-Mini";

    // The first load of a large model took about four minutes on the owner's PC.
    private static readonly TimeSpan FirstWordLimit = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan SilenceLimit = TimeSpan.FromMinutes(2);

    private readonly HttpClient _http;
    private readonly string _address;
    private string? _model;

    public LocalAiEngine(string address = MagnitudeAddress, string? model = null)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || !uri.IsLoopback || uri.Scheme != Uri.UriSchemeHttp)
            throw new DevHubException("The free AI must run on this PC.", $"Use an address such as {MagnitudeAddress}.");
        _address = address.TrimEnd('/');
        _model = model;
        // No proxy and no redirects: both could send a project to another computer.
        _http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public void Dispose() => _http.Dispose();

    /// <summary>The model that will be used. Also proves that the engine is running.</summary>
    /// <param name="again">Asks even when the answer is known, to find out whether the AI still runs.</param>
    public async Task<string> FindModelAsync(CancellationToken cancel, bool again = false)
    {
        if (_model is not null && !again) return _model;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            using var list = await _http.GetFromJsonAsync<JsonDocument>(_address + "/models", limit.Token);
            var ids = list!.RootElement.GetProperty("data").EnumerateArray().Select(m => m.GetProperty("id").GetString()!).ToList();
            return _model = ids.Find(id => id.Contains(PreferredModel, StringComparison.OrdinalIgnoreCase))
                ?? ids.FirstOrDefault()
                ?? throw new DevHubException("The free AI has no model installed.", "Open Magnitude and download a model, then try again.");
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException
            || (e is OperationCanceledException && !cancel.IsCancellationRequested))
        {
            throw NotRunning(e);
        }
    }

    public async Task<string> AskAsync(string instructions, string request, IProgress<int>? progress, CancellationToken cancel)
    {
        var body = new Dictionary<string, object>
        {
            ["model"] = await FindModelAsync(cancel),
            ["stream"] = true,
            ["temperature"] = 0.2,
            ["max_tokens"] = 16000,
            ["reasoning_effort"] = "low",
            ["messages"] = new object[]
            {
                new { role = "system", content = instructions },
                new { role = "user", content = request },
            },
        };

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(FirstWordLimit);
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, _address + "/chat/completions") { Content = JsonContent.Create(body) };
            using var response = await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (!response.IsSuccessStatusCode)
            {
                var detail = await response.Content.ReadAsStringAsync(limit.Token);
                throw new DevHubException(
                    $"The free AI refused the request ({(int)response.StatusCode}). {detail[..Math.Min(detail.Length, 300)]}".TrimEnd(),
                    response.StatusCode == HttpStatusCode.NotFound
                        ? "Check in Magnitude that the model is still installed."
                        : "Restart Magnitude, then try again.");
            }

            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(limit.Token), Encoding.UTF8);
            return await ReadAnswerAsync(reader, progress, limit);
        }
        catch (Exception e) when (e is HttpRequestException or IOException)
        {
            throw NotRunning(e);
        }
        catch (OperationCanceledException e) when (!cancel.IsCancellationRequested)
        {
            throw new DevHubException("The free AI stopped answering.", "Restart Magnitude, then try again.", inner: e);
        }
    }

    private static async Task<string> ReadAnswerAsync(StreamReader reader, IProgress<int>? progress, CancellationTokenSource limit)
    {
        var answer = new StringBuilder();
        var thinking = 0;
        string? finish = null;
        while (await reader.ReadLineAsync(limit.Token) is { } line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            limit.CancelAfter(SilenceLimit);
            var data = line[5..].Trim();
            if (data == "[DONE]") break;

            JsonDocument part;
            try { part = JsonDocument.Parse(data); }
            catch (JsonException) { continue; }
            using (part)
            {
                if (part.RootElement.TryGetProperty("error", out var error))
                    throw new DevHubException($"The free AI reported a problem: {error}", "Restart Magnitude, then try again.");
                if (!part.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0) continue;
                var choice = choices[0];
                if (choice.TryGetProperty("delta", out var delta))
                {
                    if (delta.TryGetProperty("content", out var text) && text.ValueKind == JsonValueKind.String)
                    {
                        answer.Append(text.GetString());
                        progress?.Report(answer.Length);
                    }
                    if ((delta.TryGetProperty("reasoning_content", out var thought) || delta.TryGetProperty("reasoning", out thought))
                        && thought.ValueKind == JsonValueKind.String) thinking += thought.GetString()!.Length;
                }
                if (choice.TryGetProperty("finish_reason", out var reason) && reason.ValueKind == JsonValueKind.String) finish = reason.GetString();
            }
        }

        return finish switch
        {
            "length" => throw new AnswerTooLongException(
                $"{thinking} characters of thinking and {answer.Length} of answer, ending with: {answer.ToString(Math.Max(0, answer.Length - 400), Math.Min(400, answer.Length))}"),
            null => throw new DevHubException("The free AI stopped before it finished.", "Try again. If it keeps happening, restart Magnitude."),
            _ => answer.ToString(),
        };
    }

    private static DevHubException NotRunning(Exception e) =>
        new("DevHub can't reach the free AI on this PC.", "Open Magnitude, wait until it is ready, then try again.", inner: e);
}
