namespace AbcDw;

/// <summary>
/// A change the agent proposed in a chat: the call that proposed it, and what has become of
/// it since.
/// </summary>
/// <remarks>
/// <para>
/// In a chat in manual mode the agent changes nothing by itself. Where it uses a tool that
/// would change something, nothing is done: the use is kept in the chat as a proposal, and the
/// change is made when the chat's user confirms it, as a request of their own, under their
/// name. So every change that comes of such a chat is one a person saw and agreed to. A chat
/// that its user set to auto mode has no proposals: there the change is made when the agent
/// uses the tool, as <see cref="AgentToolResult.IsChange"/> says.
/// </para>
/// <para>
/// A proposal is open to be decided until its user decides it, or writes something else in
/// the chat: then they have moved on, and what was proposed before lapses, so that nothing is
/// confirmed long after what it was proposed for.
/// </para>
/// </remarks>
/// <param name="CallId">The call of the agent that proposed the change.</param>
/// <param name="Number">The message of the chat that made the call.</param>
/// <param name="Use">The tool the call uses, and what it gives it.</param>
/// <param name="State">What has become of the proposal.</param>
/// <param name="Outcome">What the user decided and what came of it, once they have decided.</param>
public sealed record AgentProposal(
    string CallId, int Number, AgentToolUse Use, AgentProposalState State, AgentProposalOutcome? Outcome)
{
    /// <summary>The proposals of a chat, in the order they were made, each with what has become of it.</summary>
    /// <param name="messages">The messages of the chat, in order.</param>
    /// <param name="tools">The tools there are, by which a call is read.</param>
    public static IReadOnlyList<AgentProposal> Of(IReadOnlyList<AgentChatMessage> messages, AgentToolCatalog tools)
    {
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(tools);
        var proposals = new List<AgentProposal>();
        for (var at = 0; at < messages.Count; at++)
        {
            var message = messages[at].Message;
            switch (message.Role)
            {
                // A result that is a proposal answers a call of the message before it.
                case AgentMessageRole.Tool when at > 0:
                    var calls = messages[at - 1].Message.ToolCalls.ToDictionary(call => call.Id);
                    foreach (var result in message.Parts.OfType<AgentToolResult>().Where(result => result.IsProposal))
                    {
                        if (calls.TryGetValue(result.CallId, out var call))
                        {
                            proposals.Add(new AgentProposal(
                                call.Id, messages[at - 1].Number, tools.Describe(call), AgentProposalState.Open, null));
                        }
                    }

                    break;

                case AgentMessageRole.User when message.IsDecision:
                    foreach (var outcome in message.Parts.OfType<AgentProposalOutcome>())
                    {
                        var decided = proposals.FindIndex(proposal => proposal.CallId == outcome.CallId);
                        if (decided >= 0)
                        {
                            proposals[decided] = proposals[decided] with
                            {
                                State = outcome.Decision == AgentProposalDecision.Dismissed
                                    ? AgentProposalState.Dismissed
                                    : outcome.IsError ? AgentProposalState.Refused : AgentProposalState.Made,
                                Outcome = outcome,
                            };
                        }
                    }

                    break;

                // What the agent is told of the chat's mode is nothing its user wrote, and leaves a proposal open.
                case AgentMessageRole.User when message.IsModeChange:
                    break;

                // The user wrote something else: what was proposed and not decided has lapsed.
                case AgentMessageRole.User:
                    for (var open = 0; open < proposals.Count; open++)
                    {
                        if (proposals[open].State == AgentProposalState.Open)
                        {
                            proposals[open] = proposals[open] with { State = AgentProposalState.Lapsed };
                        }
                    }

                    break;
            }
        }

        return proposals;
    }

    /// <summary>The proposal a call of the agent made in a chat, or null when the chat holds no proposal of that call.</summary>
    /// <param name="messages">The messages of the chat, in order.</param>
    /// <param name="tools">The tools there are, by which a call is read.</param>
    /// <param name="callId">The call that proposed the change.</param>
    public static AgentProposal? Find(IReadOnlyList<AgentChatMessage> messages, AgentToolCatalog tools, string callId) =>
        Of(messages, tools).FirstOrDefault(proposal => proposal.CallId == callId);

    /// <summary>
    /// Holds the proposal to being open: one that was decided, or that lapsed, is decided no
    /// more, whoever asks and however.
    /// </summary>
    /// <returns>The proposal, which is open.</returns>
    /// <exception cref="InvalidOperationException">The proposal is not open. The message says what became of it, for its user to read.</exception>
    public AgentProposal RequireOpen() => State switch
    {
        AgentProposalState.Open => this,
        AgentProposalState.Made => throw new InvalidOperationException("This change was confirmed already, and made."),
        AgentProposalState.Refused => throw new InvalidOperationException(
            "This change was confirmed already, and the deployment refused to make it. Ask the agent to propose it again."),
        AgentProposalState.Dismissed => throw new InvalidOperationException(
            "This proposal was dismissed. Ask the agent to propose the change again."),
        _ => throw new InvalidOperationException(
            "This proposal has lapsed, since something else was written in the chat after it. Ask the agent to propose the change again."),
    };

    /// <summary>
    /// What its user decided of the proposal, as the message that keeps it in the chat: a
    /// message of the user that is nothing they wrote.
    /// </summary>
    /// <param name="decision">What they decided.</param>
    /// <param name="content">What the deployment answered when the change was made, or why it refused. Nothing for a proposal that was dismissed.</param>
    /// <param name="isError">Whether the change was confirmed and the deployment refused to make it.</param>
    public AgentMessage Decided(AgentProposalDecision decision, string content = "", bool isError = false) => new()
    {
        Role = AgentMessageRole.User,
        Parts = [new AgentProposalOutcome(CallId, Use.Name, decision, content, isError)],
    };
}

/// <summary>What has become of a change the agent proposed.</summary>
public enum AgentProposalState
{
    /// <summary>The user has not decided it, and can.</summary>
    Open,

    /// <summary>The user confirmed it, and the change was made.</summary>
    Made,

    /// <summary>The user confirmed it, and the deployment refused to make the change.</summary>
    Refused,

    /// <summary>The user dismissed it. Nothing was changed.</summary>
    Dismissed,

    /// <summary>The user wrote something else before deciding it, and it can no longer be confirmed. Nothing was changed.</summary>
    Lapsed,
}
