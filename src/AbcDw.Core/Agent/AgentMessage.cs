namespace AbcDw;

/// <summary>
/// One message of a chat with the agent: what the user wrote, what the agent answered, or
/// what the deployment answered the agent's calls of its tools with.
/// </summary>
/// <remarks>
/// <para>
/// A message is written the same way whichever provider answers for the agent, so that the
/// chats, and everything that shows or continues one, know nothing of providers. An
/// <see cref="IAgentProvider"/> turns messages into what its provider reads, and the
/// provider's answer into a message.
/// </para>
/// <para>
/// A message is made of <see cref="Parts"/>, in the order they were said. What the user
/// writes is text, which can come with the page of the application they had open as they
/// wrote it. An answer of the agent is text, calls of tools, or both. The results of those
/// calls are a message of their own, which follows the answer that made the calls.
/// </para>
/// </remarks>
public sealed record AgentMessage
{
    /// <summary>The most a user can write in one message, in characters: room for a long statement of SQL, and an end to what one message sends to a provider.</summary>
    public const int MaxUserTextLength = 50_000;

    /// <summary>Who said it.</summary>
    public required AgentMessageRole Role { get; init; }

    /// <summary>
    /// What was said, in the order it was said. Never empty, but in an answer a chat keeps
    /// that ended before anything of it was written, as <see cref="AgentChatMessage"/> says.
    /// </summary>
    public required IReadOnlyList<AgentPart> Parts { get; init; }

    /// <summary>
    /// Which provider wrote the message, for an answer of the agent. Null for what the user
    /// wrote and for the results of calls, which no provider wrote.
    /// </summary>
    public AgentMessageOrigin? Origin { get; init; }

    /// <summary>Whether the message is what the user decided of proposals of the agent, and nothing they wrote.</summary>
    public bool IsDecision => Role == AgentMessageRole.User && Parts.Any(part => part is AgentProposalOutcome);

    /// <summary>
    /// Whether the message is what the agent is told of the mode its user set the chat to,
    /// and nothing they wrote.
    /// </summary>
    public bool IsModeChange => Role == AgentMessageRole.User && Parts.Any(part => part is AgentModeChange);

    /// <summary>A message of the user that says the mode they set the chat to.</summary>
    public static AgentMessage OfMode(AgentChatMode mode) => new() { Role = AgentMessageRole.User, Parts = [new AgentModeChange(mode)] };

    /// <summary>
    /// The page of the application the user had open as they wrote the message, where the
    /// message says it. Null for a message that does not, and for one nobody wrote.
    /// </summary>
    public AgentOpenPage? Page => Role == AgentMessageRole.User ? Parts.OfType<AgentOpenPage>().FirstOrDefault() : null;

    /// <summary>A message of the user that says the text, written with a page of the application open or with none that is known.</summary>
    public static AgentMessage OfUser(string text, AgentOpenPage? page = null) =>
        new() { Role = AgentMessageRole.User, Parts = page is null ? [new AgentText(text)] : [new AgentText(text), page] };

    /// <summary>The text of the message: its parts that are text, one after another. Empty for a message that has none.</summary>
    public string Text => string.Concat(Parts.OfType<AgentText>().Select(part => part.Text));

    /// <summary>The calls of tools the message makes, in the order it makes them. None but in an answer of the agent.</summary>
    public IEnumerable<AgentToolCall> ToolCalls => Parts.OfType<AgentToolCall>();

