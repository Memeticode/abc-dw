using System.Text;

namespace AbcDw;

/// <summary>
/// Has a chat answered: asks a provider for what the agent says next, and keeps the answer
/// in the chat, whole or as far as it got.
/// </summary>
/// <remarks>
/// <para>
/// An answer is kept however it ended. One that the provider gave whole is kept as the
/// provider gave it. One that was stopped while it was being written, or that the provider
/// failed to finish, is kept as the text there was of it, with how it ended and what was said
/// of why. So a chat always says what became of what its user asked, also to someone who
/// comes back to it later, and nothing depends on anyone having watched the answer come.
/// </para>
/// <para>
/// What a provider is sent of a chat is what the user wrote and the answers that stand:
/// those that were had whole, or cut off, or stopped. An answer that was declined or that
/// failed, one that says nothing, and one that was asked for again are left out, so that the
/// agent does not read a failure as something it said.
/// </para>
/// <para>
/// The agent has no tools yet, so an answer is text, and one request has it.
/// </para>
/// </remarks>
/// <param name="sql">The controller that reaches the deployment's database.</param>
/// <param name="clock">What tells the time, or null for the time it is.</param>
public sealed class AgentChatAnswerer(ISqlDbController sql, TimeProvider? clock = null)
{
    private readonly AgentChatController _chats = new(sql, clock);

    /// <summary>
    /// Whether a chat waits for an answer: its last message is what its user wrote, or an
    /// answer that was declined, stopped, or failed, which can be asked for again.
    /// </summary>
    public static bool AwaitsAnswer(IReadOnlyList<AgentChatMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        return messages.Count > 0 && messages[^1] switch
        {
            { Message.Role: AgentMessageRole.User } => true,
            { Message.Role: AgentMessageRole.Agent, End: var end } => AgentChatMessage.MaySayNothing(end),
            _ => false,
        };
    }

    /// <summary>
    /// Asks the provider for the next answer of a chat, and keeps it in the chat as its next
    /// message. Answers with the message as the chat holds it, which says how it ended.
    /// </summary>
    /// <param name="chatId">The chat.</param>
    /// <param name="userName">The user whose chat it is.</param>
    /// <param name="provider">The provider to ask.</param>
    /// <param name="model">The model that is to answer, by the name the provider knows it by.</param>
    /// <param name="key">The key the provider lets the deployment in with.</param>
    /// <param name="told">Called with each piece of the answer's text as it comes, in order, or null when nobody follows it.</param>
    /// <param name="stop">
    /// Stops the answer. What was written of it by then is kept, as an answer that was
    /// stopped, and nothing is thrown.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// The user has no such chat, the user is no longer one, or the chat does not wait for an
    /// answer, as <see cref="AwaitsAnswer"/> says.
    /// </exception>
    /// <exception cref="DatabaseNotSetUpException">A table that keeps chats is missing.</exception>
    public async Task<AgentChatMessage> AnswerAsync(
        Guid chatId,
        string userName,
        IAgentProvider provider,
        string model,
        SqlSecret key,
        Action<string>? told = null,
        CancellationToken stop = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(key);

        // What there is to answer is read, and the answer kept, whether or not it is stopped
        // meanwhile: stopping is about what the provider writes.
        var messages = await _chats.GetMessagesAsync(chatId, userName, CancellationToken.None);
        if (!AwaitsAnswer(messages))
        {
            throw new InvalidOperationException(
                messages.Count == 0
                    ? "The chat is empty, so there is nothing to answer."
                    : "The chat ends with an answer of the agent, so there is nothing to answer.");
        }

        var user = await new UserController(sql).GetAsync(userName, cancellationToken: CancellationToken.None);
        var request = new AgentRequest
        {
            Model = model,
            Key = key,
            Instructions = AgentInstructions.For(user.Role, sql.EngineName),
            Messages = ToSend(messages),
        };

        var text = new StringBuilder();
        AgentAnswered? answered = null;
        var end = AgentAnswerEnd.Failed;
        string? explanation = null;
        try
        {
            await foreach (var said in provider.AnswerAsync(request, stop).ConfigureAwait(false))
            {
                switch (said)
                {
                    case AgentAnswerText piece:
                        text.Append(piece.Text);
                        told?.Invoke(piece.Text);
                        break;
                    case AgentAnswered whole:
                        answered = whole;
                        break;
                }
            }

            if (answered is null)
            {
                explanation = $"{provider.Kind} ended its answer without saying what it was.";
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            end = AgentAnswerEnd.Stopped;
        }
        catch (AgentProviderException failed)
        {
            // What a provider says of a failure is written for whoever reads the chat, and never holds the key.
            explanation = failed.Message;
        }

        if (answered is not null)
        {
            end = answered.End;
            explanation = answered.Explanation;

            // An answer that is said to be whole and says nothing is no answer.
            if (answered.Message is null && !AgentChatMessage.MaySayNothing(end))
            {
                end = AgentAnswerEnd.Failed;
                explanation = $"{provider.Kind} answered with nothing.";
            }
        }

        // An answer the provider gave is kept as it gave it. Of any other, the text there was.
        var answer = answered?.Message ?? new AgentMessage
        {
            Role = AgentMessageRole.Agent,
            Parts = text.Length > 0 ? [new AgentText(text.ToString())] : [],
            Origin = new AgentMessageOrigin(provider.Kind, model),
        };
        return await _chats.AddAsync(chatId, userName, answer, end, explanation, CancellationToken.None);
    }

    /// <summary>What a provider is sent of a chat that waits for an answer: what the user wrote, and the answers that stand.</summary>
    private static AgentMessage[] ToSend(IReadOnlyList<AgentChatMessage> messages)
    {
        var said = messages.Where(message => message.Message.Role != AgentMessageRole.Agent || Stands(message)).ToArray();

        // An answer that another answer follows was asked for again, and one that nothing
        // follows is what is being asked for again now. Neither is what the agent said.
        return said
            .Where((message, at) =>
                message.Message.Role != AgentMessageRole.Agent
                || (at + 1 < said.Length && said[at + 1].Message.Role != AgentMessageRole.Agent))
            .Select(message => message.Message)
            .ToArray();
    }

    /// <summary>Whether an answer is one the agent is held to have said: it says something, and was not declined and did not fail.</summary>
    private static bool Stands(AgentChatMessage answer) =>
        answer.End is not (AgentAnswerEnd.Declined or AgentAnswerEnd.Failed)
        && (answer.Message.ToolCalls.Any() || !string.IsNullOrWhiteSpace(answer.Message.Text));
}
