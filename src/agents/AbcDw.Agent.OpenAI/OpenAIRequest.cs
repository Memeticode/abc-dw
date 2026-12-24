using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace AbcDw.Agent.OpenAI;

/// <summary>
/// How a request for an answer is written for OpenAI: the chat as the items the Responses API
/// reads, the tools as functions it is told of, and the instructions as its instructions.
/// </summary>
/// <remarks>
/// <para>
/// OpenAI reads a chat as a list of items, and no item has to follow another of a kind. What
/// the user wrote is a message, an answer is the items OpenAI gave or a message and the calls
/// it made, and the result of each call is an item of its own.
/// </para>
/// <para>
/// The same chat is always written the same way, character for character. OpenAI binds what a
/// model sealed in an answer to everything that came before it, and remembers the beginning
/// of a chat only while it does not change.
/// </para>
/// </remarks>
internal static class OpenAIRequest
{
    // Text is written as JSON has it, without the escapes that only a page of HTML needs.
    private static readonly JsonWriterOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The request as OpenAI is sent it, as JSON.</summary>
    /// <param name="request">What the provider was asked with.</param>
    /// <param name="asGiven">
    /// Whether an earlier answer that OpenAI wrote is sent back as OpenAI gave it, with what
    /// a model sealed, or as its text and calls alone.
    /// </param>
    public static byte[] Of(AgentRequest request, bool asGiven)
    {
        var written = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(written, Options))
        {
            json.WriteStartObject();
            json.WriteString("model", request.Model);
            if (request.Instructions is { Length: > 0 } instructions)
            {
                json.WriteString("instructions", instructions);
            }

            if (request.Tools.Count > 0)
            {
                json.WriteStartArray("tools");
                foreach (var tool in request.Tools)
                {
                    WriteTool(json, tool);
                }

                json.WriteEndArray();
            }

            json.WriteStartArray("input");
            foreach (var message in request.Messages)
            {
                WriteItems(json, message, asGiven);
            }

            json.WriteEndArray();

            // OpenAI keeps nothing of the request, and so gives what a model sealed with the answer, to be sent back.
            json.WriteBoolean("store", false);
            json.WriteStartArray("include");
            json.WriteStringValue("reasoning.encrypted_content");
            json.WriteEndArray();
            json.WriteBoolean("stream", true);
            json.WriteEndObject();
        }

        return written.WrittenSpan.ToArray();
    }

    private static void WriteItems(Utf8JsonWriter json, AgentMessage message, bool asGiven)
    {
        if (message.Role == AgentMessageRole.Agent && asGiven && OpenAIAgentProvider.IsOwn(message) && WriteAsGiven(json, message))
        {
            return;
        }

        foreach (var part in message.Parts)
        {
            switch (part)
            {
                case AgentText text:
                    json.WriteStartObject();
                    json.WriteString("type", "message");
                    json.WriteString("role", message.Role == AgentMessageRole.Agent ? "assistant" : "user");
                    json.WriteString("content", text.Text);
                    json.WriteEndObject();
                    break;

                // A call goes by the ID it has in the chat, whichever provider made it up.
                case AgentToolCall call:
                    json.WriteStartObject();
                    json.WriteString("type", "function_call");
                    json.WriteString("call_id", call.Id);
                    json.WriteString("name", call.Tool);
                    json.WriteString("arguments", call.Input);
                    json.WriteEndObject();
                    break;

                case AgentToolResult result:
                    json.WriteStartObject();
                    json.WriteString("type", "function_call_output");
                    json.WriteString("call_id", result.CallId);

                    // OpenAI has no word for a call that was not carried out, so the result says it.
                    json.WriteString("output", result.IsError ? $"The call was not carried out: {result.Content}" : result.Content);
                    json.WriteEndObject();
                    break;
            }
        }
    }

    /// <summary>
    /// Writes an answer as OpenAI gave it: its items, each unchanged. False when what is kept
    /// of it is not what OpenAI gives, of which nothing is then written.
    /// </summary>
    private static bool WriteAsGiven(Utf8JsonWriter json, AgentMessage answer)
    {
        try
        {
            using var kept = JsonDocument.Parse(answer.Origin!.Original!);
            if (kept.RootElement.ValueKind != JsonValueKind.Array
                || kept.RootElement.GetArrayLength() == 0
                || kept.RootElement.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.Object))
            {
                return false;
            }

            foreach (var item in kept.RootElement.EnumerateArray())
            {
                json.WriteRawValue(item.GetRawText());
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static void WriteTool(Utf8JsonWriter json, AgentTool tool)
    {
        json.WriteStartObject();
        json.WriteString("type", "function");
        json.WriteString("name", tool.Name);
        json.WriteString("description", tool.Description);

        // The schema goes as it is written, whatever of JSON Schema it uses. OpenAI would rewrite
        // it to one it holds every call to unless it is told not to.
        json.WritePropertyName("parameters");
        json.WriteRawValue(tool.InputSchema);
        json.WriteBoolean("strict", false);
        json.WriteEndObject();
    }
}