    /// <summary>Checks that the message is one a chat can hold.</summary>
    /// <exception cref="ArgumentException">
    /// The message has no parts, a part breaks a rule of its own, a part is not one its role
    /// says, two calls or two results have the same ID, what the user wrote is longer than
    /// <see cref="MaxUserTextLength"/>, the page a user had open is said twice or with nothing
    /// they wrote, an answer of the agent does not say which provider
    /// wrote it, or another message does.
    /// </exception>
    public void Check()
    {
        if (!Enum.IsDefined(Role))
        {
            throw new ArgumentException($"'{Role}' is not who a message can be said by.");
        }

        if (Parts is null || Parts.Count == 0 || Parts.Any(part => part is null))
        {
            throw new ArgumentException("A message says something: it has at least one part.");
        }

        foreach (var part in Parts)
        {
            part.Check();
        }

        switch (Role)
        {
            case AgentMessageRole.User:
                if (Parts.Any(part => part is not (AgentText or AgentProposalOutcome or AgentModeChange or AgentOpenPage)))
                {
                    throw new ArgumentException("What a user writes is text, and what they decide is of a proposal.");
                }

                if (Parts.Count > 1 && Parts.Any(part => part is AgentModeChange))
                {
                    throw new ArgumentException("A message that says the mode of the chat says that, and nothing else.");
                }

                if (Parts.Any(part => part is AgentText) && Parts.Any(part => part is AgentProposalOutcome))
                {
                    throw new ArgumentException("A message is what a user wrote, or what they decided of proposals, and not both.");
                }

                if (Parts.Count(part => part is AgentOpenPage) is var pages and > 0
                    && (pages > 1 || !Parts.Any(part => part is AgentText)))
                {
                    throw new ArgumentException("The page a user had open is said once, with what they wrote.");
                }

                if (Text.Length > MaxUserTextLength)
                {
                    throw new ArgumentException(
                        $"The message has {Text.Length} characters. The most allowed is {MaxUserTextLength}.");
                }

                break;

            case AgentMessageRole.Agent:
                if (Parts.Any(part => part is not (AgentText or AgentToolCall)))
                {
                    throw new ArgumentException(
                        "An answer of the agent is text and calls of tools. The results of calls are a message of their own.");
                }

                CheckIdsDiffer(ToolCalls.Select(call => call.Id), "calls");
                break;

            default:
                if (Parts.Any(part => part is not AgentToolResult))
                {
                    throw new ArgumentException("A message of results holds the results of calls and nothing else.");
                }

                CheckIdsDiffer(Parts.OfType<AgentToolResult>().Select(result => result.CallId), "results");
                break;
        }

        if (Role == AgentMessageRole.Agent)
        {
            (Origin ?? throw new ArgumentException("An answer of the agent says which provider wrote it.")).Check();
        }
        else if (Origin is not null)
        {
            throw new ArgumentException("Only an answer of the agent is written by a provider.");
        }
    }

    private static void CheckIdsDiffer(IEnumerable<string> ids, string what)
    {
        if (ids.GroupBy(id => id, StringComparer.Ordinal).FirstOrDefault(group => group.Count() > 1) is { } twice)
        {
            throw new ArgumentException($"Two {what} of the message have the ID '{twice.Key}'. Each has an ID of its own.");
        }
    }

    /// <summary>Whether another message is this one in everything, each of its parts included.</summary>
    public bool Equals(AgentMessage? other) =>
        other is not null && Role == other.Role && Origin == other.Origin && Parts.SequenceEqual(other.Parts);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Role, Origin, Parts.Count);
}

/// <summary>Who a message of a chat is said by.</summary>
public enum AgentMessageRole
{
    /// <summary>The user whose chat it is.</summary>
    User,

    /// <summary>The agent: what the provider answered.</summary>
    Agent,

    /// <summary>The deployment, answering the calls of tools that the agent's answer before it made.</summary>
    Tool,
}

/// <summary>
/// Which provider wrote an answer of the agent, with which model, and what the provider said
/// of it besides the answer.
/// </summary>
/// <param name="Provider">The provider that wrote the answer.</param>
/// <param name="Model">The model that wrote it, by the name the provider knows it by.</param>
public sealed record AgentMessageOrigin(AgentProviderKind Provider, string Model)
{
    /// <summary>
    /// The answer as the provider itself gave it, in the provider's own form, or null when
    /// that was not kept. A provider can put into an answer what only it reads, such as how
    /// it reasoned, sealed, and may want all of it back as it was when the chat goes on. So
    /// an <see cref="IAgentProvider"/> that is sent a message it wrote itself sends this back
    /// in place of the parts, and one that is sent the message of another goes by the parts.
    /// </summary>
    public string? Original { get; init; }

    /// <summary>How many tokens the provider counted for what it was sent to answer, when it said.</summary>
    public long? InputTokens { get; init; }

    /// <summary>How many tokens the provider counted for the answer, when it said.</summary>
    public long? OutputTokens { get; init; }

    internal void Check()
    {
        if (!Enum.IsDefined(Provider))
        {
            throw new ArgumentException($"'{Provider}' is not a provider an agent can have.");
        }

        if (string.IsNullOrWhiteSpace(Model) || Model.Length > AgentSettings.MaxModelLength)
        {
            throw new ArgumentException(
                $"An answer names the model that wrote it, in at most {AgentSettings.MaxModelLength} characters.");
        }

        if (InputTokens < 0 || OutputTokens < 0)
        {
            throw new ArgumentException("A count of tokens is not negative.");
        }
    }
}

/// <summary>One part of a message: some text, a call of a tool, or the result of one.</summary>
public abstract record AgentPart
{
    private protected AgentPart()
    {
    }

