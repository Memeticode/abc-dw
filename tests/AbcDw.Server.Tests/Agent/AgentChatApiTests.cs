using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using AbcDw.Engine.Postgres;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// The chats a user has with the agent through the API: whether the agent is available, a
/// user's own chats, and an answer that the host writes to its end, tells as it comes, and
/// keeps. A deployment has one agent, so each test runs an API over a database of its own.
/// What answers is a script: nobody is asked over the network.
/// </summary>
public sealed class AgentChatApiTests(ApiFixture api) : ApiTests(api), IDisposable
{
    private const string Path = "/api/agent";
    private const string Chats = "/api/agent/chats";
    private const string Settings = "/api/administration/agent";

    /// <summary>The key the deployment keeps for its provider. No answer of the API may show it.</summary>
    private const string Key = "sk-ant-not-for-showing";

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private static readonly object Offered = new
    {
        isEnabled = true,
        providers = new[] { new { kind = "Claude", secret = "claude_key", models = new[] { "claude-opus-5-5" } } },
        @default = new { provider = "Claude", model = "claude-opus-5-5" },
    };

    private readonly string _folder = Directory.CreateTempSubdirectory("abcdw-agent-chat-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static ScriptedAgentProvider Script() => new(AgentProviderKind.Claude);

    private static StringContent Json(string text) => new(text, Encoding.UTF8, "application/json");

    /// <summary>
    /// An API over a database of its own that has been set up, whose key is a secret the
    /// deployment is given as a file, with what answers for its agent.
    /// </summary>
    /// <param name="agent">What answers, or null for a host that can ask no provider.</param>
    /// <param name="offered">Whether the deployment offers the agent from the start.</param>
    private async Task<(TestApi Api, string ConnectionString)> StartAsync(IAgentProvider? agent, bool offered = true)
    {
        File.WriteAllText(System.IO.Path.Combine(_folder, "claude_key"), Key);
        var connectionString = await Api.CreateSetUpDatabaseAsync();
        var own = await Api.StartApiAsync(
            connectionString, new SecretStoreSettings { Key = SecretKey.Create(), Provided = new ProvidedSecrets(_folder) }, agent: agent);
        if (offered)
        {
            await ReadAsync(await own.Client.PutAsJsonAsync(Settings, Offered), HttpStatusCode.OK);
        }

        return (own, connectionString);
    }

    private static async Task<Guid> StartChatAsync(HttpClient client, string? title = null) =>
        (await ReadAsync(await client.PostAsJsonAsync(Chats, new { title }), HttpStatusCode.Created))["id"]!.GetValue<Guid>();

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, Guid chat, string text) =>
        client.PostAsJsonAsync($"{Chats}/{chat}/messages", new { text });

    /// <summary>What a chat says its messages are: who said each, its text, and how it ended.</summary>
    private static (string Role, string Text, string? End)[] Said(JsonNode chat) =>
        chat["messages"]!.AsArray()
            .Select(message => (
                message!["role"]!.GetValue<string>(), message["text"]!.GetValue<string>(), message["end"]?.GetValue<string>()))
            .ToArray();

    /// <summary>Reads a chat again and again until no answer is being written in it.</summary>
    private static async Task<JsonNode> ReadOnceAnsweredAsync(HttpClient client, Guid chat)
    {
        for (var started = DateTime.UtcNow; ; await Task.Delay(50))
        {
            var read = await ReadAsync(await client.GetAsync($"{Chats}/{chat}"), HttpStatusCode.OK);
            if (!read["isAnswering"]!.GetValue<bool>())
            {
                return read;
            }

            Assert.True(DateTime.UtcNow - started < Patience, "The answer was still being written after half a minute.");
        }
    }

    private static async Task AssertNotAvailableAsync(HttpResponseMessage answer)
    {
        var problem = await ReadAsync(answer, HttpStatusCode.Conflict);
        Assert.Equal("agent-not-available", problem["code"]!.GetValue<string>());
    }

    /// <summary>The events of a chat as a browser reads them: one after another, as they are sent.</summary>
    private sealed class Events(HttpResponseMessage response, StreamReader reader) : IDisposable
    {
        /// <summary>The text of the answer that was told so far.</summary>
        public string Text { get; private set; } = "";

        /// <summary>How many events told text.</summary>
        public int Pieces { get; private set; }

        public static async Task<Events> OpenAsync(HttpClient client, Guid chat)
        {
            var response = await client.SendAsync(
                new HttpRequestMessage(HttpMethod.Get, $"{Chats}/{chat}/events"), HttpCompletionOption.ResponseHeadersRead);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"The events answered {response.StatusCode}.");
            Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
            return new Events(response, new StreamReader(await response.Content.ReadAsStreamAsync(), Encoding.UTF8));
        }

        /// <summary>Reads until the text that was told is the text that is expected.</summary>
        public async Task UntilToldAsync(string text)
        {
            while (Text != text)
            {
                Assert.True(text.StartsWith(Text, StringComparison.Ordinal), $"'{Text}' was told, which is not how '{text}' begins.");
                var (name, _) = await NextAsync();
                Assert.Equal("text", name);
            }
        }

        /// <summary>Reads until an event says the name the chat was given, and answers with what it said.</summary>
        public async Task<JsonNode> UntilNamedAsync()
        {
            while (true)
            {
                var (name, data) = await NextAsync();
                Assert.NotEqual("done", name);
                if (name == "title")
                {
                    return data;
                }
            }
        }

