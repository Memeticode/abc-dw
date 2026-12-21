using System.Text.Json;
using Anthropic.Models.Messages;

namespace AbcDw.Agent.Claude;

/// <summary>
/// How an answer of Claude is read: its text and its calls of tools as the parts of a
/// message, why it ended where it did, and the answer itself as Claude gave it.
/// </summary>
internal static class ClaudeAnswer
{
    /// <summary>What a provider says of an answer that is whole.</summary>
    public static AgentAnswered Of(Message answer)
    {
        var stopReason = answer.StopReason?.Raw();
        var end = stopReason switch
        {
            "tool_use" => AgentAnswerEnd.CallsTools,
            "max_tokens" or "model_context_window_exceeded" => AgentAnswerEnd.CutOff,
            "refusal" => AgentAnswerEnd.Declined,
            _ => AgentAnswerEnd.Finished,
        };

        var parts = new List<AgentPart>();
        var leftOut = false;
        foreach (var block in answer.Content)
        {
            if (block.TryPickText(out var text))
            {
                // A block of blanks alone says nothing, and Claude writes one now and then before a call.
                if (!string.IsNullOrWhiteSpace(text.Text))
                {
                    parts.Add(new AgentText(text.Text));
                }
            }
            else if (block.TryPickToolUse(out var call))
            {
                // Only an answer that ended to call tools has calls that are whole. One that was
                // cut off or declined can end in the middle of a call, which is then no call.
                if (end == AgentAnswerEnd.CallsTools)
                {
                    parts.Add(new AgentToolCall(call.ID, call.Name, JsonSerializer.Serialize(call.Input)));
                }
                else
                {
                    leftOut = true;
                }
            }
        }

        var explanation = end == AgentAnswerEnd.Declined ? ExplanationOf(answer) : null;
        if (parts.Count == 0)
        {
            return new AgentAnswered(null, end) { Explanation = explanation };
        }

        var usage = answer.Usage;
        var message = new AgentMessage
        {
            Role = AgentMessageRole.Agent,
            Parts = parts,
            Origin = new AgentMessageOrigin(AgentProviderKind.Claude, answer.Model.Raw())
            {
                // With a call left out, the answer as Claude gave it is not one Claude would take back.
                Original = leftOut ? null : $"[{string.Join(',', answer.Content.Select(block => block.Json.GetRawText()))}]",

                // What Anthropic remembered of the chat, and what it read to remember, was sent to it all the same.
                InputTokens = usage.InputTokens + (usage.CacheCreationInputTokens ?? 0) + (usage.CacheReadInputTokens ?? 0),
                OutputTokens = usage.OutputTokens,
            },
        };
        return new AgentAnswered(message, end) { Explanation = explanation };
    }

    private static string? ExplanationOf(Message answer) =>
        answer.StopDetails is { } details && !string.IsNullOrWhiteSpace(details.Explanation) ? details.Explanation : null;
}
