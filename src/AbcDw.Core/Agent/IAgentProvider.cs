namespace AbcDw;

/// <summary>
/// What answers for the agent: a provider of a model, asked for the next answer of a chat.
/// </summary>
/// <remarks>
/// <para>
/// A provider is asked one thing: given a chat so far and the tools the agent has, what does
/// the agent say next. Everything else of the agent is AbcDw's and the same for every
/// provider: keeping the chats, running the tools the answer calls as the user whose chat it
/// is, asking the user to confirm a change, and asking again with the results. So what it
/// takes to offer another provider is another implementation of this, and nothing above it
/// changes.
/// </para>
/// <para>
/// An implementation turns the <see cref="AgentRequest"/> into what its provider reads and
/// the provider's answer into an <see cref="AgentMessage"/>. It keeps nothing between two
/// requests, runs no tool, and reads nothing of the deployment but what the request holds.
/// </para>
/// </remarks>
public interface IAgentProvider
{
    /// <summary>Which provider it asks.</summary>
    AgentProviderKind Kind { get; }

    /// <summary>
    /// The model to name where a deployment has named none yet, by the name the provider
    /// knows it by. It is a suggestion to whoever sets the agent up: a deployment can name
    /// any model the provider has.
    /// </summary>
    string SuggestedModel { get; }

    /// <summary>
    /// Asks the provider for the agent's next answer. The events are the text of the answer
    /// as it is written, piece by piece, and last a single <see cref="AgentAnswered"/> with
    /// the whole answer.
    /// </summary>
    /// <param name="request">The chat so far, the tools, and what the provider is asked with.</param>
    /// <param name="cancellationToken">Stops the answer, which is then not had.</param>
    /// <exception cref="ArgumentException">The request breaks a rule that <see cref="AgentRequest.Check"/> checks.</exception>
    /// <exception cref="AgentProviderException">The provider did not answer, or refused the request.</exception>
    IAsyncEnumerable<AgentAnswerEvent> AnswerAsync(AgentRequest request, CancellationToken cancellationToken = default);
}

/// <summary>What a provider is asked with for one answer of the agent.</summary>
public sealed record AgentRequest
{
    /// <summary>The model that is to answer, by the name the provider knows it by.</summary>
    public required string Model { get; init; }

    /// <summary>The key the provider lets the deployment in with.</summary>
    public required SqlSecret Key { get; init; }

    /// <summary>
    /// What the agent is told before the chat: who it is, what it is for, and how it is to
    /// go about it. Null when it is told nothing.
    /// </summary>
    public string? Instructions { get; init; }

    /// <summary>The chat so far, in order, which ends with what the agent is to answer.</summary>
    public required IReadOnlyList<AgentMessage> Messages { get; init; }

    /// <summary>The tools the agent may call in its answer. None for an agent that can only talk.</summary>
    public IReadOnlyList<AgentTool> Tools { get; init; } = [];

    /// <summary>Checks that the request is one a provider can answer.</summary>
    /// <exception cref="ArgumentException">
    /// No model is named, a message or a tool breaks a rule of its own, two tools have the
    /// same name, or the messages are not a chat that waits for an answer: one that begins
    /// with the user, in which every answer that calls tools is followed by the results of
    /// exactly those calls and nothing else is, and that ends with the user or with results.
    /// </exception>
    public void Check()
    {
        if (string.IsNullOrWhiteSpace(Model))
        {
            throw new ArgumentException("A request names the model that is to answer.");
        }

        ArgumentNullException.ThrowIfNull(Key);
        foreach (var tool in Tools)
        {
            tool.Check();
        }

        if (Tools.GroupBy(tool => tool.Name).FirstOrDefault(group => group.Count() > 1) is { } twice)
        {
            throw new ArgumentException($"Two tools are named '{twice.Key}'. Each tool has a name of its own.");
        }

        if (Messages is null || Messages.Count == 0 || Messages[0].Role != AgentMessageRole.User)
        {
            throw new ArgumentException("A chat begins with what the user wrote.");
        }

        AgentMessage? before = null;
        foreach (var message in Messages)
        {
            message.Check();
            if (message.IsDecision || message.IsModeChange || message.Page is not null)
            {
                throw new ArgumentException(
                    "What a user decided of a proposal, the mode they set a chat to, and the page they had open are " +
                    "told to a provider in words. A request holds them as text.");
            }

            var called = before is { Role: AgentMessageRole.Agent }
                ? before.ToolCalls.Select(call => call.Id).ToArray()
                : [];
            if (message.Role == AgentMessageRole.Tool)
            {
                var answered = message.Parts.OfType<AgentToolResult>().Select(result => result.CallId);
                if (called.Length == 0 || !called.Order(StringComparer.Ordinal).SequenceEqual(answered.Order(StringComparer.Ordinal)))
                {
                    throw new ArgumentException(
                        "The results of calls follow the answer that made the calls, one result for each call of it.");
                }
            }
            else if (called.Length > 0)
            {
                throw new ArgumentException("An answer that calls tools is followed by the results of its calls.");
            }

            before = message;
        }

        if (before!.Role == AgentMessageRole.Agent)
        {
            throw new ArgumentException(
                before.ToolCalls.Any()
                    ? "An answer that calls tools is followed by the results of its calls."
                    : "The chat ends with an answer of the agent, so there is nothing to answer: it ends with what " +
                      "the user wrote or with the results of calls.");
        }
    }
}

/// <summary>Something that comes of asking a provider for an answer, as it comes.</summary>
public abstract record AgentAnswerEvent
{
    private protected AgentAnswerEvent()
    {
    }
}

/// <summary>More of the text of the answer, as the provider writes it: what follows the text of the events before it.</summary>
/// <param name="Text">The piece of text.</param>
public sealed record AgentAnswerText(string Text) : AgentAnswerEvent;

/// <summary>The answer, whole. It is the last event, and there is one.</summary>
/// <param name="Message">
/// The answer, with the text the events before it gave piece by piece and the calls of tools
/// it makes. Null when the provider wrote nothing, as one that declines can.
/// </param>
/// <param name="End">Why the answer ended where it did.</param>
public sealed record AgentAnswered(AgentMessage? Message, AgentAnswerEnd End) : AgentAnswerEvent
{
    /// <summary>
    /// What the provider said of why it declined, in its own words, for whoever reads the
    /// chat. Null when it said nothing, and for an answer that was not declined.
    /// </summary>
    public string? Explanation { get; init; }
}

/// <summary>
/// Why an answer of the agent ended where it did. A provider says one of the first four. The
/// last two are said by AbcDw of an answer it did not have whole, when it keeps what there was
/// of it in a chat.
/// </summary>
public enum AgentAnswerEnd
{
    /// <summary>The agent said what it had to say, and waits for the user.</summary>
    Finished,

    /// <summary>The agent called tools, and goes on once it is sent their results.</summary>
    CallsTools,

    /// <summary>The answer reached the most the provider writes in one answer, and stops short of its end.</summary>
    CutOff,

    /// <summary>The provider declined to answer, or to go on with an answer it had begun.</summary>
    Declined,

    /// <summary>The answer was stopped while it was being written, by its user or because the host was.</summary>
    Stopped,

    /// <summary>The provider failed to answer, or the answer broke off.</summary>
    Failed,
}

/// <summary>
/// A provider did not answer: it could not be reached, did not let the deployment in, has no
/// such model, or refused the request. The message says which, in words for whoever reads the
/// chat, and never holds the key.
/// </summary>
public sealed class AgentProviderException(string message, Exception? innerException = null)
    : Exception(message, innerException);
