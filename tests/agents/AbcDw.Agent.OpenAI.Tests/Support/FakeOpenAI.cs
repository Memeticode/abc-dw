using System.Net;
using System.Text;
using System.Text.Json;
using Xunit;

namespace AbcDw.Agent.OpenAI.Tests;

/// <summary>
/// Stands where OpenAI does for a test: it answers each request the provider sends with the
/// next of the answers a test gave it, and keeps what it was sent. No request leaves the
/// test.
/// </summary>
internal sealed class FakeOpenAI : HttpMessageHandler
{
    private readonly Queue<Func<CancellationToken, Task<HttpResponseMessage>>> _answers = new();

    /// <summary>The requests that were sent, in order.</summary>
    public List<SentRequest> Requests { get; } = [];

    /// <summary>The one request that was sent, as JSON.</summary>
    public JsonElement Sent => Assert.Single(Requests).Body;

    /// <summary>A provider whose requests come here.</summary>
    /// <param name="waits">How long the provider waits for an answer to begin, when a test says.</param>
    public OpenAIAgentProvider Provider(TimeSpan? waits = null)
    {
        var http = new HttpClient(this);
        if (waits is { } time)
        {
            http.Timeout = time;
        }

        return new OpenAIAgentProvider(http);
    }

    /// <summary>Answers the next request with a stream of events.</summary>
    public FakeOpenAI Streams(OpenAIStream stream) =>
        Answers(() => Response(HttpStatusCode.OK, stream.ToString(), "text/event-stream"));

    /// <summary>Answers the next request with a stream that is given as it reads piece by piece.</summary>
    public FakeOpenAI Streams(Stream stream) => Answers(() => new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StreamContent(stream) { Headers = { ContentType = new("text/event-stream") } },
    });

    /// <summary>Answers the next request with an error, which the provider is told not to ask about again.</summary>
    public FakeOpenAI Refuses(HttpStatusCode status, string type, string? code, string message, bool mayAskAgain = false) => Answers(() =>
    {
        var response = Response(
            status,
            JsonSerializer.Serialize(new { error = new { message, type, param = (string?)null, code } }),
            "application/json");
        response.Headers.Add("x-request-id", "req_test");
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
    public FakeOpenAI IsNotReached() => Answers(() => throw new HttpRequestException("No such host is known. (api.openai.com:443)"));

    /// <summary>Keeps the next request waiting for as long as the provider waits for it.</summary>
    public FakeOpenAI DoesNotAnswer()
    {
        _answers.Enqueue(async stopped =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, stopped);
            throw new InvalidOperationException("The request was waited for without end.");
        });
        return this;
    }

    private FakeOpenAI Answers(Func<HttpResponseMessage> answer)
    {
        _answers.Enqueue(_ => Task.FromResult(answer()));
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
            ? await answer(cancellationToken)
            : throw new InvalidOperationException("The test gave no answer for this request.");
    }

    private static HttpResponseMessage Response(HttpStatusCode status, string body, string mediaType) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, mediaType) };
}

/// <summary>A request as it was sent.</summary>
internal sealed record SentRequest(string Method, Uri Address, IReadOnlyDictionary<string, string> Headers, JsonElement Body);

/// <summary>
/// A stream of events as OpenAI writes one for a response, built up item by item the way the
/// Responses API sends it.
/// </summary>
internal sealed class OpenAIStream
{
    private readonly StringBuilder _events = new();
    private readonly List<object> _items = [];
    private readonly string _model;
    private int _sequence;

    private OpenAIStream(string model) => _model = model;

    /// <summary>Begins a response.</summary>
    public static OpenAIStream Begins(string model = "gpt-6.3-astra")
    {
        var stream = new OpenAIStream(model);
        stream.Event("response.created", new { response = stream.Response("in_progress", [], null, null) });
        return stream.Event("response.in_progress", new { response = stream.Response("in_progress", [], null, null) });
    }

    /// <summary>What the model reasoned, sealed.</summary>
    public OpenAIStream Reasoning(string sealedAs)
    {
        var (index, id) = Next("rs");
        Event("response.output_item.added", new
        {
            output_index = index, item = new { id, type = "reasoning", summary = Array.Empty<object>(), encrypted_content = (string?)null },
        });
        return Done(index, new { id, type = "reasoning", summary = Array.Empty<object>(), encrypted_content = sealedAs });
    }

    /// <summary>A message of text, written in the pieces given.</summary>
    public OpenAIStream Text(params string[] pieces)
    {
        var (index, id) = Begin();
        var text = string.Concat(pieces);
        Event("response.content_part.added", new
        {
            item_id = id, output_index = index, content_index = 0, part = new { type = "output_text", text = "", annotations = Array.Empty<object>(), logprobs = Array.Empty<object>() },
        });
        foreach (var piece in pieces)
        {
            Event("response.output_text.delta", new { item_id = id, output_index = index, content_index = 0, delta = piece, logprobs = Array.Empty<object>() });
        }

        var part = new { type = "output_text", text, annotations = Array.Empty<object>(), logprobs = Array.Empty<object>() };
        Event("response.output_text.done", new { item_id = id, output_index = index, content_index = 0, text, logprobs = Array.Empty<object>() });
        Event("response.content_part.done", new { item_id = id, output_index = index, content_index = 0, part });
        return Done(index, new { id, type = "message", status = "completed", role = "assistant", content = new[] { part } });
    }