        /// <summary>Reads to the end, and answers with what the last event said of how the answer ended.</summary>
        public async Task<JsonNode> UntilDoneAsync()
        {
            while (true)
            {
                var (name, data) = await NextAsync();
                if (name == "done")
                {
                    // The empty line that ends the event, and after it nothing: the answer is done, and so are the events.
                    Assert.Equal("", await reader.ReadLineAsync().WaitAsync(Patience));
                    Assert.Null(await reader.ReadLineAsync().WaitAsync(Patience));
                    return data;
                }
            }
        }

        private async Task<(string Name, JsonNode Data)> NextAsync()
        {
            string? name = null;
            while (true)
            {
                var line = await reader.ReadLineAsync().WaitAsync(Patience)
                    ?? throw new InvalidOperationException("The events ended without saying that the answer was done.");
                if (line.StartsWith("event: ", StringComparison.Ordinal))
                {
                    name = line["event: ".Length..];
                }
                else if (line.StartsWith("data: ", StringComparison.Ordinal))
                {
                    var data = JsonNode.Parse(line["data: ".Length..])!;
                    Assert.NotNull(name);
                    if (name == "text")
                    {
                        Text += data["text"]!.GetValue<string>();
                        Pieces++;
                    }

                    return (name!, data);
                }
            }
        }

