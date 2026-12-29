namespace AbcDw;

/// <summary>
/// Reads and changes the chats users have with the agent: starting one, listing those of a
/// user, adding a message to one, giving one another title, setting its mode and the model
/// that answers it, and taking one away.
/// </summary>
/// <remarks>
/// <para>
/// A chat is its user's alone. Everything here asks whose chat is meant, and a chat of
/// another user is, to whoever asks, a chat that is not there: nothing tells the two apart.
/// Who the user is belongs to the code that calls this, as it does for a
/// <see cref="SqlContext"/>.
/// </para>
/// <para>
/// A chat only grows. A message that was added stays as it was added, and none is taken out
/// of a chat: what the agent answered rests on everything before it, and a provider may ask
/// for an earlier answer back unchanged. A chat goes as a whole, when its user takes it away
/// or is taken away themselves.
/// </para>
/// <para>
/// The chats are kept in the deployment's database, in tables that setting the database up
/// creates. Nothing here asks a provider: this keeps what was said, and what is said next is
/// for <see cref="AgentChatAnswerer"/>, which asks an <see cref="IAgentProvider"/>.
/// </para>
/// </remarks>
/// <param name="sql">The controller that reaches the deployment's database.</param>
/// <param name="clock">What tells the time, or null for the time it is.</param>
public sealed class AgentChatController(ISqlDbController sql, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>The chats of a user, the one that was last added to first.</summary>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps chats is missing.</exception>
    public async Task<IReadOnlyList<AgentChat>> ListAsync(string userName, CancellationToken cancellationToken = default)
    {
        await AgentRegistry.RequireAsync(sql, AgentRegistry.Chats, null, cancellationToken);
        if (!UserRules.IsName(userName))
        {
            return [];
        }

        var rows = await RegistryRow.ReadAllAsync(
            sql, AgentRegistry.Chats, AgentRegistry.ChatsOf(userName), AgentRegistry.LatestChangedFirst, null, cancellationToken);
        return rows.Select(AgentRegistry.ToChat).ToArray();
    }

    /// <summary>The chat of an ID, or null when the user has no such chat.</summary>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps chats is missing.</exception>
    public async Task<AgentChat?> FindAsync(Guid id, string userName, CancellationToken cancellationToken = default)
    {
        await AgentRegistry.RequireAsync(sql, AgentRegistry.Chats, null, cancellationToken);
        if (!UserRules.IsName(userName))
        {
            return null;
        }

        var rows = await RegistryRow.ReadAllAsync(
            sql, AgentRegistry.Chats, AgentRegistry.ChatIs(id, userName), [], null, cancellationToken);
        return rows.Select(AgentRegistry.ToChat).FirstOrDefault();
    }

    /// <summary>The chat of an ID.</summary>
    /// <exception cref="InvalidOperationException">The user has no such chat.</exception>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps chats is missing.</exception>
    public async Task<AgentChat> GetAsync(Guid id, string userName, CancellationToken cancellationToken = default) =>
        await FindAsync(id, userName, cancellationToken)
        ?? throw new InvalidOperationException($"User '{userName}' has no chat '{id}'.");

    /// <summary>The messages of a chat, in the order they were added.</summary>
    /// <exception cref="InvalidOperationException">
    /// The user has no such chat, or a message of it was kept by a later version in a way this one cannot read.
    /// </exception>
    /// <exception cref="DatabaseNotSetUpException">A table that keeps chats is missing.</exception>
    public async Task<IReadOnlyList<AgentChatMessage>> GetMessagesAsync(
        Guid id, string userName, CancellationToken cancellationToken = default)
    {
        var chat = await GetAsync(id, userName, cancellationToken);
        await AgentRegistry.RequireAsync(sql, AgentRegistry.Messages, null, cancellationToken);
        var rows = await RegistryRow.ReadAllAsync(
            sql, AgentRegistry.Messages, AgentRegistry.MessagesOf(chat.Id), AgentRegistry.ByNumber, null, cancellationToken);
        return rows.Select(AgentRegistry.ToMessage).ToArray();
    }

    /// <summary>Starts a chat for a user, with no messages, and answers with it.</summary>
    /// <param name="userName">The user whose chat it is to be.</param>
    /// <param name="title">What the chat is called, or null for one that is called by how its first message begins.</param>
    /// <param name="model">The model that is to answer the chat, or null for one that the deployment's default model answers.</param>
    /// <param name="mode">The mode the chat starts in.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="ArgumentException">
    /// The title breaks a rule of <see cref="AgentChat.TitleAsTyped"/>, the model is not named
    /// as <see cref="AgentModelChoice.Check"/> asks, or the mode is none there is.
    /// </exception>
    /// <exception cref="InvalidOperationException">There is no user of that name.</exception>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps chats is missing.</exception>
    public async Task<AgentChat> StartAsync(
        string userName,
        string? title = null,
        AgentModelChoice? model = null,
        AgentChatMode mode = AgentChatMode.Manual,
        CancellationToken cancellationToken = default)
    {
        await AgentRegistry.RequireAsync(sql, AgentRegistry.Chats, null, cancellationToken);
        var user = await new UserController(sql).GetAsync(userName, cancellationToken: cancellationToken);
        model?.Check();
        CheckMode(mode);
        var now = _clock.GetUtcNow();
        var chat = new AgentChat(Guid.NewGuid(), user.Name, AgentChat.TitleAsTyped(title), now, now) { Mode = mode, Model = model };
        await sql.ExecuteAsync(AgentRegistry.Start(chat), By(user.Name), cancellationToken);
        return chat;
    }

    /// <summary>
    /// Gives a chat another title, and answers with the chat as it is then. A title that
    /// says nothing takes the title away.
    /// </summary>
    /// <exception cref="ArgumentException">The title breaks a rule of <see cref="AgentChat.TitleAsTyped"/>.</exception>
    /// <exception cref="InvalidOperationException">The user has no such chat.</exception>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps chats is missing.</exception>
    public async Task<AgentChat> RenameAsync(
        Guid id, string userName, string? title, CancellationToken cancellationToken = default)
    {
        var chat = await GetAsync(id, userName, cancellationToken);
        var renamed = chat with { Title = AgentChat.TitleAsTyped(title) };
        if (renamed.Title == chat.Title)
        {
            return chat;
        }

        renamed = renamed with { ChangedAt = _clock.GetUtcNow() };
        await sql.ExecuteAsync(AgentRegistry.Change(renamed), By(userName), cancellationToken);
        return renamed;
    }

    /// <summary>
    /// Sets a chat to a mode, and answers with the chat as it is then. The mode holds from
    /// that moment, also for an answer that is being written: its next change is proposed or
    /// made as the chat then says.
    /// </summary>
    /// <remarks>
    /// Whether the deployment allows auto mode, and whether this user may be given it, is for
    /// whoever calls this to say. What a chat is set to is kept either way, and
    /// <see cref="GetModeAsync"/> says what it comes to.
    /// </remarks>
    /// <exception cref="ArgumentException">The mode is none there is.</exception>
    /// <exception cref="InvalidOperationException">The user has no such chat.</exception>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps chats is missing.</exception>
    public async Task<AgentChat> SetModeAsync(
        Guid id, string userName, AgentChatMode mode, CancellationToken cancellationToken = default)
    {
        CheckMode(mode);
        var chat = await GetAsync(id, userName, cancellationToken);
        if (chat.Mode == mode)
        {
            return chat;
        }

        await sql.ExecuteAsync(AgentRegistry.SetMode(chat.Id, chat.UserName, mode), By(userName), cancellationToken);
        return chat with { Mode = mode };
    }

    /// <summary>
    /// The mode a chat is in for a change the agent makes now: auto where its user set it to
    /// that and the deployment allows auto mode, and manual everywhere else.
    /// </summary>
    /// <exception cref="InvalidOperationException">The user has no such chat.</exception>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps chats is missing.</exception>
    public async Task<AgentChatMode> GetModeAsync(Guid id, string userName, CancellationToken cancellationToken = default)
    {
        var chat = await GetAsync(id, userName, cancellationToken);
        if (chat.Mode != AgentChatMode.Auto)
        {
            return AgentChatMode.Manual;
        }

        try
        {
            return (await new AgentSettingsController(sql).GetAsync(cancellationToken: cancellationToken)).AllowsAuto
                ? AgentChatMode.Auto
                : AgentChatMode.Manual;
        }
        catch (DatabaseNotSetUpException)
        {
            // A deployment that keeps no settings of the agent allows nothing it did not say.
            return AgentChatMode.Manual;
        }
    }

    /// <summary>
    /// Says which model answers a chat from its next answer on, or with null that the
    /// deployment's default model does, and answers with the chat as it is then.
    /// </summary>
    /// <remarks>
    /// Whether the deployment allows the model is for whoever asks for an answer to say, at
    /// the time it is asked for: what is allowed can change while a chat names a model.
    /// </remarks>
    /// <exception cref="ArgumentException">The model is not named as <see cref="AgentModelChoice.Check"/> asks.</exception>
    /// <exception cref="InvalidOperationException">The user has no such chat.</exception>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps chats is missing.</exception>
    public async Task<AgentChat> SetModelAsync(
        Guid id, string userName, AgentModelChoice? model, CancellationToken cancellationToken = default)
    {
        model?.Check();
        var chat = await GetAsync(id, userName, cancellationToken);
        if (chat.Model == model)
        {
            return chat;
        }

        await sql.ExecuteAsync(AgentRegistry.SetModel(chat.Id, chat.UserName, model), By(userName), cancellationToken);
        return chat with { Model = model };
    }

    /// <summary>Takes a chat away, with its messages. What was said in it is gone.</summary>
    /// <exception cref="InvalidOperationException">The user has no such chat.</exception>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps chats is missing.</exception>
    public async Task RemoveAsync(Guid id, string userName, CancellationToken cancellationToken = default)
    {
        var chat = await GetAsync(id, userName, cancellationToken);
        await sql.ExecuteAsync(AgentRegistry.Remove(chat.Id, chat.UserName), By(userName), cancellationToken);
    }

    /// <summary>
    /// Adds a message to a chat as its next, and answers with it as the chat holds it. A chat
    /// that has no title when its user writes is called by how that message begins.
    /// </summary>
    /// <remarks>
    /// Whether the message follows from the ones before it, as the results of calls follow
    /// the answer that made them, is not looked at here: a chat is asked to be one a provider
    /// can answer when it is sent to one, as <see cref="AgentRequest.Check"/> does.
    /// </remarks>
    /// <param name="id">The chat.</param>
    /// <param name="userName">The user whose chat it is.</param>
    /// <param name="message">The message.</param>
    /// <param name="end">
    /// How the answer ended, for an answer of the agent. Left out, an answer that calls tools
    /// ended to call them, and any other said what it had to say.
    /// </param>
    /// <param name="explanation">Why the answer ended as it did, when something was said of it.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="ArgumentException">
    /// The message breaks a rule that <see cref="AgentMessage.Check"/> checks, other than
    /// having no parts where <see cref="AgentChatMessage"/> says an answer may; or how it
    /// ended is said of a message that is no answer, or does not go with what the answer holds.
    /// </exception>
    /// <exception cref="InvalidOperationException">The user has no such chat.</exception>
    /// <exception cref="DatabaseNotSetUpException">A table that keeps chats is missing.</exception>
    /// <exception cref="SqlBatchException">Another message was added to the chat since its last was read.</exception>
    public async Task<AgentChatMessage> AddAsync(
        Guid id,
        string userName,
        AgentMessage message,
        AgentAnswerEnd? end = null,
        string? explanation = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        end = CheckEnd(message, end, explanation);
        var chat = await GetAsync(id, userName, cancellationToken);
        await AgentRegistry.RequireAsync(sql, AgentRegistry.Messages, null, cancellationToken);
        var last = await sql.QueryAsync(AgentRegistry.LastNumberOf(chat.Id), cancellationToken: cancellationToken);
        var now = _clock.GetUtcNow();
        var added = new AgentChatMessage(last.Rows.Count == 0 ? 1 : (int)last.Rows[0][0]! + 1, message, now)
        {
            End = end,
            Explanation = string.IsNullOrWhiteSpace(explanation) ? null : explanation,
        };

        // The title is written only where the chat is given one here. A chat that has one keeps
        // whatever it has by now, which can be a name it was given since it was read above.
        var title = chat.Title is null && AgentChat.IsWritten(message) ? AgentChat.TitleFrom(message) : null;
        await sql.ExecuteAsync(
            new BatchCommand(
            [
                AgentRegistry.Add(chat.Id, added),
                title is null
                    ? AgentRegistry.Touch(chat.Id, chat.UserName, now)
                    : AgentRegistry.Change(chat with { Title = title, ChangedAt = now }),
            ]),
            By(userName),
            cancellationToken);
        return added;
    }

    /// <summary>
    /// Gives a chat a name in the place of the title it is called by, and answers with the
    /// chat as it is then. Answers with null, and changes nothing, where the chat is not
    /// called by that title any more, as one is whose user gave it another meanwhile. When
    /// the chat was last changed stays as it is: a name is no change its user made.
    /// </summary>
    /// <exception cref="ArgumentException">The name breaks a rule of <see cref="AgentChat.TitleAsTyped"/>, or says nothing.</exception>
    /// <exception cref="InvalidOperationException">The user has no such chat.</exception>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps chats is missing.</exception>
    internal async Task<AgentChat?> NameAsync(
        Guid id, string userName, string calledSoFar, string name, CancellationToken cancellationToken = default)
    {
        var title = AgentChat.TitleAsTyped(name) ?? throw new ArgumentException("A name of a chat says something.");
        var chat = await GetAsync(id, userName, cancellationToken);
        if (chat.Title != calledSoFar)
        {
            return null;
        }

        if (title == calledSoFar)
        {
            return chat;
        }

        // Whether the chat is still called as it was is asked again by the command itself, so
        // that a title its user gives it at this very moment is not written over.
        await sql.ExecuteAsync(AgentRegistry.Name(chat.Id, chat.UserName, calledSoFar, title), By(userName), cancellationToken);
        var named = await GetAsync(id, userName, cancellationToken);
        return named.Title == title ? named : null;
    }

    /// <summary>Checks a message together with how it is said to have ended, and answers with how it ended.</summary>
    private static AgentAnswerEnd? CheckEnd(AgentMessage message, AgentAnswerEnd? end, string? explanation)
    {
        if (message.Role != AgentMessageRole.Agent)
        {
            message.Check();
            return end is null && explanation is null
                ? null
                : throw new ArgumentException("Only an answer of the agent has an end, and something said of why.");
        }

        if (end is { } said && !Enum.IsDefined(said))
        {
            throw new ArgumentException($"'{said}' is not a way an answer can end.");
        }

        // An answer that did not end by itself can have been stopped before anything of it was written.
        if (message.Parts is { Count: 0 } && AgentChatMessage.MaySayNothing(end))
        {
            (message.Origin ?? throw new ArgumentException("An answer of the agent says which provider wrote it.")).Check();
        }
        else
        {
            message.Check();
        }

        var calls = message.ToolCalls.Any();
        end ??= calls ? AgentAnswerEnd.CallsTools : AgentAnswerEnd.Finished;
        if (calls != (end == AgentAnswerEnd.CallsTools))
        {
            throw new ArgumentException(
                calls
                    ? "An answer that calls tools ended to call them."
                    : "An answer that ended to call tools calls at least one.");
        }

        return end;
    }

    private static void CheckMode(AgentChatMode mode)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentException($"'{mode}' is not a mode a chat can be in. The modes are {string.Join(", ", Enum.GetNames<AgentChatMode>())}.");
        }
    }

    private static SqlContext By(string userName) => new() { User = userName };
}
