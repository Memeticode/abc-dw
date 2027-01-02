using System.Text;

namespace AbcDw;

/// <summary>
/// Has a chat answered: asks a provider for what the agent says next, runs the tools its
/// answer calls and asks again with what they came to, and keeps all of it in the chat, whole
/// or as far as it got.
/// </summary>
/// <remarks>
/// <para>
/// An answer can take several rounds. In each the provider is asked once. What it says is kept
/// as a message of the chat. When that calls tools, they are run for the user whose chat it
/// is, their results are kept as the next message, and the provider is asked again, until it
/// says what it has to say without calling anything, or the answer has taken as many rounds as
/// the deployment lets one take.
/// </para>
/// <para>
/// An answer is kept however it ended. One that the provider gave whole is kept as the
/// provider gave it. One that was stopped while it was being written, or that the provider
/// failed to finish, is kept as the text there was of it, with how it ended and what was said
/// of why. So a chat always says what became of what its user asked, also to someone who
/// comes back to it later, and nothing depends on anyone having watched the answer come.
/// </para>
/// <para>
/// What a provider is sent of a chat is what the user wrote and the answers that stand, each
/// with the results of its calls: those that were had whole, or cut off, or stopped. An
/// answer that was declined or that failed, one that says nothing, one whose calls were never
/// answered, and one that was asked for again are left out, so that the agent does not read a
/// failure as something it said.
/// </para>
/// <para>
/// A tool that changes something is not run for the agent in a chat that is in manual mode:
/// what runs the tools answers such a call with a proposal. What the user then decides of it
/// is kept in the chat as theirs, and is told to the agent in words when the chat goes on. In
/// a chat in auto mode the tool is run, and the result of the call says so.
/// </para>
/// <para>
/// The mode is the chat's, and holds from the moment its user sets it, which can be while an
/// answer is written. What runs the tools asks for it with every change, and the result of
/// each says what became of it, so the agent is never told a change was made that was
/// proposed, or the other way. The agent is told of the mode itself when an answer is next
/// asked for: where the chat is in another mode than the agent was last told, that is kept
/// in the chat as a message of its own, which is told to the agent in words.
/// </para>
/// <para>
/// A message its user wrote can say which page of the application they had open as they wrote
/// it, as <see cref="AgentOpenPage"/> has it. The agent is told that in words too, before what
/// they wrote there, with every such message: so it knows what "this table" is, and where
/// its user has gone since. It is told nothing of a page between two messages.
/// </para>
/// <para>
/// A chat lists its tools when it first needs them, and what it read stays in it. What is
/// listed can be another thing by the time the chat goes on: AbcDw was updated, or its user was
/// given another role. So with every round the listings the agent is held to have read are set
/// against what is listed now, as <see cref="AgentToolCatalog.ListedOtherwise"/> does, and
/// where one no longer holds the agent is told so in what it is told before the chat, until a
/// round has listed it again. Nothing of that is kept in the chat: it is how things stand
/// when the provider is asked.
/// </para>
/// </remarks>
/// <param name="sql">The controller that reaches the deployment's database.</param>
/// <param name="clock">What tells the time, or null for the time it is.</param>
public sealed class AgentChatAnswerer(ISqlDbController sql, TimeProvider? clock = null)
{
    private readonly AgentChatController _chats = new(sql, clock);

    /// <summary>
    /// Whether a chat waits for an answer: its last message is what its user wrote, an answer
    /// that was declined, stopped, or failed, which can be asked for again, or what is left
    /// of an answer that was not brought to an end, such as calls and their results. What
    /// the agent was told of the chat's mode asks for no answer: it is as if it were not there.
    /// </summary>
    public static bool AwaitsAnswer(IReadOnlyList<AgentChatMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        return messages.LastOrDefault(message => !message.Message.IsModeChange) switch
        {
            null => false,
            { Message.Role: AgentMessageRole.Agent, End: var end } =>
                end == AgentAnswerEnd.CallsTools || AgentChatMessage.MaySayNothing(end),
            _ => true,
        };
    }

