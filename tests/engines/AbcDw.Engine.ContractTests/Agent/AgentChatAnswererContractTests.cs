using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Having a chat answered: what a provider is asked with, and what is kept of its answer,
/// whole or as far as it got. What answers is a script, so nobody is asked. Each test has a
/// database of its own, with two users in it.
/// </summary>
public abstract class AgentChatAnswererContractTests(SqlEngineFixture engine)
{
    private const string Ana = "ana";
    private const string Ben = "ben@example.com";
    private const string Model = "claude-opus-5-5";

    private static readonly SqlSecret Key = new("sk-ant-not-for-showing");

    /// <summary>Runs a test over a database of its own that has been set up and has the two users, and disposes it afterwards.</summary>
    private async Task WithDatabaseAsync(Func<ISqlDbController, AgentChatController, ScriptedAgentProvider, Task> test)
    {
        var database = await engine.CreateSetUpDatabaseAsync();
        await using var disposal = database as IAsyncDisposable;
        var users = new UserController(database);
        await users.AddAsync(Ana, UserRole.Engineer);
        await users.AddAsync(Ben, UserRole.Consumer);
        await test(database, new AgentChatController(database), new ScriptedAgentProvider(AgentProviderKind.Claude));
    }

    private static Task<AgentChatMessage> AnswerAsync(
        ISqlDbController database,
        ScriptedAgentProvider script,
        Guid chat,
        string user = Ana,
        Action<string>? told = null,
        CancellationToken stop = default,
        AgentChatTools? tools = null,
        List<AgentChatMessage>? kept = null,
        int maxRounds = AgentSettings.UsualMaxRounds) =>
        new AgentChatAnswerer(database).AnswerAsync(chat, user, script, Model, Key, tools, new Follower(told, kept), stop, maxRounds);

    /// <summary>Follows an answer for a test: what was told, and which messages were kept, in order.</summary>
    private sealed class Follower(Action<string>? told, List<AgentChatMessage>? kept) : IAgentAnswerFollower
    {
        public void Told(string piece) => told?.Invoke(piece);

        public void Kept(AgentChatMessage message) => kept?.Add(message);
    }

    /// <summary>
    /// Three tools in one area: one a consumer may use, one that takes an engineer, and one
    /// that waits until it is stopped. What they are asked with is kept.
    /// </summary>
    private sealed class Tools : IAgentToolRunner
    {
        public static readonly AgentToolCatalog Catalog = new(
            [new AgentToolArea("reference_data", "Reference data: small tables that people edit by hand.")],
            [
                new AgentToolEntry
                {
                    Name = "reference_rows",
                    Area = "reference_data",
                    Summary = "Reads rows of a reference.",
                    InputSchema = """{"type":"object","properties":{"id":{"type":"string"},"limit":{"type":"integer"}},"required":["id"],"additionalProperties":false}""",
                    Role = UserRole.Consumer,
                },
                new AgentToolEntry
                {
                    Name = "reference_drop",
                    Area = "reference_data",
                    Summary = "Drops a reference.",
                    InputSchema = """{"type":"object","properties":{"id":{"type":"string"}},"required":["id"],"additionalProperties":false}""",
                    Role = UserRole.Engineer,
                    Changes = true,
                },
                new AgentToolEntry
                {
                    Name = "reference_wait",
                    Area = "reference_data",
                    Summary = "Waits.",
                    InputSchema = """{"type":"object","properties":{},"additionalProperties":false}""",
                    Role = UserRole.Consumer,
                },
            ]);

        public List<(string Tool, string Input)> Asked { get; } = [];

        public TaskCompletionSource Waiting { get; } = new();

        public AgentChatTools AsTools() => new(Catalog, this);

        public async Task<AgentToolOutcome> RunAsync(AgentToolEntry tool, string input, string? why, CancellationToken cancellationToken = default)
        {
            Asked.Add((tool.Name, input));
            if (tool.Name == "reference_wait")
            {
                Waiting.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            // A tool that changes something is not run: its use is answered as a proposal.
            if (tool.Changes)
            {
                return new AgentToolOutcome("""{"proposed":true}""") { IsProposal = true };
            }

            return input.Contains("no_such")
                ? new AgentToolOutcome("Reference 'no_such' does not exist.", IsError: true)
                : new AgentToolOutcome("""{"rows":[["NO","Norway"]],"totalRowCount":1}""");
        }
    }

    private static AgentToolCall Use(string id, string tool, string input) =>
        new(id, AgentToolCatalog.UseTool, $$"""{"tool":"{{tool}}","input":{{input}}}""");

    /// <summary>What a request sent of a chat, with the calls and the results in it: who said each message, and what it holds.</summary>
    private static string[] SentInFull(AgentRequest request) => request.Messages
        .Select(message => $"{message.Role}: " + string.Join(" | ", message.Parts.Select(part => part switch
        {
            AgentText text => text.Text,
            AgentToolCall call => $"call {call.Id} {call.Tool} {call.Input}",
            AgentToolResult result => $"result {result.CallId}{(result.IsError ? " error" : "")} {result.Content}",
            _ => "?",
        })))
        .ToArray();