    /// <summary>A message in which the model declines to answer, written in the pieces given.</summary>
    public OpenAIStream Declines(params string[] pieces)
    {
        var (index, id) = Begin();
        var refusal = string.Concat(pieces);
        Event("response.content_part.added", new { item_id = id, output_index = index, content_index = 0, part = new { type = "refusal", refusal = "" } });
        foreach (var piece in pieces)
        {
            Event("response.refusal.delta", new { item_id = id, output_index = index, content_index = 0, delta = piece });
        }

        var part = new { type = "refusal", refusal };
        Event("response.refusal.done", new { item_id = id, output_index = index, content_index = 0, refusal });
        Event("response.content_part.done", new { item_id = id, output_index = index, content_index = 0, part });
        return Done(index, new { id, type = "message", status = "completed", role = "assistant", content = new[] { part } });
    }

    /// <summary>A call of a tool, whose arguments are written in the pieces given.</summary>
    /// <param name="ends">False for a call the response ends in the middle of.</param>
    public OpenAIStream Calls(string callId, string name, string[] argumentPieces, bool ends = true)
    {
        var (index, id) = Next("fc");
        var arguments = string.Concat(argumentPieces);
        Event("response.output_item.added", new
        {
            output_index = index, item = new { id, type = "function_call", status = "in_progress", arguments = "", call_id = callId, name },
        });
        foreach (var piece in argumentPieces)
        {
            Event("response.function_call_arguments.delta", new { item_id = id, output_index = index, delta = piece });
        }

        if (!ends)
        {
            _items.Add(new { id, type = "function_call", status = "incomplete", arguments, call_id = callId, name });
            return this;
        }

        Event("response.function_call_arguments.done", new { item_id = id, output_index = index, arguments });
        return Done(index, new { id, type = "function_call", status = "completed", arguments, call_id = callId, name });
    }

    /// <summary>Ends the response.</summary>
    /// <param name="stoppedBy">Why the response stops short of its end, as OpenAI names it, or null for one that is whole.</param>
    /// <param name="holdsItems">False for an end that does not say the items of the response again.</param>
    public OpenAIStream Ends(string? stoppedBy = null, long inputTokens = 25, long remembered = 0, long outputTokens = 15, bool holdsItems = true)
    {
        var usage = new
        {
            input_tokens = inputTokens,
            input_tokens_details = new { cached_tokens = remembered },
            output_tokens = outputTokens,
            output_tokens_details = new { reasoning_tokens = 0 },
            total_tokens = inputTokens + outputTokens,
        };
        var items = holdsItems ? _items : [];
        return stoppedBy is null
            ? Event("response.completed", new { response = Response("completed", items, null, usage) })
            : Event("response.incomplete", new { response = Response("incomplete", items, new { reason = stoppedBy }, usage) });
    }

    /// <summary>An error in the middle of the stream, as OpenAI says one there.</summary>
    public OpenAIStream Fails(string code, string message) => Event("error", new { code, message, param = (string?)null });

    /// <summary>A response that OpenAI says has failed, in the place of its end.</summary>
    public OpenAIStream HasFailed(string code, string message) =>
        Event("response.failed", new { response = Response("failed", [], null, null, new { code, message }) });

    private (int Index, string Id) Begin()
    {
        var (index, id) = Next("msg");
        Event("response.output_item.added", new
        {
            output_index = index, item = new { id, type = "message", status = "in_progress", role = "assistant", content = Array.Empty<object>() },
        });
        return (index, id);
    }

    private (int Index, string Id) Next(string kind) => (_items.Count, $"{kind}_{_items.Count + 1}");

    private OpenAIStream Done(int index, object item)
    {
        _items.Add(item);
        return Event("response.output_item.done", new { output_index = index, item });
    }

    private object Response(string status, List<object> output, object? incompleteDetails, object? usage, object? error = null) => new
    {
        id = "resp_test",
        @object = "response",
        created_at = 1798070400,
        status,
        error,
        incomplete_details = incompleteDetails,
        instructions = (string?)null,
        model = _model,
        output = output.ToArray(),
        parallel_tool_calls = true,
        store = false,
        tool_choice = "auto",
        tools = Array.Empty<object>(),
        truncation = "disabled",
        usage,
    };

    private OpenAIStream Event(string type, object said)
    {
        var data = JsonSerializer.SerializeToNode(said)!.AsObject();
        data.Insert(0, "type", type);
        data.Insert(1, "sequence_number", _sequence++);
        _events.Append("event: ").Append(type).Append('\n');
        _events.Append("data: ").Append(data.ToJsonString()).Append("\n\n");
        return this;
    }

    public override string ToString() => _events.ToString();
}