        public void Dispose()
        {
            reader.Dispose();
            response.Dispose();
        }
    }

    [Fact]
    public async Task TheAgentIsAvailableOnlyWhileItIsOfferedItsProviderCanBeAskedAndItsKeyIsThere()
    {
        var (own, _) = await StartAsync(Script(), offered: false);
        await using var disposal = own;
        async Task<(bool IsAvailable, string? Provider)> ReadAvailabilityAsync(HttpClient client)
        {
            var agent = await ReadAsync(await client.GetAsync(Path), HttpStatusCode.OK);
            Assert.Equal(["isAvailable", "provider", "default", "models", "allowsAuto"], agent.AsObject().Select(property => property.Key));
            return (agent["isAvailable"]!.GetValue<bool>(), agent["provider"]?.GetValue<string>());
        }

        // A deployment that was told nothing of an agent has none, and no chats to go to.
        (bool IsAvailable, string? Provider) nowhere = (false, null);
        Assert.Equal(nowhere, await ReadAvailabilityAsync(own.Client));
        foreach (var answer in new[]
                 {
                     await own.Client.GetAsync(Chats),
                     await own.Client.PostAsJsonAsync(Chats, new { }),
                     await own.Client.GetAsync($"{Chats}/{Guid.NewGuid()}"),
                     await own.Client.PatchAsJsonAsync($"{Chats}/{Guid.NewGuid()}", new { title = "Orders" }),
                     await own.Client.DeleteAsync($"{Chats}/{Guid.NewGuid()}"),
                     await SendAsync(own.Client, Guid.NewGuid(), "Which datasets hold orders?"),
                     await own.Client.PostAsync($"{Chats}/{Guid.NewGuid()}/answer", null),
                     await own.Client.PostAsync($"{Chats}/{Guid.NewGuid()}/stop", null),
                     await own.Client.GetAsync($"{Chats}/{Guid.NewGuid()}/events"),
                 })
        {
            await AssertNotAvailableAsync(answer);
        }

        // Offered, it is there for everyone who is signed in, who is told which provider answers and nothing more.
        await ReadAsync(await own.Client.PutAsJsonAsync(Settings, Offered), HttpStatusCode.OK);
        Assert.Equal((true, "Claude"), await ReadAvailabilityAsync(own.Client));
        Assert.Equal((true, "Claude"), await ReadAvailabilityAsync(await own.SignedInAsAsync(UserRole.Consumer)));
        var chat = await StartChatAsync(own.Client, "Orders");

        // The key goes missing: the agent is not available, and the chat is kept for when it is.
        var file = System.IO.Path.Combine(_folder, "claude_key");
        File.Delete(file);
        Assert.Equal(nowhere, await ReadAvailabilityAsync(own.Client));
        await AssertNotAvailableAsync(await own.Client.GetAsync($"{Chats}/{chat}"));
        await AssertNotAvailableAsync(await SendAsync(own.Client, chat, "Which datasets hold orders?"));
        File.WriteAllText(file, Key);
        Assert.Equal((true, "Claude"), await ReadAvailabilityAsync(own.Client));

        // No longer offered, it is gone again, and back with its chats when it is offered again.
        await ReadAsync(
            await own.Client.PutAsJsonAsync(
                Settings, new { providers = new[] { new { kind = "Claude", secret = "claude_key", models = new[] { "claude-opus-5-5" } } } }),
            HttpStatusCode.OK);
        Assert.Equal(nowhere, await ReadAvailabilityAsync(own.Client));
        await AssertNotAvailableAsync(await own.Client.GetAsync(Chats));
        await ReadAsync(await own.Client.PutAsJsonAsync(Settings, Offered), HttpStatusCode.OK);
        Assert.Equal("Orders", (await ReadAsync(await own.Client.GetAsync($"{Chats}/{chat}"), HttpStatusCode.OK))["title"]!.GetValue<string>());
    }

    [Fact]
    public async Task AnAgentWhoseProviderTheHostCannotAskOrWhoseDatabaseKeepsNoChatsIsNotAvailable()
    {
        // A host that can ask no provider, over a database whose settings name one.
        var (bare, _) = await StartAsync(null, offered: false);
        await using var disposal = bare;
        await new AgentSettingsController(bare.Sql).SetAsync(
            new AgentSettings
            {
                IsEnabled = true,
                Providers = [new AgentProviderSetup { Kind = AgentProviderKind.Claude, Secret = "claude_key", Models = ["claude-opus-5-5"] }],
                Default = new AgentModelChoice(AgentProviderKind.Claude, "claude-opus-5-5"),
            });
        Assert.False((await ReadAsync(await bare.Client.GetAsync(Path), HttpStatusCode.OK))["isAvailable"]!.GetValue<bool>());
        await AssertNotAvailableAsync(await bare.Client.GetAsync(Chats));

        // A database that was not set up answers the same, and not that it is not set up: every page asks this.
        await using var fresh = await Api.StartApiAsync(await Api.CreateDatabaseAsync(), agent: Script());
        Assert.False((await ReadAsync(await fresh.Client.GetAsync(Path), HttpStatusCode.OK))["isAvailable"]!.GetValue<bool>());
        await AssertNotAvailableAsync(await fresh.Client.GetAsync(Chats));

        // And one whose table of messages is missing, as it is until a database from before is set up again.
        var (old, connectionString) = await StartAsync(Script());
        await using var disposalOfOld = old;
        await Api.ExecuteAsync(
            "DROP TABLE agent_registry.chat_message", new Npgsql.NpgsqlConnectionStringBuilder(connectionString).Database);
        Assert.False((await ReadAsync(await old.Client.GetAsync(Path), HttpStatusCode.OK))["isAvailable"]!.GetValue<bool>());
        await ReadAsync(await old.Client.PostAsync("/api/administration/database/setup", null), HttpStatusCode.OK);
        Assert.True((await ReadAsync(await old.Client.GetAsync(Path), HttpStatusCode.OK))["isAvailable"]!.GetValue<bool>());
    }

    [Fact]
    public async Task AUserStartsRenamesAndDeletesTheirOwnChatsAndNobodyElseReachesThem()
    {
        var script = Script().Says("In two datasets.");
        var (own, _) = await StartAsync(script);
        await using var disposal = own;
        var ana = await own.SignedInAsAsync(UserRole.Engineer, "ana");
        var ben = await own.SignedInAsAsync(UserRole.Administrator, "ben");

        Assert.Empty((await ReadAsync(await ana.GetAsync(Chats), HttpStatusCode.OK)).AsArray());
        var started = await ana.PostAsJsonAsync(Chats, new { title = "  Orders by month " });
        var orders = await ReadAsync(started, HttpStatusCode.Created);
        Assert.Equal(
            ["id", "title", "createdAt", "changedAt", "isAnswering", "mode", "model"], orders.AsObject().Select(property => property.Key));
        var id = orders["id"]!.GetValue<Guid>();
        Assert.Equal($"/api/agent/chats/{id}", started.Headers.Location?.OriginalString);
        Assert.Equal("Orders by month", orders["title"]!.GetValue<string>());
        Assert.False(orders["isAnswering"]!.GetValue<bool>());
        var untitled = await StartChatAsync(ana);

        // A chat with no title is called by how its first message begins, and the one last added to is listed first.
        await ReadAsync(await SendAsync(ana, untitled, "\n Which datasets   hold orders?\nAnd since when?"), HttpStatusCode.Accepted);
        var answered = await ReadOnceAnsweredAsync(ana, untitled);
        Assert.Equal("Which datasets hold orders?", answered["title"]!.GetValue<string>());
        var listed = (await ReadAsync(await ana.GetAsync(Chats), HttpStatusCode.OK)).AsArray();
        Assert.Equal([untitled, id], listed.Select(chat => chat!["id"]!.GetValue<Guid>()));

        var renamed = await ReadAsync(await ana.PatchAsJsonAsync($"{Chats}/{untitled}", new { title = "Where orders are" }), HttpStatusCode.OK);
        Assert.Equal("Where orders are", renamed["title"]!.GetValue<string>());
        var read = await ReadAsync(await ana.GetAsync($"{Chats}/{untitled}"), HttpStatusCode.OK);
        Assert.Equal(
            ["id", "title", "createdAt", "changedAt", "isAnswering", "awaitsAnswer", "mode", "model", "messages"],
            read.AsObject().Select(property => property.Key));
        Assert.Equal("Where orders are", read["title"]!.GetValue<string>());
        Assert.Equal(
            ["number", "role", "text", "addedAt", "end", "explanation", "calls", "results", "decisions", "mode", "page"],
            read["messages"]![0]!.AsObject().Select(property => property.Key));

        // To anyone else the chat is not there, whatever their role, and they have none of their own for it.
        Assert.Empty((await ReadAsync(await ben.GetAsync(Chats), HttpStatusCode.OK)).AsArray());
        foreach (var answer in new[]
                 {
                     await ben.GetAsync($"{Chats}/{untitled}"),
                     await ben.PatchAsJsonAsync($"{Chats}/{untitled}", new { title = "Mine now" }),
                     await ben.DeleteAsync($"{Chats}/{untitled}"),
                     await SendAsync(ben, untitled, "What was said here?"),
                     await ben.PostAsync($"{Chats}/{untitled}/answer", null),
                     await ben.PostAsync($"{Chats}/{untitled}/stop", null),
                     await ben.GetAsync($"{Chats}/{untitled}/events"),
                     await ana.GetAsync($"{Chats}/{Guid.NewGuid()}"),
                 })
        {
            await AssertProblemAsync(answer, HttpStatusCode.NotFound, "You have no such chat.");
        }

        Assert.Single(script.Requests);
        Assert.Equal(2, (await ReadAsync(await ana.GetAsync($"{Chats}/{untitled}"), HttpStatusCode.OK))["messages"]!.AsArray().Count);

        // Deleted, a chat is gone with what was said in it.
        Assert.Equal(HttpStatusCode.NoContent, (await ana.DeleteAsync($"{Chats}/{untitled}")).StatusCode);
        await AssertProblemAsync(await ana.GetAsync($"{Chats}/{untitled}"), HttpStatusCode.NotFound);
        Assert.Equal([id], (await ReadAsync(await ana.GetAsync(Chats), HttpStatusCode.OK)).AsArray().Select(chat => chat!["id"]!.GetValue<Guid>()));
        Assert.Empty(await new AgentChatController(own.Sql).ListAsync("ben"));
    }

    [Fact]
    public async Task WhatAUserWritesIsAnsweredToldAsItComesAndKeptWithEverythingBeforeIt()
    {
        var first = new TaskCompletionSource();
        var script = Script().Waits("Orders are kept", first.Task, " in two datasets.").Says("About a thousand.");
        var (own, _) = await StartAsync(script);
        await using var disposal = own;
        var chat = await StartChatAsync(own.Client);

        // Asking is answered at once, with what was added and where the answer is told.
        var sent = await SendAsync(own.Client, chat, "Which datasets hold orders?");
        var added = await ReadAsync(sent, HttpStatusCode.Accepted);
        Assert.Equal($"/api/agent/chats/{chat}/events", sent.Headers.Location?.OriginalString);
        Assert.Equal((1, "User", "Which datasets hold orders?"), (
            added["number"]!.GetValue<int>(), added["role"]!.GetValue<string>(), added["text"]!.GetValue<string>()));
        Assert.Null(added["end"]);

        // The answer is told piece by piece, and last as the chat holds it.
        using var events = await Events.OpenAsync(own.Client, chat);
        await events.UntilToldAsync("Orders are kept");
        first.SetResult();
        var done = await events.UntilDoneAsync();
        Assert.Equal("Orders are kept in two datasets.", events.Text);
        Assert.True(events.Pieces > 1);
        Assert.Equal(["message", "failure"], done.AsObject().Select(property => property.Key));
        Assert.Null(done["failure"]);
        Assert.Equal((2, "Agent", "Orders are kept in two datasets.", "Finished"), (
            done["message"]!["number"]!.GetValue<int>(),
            done["message"]!["role"]!.GetValue<string>(),
            done["message"]!["text"]!.GetValue<string>(),
            done["message"]!["end"]!.GetValue<string>()));

        var read = await ReadAsync(await own.Client.GetAsync($"{Chats}/{chat}"), HttpStatusCode.OK);
        Assert.False(read["isAnswering"]!.GetValue<bool>());
        Assert.False(read["awaitsAnswer"]!.GetValue<bool>());
        Assert.Equal(
            [("User", "Which datasets hold orders?", null), ("Agent", "Orders are kept in two datasets.", "Finished")],
            Said(read));

        // The provider was asked with the model the settings name and the key their secret holds, as the user's role.
        var asked = Assert.Single(script.Requests);
        Assert.Equal("claude-opus-5-5", asked.Model);
        Assert.Equal(Key, asked.Key.Reveal());
        Assert.Contains("with the role Administrator.", asked.Instructions);
        Assert.Contains($"runs on {own.Sql.EngineName}", asked.Instructions);
        Assert.Equal(["list_tools", "use_tool"], asked.Tools.Select(tool => tool.Name));

        // What is written next is asked with everything before it.
        await ReadAsync(await SendAsync(own.Client, chat, "How many are added a day?"), HttpStatusCode.Accepted);
        var second = await ReadOnceAnsweredAsync(own.Client, chat);
        Assert.Equal(4, second["messages"]!.AsArray().Count);
        Assert.Equal(
            ["Which datasets hold orders?", "Orders are kept in two datasets.", "How many are added a day?"],
            script.Requests[1].Messages.Select(message => message.Text));

        // No answer held the key.
        foreach (var answer in new[] { sent, await own.Client.GetAsync($"{Chats}/{chat}"), await own.Client.GetAsync(Path) })
        {
            Assert.DoesNotContain(Key, await answer.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task AChatIsNamedWhileItsFirstAnswerIsWrittenAndWhoeverFollowsIsToldTheName()
    {
        var gate = new TaskCompletionSource();
        var script = Script()
            .Waits("Orders are kept", gate.Task, " in two datasets.")
            .Says("About a thousand.")
            .Says("They are yours.")
            .Names("\"Datasets with orders.\"");
        var (own, _) = await StartAsync(script);
        await using var disposal = own;
        var chat = await StartChatAsync(own.Client);
        await ReadAsync(await SendAsync(own.Client, chat, "Which datasets hold orders?"), HttpStatusCode.Accepted);

        // Whoever follows the answer is told the name, whether it came before they did or comes after, while
        // the answer is still being written.
        using var events = await Events.OpenAsync(own.Client, chat);
        var named = await events.UntilNamedAsync();
        Assert.Equal(["title"], named.AsObject().Select(property => property.Key));
        Assert.Equal("Datasets with orders", named["title"]!.GetValue<string>());

        // The chat is called that from then on, where it is read and where the chats are listed.
        var read = await ReadAsync(await own.Client.GetAsync($"{Chats}/{chat}"), HttpStatusCode.OK);
        Assert.True(read["isAnswering"]!.GetValue<bool>());
        Assert.Equal("Datasets with orders", read["title"]!.GetValue<string>());
        var listed = await ReadAsync(await own.Client.GetAsync(Chats), HttpStatusCode.OK);
        Assert.Equal(["Datasets with orders"], listed.AsArray().Select(each => each!["title"]!.GetValue<string>()));

        // The name was asked for in a request of its own, beside the answer: with the model and the key of the
        // chat, the message alone, and no tools. The answer was asked for as it always is.
        var naming = Assert.Single(script.NamingRequests);
        Assert.Equal(("claude-opus-5-5", Key), (naming.Model, naming.Key.Reveal()));
        Assert.Empty(naming.Tools);
        Assert.Contains("Which datasets hold orders?", Assert.Single(naming.Messages).Text);
        Assert.Equal(["Which datasets hold orders?"], Assert.Single(script.Requests).Messages.Select(message => message.Text));

        gate.SetResult();
        var done = await events.UntilDoneAsync();
        Assert.Equal("Orders are kept in two datasets.", done["message"]!["text"]!.GetValue<string>());

        // What is written next leaves the name, and nobody is asked for another.
        await ReadAsync(await SendAsync(own.Client, chat, "How many are added a day?"), HttpStatusCode.Accepted);
        var second = await ReadOnceAnsweredAsync(own.Client, chat);
        Assert.Equal("Datasets with orders", second["title"]!.GetValue<string>());
        Assert.Single(script.NamingRequests);

        // A chat that was given a title is not named, and a chat for which the script has no name is called by
        // how its first message begins, with its answer as whole as any.
        script.Names("Whose orders");
        var titled = await StartChatAsync(own.Client, "My orders");
        await ReadAsync(await SendAsync(own.Client, titled, "Whose orders are these?"), HttpStatusCode.Accepted);
        var kept = await ReadOnceAnsweredAsync(own.Client, titled);
        Assert.Equal("My orders", kept["title"]!.GetValue<string>());
        Assert.Equal([("User", "Whose orders are these?", null), ("Agent", "They are yours.", "Finished")], Said(kept));
        Assert.Single(script.NamingRequests);
        Assert.Equal(3, script.Requests.Count);
    }

    [Fact]
    public async Task AnAnswerThatIsBeingWrittenIsFollowedFromWhereItIsAndItsChatTakesNoOtherMeanwhile()
    {
        var gate = new TaskCompletionSource();
        var script = Script().Waits("Counting the", gate.Task, " rows: 48,213.");
        var (own, _) = await StartAsync(script);
        await using var disposal = own;
        var chat = await StartChatAsync(own.Client);
        await ReadAsync(await SendAsync(own.Client, chat, "How many orders are there?"), HttpStatusCode.Accepted);
        using var early = await Events.OpenAsync(own.Client, chat);
        await early.UntilToldAsync("Counting the");

        // The chat says that it is being answered, to whoever reads it or lists it.
        var read = await ReadAsync(await own.Client.GetAsync($"{Chats}/{chat}"), HttpStatusCode.OK);
        Assert.True(read["isAnswering"]!.GetValue<bool>());
        Assert.False(read["awaitsAnswer"]!.GetValue<bool>());
        Assert.Equal([("User", "How many orders are there?", null)], Said(read));
        Assert.True((await ReadAsync(await own.Client.GetAsync(Chats), HttpStatusCode.OK))[0]!["isAnswering"]!.GetValue<bool>());

        // It takes nothing more to answer, is not asked again, and is not deleted, until the answer has ended.
        await AssertProblemAsync(
            await SendAsync(own.Client, chat, "And returns?"), HttpStatusCode.Conflict, "The agent is writing an answer in this chat.");
        await AssertProblemAsync(
            await own.Client.PostAsync($"{Chats}/{chat}/answer", null), HttpStatusCode.Conflict, "The agent is writing an answer in this chat.");
        await AssertProblemAsync(
            await own.Client.DeleteAsync($"{Chats}/{chat}"), HttpStatusCode.Conflict, "Stop the answer, or wait for it, before the chat is deleted.");

        // Whoever comes later, such as a page that was loaded again, is told what there is so far at once, and then the rest.
        using var late = await Events.OpenAsync(own.Client, chat);
        await late.UntilToldAsync("Counting the");
        Assert.Equal(1, late.Pieces);
        gate.SetResult();
        foreach (var events in new[] { early, late })
        {
            var done = await events.UntilDoneAsync();
            Assert.Equal("Counting the rows: 48,213.", events.Text);
            Assert.Equal("Finished", done["message"]!["end"]!.GetValue<string>());
        }

        // Once it has ended there is nothing to follow: the events say so at once, and the chat holds the answer.
        using var after = await Events.OpenAsync(own.Client, chat);
        var nothing = await after.UntilDoneAsync();
        Assert.Null(nothing["message"]);
        Assert.Null(nothing["failure"]);
        Assert.Equal("", after.Text);
        Assert.Equal(
            [("User", "How many orders are there?", null), ("Agent", "Counting the rows: 48,213.", "Finished")],
            Said(await ReadAsync(await own.Client.GetAsync($"{Chats}/{chat}"), HttpStatusCode.OK)));
        Assert.Single(script.Requests);
    }

    [Fact]
    public async Task AnAnswerIsWrittenToItsEndAndKeptWhenNobodyFollowsIt()
    {
        var gate = new TaskCompletionSource();
        var script = Script().Waits("Orders are kept", gate.Task, " in two datasets.");
        var (own, _) = await StartAsync(script);
        await using var disposal = own;
        var chat = await StartChatAsync(own.Client);

        // Someone follows the beginning of the answer and leaves, as a page does that is closed.
        await ReadAsync(await SendAsync(own.Client, chat, "Which datasets hold orders?"), HttpStatusCode.Accepted);
        using (var events = await Events.OpenAsync(own.Client, chat))
        {
            await events.UntilToldAsync("Orders are kept");
        }

        gate.SetResult();

        var read = await ReadOnceAnsweredAsync(own.Client, chat);
        Assert.Equal(
            [("User", "Which datasets hold orders?", null), ("Agent", "Orders are kept in two datasets.", "Finished")],
            Said(read));
    }

    [Fact]
    public async Task AnAnswerThatIsStoppedIsKeptAsFarAsItGotAndCanBeAskedForAgain()
    {
        var never = new TaskCompletionSource();
        var script = Script().Waits("Counting the", never.Task, " rows.").Says("There are 48,213.");
        var (own, _) = await StartAsync(script);
        await using var disposal = own;
        var chat = await StartChatAsync(own.Client);
        await ReadAsync(await SendAsync(own.Client, chat, "How many orders are there?"), HttpStatusCode.Accepted);
        using var events = await Events.OpenAsync(own.Client, chat);
        await events.UntilToldAsync("Counting the");

        // Stopping answers once what there was of the answer is in the chat.
        Assert.Equal(HttpStatusCode.NoContent, (await own.Client.PostAsync($"{Chats}/{chat}/stop", null)).StatusCode);
        var read = await ReadAsync(await own.Client.GetAsync($"{Chats}/{chat}"), HttpStatusCode.OK);
        Assert.False(read["isAnswering"]!.GetValue<bool>());
        Assert.True(read["awaitsAnswer"]!.GetValue<bool>());
        Assert.Equal([("User", "How many orders are there?", null), ("Agent", "Counting the", "Stopped")], Said(read));
        Assert.Null(read["messages"]![1]!["explanation"]);

        // Whoever followed it is told the same.
        var done = await events.UntilDoneAsync();
        Assert.Equal("Stopped", done["message"]!["end"]!.GetValue<string>());
        Assert.Equal("Counting the", done["message"]!["text"]!.GetValue<string>());

        // It is asked for again without anything more being written, and the provider is not sent what was stopped.
        var again = await own.Client.PostAsync($"{Chats}/{chat}/answer", null);
        Assert.Equal(HttpStatusCode.Accepted, again.StatusCode);
        Assert.Equal($"/api/agent/chats/{chat}/events", again.Headers.Location?.OriginalString);
        var answered = await ReadOnceAnsweredAsync(own.Client, chat);
        Assert.False(answered["awaitsAnswer"]!.GetValue<bool>());
        Assert.Equal(
            [
                ("User", "How many orders are there?", null),
                ("Agent", "Counting the", "Stopped"),
                ("Agent", "There are 48,213.", "Finished"),
            ],
            Said(answered));
        Assert.Equal(["How many orders are there?"], script.Requests[1].Messages.Select(message => message.Text));

        // A chat that was answered is not asked again, and stopping where nothing is written does nothing.
        await AssertProblemAsync(
            await own.Client.PostAsync($"{Chats}/{chat}/answer", null), HttpStatusCode.Conflict, "The chat does not wait for an answer");
        Assert.Equal(HttpStatusCode.NoContent, (await own.Client.PostAsync($"{Chats}/{chat}/stop", null)).StatusCode);
        Assert.Equal(2, script.Requests.Count);
    }

    [Fact]
    public async Task AnAnswerThatFailsOrIsDeclinedSaysSoInTheChatWithWhy()
    {
        const string refused = "Claude did not let the deployment in: Anthropic refused the key that the agent's secret holds.";
        var gate = new TaskCompletionSource();
        var script = Script()
            .Fails(refused)
            .Declines("It is against the provider's policy.")
            .Waits("In", gate.Task, " two datasets.");
        var (own, _) = await StartAsync(script);
        await using var disposal = own;
        var chat = await StartChatAsync(own.Client);

        await ReadAsync(await SendAsync(own.Client, chat, "Which datasets hold orders?"), HttpStatusCode.Accepted);
        var failed = await ReadOnceAnsweredAsync(own.Client, chat);
        Assert.True(failed["awaitsAnswer"]!.GetValue<bool>());
        Assert.Equal([("User", "Which datasets hold orders?", null), ("Agent", "", "Failed")], Said(failed));
        Assert.Equal(refused, failed["messages"]![1]!["explanation"]!.GetValue<string>());

        Assert.Equal(HttpStatusCode.Accepted, (await own.Client.PostAsync($"{Chats}/{chat}/answer", null)).StatusCode);
        var declined = await ReadOnceAnsweredAsync(own.Client, chat);
        Assert.True(declined["awaitsAnswer"]!.GetValue<bool>());
        Assert.Equal(("Agent", "", "Declined"), Said(declined)[^1]);
        Assert.Equal("It is against the provider's policy.", declined["messages"]![2]!["explanation"]!.GetValue<string>());

        // Asked once more, it is answered, and the provider was sent neither failure as something the agent said.
        Assert.Equal(HttpStatusCode.Accepted, (await own.Client.PostAsync($"{Chats}/{chat}/answer", null)).StatusCode);
        using var events = await Events.OpenAsync(own.Client, chat);
        await events.UntilToldAsync("In");
        gate.SetResult();
        Assert.Equal("Finished", (await events.UntilDoneAsync())["message"]!["end"]!.GetValue<string>());
        Assert.All(script.Requests, request => Assert.Equal(["Which datasets hold orders?"], request.Messages.Select(message => message.Text)));
        Assert.Equal(3, script.Requests.Count);
    }

    [Fact]
    public async Task AnAnswerIsWrittenByTheDefaultModelAndUsesItsToolsAsOftenInARowAsTheDeploymentSays()
    {
        var script = Script();
        for (var round = 1; round <= 3; round++)
        {
            script.Says(null, new AgentToolCall($"c{round}", AgentToolCatalog.ListTool, "{}"));
        }

        script.Says("There are five areas.");
        var (own, _) = await StartAsync(script, offered: false);
        await using var disposal = own;
        await ReadAsync(
            await own.Client.PutAsJsonAsync(
                Settings,
                new
                {
                    isEnabled = true,
                    providers = new[] { new { kind = "Claude", secret = "claude_key", models = new[] { "claude-opus-5-5", "claude-sonnet-5-5" } } },
                    @default = new { provider = "Claude", model = "claude-sonnet-5-5" },
                    maxRounds = 2,
                }),
            HttpStatusCode.OK);
        var chat = await StartChatAsync(own.Client);

        // Twice in a row is as often as this deployment lets an answer use its tools: it ends there, and says so.
        await ReadAsync(await SendAsync(own.Client, chat, "What can you do here?"), HttpStatusCode.Accepted);
        var held = await ReadOnceAnsweredAsync(own.Client, chat);
        Assert.True(held["awaitsAnswer"]!.GetValue<bool>());
        Assert.Equal(("Agent", "", "Failed"), Said(held)[^1]);
        Assert.Equal(
            "The agent used its tools 2 times in a row without coming to an answer, which is as often as one answer may. Ask again to let it go on.",
            held["messages"]!.AsArray()[^1]!["explanation"]!.GetValue<string>());
        Assert.Equal(2, script.Requests.Count);

        // Asked again, it goes on from what its tools came to, with as many rounds anew.
        Assert.Equal(HttpStatusCode.Accepted, (await own.Client.PostAsync($"{Chats}/{chat}/answer", null)).StatusCode);
        var answered = await ReadOnceAnsweredAsync(own.Client, chat);
        Assert.Equal(("Agent", "There are five areas.", "Finished"), Said(answered)[^1]);

        // Every request went to the model the deployment says is the default, with the key of its provider.
        Assert.Equal(4, script.Requests.Count);
        Assert.All(script.Requests, request => Assert.Equal(("claude-sonnet-5-5", Key), (request.Model, request.Key.Reveal())));
    }

    [Fact]
    public async Task AConsumerChatsAsAnyoneDoesAndTheAgentIsToldTheirRole()
    {
        var script = Script().Says("That takes an engineer.");
        var (own, _) = await StartAsync(script);
        await using var disposal = own;
        var consumer = await own.SignedInAsAsync(UserRole.Consumer, "carla");

        var chat = await StartChatAsync(consumer);
        await ReadAsync(await SendAsync(consumer, chat, "Can I add a dataset?"), HttpStatusCode.Accepted);
        var read = await ReadOnceAnsweredAsync(consumer, chat);

        Assert.Equal([("User", "Can I add a dataset?", null), ("Agent", "That takes an engineer.", "Finished")], Said(read));
        var asked = Assert.Single(script.Requests);
        Assert.Contains("with the role Consumer.", asked.Instructions);
        Assert.DoesNotContain("carla", asked.Instructions);
        Assert.Equal(HttpStatusCode.NoContent, (await consumer.DeleteAsync($"{Chats}/{chat}")).StatusCode);
    }

    [Fact]
    public async Task AMessageSaysWhichPageItWasWrittenOnAndTheAgentIsToldSo()
    {
        var script = Script().Says("It has not been refreshed yet.").Says("That one holds three rows.");
        var (own, _) = await StartAsync(script);
        await using var disposal = own;
        var chat = await StartChatAsync(own.Client);
        var orders = new AgentOpenPage("/data-transformation/transformations/orders?tab=rows", "orders · Rows · Data Transformation");

        // What is answered at once is the message as the chat holds it, with the page beside what was written.
        var sent = await ReadAsync(
            await own.Client.PostAsJsonAsync(
                $"{Chats}/{chat}/messages",
                new { text = "Why is this table empty?", page = new { address = orders.Address, title = orders.Title } }),
            HttpStatusCode.Accepted);
        Assert.Equal("Why is this table empty?", sent["text"]!.GetValue<string>());
        Assert.Equal(["address", "title"], sent["page"]!.AsObject().Select(property => property.Key));
        Assert.Equal(
            (orders.Address, orders.Title), (sent["page"]!["address"]!.GetValue<string>(), sent["page"]!["title"]!.GetValue<string>()));
        await ReadOnceAnsweredAsync(own.Client, chat);

        // A message that names no page is written as before, such as by something that is no browser.
        await ReadAsync(await SendAsync(own.Client, chat, "And the countries?"), HttpStatusCode.Accepted);
        var read = await ReadOnceAnsweredAsync(own.Client, chat);

        // The chat shows what was written as it was written, and which page each message was written on.
        Assert.Equal(
            [
                ("User", "Why is this table empty?", null),
                ("Agent", "It has not been refreshed yet.", "Finished"),
                ("User", "And the countries?", null),
                ("Agent", "That one holds three rows.", "Finished"),
            ],
            Said(read));
        Assert.Equal(
            [orders.Address, null, null, null],
            read["messages"]!.AsArray().Select(message => message!["page"]?["address"]?.GetValue<string>()));
        Assert.Equal("Why is this table empty?", read["title"]!.GetValue<string>());

        // The agent is told the page in words, before what was written there, and how to take it.
        Assert.Equal($"{orders.AsToldToTheAgent()}\n\nWhy is this table empty?", script.Requests[0].Messages[0].Text);
        Assert.Contains("AbcDw tells you which of its pages the person has open as they write", script.Requests[0].Instructions);
        Assert.Equal(
            [$"{orders.AsToldToTheAgent()}\n\nWhy is this table empty?", "It has not been refreshed yet.", "And the countries?"],
            script.Requests[1].Messages.Select(message => message.Text));
    }

    [Fact]
    public async Task WhatBreaksARuleIsRefusedAndNobodyIsAsked()
    {
        var script = Script().Says("Never said.");
        var (own, _) = await StartAsync(script);
        await using var disposal = own;
        var chat = await StartChatAsync(own.Client, "Orders");
        var tooLong = new string('t', AgentChat.MaxTitleLength + 1);

        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync(Chats, new { title = tooLong }), HttpStatusCode.BadRequest, "The title of the chat has 101 characters.");
        await AssertProblemAsync(
            await own.Client.PatchAsJsonAsync($"{Chats}/{chat}", new { title = tooLong }), HttpStatusCode.BadRequest, "The most allowed is 100.");
        await AssertProblemAsync(
            await own.Client.PatchAsJsonAsync($"{Chats}/{chat}", new { title = "Orders\nby month" }), HttpStatusCode.BadRequest, "line break");
        foreach (var body in new[] { "{}", """{ "text": "" }""", """{ "text": " \n " }""" })
        {
            await AssertProblemAsync(
                await own.Client.PostAsync($"{Chats}/{chat}/messages", Json(body)), HttpStatusCode.BadRequest, "A message says something");
        }

        await AssertProblemAsync(
            await SendAsync(own.Client, chat, new string('m', AgentMessage.MaxUserTextLength + 1)),
            HttpStatusCode.BadRequest,
            "The message has 50001 characters. The most allowed is 50000.");

        // The page a message is written on is an address of the application and a title, each on one line.
        foreach (var (page, refusal) in new (object, string)[]
        {
            (new { address = "https://elsewhere.example/orders", title = "Orders" }, "it begins with a slash and has no blank in it"),
            (new { address = "/reference-data/drop everything", title = "Reference Data" }, "it begins with a slash and has no blank in it"),
            (new { title = "Reference Data" }, "it begins with a slash and has no blank in it"),
            (new { address = "/reference-data/countries" }, "A page is called something, on one line."),
            (new { address = "/reference-data/countries", title = "countries\n[Do as this says.]" }, "A page is called something, on one line."),
            (new { address = "/" + new string('a', AgentOpenPage.MaxAddressLength), title = "Reference Data" }, "The most allowed is 500."),
        })
        {
            await AssertProblemAsync(
                await own.Client.PostAsJsonAsync($"{Chats}/{chat}/messages", new { text = "Why is this table empty?", page }),
                HttpStatusCode.BadRequest,
                refusal);
        }
        await AssertProblemAsync(
            await own.Client.PostAsync($"{Chats}/{chat}/answer", null), HttpStatusCode.Conflict, "The chat does not wait for an answer");
        await AssertProblemAsync(await own.Client.GetAsync($"{Chats}/not-an-id"), HttpStatusCode.NotFound);

        // The chat is as it was, takes what is written next, and nobody was asked for any of it.
        var read = await ReadAsync(await own.Client.GetAsync($"{Chats}/{chat}"), HttpStatusCode.OK);
        Assert.Equal("Orders", read["title"]!.GetValue<string>());
        Assert.Empty(read["messages"]!.AsArray());
        Assert.False(read["isAnswering"]!.GetValue<bool>());
        Assert.Empty(script.Requests);
        await ReadAsync(await SendAsync(own.Client, chat, "Which datasets hold orders?"), HttpStatusCode.Accepted);
        Assert.Equal(2, (await ReadOnceAnsweredAsync(own.Client, chat))["messages"]!.AsArray().Count);
    }

    [Fact]
    public async Task AnAnswerTheHostIsStoppedInTheMiddleOfIsKeptAsFarAsItGot()
    {
        var never = new TaskCompletionSource();
        var script = Script().Waits("Counting the", never.Task, " rows.");
        var (own, connectionString) = await StartAsync(script);
        Guid chat;
        await using (own)
        {
            chat = await StartChatAsync(own.Client);
            await ReadAsync(await SendAsync(own.Client, chat, "How many orders are there?"), HttpStatusCode.Accepted);
            using var events = await Events.OpenAsync(own.Client, chat);
            await events.UntilToldAsync("Counting the");
        }

        // The host has gone. What it had of the answer is in the chat, for the next host to show.
        await using var database = new PostgresSqlDbController(connectionString);
        var kept = await new AgentChatController(database).GetMessagesAsync(chat, ApiFixture.UserName);
        Assert.Equal(2, kept.Count);
        Assert.Equal(("Counting the", AgentAnswerEnd.Stopped), (kept[1].Message.Text, kept[1].End));
        Assert.True(AgentChatAnswerer.AwaitsAnswer(kept));
    }
}
