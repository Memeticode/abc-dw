using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// The agent's tools for reference data, through the API: what the agent is listed, and that
/// what a tool reads is what the API answers the chat's user, by the endpoint itself. A
/// deployment has one agent, so each test runs an API over a database of its own. What
/// answers is a script, which makes the calls a model would: nobody is asked over the network.
/// </summary>
[Collection(AgentToolTests.Name)]
public sealed class ReferenceAgentToolApiTests(ApiFixture api) : AgentApiTests(api)
{
    [Fact]
    public async Task TheAgentIsListedTheReferenceToolsAndReadsWithThemWhatTheApiAnswersItsUser()
    {
        var script = Script()
            .Says("Let me see what I can do.", List("c1"))
            .Says(null, List("c2", "reference_data"))
            .Says(
                null,
                Use("c3", "reference_list"),
                Use("c4", "reference_get", """{"id":"countries"}"""),
                Use("c5", "reference_rows", """{"id":"countries","limit":2,"sort":"-rank","filter":["label:Contains:e","rank:GreaterThan:1"]}"""))
            .Says(
                null,
                Use("c6", "reference_row_history", """{"id":"countries","key":["code:NO"]}"""),
                Use("c7", "reference_changes", """{"id":"countries","limit":2,"offset":1}"""),
                Use("c8", "reference_definition_changes", """{"id":"countries"}"""))
            .Says("There are three countries.");
        await using var own = await StartAsync(script);
        await CreateCountriesAsync(own.Client);

        var chat = await AskAsync(own.Client, "Which countries are there?");

        // The provider is sent the same two tools in every round, and none of the deployment's own.
        Assert.Equal(5, script.Requests.Count);
        Assert.All(script.Requests, request => Assert.Equal(["list_tools", "use_tool"], request.Tools.Select(tool => tool.Name)));
        Assert.Contains("You have two tools.", script.Requests[0].Instructions);
        Assert.Contains("- Reference data: the references of the deployment", script.Requests[0].Instructions);

        // Asked what it can do, the agent is listed the tools for reference data, and then what each takes.
        var listed = JsonNode.Parse(Assert.Single(Results(script.Requests[1])).Content)!;
        Assert.Equal(Areas, listed["areas"]!.AsArray().Select(each => each!["area"]!.GetValue<string>()));
        var area = listed["areas"]![0]!;
        Assert.Equal([.. ReadingTools, .. ChangingTools], area["tools"]!.AsArray().Select(tool => tool!["name"]!.GetValue<string>()));
        var inFull = JsonNode.Parse(Assert.Single(Results(script.Requests[2])).Content)!;
        Assert.Equal([.. ReadingTools, .. ChangingTools], Listed(inFull.ToJsonString()));

        // A tool that changes something is marked as one, and a tool that reads is not.
        Assert.All(inFull["tools"]!.AsArray().Take(ReadingTools.Length), tool => Assert.Null(tool!["changes"]));
        Assert.All(inFull["tools"]!.AsArray().Skip(ReadingTools.Length), tool => Assert.True(tool!["changes"]!.GetValue<bool>()));
        var rowsTool = inFull["tools"]![2]!;
        Assert.Equal(["id", "limit", "offset", "sort", "filter"], rowsTool["input"]!["properties"]!.AsObject().Select(property => property.Key));
        Assert.Equal(["id"], rowsTool["input"]!["required"]!.AsArray().Select(name => name!.GetValue<string>()));
        Assert.Contains("Contains, StartsWith, IsNull, and IsNotNull", rowsTool["how"]!.GetValue<string>());
        Assert.Equal(100, rowsTool["input"]!["properties"]!["limit"]!["maximum"]!.GetValue<int>());

        // What a tool reads is what the API answers the same user for the same request, to the letter.
        async Task AssertReadsAsync(AgentToolResult result, string path)
        {
            Assert.False(result.IsError, result.Content);
            Assert.Equal(await own.Client.GetStringAsync(path), result.Content);
        }

        var read = Results(script.Requests[3]);
        Assert.Equal(["c3", "c4", "c5"], read.Select(result => result.CallId));
        await AssertReadsAsync(read[0], "/api/references");
        await AssertReadsAsync(read[1], "/api/references/countries");
        await AssertReadsAsync(read[2], "/api/references/countries/rows?limit=2&sort=-rank&filter=label:Contains:e&filter=rank:GreaterThan:1");
        var rows = JsonNode.Parse(read[2].Content)!;
        Assert.Equal(["DK", "SE"], Column(rows, "code"));
        Assert.Equal(2, rows["totalRowCount"]!.GetValue<int>());

        var history = Results(script.Requests[4]);
        await AssertReadsAsync(history[0], "/api/references/countries/rows/history?key=code:NO");
        await AssertReadsAsync(history[1], "/api/references/countries/changes?limit=2&offset=1");
        await AssertReadsAsync(history[2], "/api/references/countries/definition-changes");
        Assert.Equal(["Norge", "Norway"], Column(JsonNode.Parse(history[0].Content)!, "label"));

        // The chat holds all of it: what the agent said in each round, the tools it used, and what they came to.
        var messages = chat["messages"]!.AsArray();
        Assert.Equal(
            ["User", "Agent", "Tool", "Agent", "Tool", "Agent", "Tool", "Agent", "Tool", "Agent"],
            messages.Select(message => message!["role"]!.GetValue<string>()));
        Assert.Equal(
            [null, "CallsTools", null, "CallsTools", null, "CallsTools", null, "CallsTools", null, "Finished"],
            messages.Select(message => message!["end"]?.GetValue<string>()));
        Assert.Equal(
            ["number", "role", "text", "addedAt", "end", "explanation", "calls", "results", "decisions", "mode", "page"],
            messages[1]!.AsObject().Select(property => property.Key));
        Assert.Equal("Let me see what I can do.", messages[1]!["text"]!.GetValue<string>());

        // A use of a tool is shown as the tool it used, with what that does and what it was given.
        var listing = Assert.Single(messages[1]!["calls"]!.AsArray())!;
        Assert.Equal(["id", "tool", "does", "input", "changes", "preview", "keepsWhy"], listing.AsObject().Select(property => property.Key));
        Assert.Equal(("c1", "list_tools", "Lists what the agent can do for you here.", "{}"), (
            listing["id"]!.GetValue<string>(), listing["tool"]!.GetValue<string>(), listing["does"]!.GetValue<string>(),
            listing["input"]!.GetValue<string>()));
        var uses = messages[5]!["calls"]!.AsArray();
        Assert.Equal(["reference_list", "reference_get", "reference_rows"], uses.Select(call => call!["tool"]!.GetValue<string>()));
        Assert.Equal("""{"id":"countries"}""", uses[1]!["input"]!.GetValue<string>());
        Assert.StartsWith("Reads the definition of one reference", uses[1]!["does"]!.GetValue<string>());
        Assert.Empty(messages[5]!["results"]!.AsArray());

        var shown = messages[6]!["results"]!.AsArray();
        Assert.Equal(["callId", "isError", "content", "isCut", "isProposal", "isChange"], shown[0]!.AsObject().Select(property => property.Key));
        Assert.Equal(["c3", "c4", "c5"], shown.Select(result => result!["callId"]!.GetValue<string>()));
        Assert.Equal(read[2].Content, shown[2]!["content"]!.GetValue<string>());
        Assert.All(shown, result => Assert.False(result!["isError"]!.GetValue<bool>() || result["isCut"]!.GetValue<bool>()));
        Assert.Empty(messages[6]!["calls"]!.AsArray());
        Assert.Equal("", messages[6]!["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task ACallThatTheDeploymentRefusesIsAnsweredWithWhyForTheAgentToCorrect()
    {
        var script = Script()
            .Says(
                null,
                Use("c1", "reference_get", """{"id":"nothing"}"""),
                Use("c2", "reference_rows", """{"id":"countries","limit":500}"""),
                Use("c3", "reference_rows", """{"id":"countries","filter":["label:Like:nor"]}"""),
                Use("c4", "reference_rows", """{"id":"countries","filter":["colour:Equal:red"]}"""),
                Use("c5", "reference_row_history", """{"id":"countries","key":["NO"]}"""),
                Use("c6", "reference_rows", """{"id":"countries","limit":"many"}"""),
                Use("c7", "reference_get"),
                Use("c8", "reference_nothing", """{"id":"countries"}"""),
                Use("c9", "reference_rows", """{"id":"countries","limit":{"at":"most"}}"""))
            .Says("I could not read that.");
        await using var own = await StartAsync(script);
        await CreateCountriesAsync(own.Client);

        var chat = await AskAsync(own.Client, "Tell me about nothing.");

        var refused = Results(script.Requests[1]);
        Assert.All(refused, result => Assert.True(result.IsError, result.Content));
        Assert.Equal(
            [
                "Reference 'nothing' does not exist.",
                "'limit' is from 1 to 100. To read more, read the next page with 'offset'.",
                "'Like' is not a filter operator. The operators are: Equal, NotEqual, LessThan, LessThanOrEqual, GreaterThan, GreaterThanOrEqual, Contains, StartsWith, IsNull, IsNotNull.",
                "Reference 'countries' has no column named 'colour'.",
                "The key 'NO' must be given as column:value.",
                "'limit' must be a whole number, but it is 'many'.",
                "The tool 'reference_get' needs 'id'. It takes: id.",
                "There is no tool 'reference_nothing'. Call list_tools for the tools there are.",
                "'limit' is a text, a number, or a list of them.",
            ],
            refused.Select(result => result.Content));

        // The chat shows each as what went wrong, and the agent went on to its answer.
        Assert.All(chat["messages"]![2]!["results"]!.AsArray(), result => Assert.True(result!["isError"]!.GetValue<bool>()));
        Assert.Equal("Finished", chat["messages"]![3]!["end"]!.GetValue<string>());
        Assert.Equal("reference_nothing", chat["messages"]![1]!["calls"]![7]!["tool"]!.GetValue<string>());
        Assert.Null(chat["messages"]![1]!["calls"]![7]!["does"]);
    }

    [Fact]
    public async Task AToolIsRunAsTheChatsUserWithTheirRoleAndNoLongerOnceTheyAreKeptOut()
    {
        var script = Script()
            .Says(null, List("c1"), Use("c2", "reference_rows", """{"id":"countries","limit":1}"""))
            .Says("One of three.")
            .Says(null, Use("c3", "reference_list"))
            .Says("I can no longer read for you.");
        var keptOut = false;
        HttpClient? administrator = null;
        var provider = new Hooked(script, async asked =>
        {
            // While the second answer is under way, an administrator keeps its user from signing in.
            if (asked == 3 && !keptOut)
            {
                keptOut = true;
                await ReadAsync(
                    await administrator!.PutAsJsonAsync("/api/administration/users/carla", new { role = "Consumer", isEnabled = false }),
                    HttpStatusCode.OK);
            }
        });
        await using var own = await StartAsync(provider);
        administrator = own.Client;
        await CreateCountriesAsync(own.Client);
        var consumer = await own.SignedInAsAsync(UserRole.Consumer, "carla");

        // A consumer is listed every tool that reads and none that changes something, and reads with them.
        var chat = await AskAsync(consumer, "How many countries are there?");
        var results = Results(script.Requests[1]);
        Assert.Equal(ReadingTools, Listed(results[0].Content));
        Assert.False(results[1].IsError, results[1].Content);
        Assert.Equal(3, JsonNode.Parse(results[1].Content)!["totalRowCount"]!.GetValue<int>());
        Assert.Contains("with the role Consumer.", script.Requests[0].Instructions);
        Assert.DoesNotContain("carla", script.Requests[0].Instructions);
        Assert.Equal("Finished", chat["messages"]!.AsArray()[^1]!["end"]!.GetValue<string>());

        // Kept out in the middle of an answer, nothing more is read for them, whatever the agent calls.
        var id = chat["id"]!.GetValue<Guid>();
        await ReadAsync(await consumer.PostAsJsonAsync($"{Chats}/{id}/messages", new { text = "And which references?" }), HttpStatusCode.Accepted);
        var kept = await WaitForAsync(own, id, "carla", count: 8);
        var refused = Assert.Single(Results(script.Requests[3]));
        Assert.True(refused.IsError);
        Assert.Equal("The person whose chat this is may no longer sign in, so nothing is read or done for them.", refused.Content);
        Assert.Equal(AgentAnswerEnd.Finished, kept[^1].End);
    }

    [Fact]
    public async Task EachMessageOfAnAnswerIsToldAsItIsKeptBetweenTheTextOfTheRounds()
    {
        var script = Script()
            .Says("Let me look.", Use("c1", "reference_list"))
            .Says("There is one.");
        var following = new TaskCompletionSource();
        var provider = new Hooked(script, async asked =>
        {
            if (asked == 1)
            {
                await following.Task.WaitAsync(Patience);
            }
        });
        await using var own = await StartAsync(provider);
        await CreateCountriesAsync(own.Client);
        var chat = (await ReadAsync(await own.Client.PostAsJsonAsync(Chats, new { }), HttpStatusCode.Created))["id"]!.GetValue<Guid>();
        await ReadAsync(
            await own.Client.PostAsJsonAsync($"{Chats}/{chat}/messages", new { text = "Which references are there?" }), HttpStatusCode.Accepted);

        using var response = await own.Client.SendAsync(
            new HttpRequestMessage(HttpMethod.Get, $"{Chats}/{chat}/events"), HttpCompletionOption.ResponseHeadersRead);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(), Encoding.UTF8);
        following.SetResult();
        var events = new List<(string Name, JsonNode Data)>();
        string? name = null;
        while (events.Count == 0 || events[^1].Name != "done")
        {
            var line = await reader.ReadLineAsync().WaitAsync(Patience) ?? throw new InvalidOperationException("The events ended early.");
            if (line.StartsWith("event: ", StringComparison.Ordinal))
            {
                name = line["event: ".Length..];
            }
            else if (line.StartsWith("data: ", StringComparison.Ordinal))
            {
                events.Add((name!, JsonNode.Parse(line["data: ".Length..])!));
            }
        }

        // The text of a round, then the message it became, then what its tools came to, and so on to the end.
        var kinds = events.Select(told => told.Name).ToList();
        var firstMessage = kinds.IndexOf("message");
        Assert.True(firstMessage > 0);
        Assert.All(kinds.Take(firstMessage), kind => Assert.Equal("text", kind));
        Assert.Equal("Let me look.", string.Concat(events.Take(firstMessage).Select(told => told.Data["text"]!.GetValue<string>())));
        Assert.Equal("message", kinds[firstMessage + 1]);
        var said = events[firstMessage].Data;
        Assert.Equal((2, "Agent", "CallsTools", "reference_list"), (
            said["number"]!.GetValue<int>(), said["role"]!.GetValue<string>(), said["end"]!.GetValue<string>(),
            said["calls"]![0]!["tool"]!.GetValue<string>()));
        var found = events[firstMessage + 1].Data;
        Assert.Equal((3, "Tool", "c1"), (
            found["number"]!.GetValue<int>(), found["role"]!.GetValue<string>(), found["results"]![0]!["callId"]!.GetValue<string>()));
        Assert.Contains("countries", found["results"]![0]!["content"]!.GetValue<string>());

        // What is told after belongs to the next message: the text begins anew.
        var rest = events.Skip(firstMessage + 2).ToList();
        Assert.Equal("There is one.", string.Concat(rest.Where(told => told.Name == "text").Select(told => told.Data["text"]!.GetValue<string>())));
        Assert.Equal((4, "Finished"), (
            rest[^1].Data["message"]!["number"]!.GetValue<int>(), rest[^1].Data["message"]!["end"]!.GetValue<string>()));
    }

    /// <summary>Reads the messages of a chat from the database, again and again, until it holds so many.</summary>
    private static async Task<IReadOnlyList<AgentChatMessage>> WaitForAsync(TestApi own, Guid chat, string user, int count)
    {
        for (var started = DateTime.UtcNow; ; await Task.Delay(50))
        {
            var messages = await new AgentChatController(own.Sql).GetMessagesAsync(chat, user);
            if (messages.Count >= count)
            {
                return messages;
            }

            Assert.True(DateTime.UtcNow - started < Patience, $"The chat held {messages.Count} messages after half a minute.");
        }
    }

    /// <summary>A provider that does something of the test's before each answer of a script, and says which answer it is at.</summary>
    private sealed class Hooked(ScriptedAgentProvider script, Func<int, Task> before) : IAgentProvider
    {
        private int _asked;

        public AgentProviderKind Kind => script.Kind;

        public string SuggestedModel => script.SuggestedModel;

        public async IAsyncEnumerable<AgentAnswerEvent> AnswerAsync(
            AgentRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            // A request for the name of a chat is no answer of the script, and is not counted as one.
            if (!AgentChatNamer.Asks(request))
            {
                await before(Interlocked.Increment(ref _asked));
            }

            await foreach (var said in script.AnswerAsync(request, cancellationToken))
            {
                yield return said;
            }
        }
    }
}
