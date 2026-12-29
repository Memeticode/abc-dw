using System.Text.Json;
using AbcDw.Agent.Claude;
using AbcDw.Agent.OpenAI;

namespace AbcDw.Host;

/// <summary>Says which providers the host can ask for the agent's answers.</summary>
/// <remarks>
/// <para>
/// A host can ask Claude, through Anthropic's API, and the models of OpenAI, through
/// OpenAI's. Nothing of that is a setting of the host: which of them may answer, with which
/// models, and which secret holds the key of each is the deployment's to say, on the
/// Administration page, and a key goes to its provider's own address whatever the host is told.
/// </para>
/// <para>
/// One setting there is, for trying the application without asking anyone, as its browser
/// tests do: <c>AbcDw:Agent:Script</c>. It holds a script as JSON, a list of answers, and a
/// host that is given one answers each request with the next of them, in the place of the
/// providers, and asks nobody: it has one provider then, which stands where Claude does. Each
/// answer is an object with one of:
/// </para>
/// <list type="table">
/// <item><term><c>says</c></term><description>The text of an answer. With <c>waitsMs</c> and <c>then</c>, it is told as far as that, waits so many milliseconds, and goes on with <c>then</c>. With <c>calls</c>, a list of objects with a <c>tool</c> and its <c>input</c>, the answer calls those tools, with or without text.</description></item>
/// <item><term><c>cutOff</c></term><description>The text of an answer that is cut off after it.</description></item>
/// <item><term><c>declines</c></term><description>What the provider says of declining to answer.</description></item>
/// <item><term><c>fails</c></term><description>What a request that fails says. With <c>says</c>, that much is told before it fails.</description></item>
/// </list>
/// <para>
/// An object with <c>names</c> is no answer: it is what the script says when it is next asked
/// for the name of a chat, which takes none of the answers. A script without one names no chat.
/// </para>
/// <para>
/// A host that answers from a script says so in its log as it starts, since nothing it then
/// says for the agent was said by a model.
/// </para>
/// </remarks>
internal static class AgentProviderSettings
{
    /// <summary>The name of the setting that holds a script to answer from in the place of the providers.</summary>
    public const string ScriptSetting = "AbcDw:Agent:Script";

    /// <summary>The providers the host can ask, and whether they answer from a script.</summary>
    /// <exception cref="InvalidOperationException">The script is not one that can be read.</exception>
    public static (IReadOnlyList<IAgentProvider> Providers, bool AreScripted) Read(IConfiguration configuration)
    {
        var script = configuration[ScriptSetting];
        return string.IsNullOrWhiteSpace(script)
            ? ([new ClaudeAgentProvider(), new OpenAIAgentProvider()], false)
            : ([Scripted(script)], true);
    }

    private static ScriptedAgentProvider Scripted(string script)
    {
        var provider = new ScriptedAgentProvider(AgentProviderKind.Claude);
        try
        {
            using var document = JsonDocument.Parse(script);
            foreach (var answer in document.RootElement.EnumerateArray())
            {
                var says = Text(answer, "says");
                if (Text(answer, "names") is { } name)
                {
                    provider.Names(name);
                }
                else if (Text(answer, "fails") is { } failure)
                {
                    provider.Fails(failure, says);
                }
                else if (Text(answer, "declines") is { } explanation)
                {
                    provider.Declines(explanation, says);
                }
                else if (Text(answer, "cutOff") is { } cutOff)
                {
                    provider.IsCutOff(cutOff);
                }
                else if (answer.TryGetProperty("waitsMs", out var waits))
                {
                    provider.Waits(says ?? "", TimeSpan.FromMilliseconds(waits.GetDouble()), Text(answer, "then") ?? "");
                }
                else
                {
                    var calls = answer.TryGetProperty("calls", out var listed)
                        ? listed.EnumerateArray()
                            .Select((call, at) => new AgentToolCall(
                                $"call_{provider.Remaining + 1}_{at + 1}",
                                Text(call, "tool") ?? "",
                                call.TryGetProperty("input", out var input) ? input.GetRawText() : "{}"))
                            .ToArray()
                        : [];
                    provider.Says(says, calls);
                }
            }
        }
        catch (Exception unreadable) when (unreadable is JsonException or InvalidOperationException or ArgumentException or FormatException)
        {
            throw new InvalidOperationException(
                $"The setting '{ScriptSetting}' holds a script the agent is to answer from, and it cannot be read: " +
                $"{unreadable.Message} It is a JSON list of answers, each an object with 'says', 'cutOff', 'declines', " +
                "or 'fails', and of names of chats, each an object with 'names'.");
        }

        return provider;
    }

    private static string? Text(JsonElement answer, string name) =>
        answer.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