    /// <summary>Checks that the part is one a message can hold.</summary>
    /// <exception cref="ArgumentException">The part breaks a rule of its kind.</exception>
    internal abstract void Check();
}

/// <summary>Text that the user wrote or the agent answered.</summary>
/// <param name="Text">The text, which says something.</param>
public sealed record AgentText(string Text) : AgentPart
{
    internal override void Check()
    {
        if (string.IsNullOrWhiteSpace(Text))
        {
            throw new ArgumentException("A part of a message that is text says something. Leave it out instead.");
        }
    }
}

/// <summary>
/// A call of a tool that the agent makes in an answer: which <see cref="AgentTool"/> it asks
/// for, and with what. The deployment decides whether the call is run, and answers it with an
/// <see cref="AgentToolResult"/> either way.
/// </summary>
/// <param name="Id">What tells the call from the others, which the provider made up. The result of the call names it.</param>
/// <param name="Tool">The name of the tool that is called.</param>
/// <param name="Input">What the tool is called with: a JSON object, as text.</param>
public sealed record AgentToolCall(string Id, string Tool, string Input) : AgentPart
{
    internal override void Check()
    {
        if (string.IsNullOrWhiteSpace(Id))
        {
            throw new ArgumentException("A call of a tool has an ID, which its result names.");
        }

        AgentTool.CheckName(Tool);
        if (!AgentTool.IsJsonObject(Input))
        {
            throw new ArgumentException($"What tool '{Tool}' is called with is a JSON object.");
        }
    }
}

/// <summary>What the deployment answers a call of a tool with.</summary>
/// <param name="CallId">The ID of the call it answers.</param>
/// <param name="Content">The answer, as text the agent reads: what the tool found or did, or why it did not.</param>
/// <param name="IsError">
/// Whether the call was not carried out: the tool failed, the user may not do what it does,
/// or the user declined it. The content then says why.
/// </param>
public sealed record AgentToolResult(string CallId, string Content, bool IsError = false) : AgentPart
{
    /// <summary>
    /// Whether the call was not carried out because it would change something, and was put
    /// to the user as a proposal in its place: nothing is changed until they confirm it, and
    /// what they decide is said later, by an <see cref="AgentProposalOutcome"/>.
    /// </summary>
    public bool IsProposal { get; init; }

    /// <summary>
    /// Whether the call changed something: the chat was in auto mode, and the change was made
    /// at once, as the user, without being put to them first. The content says what the
    /// deployment answered.
    /// </summary>
    public bool IsChange { get; init; }

    internal override void Check()
    {
        if (string.IsNullOrWhiteSpace(CallId))
        {
            throw new ArgumentException("The result of a call names the call by its ID.");
        }

        if (IsChange && (IsError || IsProposal))
        {
            throw new ArgumentException("A change that was made was neither refused nor proposed.");
        }

        if (Content is null)
        {
            throw new ArgumentException("The result of a call has an answer, which can be empty.");
        }
    }
}

/// <summary>
/// What the user decided of a change the agent proposed, and what came of it: a part of a
/// message of the user, since it is the user's act, and nothing the agent did.
/// </summary>
/// <remarks>
/// The agent changes nothing by itself. A call of a tool that would change something is
/// answered with a proposal, as <see cref="AgentToolResult.IsProposal"/> says, and the change
/// is made when the user confirms it, as a request of their own. This is what the chat keeps
/// of that, and what the agent is told when it is asked to go on.
/// </remarks>
/// <param name="CallId">The call of the agent that proposed the change.</param>
/// <param name="Tool">The name of the tool the call used, for whoever reads the chat.</param>
/// <param name="Decision">What the user decided.</param>
/// <param name="Content">
/// What the deployment answered when the change was made, or why it refused to make it. Empty
/// for a proposal that was dismissed.
/// </param>
/// <param name="IsError">Whether the user confirmed the change and the deployment refused to make it.</param>
public sealed record AgentProposalOutcome(
    string CallId, string Tool, AgentProposalDecision Decision, string Content = "", bool IsError = false) : AgentPart
{
    /// <summary>What the agent is told of the decision when the chat goes on.</summary>
    public string AsToldToTheAgent() => Decision switch
    {
        AgentProposalDecision.Dismissed =>
            $"[The person dismissed the change you proposed with {Tool} (call {CallId}). It was not made. Do not propose it again unless they ask.]",
        _ when IsError =>
            $"[The person confirmed the change you proposed with {Tool} (call {CallId}), and the deployment refused to make it: {Content}]",
        _ =>
            $"[The person confirmed the change you proposed with {Tool} (call {CallId}), and it was made. The deployment answered: {Content}]",
    };

    internal override void Check()
    {
        if (string.IsNullOrWhiteSpace(CallId))
        {
            throw new ArgumentException("What was decided of a proposal names the call that proposed it.");
        }

        AgentTool.CheckName(Tool);
        if (!Enum.IsDefined(Decision))
        {
            throw new ArgumentException($"'{Decision}' is not something a user decides of a proposal.");
        }

        if (Content is null)
        {
            throw new ArgumentException("What came of a proposal can be empty, and is not missing.");
        }

        if (IsError && Decision != AgentProposalDecision.Confirmed)
        {
            throw new ArgumentException("Only a change that was confirmed can have been refused by the deployment.");
        }
    }
}

