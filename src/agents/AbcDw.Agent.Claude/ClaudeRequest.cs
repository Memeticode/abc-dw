using System.Text.Json;
using Anthropic.Models.Messages;

namespace AbcDw.Agent.Claude;

/// <summary>
/// How a request for an answer is written for Claude: the chat as the messages Claude reads,
/// the tools as Claude is told of them, and the instructions as its system prompt.
/// </summary>
/// <remarks>
/// <para>
/// Claude reads a chat as turns of a user and an assistant. What the user wrote and the
/// results of calls are both the user's turn, so results and what the user wrote right after
/// them go into one turn, the results first.
/// </para>
/// <para>
/// The same chat is always written the same way, character for character. Claude binds what
/// it sealed in an answer to everything that came before it, and Anthropic remembers the
/// beginning of a chat only while it does not change.
/// </para>
/// </remarks>
internal static class ClaudeRequest
{
    /// <summary>The request as Claude is sent it.</summary>
    /// <param name="request">What the provider was asked with.</param>
    /// <param name="maxAnswerTokens">The most tokens the answer may be.</param>
    /// <param name="asGiven">
    /// Whether an earlier answer that Claude wrote is sent back as Claude gave it, with what
    /// it sealed, or as its text and calls alone.
    /// </param>
    public static MessageCreateParams Of(AgentRequest request, long maxAnswerTokens, bool asGiven)
    {
        var parameters = new MessageCreateParams
        {
            Model = request.Model,
            MaxTokens = maxAnswerTokens,
            Messages = TurnsOf(request.Messages, asGiven),

            // What stays the same from one request of a chat to the next is remembered for a few minutes.
            CacheControl = new CacheControlEphemeral(),
        };
        if (request.Instructions is { Length: > 0 } instructions)
        {
            parameters = parameters with { System = instructions };
        }

        if (request.Tools.Count > 0)
        {
            parameters = parameters with { Tools = request.Tools.Select<AgentTool, ToolUnion>(tool => ToolOf(tool)).ToList() };
        }

        return parameters;
    }

    private static List<MessageParam> TurnsOf(IReadOnlyList<AgentMessage> messages, bool asGiven)
    {
        var turns = new List<MessageParam>();
        List<ContentBlockParam>? users = null;
        foreach (var message in messages)
        {
            if (message.Role == AgentMessageRole.Agent)
            {
                EndUsersTurn();
                turns.Add(new AssistantMessageParam
                {
                    Content = (asGiven && ClaudeAgentProvider.IsOwn(message) ? AsGiven(message) : null) ?? AsSaid(message),
                });
                continue;
            }

            users ??= [];
            foreach (var part in message.Parts)
            {
                switch (part)
                {
                    case AgentText text:
                        users.Add(new TextBlockParam { Text = text.Text });
                        break;
                    case AgentToolResult result:
                        users.Add(new ToolResultBlockParam
                        {
                            ToolUseID = result.CallId, Content = result.Content, IsError = result.IsError,
                        });
                        break;
                }
            }
        }

        EndUsersTurn();
        return turns;

        void EndUsersTurn()
        {
            if (users is { Count: > 0 })
            {
                turns.Add(new UserMessageParam { Content = users });
            }

            users = null;
        }
    }

    /// <summary>
    /// An answer as Claude gave it: its blocks, each unchanged. Null when what is kept of it
    /// is not what Claude gives, which is then not sent.
    /// </summary>
    private static List<ContentBlockParam>? AsGiven(AgentMessage answer)
    {
        try
        {
            using var kept = JsonDocument.Parse(answer.Origin!.Original!);
            return kept.RootElement.ValueKind == JsonValueKind.Array && kept.RootElement.GetArrayLength() > 0
                ? kept.RootElement.EnumerateArray().Select(block => new ContentBlockParam(block.Clone())).ToList()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>An answer as its text and its calls of tools, which is how an answer another provider wrote is told to Claude.</summary>
    private static List<ContentBlockParam> AsSaid(AgentMessage answer)
    {
        var blocks = new List<ContentBlockParam>();
        foreach (var part in answer.Parts)
        {
            switch (part)
            {
                case AgentText text:
                    blocks.Add(new TextBlockParam { Text = text.Text });
                    break;
                case AgentToolCall call:
                    blocks.Add(new ToolUseBlockParam { ID = call.Id, Name = call.Tool, Input = MembersOf(call.Input) });
                    break;
            }
        }

        return blocks;
    }

    private static Tool ToolOf(AgentTool tool) => new()
    {
        Name = tool.Name,
        Description = tool.Description,

        // The schema goes as it is written, whatever of JSON Schema it uses.
        InputSchema = InputSchema.FromRawUnchecked(MembersOf(tool.InputSchema)),
    };

    /// <summary>The members of a JSON object that is given as text.</summary>
    private static Dictionary<string, JsonElement> MembersOf(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.EnumerateObject().ToDictionary(member => member.Name, member => member.Value.Clone());
    }
}
