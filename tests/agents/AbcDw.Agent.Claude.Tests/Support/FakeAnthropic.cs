using System.Net;
using System.Text;
using System.Text.Json;
using Xunit;

namespace AbcDw.Agent.Claude.Tests;

/// <summary>
/// Stands where Anthropic does for a test: it answers each request the provider sends with
/// the next of the answers a test gave it, and keeps what it was sent. No request leaves
/// the test.
/// </summary>
internal sealed class FakeAnthropic : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _answers = new();

    /// <summary>The requests that were sent, in order.</summary>
    public List<SentRequest> Requests { get; } = [];

    /// <summary>The one request that was sent, as JSON.</summary>
    public JsonElement Sent => Assert.Single(Requests).Body;

    /// <summary>A provider whose requests come here.</summary>
    public ClaudeAgentProvider Provider() => new(new HttpClient(this));

    /// <summary>Answers the next request with a stream of events.</summary>
    public FakeAnthropic Streams(ClaudeStream stream) =>
        Answers(_ => Response(HttpStatusCode.OK, stream.ToString(), "text/event-stream"));

    /// <summary>Answers the next request with a stream that is given as it reads piece by piece.</summary>
    public FakeAnthropic Streams(Stream stream) => Answers(_ => new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StreamContent(stream) { Headers = { ContentType = new("text/event-stream") } },
    });

    /// <summary>Answers the next request with an error, which the provider is told not to ask about again.</summary>
    public FakeAnthropic Refuses(HttpStatusCode status, string type, string message, bool mayAskAgain = false) => Answers(_ =>
    {
        var response = Response(
            status,
            JsonSerializer.Serialize(new { type = "error", error = new { type, message }, request_id = "req_011CTest" }),
            "application/json");
        response.Headers.Add("request-id", "req_011CTest");
        if (mayAskAgain)
        {
            // Asked again at once, so that a test does not wait.
            response.Headers.Add("retry-after-ms", "1");
        }
        else
        {
            response.Headers.Add("x-should-retry", "false");
        }

        return response;
    });

    /// <summary>Does not answer the next request at all, as a server that cannot be reached does not.</summary>
    public FakeAnthropic IsNotReached() => Answers(_ => throw new HttpRequestException("No such host is known. (api.anthropic.com:443)"));

    private FakeAnthropic Answers(Func<HttpRequestMessage, HttpResponseMessage> answer)
    {
        _answers.Enqueue(answer);
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? "{}" : await request.Content.ReadAsStringAsync(cancellationToken);
        using var document = JsonDocument.Parse(body);
        Requests.Add(new SentRequest(
            request.Method.Method,
            request.RequestUri!,
            request.Headers.ToDictionary(header => header.Key, header => string.Join(",", header.Value), StringComparer.OrdinalIgnoreCase),
            document.RootElement.Clone()));
        return _answers.TryDequeue(out var answer)
            ? answer(request)
            : throw new InvalidOperationException("The test gave no answer for this request.");
    }

    private static HttpResponseMessage Response(HttpStatusCode status, string body, string mediaType) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, mediaType) };
}

/// <summary>A request as it was sent.</summary>
internal sealed record SentRequest(string Method, Uri Address, IReadOnlyDictionary<string, string> Headers, JsonElement Body);

/// <summary>
/// A stream of events as Anthropic writes one for a message, built up block by block the way
/// the Messages API sends it.
/// </summary>
internal sealed class ClaudeStream
{
    private readonly StringBuilder _events = new();
    private int _blocks;

    /// <summary>Begins a message.</summary>
    public static ClaudeStream Begins(string model = "claude-opus-5-5", long inputTokens = 25, long cacheRead = 0, long cacheCreated = 0)
    {
        var stream = new ClaudeStream();
        stream.Event("message_start", new
        {
            type = "message_start",
            message = new
            {
                id = "msg_01Test",
                type = "message",
                role = "assistant",
                model,
                content = Array.Empty<object>(),
                stop_reason = (string?)null,
                stop_sequence = (string?)null,
                usage = new
                {
                    input_tokens = inputTokens,
                    cache_creation_input_tokens = cacheCreated,
                    cache_read_input_tokens = cacheRead,
                    output_tokens = 1,
                },
            },
        });
        return stream.Ping();
    }

    /// <summary>A sign of life, which Anthropic sends now and then and which says nothing.</summary>
    public ClaudeStream Ping() => Event("ping", new { type = "ping" });

    /// <summary>A block of text, written in the pieces given.</summary>
    public ClaudeStream Text(params string[] pieces)
    {
        var index = _blocks++;
        Event("content_block_start", new { type = "content_block_start", index, content_block = new { type = "text", text = "" } });
        foreach (var piece in pieces)
        {
            Event("content_block_delta", new { type = "content_block_delta", index, delta = new { type = "text_delta", text = piece } });
        }

        return Event("content_block_stop", new { type = "content_block_stop", index });
    }

    /// <summary>A block of what the model thought, sealed with a signature.</summary>
    public ClaudeStream Thinking(string thinking, string signature)
    {
        var index = _blocks++;
        Event("content_block_start", new { type = "content_block_start", index, content_block = new { type = "thinking", thinking = "", signature = "" } });
        if (thinking.Length > 0)
        {
            Event("content_block_delta", new { type = "content_block_delta", index, delta = new { type = "thinking_delta", thinking } });
        }

        Event("content_block_delta", new { type = "content_block_delta", index, delta = new { type = "signature_delta", signature } });
        return Event("content_block_stop", new { type = "content_block_stop", index });
    }

    /// <summary>A call of a tool, whose input is written in the pieces given.</summary>
    /// <param name="ends">False for a call the message ends in the middle of.</param>
    public ClaudeStream ToolUse(string id, string name, string[] inputPieces, bool ends = true)
    {
        var index = _blocks++;
        Event("content_block_start", new
        {
            type = "content_block_start", index, content_block = new { type = "tool_use", id, name, input = new { } },
        });
        foreach (var piece in inputPieces)
        {
            Event("content_block_delta", new { type = "content_block_delta", index, delta = new { type = "input_json_delta", partial_json = piece } });
        }

        return ends ? Event("content_block_stop", new { type = "content_block_stop", index }) : this;
    }

    /// <summary>Ends the message.</summary>
    public ClaudeStream Ends(string stopReason = "end_turn", long outputTokens = 15, object? stopDetails = null)
    {
        Event("message_delta", new
        {
            type = "message_delta",
            delta = new { stop_reason = stopReason, stop_sequence = (string?)null, stop_details = stopDetails },
            usage = new { output_tokens = outputTokens },
        });
        return Event("message_stop", new { type = "message_stop" });
    }

    /// <summary>An error in the middle of the stream, as Anthropic says one there.</summary>
    public ClaudeStream Fails(string type, string message) =>
        Event("error", new { type = "error", error = new { type, message } });

    private ClaudeStream Event(string name, object data)
    {
        _events.Append("event: ").Append(name).Append('\n');
        _events.Append("data: ").Append(JsonSerializer.Serialize(data)).Append("\n\n");
        return this;
    }

    public override string ToString() => _events.ToString();
}