    /// <summary>
    /// Has the next answer of a chat written, round by round, and keeps each message of it in
    /// the chat as it is had. Answers with the last message it kept, which says how the
    /// answer ended.
    /// </summary>
    /// <param name="chatId">The chat.</param>
    /// <param name="userName">The user whose chat it is.</param>
    /// <param name="provider">The provider to ask.</param>
    /// <param name="model">The model that is to answer, by the name the provider knows it by.</param>
    /// <param name="key">The key the provider lets the deployment in with.</param>
    /// <param name="tools">The tools the agent has and what runs them, or null for an agent that can only talk.</param>
    /// <param name="follower">Who is told the answer as it comes, or null when nobody follows it.</param>
    /// <param name="stop">
    /// Stops the answer. What was written of it by then is kept, as an answer that was
    /// stopped, and nothing is thrown.
    /// </param>
    /// <param name="maxRounds">
    /// The most rounds the answer may take: how often the provider is asked for it, each time
    /// but the first with the results of the calls it made the time before. A deployment says
    /// it in <see cref="AgentSettings.MaxRounds"/>.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">The answer may take no round at all.</exception>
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
        AgentChatTools? tools = null,
        IAgentAnswerFollower? follower = null,
        CancellationToken stop = default,
        int maxRounds = AgentSettings.UsualMaxRounds)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRounds, 1);

        // What there is to answer is read, and the answer kept, whether or not it is stopped
        // meanwhile: stopping is about what the provider writes and what the tools do.
        var messages = (await _chats.GetMessagesAsync(chatId, userName, CancellationToken.None)).ToList();
        if (!AwaitsAnswer(messages))
        {
            throw new InvalidOperationException(
                messages.Count == 0
                    ? "The chat is empty, so there is nothing to answer."
                    : "The chat ends with an answer of the agent, so there is nothing to answer.");
        }

        var user = await new UserController(sql).GetAsync(userName, cancellationToken: CancellationToken.None);
        var covers = tools?.Catalog.AreasFor(user.Role).Select(area => area.About).ToArray() ?? [];
        var proposes = tools?.Catalog.For(user.Role).Any(tool => tool.Changes) == true;

        // The agent is told of the mode its user set the chat to, where that is not what it was
        // told last. Not after an answer that is asked for again, which nothing is to follow.
        var mode = await _chats.GetModeAsync(chatId, userName, CancellationToken.None);
        var told = messages
            .SelectMany(message => message.Message.Parts.OfType<AgentModeChange>())
            .LastOrDefault()?.Mode ?? AgentChatMode.Manual;
        if (mode != told && messages[^1].Message.Role != AgentMessageRole.Agent)
        {
            var noted = await _chats.AddAsync(chatId, userName, AgentMessage.OfMode(mode), cancellationToken: CancellationToken.None);
            messages.Add(noted);
            follower?.Kept(noted);
        }

        // One round per pass: ask the provider, keep what it said, run the calls it made,
        // and ask again with their results, until it answers without calling anything.
        for (var round = 1; ; round++)
        {
            // The provider keeps nothing between rounds, so each request holds the whole chat
            // so far, and the same two tools every time. What the agent is told before the chat
            // is the same every time too, but for which of the listings it read no longer hold.
            var sent = ToSend(messages);
            var request = new AgentRequest
            {
                Model = model,
                Key = key,
                Instructions = AgentInstructions.For(
                    user.Role, sql.EngineName, covers, proposes, tools?.Catalog.ListedOtherwise(user.Role, sent)),
                Messages = sent,
                Tools = tools is null ? [] : AgentToolCatalog.Tools,
            };
            var said = await AskAsync(chatId, userName, provider, request, follower, stop);
            messages.Add(said);
            follower?.Kept(said);

            // Any end but calls is the end of the answer: it is whole, or it was cut off,
            // declined, or stopped, or it failed.
            if (said.End != AgentAnswerEnd.CallsTools)
            {
                return said;
            }

            // The calls are answered, each of them, also when the answer is stopped meanwhile:
            // an answer that made calls is not left without their results. They run one after
            // another, in the order the agent made them, with the role the user has.
            var results = new List<AgentPart>();
            foreach (var call in said.Message.ToolCalls)
            {
                results.Add(await RunAsync(call, user.Role, tools, stop));
            }

            // The results of one round are one message of the chat, which the next request holds.
            var found = await _chats.AddAsync(
                chatId, userName, new AgentMessage { Role = AgentMessageRole.Tool, Parts = results }, cancellationToken: CancellationToken.None);
            messages.Add(found);
            follower?.Kept(found);

            // Stopped, or out of rounds: the answer ends here with a message that says
            // nothing, so that the chat shows how it ended and can be asked to go on.
            if (stop.IsCancellationRequested || round >= maxRounds)
            {
                var end = await _chats.AddAsync(
                    chatId,
                    userName,
                    new AgentMessage { Role = AgentMessageRole.Agent, Parts = [], Origin = new AgentMessageOrigin(provider.Kind, model) },
                    stop.IsCancellationRequested ? AgentAnswerEnd.Stopped : AgentAnswerEnd.Failed,
                    stop.IsCancellationRequested
                        ? null
                        : $"The agent used its tools {maxRounds:N0} times in a row without coming to an answer, which is as often as one answer may. Ask again to let it go on.",
                    CancellationToken.None);
                follower?.Kept(end);
                return end;
            }
        }
    }

    /// <summary>Asks the provider once, and keeps what it said, or what there was of it, as the chat's next message.</summary>
    private async Task<AgentChatMessage> AskAsync(
        Guid chatId, string userName, IAgentProvider provider, AgentRequest request, IAgentAnswerFollower? follower, CancellationToken stop)
    {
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
                        follower?.Told(piece.Text);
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
            Origin = new AgentMessageOrigin(provider.Kind, request.Model),
        };
        return await _chats.AddAsync(chatId, userName, answer, end, explanation, CancellationToken.None);
    }

    /// <summary>Answers one call of the agent. Whatever goes wrong is the result of the call, for the agent to read.</summary>
    private static async Task<AgentToolResult> RunAsync(
        AgentToolCall call, UserRole role, AgentChatTools? tools, CancellationToken stop)
    {
        if (tools is null)
        {
            return new AgentToolResult(call.Id, "You have no tools.", IsError: true);
        }

        if (stop.IsCancellationRequested)
        {
            return new AgentToolResult(call.Id, "The answer was stopped before this call was made.", IsError: true);
        }

        try
        {
            return await tools.Catalog.RunAsync(call, role, tools.Runner, stop).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            return new AgentToolResult(call.Id, "The answer was stopped while this call was being made.", IsError: true);
        }
    }

    /// <summary>
    /// What a provider is sent of a chat that waits for an answer: what the user wrote, and
    /// the answers that stand, each with the results of its calls.
    /// </summary>
    private static AgentMessage[] ToSend(IReadOnlyList<AgentChatMessage> messages)
    {
        // First what is no part of what was said: answers that do not stand, calls that were
        // never answered, and results whose calls are left out with them.
        var said = new List<AgentChatMessage>();
        for (var at = 0; at < messages.Count; at++)
        {
            var message = messages[at];
            switch (message.Message.Role)
            {
                case AgentMessageRole.Agent when message.End == AgentAnswerEnd.CallsTools:
                    if (at + 1 < messages.Count && messages[at + 1].Message.Role == AgentMessageRole.Tool)
                    {
                        said.Add(message);
                        said.Add(messages[at + 1]);
                    }

                    break;
                case AgentMessageRole.Agent when Stands(message):
                case AgentMessageRole.User:
                    said.Add(message);
                    break;
            }
        }

        // An answer that another answer follows was asked for again, and one that nothing
        // follows is what is being asked for again now. Neither is what the agent said. An
        // answer that made calls is followed by their results, and stays.
        // What the user decided of a proposal, the mode they set the chat to, and the page they
        // had open as they wrote are told to the agent in words, as something the user said.
        return said
            .Where((message, at) =>
                message.Message.Role != AgentMessageRole.Agent
                || (at + 1 < said.Count && said[at + 1].Message.Role != AgentMessageRole.Agent))
            .Select(message => message.Message switch
            {
                { IsDecision: true } decided => AgentMessage.OfUser(string.Join(
                    "\n", decided.Parts.OfType<AgentProposalOutcome>().Select(outcome => outcome.AsToldToTheAgent()))),
                { IsModeChange: true } noted => AgentMessage.OfUser(noted.Parts.OfType<AgentModeChange>().First().AsToldToTheAgent()),
                { Page: { } page } written => AgentMessage.OfUser($"{page.AsToldToTheAgent()}\n\n{written.Text}"),
                var plain => plain,
            })
            .ToArray();
    }

    /// <summary>Whether an answer is one the agent is held to have said: it says something, and was not declined and did not fail.</summary>
    private static bool Stands(AgentChatMessage answer) =>
        answer.End is not (AgentAnswerEnd.Declined or AgentAnswerEnd.Failed)
        && !string.IsNullOrWhiteSpace(answer.Message.Text);
}

/// <summary>The tools the agent has in a chat, and what runs them for the chat's user.</summary>
/// <param name="Catalog">The tools there are.</param>
/// <param name="Runner">What runs one for the user whose chat it is.</param>
public sealed record AgentChatTools(AgentToolCatalog Catalog, IAgentToolRunner Runner);

/// <summary>Who is told an answer as it comes: the text as it is written, and each message as it is kept.</summary>
public interface IAgentAnswerFollower
{
    /// <summary>More of the text of what the agent is saying in this round, which follows what was told since the last message was kept.</summary>
    void Told(string piece);

    /// <summary>
    /// A message of the answer was kept in the chat: what the agent said in a round, or the
    /// results of its calls. What was told before it is the text of that message, and what
    /// is told after belongs to the next.
    /// </summary>
    void Kept(AgentChatMessage message);
}
