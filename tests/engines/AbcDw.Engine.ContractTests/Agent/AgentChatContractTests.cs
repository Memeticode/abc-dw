using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// The chats users have with the agent, as the database keeps them: whose each is, the
/// messages of each as they were said, what a chat is called, and what goes when a chat or
/// its user does. Each test has a database of its own, with two users in it.
/// </summary>
public abstract class AgentChatContractTests(SqlEngineFixture engine)
{
    private const string Ana = "ana";
    private const string Ben = "ben@example.com";

    private static readonly SqlObjectName Chats = new("agent_registry", "chat");
    private static readonly SqlObjectName Messages = new("agent_registry", "chat_message");

    private static readonly AgentMessageOrigin Claude = new(AgentProviderKind.Claude, "claude-opus-5-5");

    /// <summary>A clock that stands still until a test moves it.</summary>
    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

        public override DateTimeOffset GetUtcNow() => _now;

        public DateTimeOffset Advance()
        {
            _now += TimeSpan.FromMinutes(1);
            return _now;
        }
    }

    /// <summary>Runs a test over a database of its own that has been set up and has the two users, and disposes it afterwards.</summary>
    private async Task WithDatabaseAsync(Func<ISqlDbController, AgentChatController, Clock, Task> test)
    {
        var database = await engine.CreateSetUpDatabaseAsync();
        await using var disposal = database as IAsyncDisposable;
        var users = new UserController(database);
        await users.AddAsync(Ana, UserRole.Engineer);
        await users.AddAsync(Ben, UserRole.Consumer);
        var clock = new Clock();
        await test(database, new AgentChatController(database, clock), clock);
    }

    private static async Task<long> CountAsync(ISqlDbController database, SqlObjectName table) =>
        (await database.QueryAsync(new GetRowsQuery(table, 1, 0))).TotalRowCount;

    // Whose a chat is

    [Fact]
    public Task AUserHasTheChatsTheyStartedTheOneLastAddedToFirst() => WithDatabaseAsync(async (_, chats, clock) =>
    {
        Assert.Empty(await chats.ListAsync(Ana));

        var started = clock.GetUtcNow();
        var orders = await chats.StartAsync(Ana, "  Orders by month ");
        clock.Advance();
        var untitled = await chats.StartAsync(Ana);

        Assert.Equal(new AgentChat(orders.Id, Ana, "Orders by month", started, started), orders);
        Assert.Null(untitled.Title);
        Assert.NotEqual(orders.Id, untitled.Id);
        Assert.Equal([untitled, orders], await chats.ListAsync(Ana));
        Assert.Equal(orders, await chats.FindAsync(orders.Id, Ana));
        Assert.Equal(orders, await chats.GetAsync(orders.Id, Ana));
        Assert.Empty(await chats.GetMessagesAsync(orders.Id, Ana));

        // Adding to the older one puts it first.
        var added = clock.Advance();
        await chats.AddAsync(orders.Id, Ana, AgentMessage.OfUser("Which datasets hold orders?"));
        Assert.Equal([orders with { ChangedAt = added }, untitled], await chats.ListAsync(Ana));
    });

    [Fact]
    public Task AChatOfAnotherUserIsAChatThatIsNotThere() => WithDatabaseAsync(async (database, chats, _) =>
    {
        var hers = await chats.StartAsync(Ana, "Orders");
        await chats.AddAsync(hers.Id, Ana, AgentMessage.OfUser("Which datasets hold orders?"));
        var his = await chats.StartAsync(Ben);

        Assert.Equal([his], await chats.ListAsync(Ben));
        Assert.Null(await chats.FindAsync(hers.Id, Ben));

        // It is refused in the words a chat that never was is refused in.
        var refusal = $"User '{Ben}' has no chat '{hers.Id}'.";
        var never = Guid.NewGuid();
        Assert.Equal(
            $"User '{Ben}' has no chat '{never}'.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => chats.GetAsync(never, Ben))).Message);
        Assert.Equal(refusal, (await Assert.ThrowsAsync<InvalidOperationException>(() => chats.GetAsync(hers.Id, Ben))).Message);
        Assert.Equal(
            refusal, (await Assert.ThrowsAsync<InvalidOperationException>(() => chats.GetMessagesAsync(hers.Id, Ben))).Message);
        Assert.Equal(
            refusal,
            (await Assert.ThrowsAsync<InvalidOperationException>(
                () => chats.AddAsync(hers.Id, Ben, AgentMessage.OfUser("And mine?")))).Message);
        Assert.Equal(
            refusal, (await Assert.ThrowsAsync<InvalidOperationException>(() => chats.RenameAsync(hers.Id, Ben, "Mine"))).Message);
        Assert.Equal(refusal, (await Assert.ThrowsAsync<InvalidOperationException>(() => chats.RemoveAsync(hers.Id, Ben))).Message);

        // And is as it was.
        Assert.Equal("Orders", (await chats.GetAsync(hers.Id, Ana)).Title);
        Assert.Single(await chats.GetMessagesAsync(hers.Id, Ana));
        Assert.Equal(2, await CountAsync(database, Chats));
    });

    [Fact]
    public Task AChatIsStartedForAUserThereIsAndWhoIsNoUserHasNone() => WithDatabaseAsync(async (database, chats, _) =>
    {
        Assert.Equal(
            "There is no user named 'nobody'.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => chats.StartAsync("nobody"))).Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => chats.StartAsync("Not A Name"));
        await Assert.ThrowsAsync<ArgumentException>(() => chats.StartAsync(Ana, new string('t', AgentChat.MaxTitleLength + 1)));

        Assert.Empty(await chats.ListAsync("nobody"));
        Assert.Empty(await chats.ListAsync("Not A Name"));
        Assert.Null(await chats.FindAsync(Guid.NewGuid(), "Not A Name"));
        Assert.Equal(0, await CountAsync(database, Chats));
    });

    // The messages

    [Fact]
    public Task AChatKeepsItsMessagesInOrderEachAsItWasSaid() => WithDatabaseAsync(async (_, chats, clock) =>
    {
        var chat = await chats.StartAsync(Ana);
        var question = AgentMessage.OfUser("Welche Spalten hat « orders » ? 市場\nAnd how many rows?");
        var looks = new AgentMessage
        {
            Role = AgentMessageRole.Agent,
            Parts =
            [
                new AgentText("Let me look. "),
                new AgentToolCall("toolu_01", "read_columns", "{ \"dataset\":  \"orders\",\n \"note\": \"it's \\\"quoted\\\"\" }"),
                new AgentToolCall("toolu_02", "count_rows", "{}"),
            ],
            Origin = Claude with
            {
                // Longer than any column with a length holds, on either engine.
                Original = $$"""{"content":[{"type":"thinking","signature":"{{new string('s', 9000)}}"}]}""",
                InputTokens = 5_000_000_000,
                OutputTokens = 87,
            },
        };
        var found = new AgentMessage
        {
            Role = AgentMessageRole.Tool,
            Parts =
            [
                new AgentToolResult("toolu_01", "id, placed_at, total"),
                new AgentToolResult("toolu_02", "You may not count the rows of this dataset.", IsError: true),
            ],
        };
        var says = new AgentMessage
        {
            Role = AgentMessageRole.Agent,
            Parts = [new AgentText(new string('é', 12_000))],
            Origin = new AgentMessageOrigin(AgentProviderKind.Claude, "claude-sonnet-5-5"),
        };

        // An answer is kept with how it ended, which nobody need say of one that ended by itself:
        // one that calls tools ended to call them, and any other said what it had to say.
        var times = new List<DateTimeOffset>();
        var ends = new AgentAnswerEnd?[] { null, AgentAnswerEnd.CallsTools, null, AgentAnswerEnd.Finished };
        foreach (var message in new[] { question, looks, found, says })
        {
            times.Add(clock.Advance());
            var added = await chats.AddAsync(chat.Id, Ana, message);
            Assert.Equal(new AgentChatMessage(times.Count, message, times[^1]) { End = ends[times.Count - 1] }, added);
        }

        var kept = await chats.GetMessagesAsync(chat.Id, Ana);
        Assert.Equal(
            [
                new AgentChatMessage(1, question, times[0]),
                new AgentChatMessage(2, looks, times[1]) { End = AgentAnswerEnd.CallsTools },
                new AgentChatMessage(3, found, times[2]),
                new AgentChatMessage(4, says, times[3]) { End = AgentAnswerEnd.Finished },
            ],
            kept);
        Assert.Equal(times[3], (await chats.GetAsync(chat.Id, Ana)).ChangedAt);
        Assert.Equal(chat.CreatedAt, (await chats.GetAsync(chat.Id, Ana)).CreatedAt);
    });

    [Fact]
    public Task AnAnswerIsKeptWithHowItEndedAndOneThatDidNotEndByItselfMaySayNothing() => WithDatabaseAsync(async (database, chats, clock) =>
    {
        var chat = await chats.StartAsync(Ana);
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("Which datasets hold orders?"));
        var nothing = new AgentMessage { Role = AgentMessageRole.Agent, Parts = [], Origin = Claude };
        var some = nothing with { Parts = [new AgentText("Orders are")] };
        var why = $"Anthropic could not answer at the moment: {new string('x', 9000)}";

        var at = clock.Advance();
        var failed = await chats.AddAsync(chat.Id, Ana, nothing, AgentAnswerEnd.Failed, why);
        var stopped = await chats.AddAsync(chat.Id, Ana, some, AgentAnswerEnd.Stopped, "  ");
        var declined = await chats.AddAsync(chat.Id, Ana, nothing, AgentAnswerEnd.Declined);
        var cutOff = await chats.AddAsync(chat.Id, Ana, some, AgentAnswerEnd.CutOff);

        Assert.Equal(new AgentChatMessage(2, nothing, at) { End = AgentAnswerEnd.Failed, Explanation = why }, failed);
        Assert.Equal(new AgentChatMessage(3, some, at) { End = AgentAnswerEnd.Stopped }, stopped);
        Assert.Equal([failed, stopped, declined, cutOff], (await chats.GetMessagesAsync(chat.Id, Ana)).Skip(1));

        // An answer that came to an end of its own says something, how a message ended is said of answers alone,
        // and an answer ended to call tools exactly when it calls some.
        var calls = some with { Parts = [new AgentToolCall("toolu_01", "count_rows", "{}")] };
        foreach (var refused in new Func<Task>[]
                 {
                     () => chats.AddAsync(chat.Id, Ana, nothing),
                     () => chats.AddAsync(chat.Id, Ana, nothing, AgentAnswerEnd.Finished),
                     () => chats.AddAsync(chat.Id, Ana, nothing, AgentAnswerEnd.CutOff),
                     () => chats.AddAsync(chat.Id, Ana, nothing with { Origin = null }, AgentAnswerEnd.Failed),
                     () => chats.AddAsync(chat.Id, Ana, some, (AgentAnswerEnd)99),
                     () => chats.AddAsync(chat.Id, Ana, some, AgentAnswerEnd.CallsTools),
                     () => chats.AddAsync(chat.Id, Ana, calls, AgentAnswerEnd.Finished),
                     () => chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("And lines?"), AgentAnswerEnd.Finished),
                     () => chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("And lines?"), explanation: "Because."),
                 })
        {
            await Assert.ThrowsAsync<ArgumentException>(refused);
        }

        Assert.Equal(5, await CountAsync(database, Messages));

        // A way of ending that a later version kept is told, not read as another.
        await database.ExecuteAsync(new UpdateRowsCommand(Messages, [new(new SqlColumnName("ended"), "Paused")])
        {
            Filters = [new(new SqlColumnName("number"), SqlFilterOperator.Equal, 5)],
        });
        Assert.Equal(
            "Message 5 of the chat ended as 'Paused', which this version does not know.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => chats.GetMessagesAsync(chat.Id, Ana))).Message);
    });

    [Fact]
    public Task AProposalAndWhatItsUserDecidedOfItAreKeptAsTheyWere() => WithDatabaseAsync(async (database, chats, clock) =>
    {
        var chat = await chats.StartAsync(Ana);
        var call = new AgentToolCall("toolu_01", "use_tool", """{"tool":"reference_add_rows","input":{"id":"countries"}}""");
        var proposed = new AgentToolResult("toolu_01", """{"proposed":true}""") { IsProposal = true };
        var made = new AgentProposalOutcome("toolu_01", "reference_add_rows", AgentProposalDecision.Confirmed, """{"rows":1}""");
        var refused = made with { Content = $"The key is there. {new string('x', 9000)}", IsError = true };
        var dismissed = new AgentProposalOutcome("toolu_02", "reference_drop", AgentProposalDecision.Dismissed);
        AgentMessage[] said =
        [
            new() { Role = AgentMessageRole.Agent, Parts = [call], Origin = Claude },
            new() { Role = AgentMessageRole.Tool, Parts = [proposed] },
            new() { Role = AgentMessageRole.User, Parts = [made] },
            new() { Role = AgentMessageRole.User, Parts = [refused, dismissed] },
        ];
        foreach (var message in said)
        {
            await chats.AddAsync(chat.Id, Ana, message);
        }

        var kept = await chats.GetMessagesAsync(chat.Id, Ana);
        Assert.Equal(said, kept.Select(message => message.Message));
        Assert.True(Assert.IsType<AgentToolResult>(kept[1].Message.Parts[0]).IsProposal);
        Assert.Equal([refused, dismissed], kept[3].Message.Parts);
        Assert.True(kept[2].Message.IsDecision);

        // A chat is not called by what was decided in it: that is nothing its user wrote.
        Assert.Null((await chats.GetAsync(chat.Id, Ana)).Title);
        clock.Advance();
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("Add Finland as well."));
        Assert.Equal("Add Finland as well.", (await chats.GetAsync(chat.Id, Ana)).Title);

        // A decision that a later version kept is told, not read as another.
        await database.ExecuteAsync(new UpdateRowsCommand(
            Messages, [new(new SqlColumnName("parts"), """[{"kind":"proposal_outcome","id":"toolu_01","tool":"reference_add_rows","decision":"Postponed"}]""")])
        {
            Filters = [new(new SqlColumnName("number"), SqlFilterOperator.Equal, 3)],
        });
        Assert.Equal(
            "Message 3 of the chat holds a decision 'Postponed', which this version does not know.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => chats.GetMessagesAsync(chat.Id, Ana))).Message);
    });

    [Fact]
    public Task AMessageThatBreaksARuleIsNotAdded() => WithDatabaseAsync(async (database, chats, _) =>
    {
        var chat = await chats.StartAsync(Ana);

        var refusal = await Assert.ThrowsAsync<ArgumentException>(
            () => chats.AddAsync(chat.Id, Ana, new AgentMessage { Role = AgentMessageRole.Agent, Parts = [new AgentText("Three.")] }));

        Assert.Equal("An answer of the agent says which provider wrote it.", refusal.Message);
        await Assert.ThrowsAsync<ArgumentException>(() => chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser(" ")));
        Assert.Equal(0, await CountAsync(database, Messages));
        Assert.Equal(chat, await chats.GetAsync(chat.Id, Ana));
    });

    [Fact]
    public Task AMessageCannotBeTheSameNumberOfItsChatAsAnother() => WithDatabaseAsync(async (database, chats, _) =>
    {
        var chat = await chats.StartAsync(Ana);
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("Which datasets hold orders?"));

        // As a message would be that was numbered while another was being added.
        await Assert.ThrowsAnyAsync<Exception>(() => database.ExecuteAsync(new InsertRowsCommand(
            Messages,
            [new("chat_id"), new("number"), new("role"), new("parts"), new("added_at")],
            [[chat.Id, 1, "User", """[{"kind":"text","text":"And lines?"}]""", DateTimeOffset.UtcNow]])));

        Assert.Equal("Which datasets hold orders?", Assert.Single(await chats.GetMessagesAsync(chat.Id, Ana)).Message.Text);
    });

    [Fact]
    public Task AMessageThatALaterVersionKeptInAWayThisOneCannotReadIsToldAndNotLeftOut() => WithDatabaseAsync(async (database, chats, _) =>
    {
        var chat = await chats.StartAsync(Ana);
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("What is on this picture?"));
        await database.ExecuteAsync(new InsertRowsCommand(
            Messages,
            [new("chat_id"), new("number"), new("role"), new("parts"), new("added_at")],
            [[chat.Id, 2, "User", """[{"kind":"image","id":"img_1"}]""", DateTimeOffset.UtcNow]]));

        var unreadable = await Assert.ThrowsAsync<InvalidOperationException>(() => chats.GetMessagesAsync(chat.Id, Ana));

        Assert.Equal("Message 2 of the chat holds a part of the kind 'image', which this version does not know.", unreadable.Message);

        // The chat is still there, and can be taken away.
        Assert.Equal(chat.Id, Assert.Single(await chats.ListAsync(Ana)).Id);
        await chats.RemoveAsync(chat.Id, Ana);
    });

    // What a chat is called

    [Fact]
    public Task AChatWithoutATitleIsCalledByHowItsUsersMessageBegins() => WithDatabaseAsync(async (_, chats, _) =>
    {
        var chat = await chats.StartAsync(Ana);
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("\n  Which   datasets\thold orders?  \nI mean those of the ERP."));
        Assert.Equal("Which datasets hold orders?", (await chats.GetAsync(chat.Id, Ana)).Title);

        // What is said after that leaves it as it is.
        await chats.AddAsync(
            chat.Id, Ana, new AgentMessage { Role = AgentMessageRole.Agent, Parts = [new AgentText("Three of them.")], Origin = Claude });
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("And lines?"));
        Assert.Equal("Which datasets hold orders?", (await chats.GetAsync(chat.Id, Ana)).Title);

        // A long beginning is cut to a title, and a character of two places is not cut in half.
        var longer = await chats.StartAsync(Ana);
        await chats.AddAsync(longer.Id, Ana, AgentMessage.OfUser(new string('a', 98) + "😀 and more"));
        Assert.Equal(new string('a', 98) + "…", (await chats.GetAsync(longer.Id, Ana)).Title);

        // A chat that was given a title keeps it.
        var titled = await chats.StartAsync(Ana, "Orders");
        await chats.AddAsync(titled.Id, Ana, AgentMessage.OfUser("Which datasets hold orders?"));
        Assert.Equal("Orders", (await chats.GetAsync(titled.Id, Ana)).Title);
    });

    [Fact]
    public Task AChatIsGivenAnotherTitleOrNone() => WithDatabaseAsync(async (_, chats, clock) =>
    {
        var chat = await chats.StartAsync(Ana, "Orders");
        var renamedAt = clock.Advance();

        var renamed = await chats.RenameAsync(chat.Id, Ana, " Données – Märkte 市場 ");

        Assert.Equal(chat with { Title = "Données – Märkte 市場", ChangedAt = renamedAt }, renamed);
        Assert.Equal(renamed, await chats.GetAsync(chat.Id, Ana));

        // The title it has already is no change.
        clock.Advance();
        Assert.Equal(renamed, await chats.RenameAsync(chat.Id, Ana, "Données – Märkte 市場"));
        Assert.Equal(renamed, await chats.GetAsync(chat.Id, Ana));

        await Assert.ThrowsAsync<ArgumentException>(() => chats.RenameAsync(chat.Id, Ana, "Orders\nby month"));
        Assert.Equal(renamed, await chats.GetAsync(chat.Id, Ana));

        // One that says nothing takes the title away, and the user's next message gives it one.
        Assert.Null((await chats.RenameAsync(chat.Id, Ana, "  ")).Title);
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("Lines of an order"));
        Assert.Equal("Lines of an order", (await chats.GetAsync(chat.Id, Ana)).Title);
    });

    // What goes with what

    [Fact]
    public Task AChatThatIsTakenAwayTakesItsMessagesAndNoOtherChat() => WithDatabaseAsync(async (database, chats, _) =>
    {
        var one = await chats.StartAsync(Ana);
        var other = await chats.StartAsync(Ana);
        await chats.AddAsync(one.Id, Ana, AgentMessage.OfUser("Which datasets hold orders?"));
        await chats.AddAsync(one.Id, Ana, AgentMessage.OfUser("And lines?"));
        await chats.AddAsync(other.Id, Ana, AgentMessage.OfUser("What is a reference?"));

        await chats.RemoveAsync(one.Id, Ana);

        Assert.Equal([other.Id], (await chats.ListAsync(Ana)).Select(chat => chat.Id));
        Assert.Equal(1, await CountAsync(database, Messages));
        Assert.Single(await chats.GetMessagesAsync(other.Id, Ana));
        await Assert.ThrowsAsync<InvalidOperationException>(() => chats.RemoveAsync(one.Id, Ana));
    });

    [Fact]
    public Task AUserWhoIsTakenAwayTakesTheirChatsAlongAndASecondOfTheirNameStartsWithNone() => WithDatabaseAsync(async (database, chats, _) =>
    {
        var users = new UserController(database);
        var hers = await chats.StartAsync(Ana);
        await chats.AddAsync(hers.Id, Ana, AgentMessage.OfUser("Which datasets hold orders?"));
        foreach (var title in new[] { "One", "Two" })
        {
            var his = await chats.StartAsync(Ben, title);
            await chats.AddAsync(his.Id, Ben, AgentMessage.OfUser("What do the rows of customers say?"));
        }

        // The step is said before it is taken.
        var plan = await users.PlanRemoveAsync(Ben);
        Assert.Contains(
            "Delete the rows filtered on user_name of table agent_registry.chat",
            plan.Commands.Select(SqlCommandDescriptions.Describe));
        Assert.Equal(3, await CountAsync(database, Chats));

        await users.RemoveAsync(Ben);

        Assert.Equal(1, await CountAsync(database, Chats));
        Assert.Equal(1, await CountAsync(database, Messages));
        Assert.Single(await chats.GetMessagesAsync(hers.Id, Ana));

        await users.AddAsync(Ben, UserRole.Consumer);
        Assert.Empty(await chats.ListAsync(Ben));
    });

    [Fact]
    public async Task AUserIsTakenAwayFromADatabaseThatKeepsNoChats()
    {
        var database = await engine.CreateEmptyDatabaseAsync();
        await using var disposal = database as IAsyncDisposable;
        await new AbcDwDatabase(
            database,
            AbcDwDatabase.OwnSchemas,
            AbcDwDatabase.OwnTables.Where(table => table.Name.Schema != "agent_registry").ToArray())
            .SetUpAsync();
        var users = new UserController(database);
        await users.AddAsync(Ana, UserRole.Administrator);
        await users.AddAsync(Ben, UserRole.Consumer);

        await users.RemoveAsync(Ben);

        Assert.Equal([Ana], (await users.ListAsync()).Select(user => user.Name));

        // And says so where chats are asked for.
        var chats = new AgentChatController(database);
        var missing = await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => chats.ListAsync(Ana));
        Assert.Contains("agent_registry.chat", missing.Message);
        await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => chats.StartAsync(Ana));
    }

    // The mode of a chat, and the model that answers it

    [Fact]
    public Task AChatStartsInManualModeAnsweredByTheDefaultModelUnlessItIsStartedOtherwise() => WithDatabaseAsync(async (_, chats, _) =>
    {
        var usual = await chats.StartAsync(Ana);
        Assert.Equal(AgentChatMode.Manual, usual.Mode);
        Assert.Null(usual.Model);

        var sonnet = new AgentModelChoice(AgentProviderKind.Claude, "claude-sonnet-5-6");
        var chosen = await chats.StartAsync(Ana, "Orders", sonnet, AgentChatMode.Auto);
        Assert.Equal((AgentChatMode.Auto, sonnet), (chosen.Mode, chosen.Model));
        Assert.Equal(chosen, await chats.GetAsync(chosen.Id, Ana));
        Assert.Equal(usual, await chats.GetAsync(usual.Id, Ana));

        await Assert.ThrowsAsync<ArgumentException>(
            () => chats.StartAsync(Ana, model: new AgentModelChoice(AgentProviderKind.Claude, "a model")));
        await Assert.ThrowsAsync<ArgumentException>(() => chats.StartAsync(Ana, mode: (AgentChatMode)7));
        Assert.Equal(2, (await chats.ListAsync(Ana)).Count);
    });

    [Fact]
    public Task TheModeAndTheModelOfAChatAreSetByItsUserAndNothingElseOfItChanges() => WithDatabaseAsync(async (_, chats, clock) =>
    {
        var chat = await chats.StartAsync(Ana, "Orders");
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("Which datasets hold orders?"));
        var before = await chats.GetAsync(chat.Id, Ana);
        clock.Advance();

        var auto = await chats.SetModeAsync(chat.Id, Ana, AgentChatMode.Auto);
        Assert.Equal(before with { Mode = AgentChatMode.Auto }, auto);
        Assert.Equal(auto, await chats.GetAsync(chat.Id, Ana));

        var other = new AgentModelChoice(AgentProviderKind.OpenAI, "gpt-6.3-astra");
        var asked = await chats.SetModelAsync(chat.Id, Ana, other);
        Assert.Equal(auto with { Model = other }, asked);
        Assert.Equal(asked, await chats.GetAsync(chat.Id, Ana));

        // Back to the default model and to manual. Neither is a message, and neither moves the chat among the others.
        await chats.SetModelAsync(chat.Id, Ana, null);
        await chats.SetModeAsync(chat.Id, Ana, AgentChatMode.Manual);
        Assert.Equal(before, await chats.GetAsync(chat.Id, Ana));
        Assert.Single(await chats.GetMessagesAsync(chat.Id, Ana));

        // A chat is its user's: nobody else sets anything of it, and it is set to nothing there is none of.
        await Assert.ThrowsAsync<InvalidOperationException>(() => chats.SetModeAsync(chat.Id, Ben, AgentChatMode.Auto));
        await Assert.ThrowsAsync<InvalidOperationException>(() => chats.SetModelAsync(chat.Id, Ben, other));
        await Assert.ThrowsAsync<ArgumentException>(() => chats.SetModeAsync(chat.Id, Ana, (AgentChatMode)7));
        await Assert.ThrowsAsync<ArgumentException>(
            () => chats.SetModelAsync(chat.Id, Ana, new AgentModelChoice(AgentProviderKind.Claude, "")));
        Assert.Equal(before, await chats.GetAsync(chat.Id, Ana));
    });

    [Fact]
    public Task AChatThatIsSetToAutoIsInAutoModeOnlyWhileTheDeploymentAllowsIt() => WithDatabaseAsync(async (database, chats, _) =>
    {
        var settings = new AgentSettingsController(database);
        var chat = await chats.StartAsync(Ana);
        Assert.Equal(AgentChatMode.Manual, await chats.GetModeAsync(chat.Id, Ana));

        // Set to auto in a deployment that does not allow it, the chat is in manual mode all the same.
        await chats.SetModeAsync(chat.Id, Ana, AgentChatMode.Auto);
        Assert.Equal(AgentChatMode.Manual, await chats.GetModeAsync(chat.Id, Ana));

        await settings.SetAsync(new AgentSettings { AllowsAuto = true });
        Assert.Equal(AgentChatMode.Auto, await chats.GetModeAsync(chat.Id, Ana));

        // No longer allowed, it is manual again, and still set to auto for when it is.
        await settings.SetAsync(AgentSettings.None);
        Assert.Equal(AgentChatMode.Manual, await chats.GetModeAsync(chat.Id, Ana));
        Assert.Equal(AgentChatMode.Auto, (await chats.GetAsync(chat.Id, Ana)).Mode);
        await Assert.ThrowsAsync<InvalidOperationException>(() => chats.GetModeAsync(chat.Id, Ben));
    });

    [Fact]
    public Task AChatIsKeptWithItsModeItsModelAndWhatTheAgentWasToldAndMadeInIt() => WithDatabaseAsync(async (database, chats, _) =>
    {
        var chat = await chats.StartAsync(
            Ana, model: new AgentModelChoice(AgentProviderKind.OpenAI, "gpt-6.3-astra"), mode: AgentChatMode.Auto);

        var kept = await database.QueryAsync(new GetRowsQuery(Chats, 10));
        Assert.Equal(
            ["id", "user_name", "title", "created_at", "changed_at", "mode", "provider", "model"],
            kept.Columns.Select(column => column.Name.Name));
        Assert.Equal(["Auto", "OpenAI", "gpt-6.3-astra"], Assert.Single(kept.Rows).Skip(5));

        await chats.SetModelAsync(chat.Id, Ana, null);
        await chats.SetModeAsync(chat.Id, Ana, AgentChatMode.Manual);
        Assert.Equal(["Manual", null, null], Assert.Single((await database.QueryAsync(new GetRowsQuery(Chats, 10))).Rows).Skip(5));

        // What the agent is told of the mode is a message of the chat, and gives the chat no title.
        var told = await chats.AddAsync(chat.Id, Ana, AgentMessage.OfMode(AgentChatMode.Auto));
        Assert.Null((await chats.GetAsync(chat.Id, Ana)).Title);

        // A change the agent made is kept as one, apart from a call that read and one that was proposed.
        var made = new AgentMessage
        {
            Role = AgentMessageRole.Tool,
            Parts =
            [
                new AgentToolResult("c1", """{"made":true}""") { IsChange = true },
                new AgentToolResult("c2", """{"proposed":true}""") { IsProposal = true },
                new AgentToolResult("c3", "{}"),
            ],
        };
        await chats.AddAsync(chat.Id, Ana, made);

        var messages = await chats.GetMessagesAsync(chat.Id, Ana);
        Assert.Equal([AgentMessage.OfMode(AgentChatMode.Auto), made], messages.Select(message => message.Message));
        Assert.True(messages[0].Message.IsModeChange);
        Assert.Equal(told.Number, messages[0].Number);
        Assert.Equal(
            [(true, false), (false, true), (false, false)],
            messages[1].Message.Parts.OfType<AgentToolResult>().Select(result => (result.IsChange, result.IsProposal)));
    });

    [Fact]
    public Task WhatAUserWroteIsKeptWithThePageTheyHadOpen() => WithDatabaseAsync(async (_, chats, _) =>
    {
        var chat = await chats.StartAsync(Ana);
        var page = new AgentOpenPage("/data-sources/sources/crm/relations/dbo/Order%20Lines?tab=rows", "dbo.Order Lines · Rows · crm · Data Sources");
        var there = await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("Why is this table empty?", page));
        var nowhere = await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("And this one?"));

        // The chat is called by what was written, and not by where.
        Assert.Equal("Why is this table empty?", (await chats.GetAsync(chat.Id, Ana)).Title);

        var messages = await chats.GetMessagesAsync(chat.Id, Ana);
        Assert.Equal([there.Message, nowhere.Message], messages.Select(message => message.Message));
        Assert.Equal(page, messages[0].Message.Page);
        Assert.Equal("Why is this table empty?", messages[0].Message.Text);
        Assert.Null(messages[1].Message.Page);

        // A page that is no address of the application is not kept, and neither is what was written with it.
        await Assert.ThrowsAsync<ArgumentException>(
            () => chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("And here?", new AgentOpenPage("elsewhere", "Elsewhere"))));
        Assert.Equal(2, (await chats.GetMessagesAsync(chat.Id, Ana)).Count);
    });
}