    /// <summary>What a request sent of a chat: who said each message, and its text.</summary>
    private static (AgentMessageRole Role, string Text)[] Sent(AgentRequest request) =>
        request.Messages.Select(message => (message.Role, message.Text)).ToArray();

    [Fact]
    public Task AnAnswerIsAskedForWithTheChatSoFarToldAsItComesAndKeptAsTheProviderGaveIt() => WithDatabaseAsync(async (database, chats, script) =>
    {
        script.Says("Orders are kept in two datasets.").Says("About a thousand a day.").Says("Ask an engineer.");
        var chat = await chats.StartAsync(Ana);
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("Which datasets hold orders?"));
        var told = new List<string>();

        var first = await AnswerAsync(database, script, chat.Id, told: told.Add);

        // The answer is the chat's next message, as the provider gave it, and was told piece by piece on the way.
        Assert.Equal(2, first.Number);
        Assert.Equal(AgentMessageRole.Agent, first.Message.Role);
        Assert.Equal("Orders are kept in two datasets.", first.Message.Text);
        Assert.Equal(new AgentMessageOrigin(AgentProviderKind.Claude, Model), first.Message.Origin);
        Assert.Equal(AgentAnswerEnd.Finished, first.End);
        Assert.Null(first.Explanation);
        Assert.True(told.Count > 1);
        Assert.Equal("Orders are kept in two datasets.", string.Concat(told));
        var kept = await chats.GetMessagesAsync(chat.Id, Ana);
        Assert.Equal((2, first.Message, AgentAnswerEnd.Finished), (kept[^1].Number, kept[^1].Message, kept[^1].End));
        Assert.False(AgentChatAnswerer.AwaitsAnswer(kept));

        // The provider was asked with the model and the key it was given, no tools, and what the agent is told
        // of its user: their role, and nothing else of who they are.
        var asked = Assert.Single(script.Requests);
        Assert.Equal(Model, asked.Model);
        Assert.Equal(Key.Reveal(), asked.Key.Reveal());
        Assert.Empty(asked.Tools);
        Assert.Equal(AgentInstructions.For(UserRole.Engineer, database.EngineName), asked.Instructions);
        Assert.Contains("You have no tools yet.", asked.Instructions);
        Assert.Contains("with the role Engineer", asked.Instructions);
        Assert.Contains($"runs on {database.EngineName}", asked.Instructions);
        Assert.DoesNotContain(Ana, asked.Instructions);
        Assert.Equal([(AgentMessageRole.User, "Which datasets hold orders?")], Sent(asked));

        // What is asked next is asked with everything before it.
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("How many are added a day?"));
        var second = await AnswerAsync(database, script, chat.Id);
        Assert.Equal(4, second.Number);
        Assert.Equal(
            [
                (AgentMessageRole.User, "Which datasets hold orders?"),
                (AgentMessageRole.Agent, "Orders are kept in two datasets."),
                (AgentMessageRole.User, "How many are added a day?"),
            ],
            Sent(script.Requests[1]));

