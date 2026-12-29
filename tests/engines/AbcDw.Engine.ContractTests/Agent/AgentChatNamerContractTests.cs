using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Giving a chat a name of its own: which chats are named, what a provider is asked with, and
/// what becomes of what it says. What answers is a script, so nobody is asked. Each test has
/// a database of its own, with two users in it.
/// </summary>
public abstract class AgentChatNamerContractTests(SqlEngineFixture engine)
{
    private const string Ana = "ana";
    private const string Ben = "ben@example.com";
    private const string Model = "claude-opus-5-5";

    private static readonly SqlSecret Key = new("sk-ant-not-for-showing");
    private static readonly AgentMessageOrigin Claude = new(AgentProviderKind.Claude, Model);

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
    private async Task WithDatabaseAsync(Func<AgentChatController, AgentChatNamer, ScriptedAgentProvider, Clock, Task> test)
    {
        var database = await engine.CreateSetUpDatabaseAsync();
        await using var disposal = database as IAsyncDisposable;
        var users = new UserController(database);
        await users.AddAsync(Ana, UserRole.Engineer);
        await users.AddAsync(Ben, UserRole.Consumer);
        var clock = new Clock();
        await test(
            new AgentChatController(database, clock),
            new AgentChatNamer(database, clock),
            new ScriptedAgentProvider(AgentProviderKind.Claude),
            clock);
    }

    private static AgentMessage Answer(string text) =>
        new() { Role = AgentMessageRole.Agent, Parts = [new AgentText(text)], Origin = Claude };

