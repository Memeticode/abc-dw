using System.Text.Json;

namespace AbcDw.Agent.OpenAI;

/// <summary>
/// How an answer of OpenAI is read: the events of its stream as they come, and from the last
/// of them its text and its calls of tools as the parts of a message, why it ended where it
/// did, and the answer itself as OpenAI gave it.
/// </summary>
/// <param name="asked">The model that was asked, by which the answer is known should OpenAI not name the one that wrote it.</param>
internal sealed class OpenAIAnswer(string asked)
{
    private readonly SortedDictionary<int, JsonElement> _done = [];
    private JsonElement? _response;

    /// <summary>Whether OpenAI said that the answer has ended, so that it can be told whole.</summary>
    public bool HasEnded => _response is not null;

    /// <summary>
    /// Reads one event of the stream, and gives the text it adds to the answer, or null for
    /// an event that adds none.
    /// </summary>
    /// <param name="data">The event, as the JSON OpenAI writes.</param>
    /// <exception cref="OpenAIError">The event says that the answer broke off.</exception>
    /// <exception cref="JsonException">The event is not JSON.</exception>
    public string? Read(string data)
    {
        using var document = JsonDocument.Parse(data);
        var said = document.RootElement;
        switch (Text(said, "type"))
        {
            case "response.output_text.delta":
                return Text(said, "delta");

            case "response.output_item.done":
                if (Member(said, "item") is { ValueKind: JsonValueKind.Object } item
                    && Member(said, "output_index") is { ValueKind: JsonValueKind.Number } index
                    && index.TryGetInt32(out var at))
                {
                    _done[at] = item.Clone();
                }

                break;

            // An answer that stops short of its end has ended all the same, and says why.
            case "response.completed" or "response.incomplete":
                if (Member(said, "response") is { ValueKind: JsonValueKind.Object } response)
                {
                    _response = response.Clone();
                }

                break;

            case "response.failed":
                throw OpenAIError.OfABrokenAnswer(Member(Member(said, "response"), "error"));

            case "error":
                throw OpenAIError.OfABrokenAnswer(Member(said, "error") ?? said);
        }

        return null;
    }

    /// <summary>What a provider says of the answer, which has ended.</summary>
    /// <exception cref="InvalidDataException">The answer makes a call that cannot be read.</exception>
    public AgentAnswered Told()
    {
        var response = _response ?? throw new InvalidOperationException("The answer has not ended.");
        var items = ItemsOf(response);
        var declined = RefusalsOf(items).ToArray();
        var reason = Text(Member(response, "incomplete_details"), "reason");
        var end = declined.Length > 0 || reason == "content_filter" ? AgentAnswerEnd.Declined
            : Text(response, "status") == "incomplete" ? AgentAnswerEnd.CutOff
            : items.Any(item => Text(item, "type") == "function_call") ? AgentAnswerEnd.CallsTools
            : AgentAnswerEnd.Finished;

        var parts = new List<AgentPart>();
        var leftOut = false;
        foreach (var item in items)
        {
            switch (Text(item, "type"))
            {
                case "message":
                    // A text of blanks alone says nothing, and a model writes one now and then before a call.
                    parts.AddRange(ContentOf(item, "output_text", "text")
                        .Where(text => !string.IsNullOrWhiteSpace(text))
                        .Select(text => new AgentText(text)));
                    break;

                // Only an answer that ended to call tools has calls that are whole. One that was
                // cut off or declined can end in the middle of a call, which is then no call.
                case "function_call" when end == AgentAnswerEnd.CallsTools:
                    parts.Add(CallOf(item));
                    break;

                case "function_call":
                    leftOut = true;
                    break;
            }
        }

        // What OpenAI said of declining is its own to say, and no text of the answer.
        var explanation = declined.Length > 0 ? string.Join(' ', declined) : null;
        if (parts.Count == 0)
        {
            return new AgentAnswered(null, end) { Explanation = explanation };
        }

        var usage = Member(response, "usage");
        var message = new AgentMessage
        {
            Role = AgentMessageRole.Agent,
            Parts = parts,
            Origin = new AgentMessageOrigin(AgentProviderKind.OpenAI, Text(response, "model") is { Length: > 0 } model ? model : asked)
            {
                // With a call left out, the answer as OpenAI gave it is not one OpenAI would take back.
                Original = leftOut ? null : $"[{string.Join(',', items.Select(item => item.GetRawText()))}]",

                // OpenAI counts what it remembered of the chat among what it was sent, and what a
                // model reasoned among what it wrote.
                InputTokens = Count(usage, "input_tokens"),
                OutputTokens = Count(usage, "output_tokens"),
            },
        };
        return new AgentAnswered(message, end) { Explanation = explanation };
    }

    /// <summary>
    /// The items of the answer, in order: those its end holds, or, where it holds none, those
    /// OpenAI said were done as the answer was written.
    /// </summary>
    private List<JsonElement> ItemsOf(JsonElement response)
    {
        var held = Member(response, "output") is { ValueKind: JsonValueKind.Array } output ? output.EnumerateArray().ToList() : [];
        return held.Count > 0 ? held : [.. _done.Values];
    }

    /// <summary>What a model said of declining to answer, wherever the items say so.</summary>
    private static IEnumerable<string> RefusalsOf(List<JsonElement> items) => items
        .Where(item => Text(item, "type") == "message")
        .SelectMany(item => ContentOf(item, "refusal", "refusal"))
        .Where(refusal => !string.IsNullOrWhiteSpace(refusal));

    /// <summary>The pieces of one kind that a message holds, each as the text it has under a name.</summary>
    private static IEnumerable<string> ContentOf(JsonElement message, string kind, string name) =>
        Member(message, "content") is { ValueKind: JsonValueKind.Array } content
            ? content.EnumerateArray().Where(piece => Text(piece, "type") == kind).Select(piece => Text(piece, name)).OfType<string>()
            : [];

    private static AgentToolCall CallOf(JsonElement item)
    {
        if (Text(item, "call_id") is not { Length: > 0 } id || Text(item, "name") is not { Length: > 0 } name)
        {
            throw new InvalidDataException("It calls a tool without an ID or without the name of the tool.");
        }

        // A call with nothing is one with an object that has no members.
        if (Text(item, "arguments") is not { } arguments || string.IsNullOrWhiteSpace(arguments))
        {
            return new AgentToolCall(id, name, "{}");
        }

        try
        {
            using var document = JsonDocument.Parse(arguments);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                return new AgentToolCall(id, name, JsonSerializer.Serialize(document.RootElement));
            }
        }
        catch (JsonException)
        {
            // Told below, as what is no object is.
        }

        throw new InvalidDataException($"What it calls the tool '{name}' with is not a JSON object.");
    }

    /// <summary>A member of a JSON object, or null where there is no such object or no such member, or the member is null.</summary>
    private static JsonElement? Member(JsonElement? json, string name) =>
        json is { ValueKind: JsonValueKind.Object } held
        && held.TryGetProperty(name, out var member)
        && member.ValueKind != JsonValueKind.Null
            ? member
            : null;

    /// <summary>A member of a JSON object that is text, or null.</summary>
    internal static string? Text(JsonElement? json, string name) =>
        Member(json, name) is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;

    private static long? Count(JsonElement? json, string name) =>
        Member(json, name) is { ValueKind: JsonValueKind.Number } count && count.TryGetInt64(out var value) && value >= 0 ? value : null;
}