        // Someone of another role is told of that role.
        var his = await chats.StartAsync(Ben);
        await chats.AddAsync(his.Id, Ben, AgentMessage.OfUser("Can I add a dataset?"));
        await AnswerAsync(database, script, his.Id, Ben);
        Assert.Equal(AgentInstructions.For(UserRole.Consumer, database.EngineName), script.Requests[2].Instructions);
        Assert.Equal([(AgentMessageRole.User, "Can I add a dataset?")], Sent(script.Requests[2]));
    });

    [Fact]
    public Task AnAnswerThatIsStoppedIsKeptAsFarAsItGotAndStandsUnlessItIsAskedForAgain() => WithDatabaseAsync(async (database, chats, script) =>
    {
        var never = new TaskCompletionSource();
        script
            .Waits("Counting the", never.Task, " rows.")
            .Says("There are 48,213.")
            .Says("Yes, since March.")
            .Waits("It", never.Task, " never ends.")
            .Says("Briefly: no.");
        var chat = await chats.StartAsync(Ana);
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("How many orders are there?"));

        async Task<AgentChatMessage> AnswerUntilToldAsync(string text)
        {
            using var stop = new CancellationTokenSource();
            var written = "";
            var reached = new TaskCompletionSource();
            var answering = AnswerAsync(
                database,
                script,
                chat.Id,
                told: piece =>
                {
                    written += piece;
                    if (written == text)
                    {
                        reached.TrySetResult();
                    }
                },
                stop: stop.Token);
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            await stop.CancelAsync();
            return await answering;
        }

        // Stopped, nothing is thrown: what there was of the answer is in the chat, with that it was stopped.
        var stopped = await AnswerUntilToldAsync("Counting the");
        Assert.Equal(2, stopped.Number);
        Assert.Equal("Counting the", stopped.Message.Text);
        Assert.Equal(AgentAnswerEnd.Stopped, stopped.End);
        Assert.Null(stopped.Explanation);
        Assert.Null(stopped.Message.Origin!.Original);
        Assert.True(AgentChatAnswerer.AwaitsAnswer(await chats.GetMessagesAsync(chat.Id, Ana)));

        // Asked for again, the provider is not sent the answer that is being asked for again.
        var again = await AnswerAsync(database, script, chat.Id);
        Assert.Equal(3, again.Number);
        Assert.Equal(AgentAnswerEnd.Finished, again.End);
        Assert.Equal([(AgentMessageRole.User, "How many orders are there?")], Sent(script.Requests[1]));

        // Nor later: of the two answers to one question, the one that came of asking again is what the agent said.
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("Does that include returns?"));
        await AnswerAsync(database, script, chat.Id);
        Assert.Equal(
            [
                (AgentMessageRole.User, "How many orders are there?"),
                (AgentMessageRole.Agent, "There are 48,213."),
                (AgentMessageRole.User, "Does that include returns?"),
            ],
            Sent(script.Requests[2]));

        // An answer that was stopped and then written past, not asked for again, is what the agent said as far as it got.
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("And is that growing?"));
        Assert.Equal(AgentAnswerEnd.Stopped, (await AnswerUntilToldAsync("It")).End);
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("Shorter, please."));
        await AnswerAsync(database, script, chat.Id);
        Assert.Equal(
            [
                (AgentMessageRole.User, "And is that growing?"),
                (AgentMessageRole.Agent, "It"),
                (AgentMessageRole.User, "Shorter, please."),
            ],
            Sent(script.Requests[4])[^3..]);
        Assert.Equal(0, script.Remaining);
    });

    [Fact]
    public Task AnAnswerThatFailsOrIsDeclinedIsKeptWithWhyAndIsNotWhatTheAgentSaid() => WithDatabaseAsync(async (database, chats, script) =>
    {
        const string refused = "Claude did not let the deployment in: Anthropic refused the key that the agent's secret holds.";
        script
            .Fails(refused)
            .Fails("Claude's answer broke off.", text: "Orders are")
            .Declines("It is against the provider's policy.")
            .IsCutOff("Orders are kept in")
            .Says("In two datasets.");
        var chat = await chats.StartAsync(Ana);
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("Which datasets hold orders?"));

        // A failure throws nothing: the chat says that the answer failed, why, and what there was of it.
        var failed = await AnswerAsync(database, script, chat.Id);
        Assert.Equal(AgentAnswerEnd.Failed, failed.End);
        Assert.Equal(refused, failed.Explanation);
        Assert.Empty(failed.Message.Parts);
        Assert.Equal(new AgentMessageOrigin(AgentProviderKind.Claude, Model), failed.Message.Origin);

        var brokeOff = await AnswerAsync(database, script, chat.Id);
        Assert.Equal(AgentAnswerEnd.Failed, brokeOff.End);
        Assert.Equal("Claude's answer broke off.", brokeOff.Explanation);
        Assert.Equal("Orders are", brokeOff.Message.Text);

        var declined = await AnswerAsync(database, script, chat.Id);
        Assert.Equal(AgentAnswerEnd.Declined, declined.End);
        Assert.Equal("It is against the provider's policy.", declined.Explanation);
        Assert.Empty(declined.Message.Parts);

        // Each can be asked for again, and none of them is sent to the provider as something the agent said.
        Assert.True(AgentChatAnswerer.AwaitsAnswer(await chats.GetMessagesAsync(chat.Id, Ana)));
        var cutOff = await AnswerAsync(database, script, chat.Id);
        Assert.Equal(AgentAnswerEnd.CutOff, cutOff.End);
        Assert.Equal("Orders are kept in", cutOff.Message.Text);
        Assert.All(script.Requests, request => Assert.Equal([(AgentMessageRole.User, "Which datasets hold orders?")], Sent(request)));

        // An answer that was cut off stands, and is not asked for again by itself.
        Assert.False(AgentChatAnswerer.AwaitsAnswer(await chats.GetMessagesAsync(chat.Id, Ana)));
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("Go on."));
        await AnswerAsync(database, script, chat.Id);
        Assert.Equal(
            [
                (AgentMessageRole.User, "Which datasets hold orders?"),
                (AgentMessageRole.Agent, "Orders are kept in"),
                (AgentMessageRole.User, "Go on."),
            ],
            Sent(script.Requests[4]));

        // The chat holds all of it, in order, as it happened.
        var all = await chats.GetMessagesAsync(chat.Id, Ana);
        Assert.Equal(
            new AgentAnswerEnd?[]
            {
                null, AgentAnswerEnd.Failed, AgentAnswerEnd.Failed, AgentAnswerEnd.Declined, AgentAnswerEnd.CutOff, null, AgentAnswerEnd.Finished,
            },
            all.Select(message => message.End));
    });

    [Fact]
    public Task AChatThatDoesNotWaitForAnAnswerIsNotAnswered() => WithDatabaseAsync(async (database, chats, script) =>
    {
        script.Says("Two.").Says("Never said.");
        var empty = await chats.StartAsync(Ana);
        var answered = await chats.StartAsync(Ana);
        await chats.AddAsync(answered.Id, Ana, AgentMessage.OfUser("How many datasets hold orders?"));
        await AnswerAsync(database, script, answered.Id);

        Assert.Equal(
            "The chat is empty, so there is nothing to answer.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => AnswerAsync(database, script, empty.Id))).Message);
        Assert.Equal(
            "The chat ends with an answer of the agent, so there is nothing to answer.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => AnswerAsync(database, script, answered.Id))).Message);

        // A chat of someone else is a chat that is not there.
        var hers = await chats.StartAsync(Ana);
        await chats.AddAsync(hers.Id, Ana, AgentMessage.OfUser("Which datasets hold orders?"));
        Assert.Equal(
            $"User '{Ben}' has no chat '{hers.Id}'.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => AnswerAsync(database, script, hers.Id, Ben))).Message);

        // Nobody was asked for any of them, and nothing was added.
        Assert.Single(script.Requests);
        Assert.Empty(await chats.GetMessagesAsync(empty.Id, Ana));
        Assert.Equal(2, (await chats.GetMessagesAsync(answered.Id, Ana)).Count);
        Assert.Single(await chats.GetMessagesAsync(hers.Id, Ana));
    });

    // The tools

    [Fact]
    public Task TheToolsAnAnswerCallsAreRunTheirResultsKeptAndTheProviderAskedAgainWithThem() => WithDatabaseAsync(async (database, chats, script) =>
    {
        var tools = new Tools();
        script
            .Says("Let me look.", new AgentToolCall("c1", AgentToolCatalog.ListTool, "{}"))
            .Says(null, Use("c2", "reference_rows", """{"id":"countries"}"""), Use("c3", "reference_rows", """{"id":"no_such","limit":5}"""))
            .Says("Norway is the only one.")
            .Says("Yes.");
        var chat = await chats.StartAsync(Ana);
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("Which countries are there?"));
        var kept = new List<AgentChatMessage>();
        var told = new List<string>();

        var last = await AnswerAsync(database, script, chat.Id, told: told.Add, tools: tools.AsTools(), kept: kept);

        // The answer took three rounds. Each message of it is in the chat, in order, and was told as it was kept.
        Assert.Equal((6, "Norway is the only one.", AgentAnswerEnd.Finished), (last.Number, last.Message.Text, last.End));
        var all = await chats.GetMessagesAsync(chat.Id, Ana);
        Assert.Equal(
            new (AgentMessageRole, AgentAnswerEnd?)[]
            {
                (AgentMessageRole.User, null),
                (AgentMessageRole.Agent, AgentAnswerEnd.CallsTools),
                (AgentMessageRole.Tool, null),
                (AgentMessageRole.Agent, AgentAnswerEnd.CallsTools),
                (AgentMessageRole.Tool, null),
                (AgentMessageRole.Agent, AgentAnswerEnd.Finished),
            },
            all.Select(message => (message.Message.Role, message.End)));
        Assert.Equal(all.Skip(1).Select(message => message.Number), kept.Select(message => message.Number));
        Assert.Equal("Let me look.Norway is the only one.", string.Concat(told));
        Assert.False(AgentChatAnswerer.AwaitsAnswer(all));

        // The tools were run for what the agent asked, each once, and what went wrong with one is its result.
        Assert.Equal(
            [("reference_rows", """{"id":"countries"}"""), ("reference_rows", """{"id":"no_such","limit":5}""")],
            tools.Asked);

        // The provider is sent the two tools that stand for all of them, whatever the catalogue holds, and is told what they cover.
        Assert.All(script.Requests, request => Assert.Equal([AgentToolCatalog.ListTool, AgentToolCatalog.UseTool], request.Tools.Select(tool => tool.Name)));
        Assert.Contains("You have two tools.", script.Requests[0].Instructions);
        Assert.Contains("- Reference data: small tables that people edit by hand.", script.Requests[0].Instructions);
        Assert.DoesNotContain("You have no tools yet.", script.Requests[0].Instructions);

        // Each round is asked with everything before it: the calls as they were made, and their results.
        Assert.Equal(["User: Which countries are there?"], SentInFull(script.Requests[0]));
        Assert.Equal(
            [
                "User: Which countries are there?",
                "Agent: Let me look. | call c1 list_tools {}",
                $"Tool: result c1 {Tools.Catalog.List(UserRole.Engineer)}",
            ],
            SentInFull(script.Requests[1]));
        Assert.Equal(
            """Tool: result c2 {"rows":[["NO","Norway"]],"totalRowCount":1} | result c3 error Reference 'no_such' does not exist.""",
            SentInFull(script.Requests[2])[^1]);
        Assert.Equal(5, script.Requests[2].Messages.Count);

        // And so is what is written next, with the answer the rounds came to.
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("Only one?"));
        await AnswerAsync(database, script, chat.Id, tools: tools.AsTools());
        Assert.Equal(["Agent: Norway is the only one.", "User: Only one?"], SentInFull(script.Requests[3])[^2..]);
        Assert.Equal(7, script.Requests[3].Messages.Count);
    });

    [Fact]
    public Task AnAgentWhoseChatHoldsAListingThatNoLongerHoldsIsToldSoUntilItHasListedAgain() => WithDatabaseAsync(async (database, chats, script) =>
    {
        const string covers = "Reference data: small tables that people edit by hand.";

        // The tools as a later version of AbcDw has them: one of them says how a filter is written, which it did not.
        var tools = new Tools();
        var later = new AgentChatTools(
            new AgentToolCatalog(
                [new AgentToolArea("reference_data", covers)],
                [
                    .. Tools.Catalog.For(UserRole.Administrator).Select(tool =>
                        tool.Name == "reference_rows" ? tool with { Details = "A filter is written column:operator:value." } : tool),
                ]),
            tools);
        script
            .Says(
                null,
                new AgentToolCall("c1", AgentToolCatalog.ListTool, "{}"),
                new AgentToolCall("c2", AgentToolCatalog.ListTool, """{"area":"reference_data"}"""))
            .Says("The rows cannot be filtered.")
            .Says("Let me look again.", new AgentToolCall("c3", AgentToolCatalog.ListTool, """{"area":"Reference data"}"""))
            .Says("They can be filtered now.")
            .Says("Yes.")
            .Says("Not any more.");
        var chat = await chats.StartAsync(Ana);
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("Can the rows of a reference be filtered?"));
        await AnswerAsync(database, script, chat.Id, tools: tools.AsTools());

        // While the chat holds what is listed, the agent is told what it is always told.
        var usual = AgentInstructions.For(UserRole.Engineer, database.EngineName, [covers], proposes: true);
        Assert.Equal([usual, usual], script.Requests.Select(request => request.Instructions));

        // AbcDw is updated, and the chat goes on. The agent is told that the area is no longer as it listed it. The
        // tools there are stayed the same, so nothing is said of the list of them.
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("How about now?"));
        await AnswerAsync(database, script, chat.Id, tools: later);
        Assert.Equal(
            AgentInstructions.For(UserRole.Engineer, database.EngineName, [covers], proposes: true, ["reference_data"]),
            script.Requests[2].Instructions);
        Assert.Contains("What the tools of the area reference_data take and do has changed.", script.Requests[2].Instructions);
        Assert.DoesNotContain("Which tools there are has changed", script.Requests[2].Instructions);

        // It listed the area again in that round, so the round after it is told nothing of it, and neither is the next answer.
        Assert.Equal($"Tool: result c3 {later.Catalog.List(UserRole.Engineer, "reference_data")}", SentInFull(script.Requests[3])[^1]);
        Assert.Equal(usual, script.Requests[3].Instructions);
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("Sure?"));
        await AnswerAsync(database, script, chat.Id, tools: later);
        Assert.Equal(usual, script.Requests[4].Instructions);

        // Nothing of it is kept in the chat, which holds what was written, asked, and answered, as every chat does.
        Assert.Equal(
            [
                AgentMessageRole.User, AgentMessageRole.Agent, AgentMessageRole.Tool, AgentMessageRole.Agent,
                AgentMessageRole.User, AgentMessageRole.Agent, AgentMessageRole.Tool, AgentMessageRole.Agent,
                AgentMessageRole.User, AgentMessageRole.Agent,
            ],
            (await chats.GetMessagesAsync(chat.Id, Ana)).Select(message => message.Message.Role));

        // A user who is given another role is listed otherwise too: as a consumer she has fewer tools than her chat read of.
        await new UserController(database).ChangeAsync(Ana, UserRole.Consumer, isEnabled: true);
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("May I drop one?"));
        await AnswerAsync(database, script, chat.Id, tools: later);
        Assert.Equal(
            AgentInstructions.For(UserRole.Consumer, database.EngineName, [covers], proposes: false, [null, "reference_data"]),
            script.Requests[5].Instructions);
        Assert.Contains(
            "Which tools there are has changed, and so has what the tools of the area reference_data take and do.",
            script.Requests[5].Instructions);
    });

    [Fact]
    public Task AToolIsListedAndUsedOnlyForAUserWhoseRoleMayUseIt() => WithDatabaseAsync(async (database, chats, script) =>
    {
        var tools = new Tools();
        script
            .Says(null, new AgentToolCall("c1", AgentToolCatalog.ListTool, """{"area":"reference_data"}"""))
            .Says(null, Use("c2", "reference_drop", """{"id":"countries"}"""))
            .Says("That takes an engineer.")
            .Says(null, new AgentToolCall("c3", AgentToolCatalog.ListTool, "{}"), Use("c4", "reference_drop", """{"id":"countries"}"""))
            .Says("Done.");

        // A consumer is listed what a consumer may use. A tool that takes more is, to the agent, a tool that is not there.
        var his = await chats.StartAsync(Ben);
        await chats.AddAsync(his.Id, Ben, AgentMessage.OfUser("Drop the reference countries."));
        await AnswerAsync(database, script, his.Id, Ben, tools: tools.AsTools());
        var listed = script.Requests[1].Messages[^1].Parts.OfType<AgentToolResult>().Single();
        Assert.Equal(Tools.Catalog.List(UserRole.Consumer, "reference_data"), listed.Content);
        Assert.Contains("reference_rows", listed.Content);
        Assert.DoesNotContain("reference_drop", listed.Content);
        var refused = script.Requests[2].Messages[^1].Parts.OfType<AgentToolResult>().Single();
        Assert.True(refused.IsError);
        Assert.Equal("There is no tool 'reference_drop'. Call list_tools for the tools there are.", refused.Content);
        Assert.Empty(tools.Asked);

        // An engineer is listed it, and it is run for them.
        var hers = await chats.StartAsync(Ana);
        await chats.AddAsync(hers.Id, Ana, AgentMessage.OfUser("Drop the reference countries."));
        await AnswerAsync(database, script, hers.Id, tools: tools.AsTools());
        var results = script.Requests[4].Messages[^1].Parts.OfType<AgentToolResult>().ToArray();
        Assert.Contains("reference_drop", results[0].Content);
        Assert.False(results[1].IsError);
        Assert.Equal([("reference_drop", """{"id":"countries"}""")], tools.Asked);

        // What changes something is proposed, and each is told of that as their role has it.
        Assert.True(results[1].IsProposal);
        Assert.True(Assert.IsType<AgentToolResult>((await chats.GetMessagesAsync(hers.Id, Ana))[2].Message.Parts[1]).IsProposal);
        Assert.Contains("In manual mode you never make a change yourself", script.Requests[3].Instructions);
        Assert.Contains("You cannot change anything for this person", script.Requests[0].Instructions);

        // What the user decides of it is kept as theirs, and told to the agent in words when it is asked to go on.
        script.Says("It is gone.");
        var decided = new AgentProposalOutcome("c4", "reference_drop", AgentProposalDecision.Confirmed, "Done.");
        await chats.AddAsync(hers.Id, Ana, new AgentMessage { Role = AgentMessageRole.User, Parts = [decided] });
        Assert.True(AgentChatAnswerer.AwaitsAnswer(await chats.GetMessagesAsync(hers.Id, Ana)));
        var went = await AnswerAsync(database, script, hers.Id, tools: tools.AsTools());
        Assert.Equal("It is gone.", went.Message.Text);
        Assert.Equal(
            [
                "Agent: Done.",
                "User: [The person confirmed the change you proposed with reference_drop (call c4), and it was made. The deployment answered: Done.]",
            ],
            SentInFull(script.Requests[^1])[^2..]);
    });

    [Fact]
    public Task AnAnswerThatIsStoppedWhileAToolIsRunKeepsEveryCallAnsweredAndCanBeAskedForAgain() => WithDatabaseAsync(async (database, chats, script) =>
    {
        var tools = new Tools();
        script
            .Says("One moment.", Use("c1", "reference_wait", "{}"), Use("c2", "reference_rows", """{"id":"countries"}"""))
            .Says("Never mind the wait: Norway.");
        var chat = await chats.StartAsync(Ana);
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("Which countries are there?"));

        using var stop = new CancellationTokenSource();
        var answering = AnswerAsync(database, script, chat.Id, stop: stop.Token, tools: tools.AsTools());
        await tools.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        await stop.CancelAsync();
        var stopped = await answering;

        // Nothing is thrown. Every call the answer made has a result, which says that it was stopped, and the answer ends there.
        Assert.Equal((AgentAnswerEnd.Stopped, 0), (stopped.End, stopped.Message.Parts.Count));
        var all = await chats.GetMessagesAsync(chat.Id, Ana);
        Assert.Equal(
            new AgentAnswerEnd?[] { null, AgentAnswerEnd.CallsTools, null, AgentAnswerEnd.Stopped }, all.Select(message => message.End));
        Assert.Equal(
            [
                ("c1", true, "The answer was stopped while this call was being made."),
                ("c2", true, "The answer was stopped before this call was made."),
            ],
            all[2].Message.Parts.OfType<AgentToolResult>().Select(result => (result.CallId, result.IsError, result.Content)));
        Assert.Equal([("reference_wait", "{}")], tools.Asked);
        Assert.True(AgentChatAnswerer.AwaitsAnswer(all));

        // Asked for again, the provider reads what was called and what came of it, and goes on from there.
        var again = await AnswerAsync(database, script, chat.Id, tools: tools.AsTools());
        Assert.Equal(AgentAnswerEnd.Finished, again.End);
        Assert.Equal(3, script.Requests[1].Messages.Count);
        Assert.StartsWith("Tool: result c1 error", SentInFull(script.Requests[1])[^1]);
    });

    [Fact]
    public Task AnAnswerTakesOnlySoManyRoundsAndCallsThatWereNeverAnsweredAreNotSentAgain() => WithDatabaseAsync(async (database, chats, script) =>
    {
        // As often as the deployment lets an answer use its tools in a row.
        const int rounds = 4;
        var tools = new Tools();
        for (var round = 1; round <= rounds; round++)
        {
            script.Says(null, new AgentToolCall($"c{round}", AgentToolCatalog.ListTool, "{}"));
        }

        var chat = await chats.StartAsync(Ana);
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("Which countries are there?"));

        // An agent that goes on using its tools is held up: the answer fails, saying why, and can be asked for again.
        var held = await AnswerAsync(database, script, chat.Id, tools: tools.AsTools(), maxRounds: rounds);
        Assert.Equal(AgentAnswerEnd.Failed, held.End);
        Assert.Equal(
            "The agent used its tools 4 times in a row without coming to an answer, which is as often as one answer may. Ask again to let it go on.",
            held.Explanation);
        Assert.Equal(rounds, script.Requests.Count);
        Assert.Equal(0, script.Remaining);
        Assert.Equal(2 + (2 * rounds), (await chats.GetMessagesAsync(chat.Id, Ana)).Count);

        // A host that was ended in the middle of an answer can leave calls with no results. They are not
        // what the agent said: the chat waits for an answer, and the provider is not sent them.
        var left = await chats.StartAsync(Ana);
        await chats.AddAsync(left.Id, Ana, AgentMessage.OfUser("Which countries are there?"));
        await chats.AddAsync(
            left.Id,
            Ana,
            new AgentMessage
            {
                Role = AgentMessageRole.Agent,
                Parts = [new AgentText("Let me look."), Use("lost", "reference_rows", """{"id":"countries"}""")],
                Origin = new AgentMessageOrigin(AgentProviderKind.Claude, Model),
            });
        Assert.True(AgentChatAnswerer.AwaitsAnswer(await chats.GetMessagesAsync(left.Id, Ana)));

        // An agent that calls a tool where it was given none is told so, and goes on.
        script.Says(null, new AgentToolCall("c0", AgentToolCatalog.ListTool, "{}")).Says("I have no tools here.");
        var answered = await AnswerAsync(database, script, left.Id);
        Assert.Equal(AgentAnswerEnd.Finished, answered.End);
        Assert.Equal(["User: Which countries are there?"], SentInFull(script.Requests[^2]));
        Assert.Empty(script.Requests[^2].Tools);
        Assert.Equal("Tool: result c0 error You have no tools.", SentInFull(script.Requests[^1])[^1]);
    });

    // The mode of the chat

    [Fact]
    public Task TheAgentIsToldOfTheModeOfTheChatWhenAnAnswerIsNextAskedFor() => WithDatabaseAsync(async (database, chats, script) =>
    {
        await new AgentSettingsController(database).SetAsync(new AgentSettings { AllowsAuto = true });
        script.Says("They are in two datasets.").Says("Norway is added.").Says("You are welcome.").Says("I have proposed Sweden.");
        var chat = await chats.StartAsync(Ana);
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("Which datasets hold orders?"));

        // A chat starts in manual mode, which the agent takes it to be in: nothing is said of it.
        await AnswerAsync(database, script, chat.Id);
        Assert.Equal(2, (await chats.GetMessagesAsync(chat.Id, Ana)).Count);

        // Set to auto, the chat waits for no answer, and nothing is kept until one is asked for.
        await chats.SetModeAsync(chat.Id, Ana, AgentChatMode.Auto);
        var asBefore = await chats.GetMessagesAsync(chat.Id, Ana);
        Assert.Equal(2, asBefore.Count);
        Assert.False(AgentChatAnswerer.AwaitsAnswer(asBefore));

        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("Add Norway to the countries."));
        var kept = new List<AgentChatMessage>();
        await AnswerAsync(database, script, chat.Id, kept: kept);

        // The agent is told in words, as something its user said, after what they wrote. The chat keeps that it was told.
        var all = await chats.GetMessagesAsync(chat.Id, Ana);
        Assert.Equal(5, all.Count);
        Assert.Equal(AgentMessage.OfMode(AgentChatMode.Auto), all[3].Message);
        Assert.Equal([4, 5], kept.Select(message => message.Number));
        Assert.False(AgentChatAnswerer.AwaitsAnswer(all));
        Assert.Equal(
            [
                (AgentMessageRole.User, "Which datasets hold orders?"),
                (AgentMessageRole.Agent, "They are in two datasets."),
                (AgentMessageRole.User, "Add Norway to the countries."),
                (AgentMessageRole.User, new AgentModeChange(AgentChatMode.Auto).AsToldToTheAgent()),
            ],
            Sent(script.Requests[1]));

        // It is told once: the next answer says nothing more of the mode, and is sent what was said before.
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("Thanks."));
        await AnswerAsync(database, script, chat.Id);
        Assert.Equal(7, (await chats.GetMessagesAsync(chat.Id, Ana)).Count);
        Assert.Equal(new AgentModeChange(AgentChatMode.Auto).AsToldToTheAgent(), Sent(script.Requests[2])[3].Text);

        // Set back to manual, it is told that.
        await chats.SetModeAsync(chat.Id, Ana, AgentChatMode.Manual);
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("And Sweden."));
        await AnswerAsync(database, script, chat.Id);
        all = await chats.GetMessagesAsync(chat.Id, Ana);
        Assert.Equal(10, all.Count);
        Assert.Equal(AgentMessage.OfMode(AgentChatMode.Manual), all[8].Message);
        Assert.Equal(new AgentModeChange(AgentChatMode.Manual).AsToldToTheAgent(), Sent(script.Requests[3])[^1].Text);
    });

    [Fact]
    public Task TheAgentIsToldThePageItsUserHadOpenWithWhatTheyWroteThere() => WithDatabaseAsync(async (database, chats, script) =>
    {
        script.Says("It has not been refreshed yet.").Says("That one holds three rows.").Says("You are welcome.");
        var chat = await chats.StartAsync(Ana);
        var orders = new AgentOpenPage("/data-transformation/transformations/orders?tab=rows", "orders · Rows · Data Transformation");
        var countries = new AgentOpenPage("/reference-data/countries", "countries · Reference Data");

        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("Why is this table empty?", orders));
        await AnswerAsync(database, script, chat.Id);

        // The page is told in words, before what was written there, as something the user said.
        Assert.Equal(
            [(AgentMessageRole.User, $"{orders.AsToldToTheAgent()}\n\nWhy is this table empty?")],
            Sent(script.Requests[0]));
        Assert.Contains("AbcDw tells you which of its pages the person has open as they write", script.Requests[0].Instructions);

        // Each message says where it was written, so the agent knows where its user has gone since,
        // and what was told before is sent again as it was.
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("And this one?", countries));
        await AnswerAsync(database, script, chat.Id);
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("Thanks."));
        await AnswerAsync(database, script, chat.Id);
        Assert.Equal(
            [
                (AgentMessageRole.User, $"{orders.AsToldToTheAgent()}\n\nWhy is this table empty?"),
                (AgentMessageRole.Agent, "It has not been refreshed yet."),
                (AgentMessageRole.User, $"{countries.AsToldToTheAgent()}\n\nAnd this one?"),
                (AgentMessageRole.Agent, "That one holds three rows."),
                (AgentMessageRole.User, "Thanks."),
            ],
            Sent(script.Requests[2]));

        // The chat keeps what was written as it was written, with the page beside it.
        var all = await chats.GetMessagesAsync(chat.Id, Ana);
        Assert.Equal(6, all.Count);
        Assert.Equal(("Why is this table empty?", orders), (all[0].Message.Text, all[0].Message.Page));
        Assert.Equal(("And this one?", countries), (all[2].Message.Text, all[2].Message.Page));
        Assert.Null(all[4].Message.Page);
    });

    [Fact]
    public Task AChatThatIsSetToAutoWhereThatIsNotAllowedOrWhoseAnswerIsAskedForAgainIsToldNothingOfIt() => WithDatabaseAsync(async (database, chats, script) =>
    {
        script.Says("They are in two datasets.").Declines("It is against the provider's policy.").Says("Norway is added.").Says("Done.");
        var chat = await chats.StartAsync(Ana, mode: AgentChatMode.Auto);
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("Which datasets hold orders?"));

        // The deployment does not allow auto mode, so the chat is in manual mode, as the agent takes it to be.
        await AnswerAsync(database, script, chat.Id);
        Assert.Equal(2, (await chats.GetMessagesAsync(chat.Id, Ana)).Count);

        // Allowed now. An answer that was declined is asked for again with nothing after it.
        await new AgentSettingsController(database).SetAsync(new AgentSettings { AllowsAuto = true });
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("Add Norway to the countries."));
        await AnswerAsync(database, script, chat.Id);
        var declined = await chats.GetMessagesAsync(chat.Id, Ana);
        Assert.Equal(AgentMessage.OfMode(AgentChatMode.Auto), declined[3].Message);
        Assert.Equal(AgentAnswerEnd.Declined, declined[4].End);
        Assert.True(AgentChatAnswerer.AwaitsAnswer(declined));

        await AnswerAsync(database, script, chat.Id);
        var all = await chats.GetMessagesAsync(chat.Id, Ana);
        Assert.Equal(6, all.Count);
        Assert.Single(all, message => message.Message.IsModeChange);
        Assert.Equal("Norway is added.", all[5].Message.Text);
    });
}