/// <summary>
/// The mode its user set a chat to, as the agent is told of it: a part of a message of the
/// user, since it is the user's act, and nothing they wrote.
/// </summary>
/// <remarks>
/// The mode of a chat is the chat's own, as <see cref="AgentChat.Mode"/> has it, and holds
/// from the moment it is set. This is what the chat keeps of the agent having been told, which
/// happens when an answer is next asked for.
/// </remarks>
/// <param name="Mode">The mode the chat is in from here on.</param>
public sealed record AgentModeChange(AgentChatMode Mode) : AgentPart
{
    /// <summary>What the agent is told of the mode when the chat goes on.</summary>
    public string AsToldToTheAgent() => Mode switch
    {
        AgentChatMode.Auto =>
            "[The person switched this chat to auto mode. From now on a tool that changes something is carried out at " +
            "once, under their name, without being put to them first. Change only what they asked for, say what you are " +
            "about to change before you do, and say afterwards what was changed.]",
        _ =>
            "[The person switched this chat to manual mode. From now on a tool that changes something changes nothing: " +
            "its use is put to the person as a proposal, which they confirm or dismiss.]",
    };

    internal override void Check()
    {
        if (!Enum.IsDefined(Mode))
        {
            throw new ArgumentException($"'{Mode}' is not a mode a chat can be in.");
        }
    }
}

/// <summary>
/// The page of the application its user had open as they wrote a message: a part of that
/// message beside its text, since it is where they were, and nothing they wrote.
/// </summary>
/// <remarks>
/// It is what the browser says of itself: the address it shows, and what it calls the page.
/// An address can be one that someone else wrote and the user only followed, so both are held
/// to one line and to a length, and the agent is told them as where its user is, and as
/// nothing its user asked for.
/// </remarks>
/// <param name="Address">
/// The address of the page within the application, from the slash it begins with: its path,
/// which names what is open by its ID, and after a question mark what the address says of the
/// view, such as the tab that is shown.
/// </param>
/// <param name="Title">
/// What the page is called, the nearest first, as the browser's tab has it without the name
/// of the deployment, such as <c>orders · Rows · Data Transformation</c>.
/// </param>
public sealed record AgentOpenPage(string Address, string Title) : AgentPart
{
    /// <summary>The longest address of a page that is kept, in characters.</summary>
    public const int MaxAddressLength = 500;

    /// <summary>The longest title of a page that is kept, in characters.</summary>
    public const int MaxTitleLength = 300;

    /// <summary>
    /// What the agent is told of the page, with what its user wrote there. It says that it
    /// is AbcDw's and nothing its user sees, so that the agent does not speak of it to them.
    /// </summary>
    public string AsToldToTheAgent() =>
        $"[Note from AbcDw, which the person does not see: they had this page open as they wrote this: {Title} (address: {Address})]";

    internal override void Check()
    {
        if (Address is null || !Address.StartsWith('/') || Address.Any(each => char.IsWhiteSpace(each) || char.IsControl(each)))
        {
            throw new ArgumentException(
                "The address of a page is its address within the application: it begins with a slash and has no blank in it.");
        }

        if (Address.Length > MaxAddressLength)
        {
            throw new ArgumentException(
                $"The address of the page has {Address.Length} characters. The most allowed is {MaxAddressLength}.");
        }

        if (string.IsNullOrWhiteSpace(Title) || Title.Any(char.IsControl))
        {
            throw new ArgumentException("A page is called something, on one line.");
        }

        if (Title.Length > MaxTitleLength)
        {
            throw new ArgumentException(
                $"The title of the page has {Title.Length} characters. The most allowed is {MaxTitleLength}.");
        }
    }
}

/// <summary>What a user decides of a change the agent proposed.</summary>
public enum AgentProposalDecision
{
    /// <summary>The user confirmed the change, and it was put to the deployment as their own request.</summary>
    Confirmed,

    /// <summary>The user dismissed the proposal. Nothing was changed.</summary>
    Dismissed,
}
