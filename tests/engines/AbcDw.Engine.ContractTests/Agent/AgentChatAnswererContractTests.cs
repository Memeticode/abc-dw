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
        CancellationToken stop = default) =>
        new AgentChatAnswerer(database).AnswerAsync(chat, user, script, Model, Key, told, stop);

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
        Assert.Contains("with the role Engineer", asked.Instructions);
        Assert.Contains($"runs on {database.EngineName}", asked.Instructions);
        Assert.Contains("You have no tools yet.", asked.Instructions);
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
}