    [Fact]
    public Task AChatIsNamedByTheFirstMessageItsUserWroteInIt() => WithDatabaseAsync(async (chats, namer, script, clock) =>
    {
        var chat = await chats.StartAsync(Ana);
        var written = clock.Advance();
        await chats.AddAsync(
            chat.Id,
            Ana,
            AgentMessage.OfUser(
                "How many orders did we have each month?\nLast year only.",
                new AgentOpenPage("/data-sources", "Data Sources")));
        Assert.Equal("How many orders did we have each month?", (await chats.GetAsync(chat.Id, Ana)).Title);

        // What a model says is taken as a name without what stands around it.
        clock.Advance();
        script.Names("\n  \"Orders by month.\"\nThat is my suggestion.");
        var named = await namer.NameAsync(chat.Id, Ana, script, Model, Key);

        // The chat is called that from now on, and was not changed by its user: it stands in the list where it stood.
        Assert.NotNull(named);
        Assert.Equal("Orders by month", named.Title);
        Assert.Equal(written, named.ChangedAt);
        Assert.Equal(named, await chats.GetAsync(chat.Id, Ana));

        // The provider was asked once, for a name and not for an answer: with the model of the chat, what a name
        // is to be, no tools, and the message as what is to be named, without the page it was written on.
        Assert.Empty(script.Requests);
        var request = Assert.Single(script.NamingRequests);
        Assert.True(AgentChatNamer.Asks(request));
        Assert.Equal(Model, request.Model);
        Assert.Equal(AgentChatNamer.Instructions, request.Instructions);
        Assert.Empty(request.Tools);
        var sent = Assert.Single(request.Messages);
        Assert.Equal(AgentMessageRole.User, sent.Role);
        Assert.Equal(
            $"{AgentChatNamer.MessageBegins}\nHow many orders did we have each month?\nLast year only.\n{AgentChatNamer.MessageEnds}",
            sent.Text);
        Assert.Null(sent.Page);

        // What is added to the chat afterwards leaves the name, and says when the chat was last added to.
        var answered = clock.Advance();
        await chats.AddAsync(chat.Id, Ana, Answer("Here they are."));
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("And the year before?"));
        Assert.Equal(named with { ChangedAt = answered }, await chats.GetAsync(chat.Id, Ana));

        // A chat is named once: asked again, nothing is asked of the provider and nothing changes.
        script.Names("Another name");
        Assert.Null(await namer.NameAsync(chat.Id, Ana, script, Model, Key));
        Assert.Single(script.NamingRequests);
        Assert.Equal("Orders by month", (await chats.GetAsync(chat.Id, Ana)).Title);
    });

    [Fact]
    public Task AChatItsUserGaveATitleKeepsIt() => WithDatabaseAsync(async (chats, namer, script, _) =>
    {
        script.Names("Orders by month").Names("Orders by month");

        // A title that was given when the chat was started.
        var titled = await chats.StartAsync(Ana, "My orders");
        await chats.AddAsync(titled.Id, Ana, AgentMessage.OfUser("How many orders did we have each month?"));
        Assert.Null(await namer.NameAsync(titled.Id, Ana, script, Model, Key));
        Assert.Equal("My orders", (await chats.GetAsync(titled.Id, Ana)).Title);

        // A title that was given after the first message.
        var renamed = await chats.StartAsync(Ana);
        await chats.AddAsync(renamed.Id, Ana, AgentMessage.OfUser("How many orders did we have each month?"));
        await chats.RenameAsync(renamed.Id, Ana, "Orders, for the board");
        Assert.Null(await namer.NameAsync(renamed.Id, Ana, script, Model, Key));
        Assert.Equal("Orders, for the board", (await chats.GetAsync(renamed.Id, Ana)).Title);

        // The provider was asked for neither.
        Assert.Empty(script.NamingRequests);
    });

    [Fact]
    public Task AChatIsNamedByItsFirstMessageHoweverMuchWasWrittenSince() => WithDatabaseAsync(async (chats, namer, script, _) =>
    {
        script.Names("Countries");

        // Nothing was written in it yet.
        var chat = await chats.StartAsync(Ana);
        Assert.Null(await namer.NameAsync(chat.Id, Ana, script, Model, Key));
        Assert.Empty(script.NamingRequests);

        // The mode the user set the chat to is no message they wrote: the chat is named by what they wrote first.
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfMode(AgentChatMode.Auto));
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("Add Finland to the countries."));
        await chats.AddAsync(chat.Id, Ana, Answer("Finland is in."));
        Assert.Equal("Countries", (await namer.NameAsync(chat.Id, Ana, script, Model, Key))?.Title);
        Assert.Contains("Add Finland to the countries.", Assert.Single(Assert.Single(script.NamingRequests).Messages).Text);

        // A chat that no name was had for when it began is named later, by its first message and not by its last.
        var longer = await chats.StartAsync(Ana);
        await chats.AddAsync(longer.Id, Ana, AgentMessage.OfUser("Add Finland to the countries."));
        Assert.Null(await namer.NameAsync(longer.Id, Ana, script, Model, Key));
        await chats.AddAsync(longer.Id, Ana, Answer("Finland is in."));
        await chats.AddAsync(longer.Id, Ana, AgentMessage.OfUser("And Sweden."));
        Assert.Equal("Add Finland to the countries.", (await chats.GetAsync(longer.Id, Ana)).Title);
        script.Names("Nordic countries");
        Assert.Equal("Nordic countries", (await namer.NameAsync(longer.Id, Ana, script, Model, Key))?.Title);
        var asked = script.NamingRequests[^1];
        Assert.Contains("Add Finland to the countries.", Assert.Single(asked.Messages).Text);
        Assert.DoesNotContain("Sweden", Assert.Single(asked.Messages).Text);
    });

    [Fact]
    public Task AChatIsCalledAsItWasWhereNoNameIsHad() => WithDatabaseAsync(async (chats, namer, script, _) =>
    {
        var chat = await chats.StartAsync(Ana);
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser("Which datasets hold orders?"));
        var asIs = await chats.GetAsync(chat.Id, Ana);

        // The provider fails, as the script does that has no name.
        Assert.Null(await namer.NameAsync(chat.Id, Ana, script, Model, Key));
        Assert.Equal(asIs, await chats.GetAsync(chat.Id, Ana));

        // What it says is no name: nothing but marks, or far longer than a name is.
        script.Names("\"\"").Names(new string('n', AgentChatNamer.MaxNameLength + 1));
        Assert.Null(await namer.NameAsync(chat.Id, Ana, script, Model, Key));
        Assert.Null(await namer.NameAsync(chat.Id, Ana, script, Model, Key));
        Assert.Equal(asIs, await chats.GetAsync(chat.Id, Ana));

        // The asking is stopped.
        script.Names("Datasets with orders");
        using var stopped = new CancellationTokenSource();
        await stopped.CancelAsync();
        Assert.Null(await namer.NameAsync(chat.Id, Ana, script, Model, Key, stopped.Token));
        Assert.Equal(asIs, await chats.GetAsync(chat.Id, Ana));

        // A chat that got no name is asked about again, and is named when one is had.
        script.Names("Datasets with orders");
        Assert.Equal("Datasets with orders", (await namer.NameAsync(chat.Id, Ana, script, Model, Key))?.Title);
    });

    [Fact]
    public Task ALongMessageIsSentAsFarAsItTakesToNameItAndAChatIsItsUsersAlone() => WithDatabaseAsync(async (chats, namer, script, _) =>
    {
        var chat = await chats.StartAsync(Ana);
        var text = "Orders. " + new string('x', AgentChatNamer.MaxMessageLength * 2);
        await chats.AddAsync(chat.Id, Ana, AgentMessage.OfUser(text));

        // Nobody names a chat of someone else.
        script.Names("Orders");
        await Assert.ThrowsAsync<InvalidOperationException>(() => namer.NameAsync(chat.Id, Ben, script, Model, Key));
        Assert.Empty(script.NamingRequests);

        Assert.Equal("Orders", (await namer.NameAsync(chat.Id, Ana, script, Model, Key))?.Title);
        var sent = Assert.Single(Assert.Single(script.NamingRequests).Messages).Text;
        Assert.Equal(
            $"{AgentChatNamer.MessageBegins}\n{text[..AgentChatNamer.MaxMessageLength]}…\n{AgentChatNamer.MessageEnds}",
            sent);
    });
}
