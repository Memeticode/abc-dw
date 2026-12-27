using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// The agent's tools that change reference data, through the API: that using one changes
/// nothing and leaves a proposal, that the change is made when the chat's user confirms it, as
/// their own request, and that the agent then goes on with what came of it.
/// </summary>
[Collection(AgentToolTests.Name)]
public sealed class ReferenceAgentChangeApiTests(ApiFixture api) : AgentApiTests(api)
{
    private static Task<HttpResponseMessage> ConfirmAsync(HttpClient client, JsonNode chat, string call, string? comment = null) =>
        client.PostAsJsonAsync($"{Chats}/{chat["id"]!.GetValue<Guid>()}/proposals/{call}", new { comment });

    private static Task<HttpResponseMessage> PreviewAsync(HttpClient client, JsonNode chat, string call) =>
        client.PostAsync($"{Chats}/{chat["id"]!.GetValue<Guid>()}/proposals/{call}?preview=true", null);

    private static Task<HttpResponseMessage> DismissAsync(HttpClient client, JsonNode chat, string call) =>
        client.PostAsync($"{Chats}/{chat["id"]!.GetValue<Guid>()}/proposals/{call}/dismiss", null);

    /// <summary>Confirms a proposal, and answers with the chat once the agent has gone on and answered.</summary>
    private static async Task<JsonNode> ConfirmAndWaitAsync(HttpClient client, JsonNode chat, string call, string? comment = null)
    {
        await ReadAsync(await ConfirmAsync(client, chat, call, comment), HttpStatusCode.Accepted);
        return await ReadOnceAnsweredAsync(client, chat["id"]!.GetValue<Guid>());
    }

    private static async Task<string?[]> LabelsAsync(HttpClient client) =>
        Column(await ReadAsync(await client.GetAsync("/api/references/countries/rows?sort=code"), HttpStatusCode.OK), "label");

    /// <summary>What the provider was told last, as what the user said: what the user decided of a proposal.</summary>
    private static string ToldLast(ScriptedAgentProvider script) => script.Requests[^1].Messages[^1].Text;

    [Fact]
    public async Task AChangeTheAgentProposesIsMadeWhenItsUserConfirmsItAsTheirOwnAndTheAgentGoesOn()
    {
        var script = Script()
            .Says("I will add Finland.", Use("c1", "reference_add_rows", """{"id":"countries","rows":[{"code":"FI","label":"Finland","rank":4}]}"""))
            .Says("I have proposed adding Finland. Confirm it to have it added.")
            .Says("Finland is in. I will describe the reference next.", Use("c2", "reference_set_description", """{"id":"countries","description":"The countries we sell in."}"""))
            .Says("I have proposed a description.")
            .Says("Both are done.");
        await using var own = await StartAsync(script);
        await CreateCountriesAsync(own.Client);

        var chat = await AskAsync(own.Client, "Add Finland, and describe the reference.");

        // Using the tool changed nothing. The agent was told that it proposed, and what a proposal is.
        Assert.Equal(["Denmark", "Norge", "Sweden"], await LabelsAsync(own.Client));
        var proposed = Assert.Single(Results(script.Requests[1]));
        Assert.True(proposed.IsProposal);
        Assert.False(proposed.IsError);
        Assert.Equal(
            """{"proposed":true,"note":"Nothing has been changed. The change was put to the person as a proposal, and is made only if they confirm it. Say briefly what you proposed and end your answer: you will be told what they decided."}""",
            proposed.Content);
        Assert.Contains("In manual mode you never make a change yourself", script.Requests[0].Instructions);

        // The chat shows the use as a proposal: a tool that changes, with what it would be given, and nothing made.
        var call = chat["messages"]![1]!["calls"]![0]!;
        Assert.Equal(("reference_add_rows", true, "None"), (
            call["tool"]!.GetValue<string>(), call["changes"]!.GetValue<bool>(), call["preview"]!.GetValue<string>()));
        Assert.True(chat["messages"]![2]!["results"]![0]!["isProposal"]!.GetValue<bool>());
        Assert.False(chat["awaitsAnswer"]!.GetValue<bool>());
        Assert.Equal(2, script.Requests.Count);

        // Confirmed, the change is made as the user's own request, with why they said it is made, and the chat says so.
        var confirmed = await ConfirmAsync(own.Client, chat, "c1", "Asked for by sales");
        var decided = await ReadAsync(confirmed, HttpStatusCode.Accepted);
        Assert.Equal(
            ["callId", "tool", "decision", "isError", "content"], decided["decisions"]![0]!.AsObject().Select(property => property.Key));
        Assert.Equal(("c1", "reference_add_rows", "Confirmed", false, """{"rows":1}"""), (
            decided["decisions"]![0]!["callId"]!.GetValue<string>(),
            decided["decisions"]![0]!["tool"]!.GetValue<string>(),
            decided["decisions"]![0]!["decision"]!.GetValue<string>(),
            decided["decisions"]![0]!["isError"]!.GetValue<bool>(),
            decided["decisions"]![0]!["content"]!.GetValue<string>()));
        Assert.Equal(("User", ""), (decided["role"]!.GetValue<string>(), decided["text"]!.GetValue<string>()));
        Assert.Equal(["Denmark", "Finland", "Norge", "Sweden"], await LabelsAsync(own.Client));
        var changes = await ReadAsync(await own.Client.GetAsync("/api/references/countries/changes?limit=1"), HttpStatusCode.OK);
        Assert.Equal(["FI"], Column(changes, "code"));
        Assert.Contains(ApiFixture.UserName, changes.ToJsonString());
        Assert.Contains("Asked for by sales", changes.ToJsonString());

        // The agent goes on by itself: it is told what was decided and what came of it, and proposes the next step.
        chat = await ReadOnceAnsweredAsync(own.Client, chat["id"]!.GetValue<Guid>());
        Assert.Equal(4, script.Requests.Count);
        Assert.Equal(
            """[The person confirmed the change you proposed with reference_add_rows (call c1), and it was made. The deployment answered: {"rows":1}]""",
            script.Requests[2].Messages[^1].Text);
        Assert.Equal(AgentMessageRole.User, script.Requests[2].Messages[^1].Role);

        // A change whose endpoint can say what it would do is looked over when it is proposed, and the agent is told the steps.
        var described = Assert.Single(Results(script.Requests[3]));
        Assert.True(described.IsProposal);
        var plan = JsonNode.Parse(described.Content)!;
        Assert.True(plan["proposed"]!.GetValue<bool>());
        Assert.NotEmpty(plan["wouldDo"]!.AsArray());
        Assert.Null((await ReadAsync(await own.Client.GetAsync("/api/references/countries"), HttpStatusCode.OK))["description"]);

        // Whoever is about to confirm it is shown what it would do, as the endpoint itself says it, and nothing is made.
        var preview = await PreviewAsync(own.Client, chat, "c2");
        var steps = await ReadAsync(preview, HttpStatusCode.OK);
        Assert.Equal(
            await (await own.Client.PutAsJsonAsync(
                "/api/references/countries/description?preview=true", new { description = "The countries we sell in." })).Content.ReadAsStringAsync(),
            await preview.Content.ReadAsStringAsync());
        Assert.True(steps["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(
            plan["wouldDo"]!.AsArray().Select(step => step!.GetValue<string>()),
            steps["steps"]!.AsArray().Select(step => step!["description"]!.GetValue<string>()));
        Assert.Null((await ReadAsync(await own.Client.GetAsync("/api/references/countries"), HttpStatusCode.OK))["description"]);

        chat = await ConfirmAndWaitAsync(own.Client, chat, "c2", "So that people know what it is");
        Assert.Equal(
            "The countries we sell in.",
            (await ReadAsync(await own.Client.GetAsync("/api/references/countries"), HttpStatusCode.OK))["description"]!.GetValue<string>());
        var history = await ReadAsync(await own.Client.GetAsync("/api/references/countries/definition-changes"), HttpStatusCode.OK);
        Assert.Equal(
            ("DescriptionChanged", ApiFixture.UserName, "So that people know what it is"),
            (history[0]!["kind"]!.GetValue<string>(), history[0]!["changedBy"]!.GetValue<string>(), history[0]!["comment"]!.GetValue<string>()));
        Assert.Equal("Both are done.", chat["messages"]!.AsArray()[^1]!["text"]!.GetValue<string>());
        Assert.Equal(0, script.Remaining);

        // A proposal is decided once.
        await AssertProblemAsync(await ConfirmAsync(own.Client, chat, "c1"), HttpStatusCode.Conflict, "This change was confirmed already, and made.");
        await AssertProblemAsync(await DismissAsync(own.Client, chat, "c2"), HttpStatusCode.Conflict, "This change was confirmed already, and made.");
        await AssertProblemAsync(await ConfirmAsync(own.Client, chat, "c9"), HttpStatusCode.NotFound, "The chat holds no such proposal.");
        Assert.Equal(["Denmark", "Finland", "Norge", "Sweden"], await LabelsAsync(own.Client));
    }

    [Fact]
    public async Task AProposalThatIsDismissedOrThatItsUserWritesPastChangesNothing()
    {
        var script = Script()
            .Says(null, Use("c1", "reference_delete_row", """{"id":"countries","key":{"code":"DK"}}"""))
            .Says("I have proposed removing Denmark.")
            .Says("Understood, Denmark stays.")
            .Says(null, Use("c2", "reference_drop", """{"id":"countries"}"""))
            .Says("I have proposed dropping the reference.")
            .Says("Then I will leave it.");
        await using var own = await StartAsync(script);
        await CreateCountriesAsync(own.Client);
        var chat = await AskAsync(own.Client, "Remove Denmark.");

        // Dismissed, nothing is changed, the chat says so, and the agent is told and goes on.
        var dismissed = await ReadAsync(await DismissAsync(own.Client, chat, "c1"), HttpStatusCode.Accepted);
        Assert.Equal(("Dismissed", false, ""), (
            dismissed["decisions"]![0]!["decision"]!.GetValue<string>(),
            dismissed["decisions"]![0]!["isError"]!.GetValue<bool>(),
            dismissed["decisions"]![0]!["content"]!.GetValue<string>()));
        chat = await ReadOnceAnsweredAsync(own.Client, chat["id"]!.GetValue<Guid>());
        Assert.Equal(
            "[The person dismissed the change you proposed with reference_delete_row (call c1). It was not made. Do not propose it again unless they ask.]",
            ToldLast(script));
        Assert.Equal("Understood, Denmark stays.", chat["messages"]!.AsArray()[^1]!["text"]!.GetValue<string>());
        Assert.Equal(["Denmark", "Norge", "Sweden"], await LabelsAsync(own.Client));
        await AssertProblemAsync(await ConfirmAsync(own.Client, chat, "c1"), HttpStatusCode.Conflict, "This proposal was dismissed.");

        // A proposal its user writes past has lapsed: they have moved on, and it is not confirmed afterwards.
        var id = chat["id"]!.GetValue<Guid>();
        await ReadAsync(await own.Client.PostAsJsonAsync($"{Chats}/{id}/messages", new { text = "Drop the whole reference." }), HttpStatusCode.Accepted);
        chat = await ReadOnceAnsweredAsync(own.Client, id);
        Assert.True((await ReadAsync(await PreviewAsync(own.Client, chat, "c2"), HttpStatusCode.OK))["wouldSucceed"]!.GetValue<bool>());
        await ReadAsync(await own.Client.PostAsJsonAsync($"{Chats}/{id}/messages", new { text = "No, wait." }), HttpStatusCode.Accepted);
        chat = await ReadOnceAnsweredAsync(own.Client, id);
        foreach (var answer in new[]
                 {
                     await ConfirmAsync(own.Client, chat, "c2"), await PreviewAsync(own.Client, chat, "c2"), await DismissAsync(own.Client, chat, "c2"),
                 })
        {
            await AssertProblemAsync(answer, HttpStatusCode.Conflict, "This proposal has lapsed, since something else was written in the chat after it.");
        }

        await ReadAsync(await own.Client.GetAsync("/api/references/countries"), HttpStatusCode.OK);
        Assert.Equal(0, script.Remaining);
    }

    [Fact]
    public async Task AChangeThatCannotBeMadeIsToldToTheAgentWhenItIsProposedOrToItsUserWhenItIsConfirmed()
    {
        var script = Script()
            .Says(
                null,
                Use("c1", "reference_set_description", """{"id":"nothing","description":"x"}"""),
                Use("c2", "reference_change_columns", """{"id":"countries","drop":["code"]}"""),
                Use("c3", "reference_add_check", """{"id":"countries","condition":{"kind":"Compare","column":"rank","comparison":"LessThan","values":["2"]}}"""),
                Use("c4", "reference_import_rows", """{"id":"countries","mode":"Add","columns":["code","label","rank"],"rows":[["NO","Norway","1"]]}"""),
                Use("c5", "reference_create", """{"id":"countries","columns":[{"name":"code","dataKind":"String","isNullable":false,"maxLength":10}],"keyColumns":["code"]}"""),
                Use("c6", "reference_add_rows", """{"id":"countries","rows":[{"code":"NO","label":"Norway","rank":1}]}"""))
            .Says("Five of those cannot be made. I have proposed adding the row.")
            .Says("Norway is there already, so that was refused.");
        await using var own = await StartAsync(script);
        await CreateCountriesAsync(own.Client);

        var chat = await AskAsync(own.Client, "Change a few things.");

        // What the endpoint's own preview refuses is told to the agent, and is no proposal: its user is not asked to confirm what cannot be made.
        var results = Results(script.Requests[1]);
        Assert.Equal([true, true, true, true, true, false], results.Select(result => result.IsError));
        Assert.Equal([false, false, false, false, false, true], results.Select(result => result.IsProposal));
        Assert.Equal("Reference 'nothing' does not exist.", results[0].Content);
        Assert.All(results.Take(5), result => Assert.False(string.IsNullOrWhiteSpace(result.Content)));
        Assert.StartsWith("This import cannot be made. What keeps it from being made: [", results[3].Content);
        Assert.Equal("Reference 'countries' already exists.", results[4].Content);
        foreach (var call in new[] { "c1", "c2", "c3", "c4", "c5" })
        {
            await AssertProblemAsync(await ConfirmAsync(own.Client, chat, call), HttpStatusCode.NotFound, "The chat holds no such proposal.");
        }

        // A change of rows has no preview, so it is refused when it is made. The chat says why, and the agent is told.
        var refused = await ReadAsync(await ConfirmAsync(own.Client, chat, "c6"), HttpStatusCode.Accepted);
        Assert.Equal(("Confirmed", true), (
            refused["decisions"]![0]!["decision"]!.GetValue<string>(), refused["decisions"]![0]!["isError"]!.GetValue<bool>()));
        var why = refused["decisions"]![0]!["content"]!.GetValue<string>();
        Assert.False(string.IsNullOrWhiteSpace(why));
        chat = await ReadOnceAnsweredAsync(own.Client, chat["id"]!.GetValue<Guid>());
        Assert.Equal(
            $"[The person confirmed the change you proposed with reference_add_rows (call c6), and the deployment refused to make it: {why}]",
            ToldLast(script));
        Assert.Equal(["Denmark", "Norge", "Sweden"], await LabelsAsync(own.Client));
        await AssertProblemAsync(
            await ConfirmAsync(own.Client, chat, "c6"), HttpStatusCode.Conflict, "the deployment refused to make it. Ask the agent to propose it again.");
    }

    [Fact]
    public async Task EveryToolThatChangesReferenceDataMakesItsChangeOnceItIsConfirmed()
    {
        // The agent is asked for one change after another, proposes each, and each is confirmed.
        var script = Script();
        await using var own = await StartAsync(script);
        await ReadAsync(await own.Client.PostAsJsonAsync("/api/references", Countries("regions")), HttpStatusCode.Created);
        await ReadAsync(
            await own.Client.PostAsJsonAsync("/api/references/regions/rows", new { rows = new[] { new { code = "N", label = "North", rank = 1 } } }),
            HttpStatusCode.OK);
        JsonNode? chat = null;
        var step = 0;

        async Task<JsonNode> MakeAsync(string tool, string input)
        {
            var call = $"c{++step}";
            script.Says(null, Use(call, tool, input)).Says($"I have proposed {tool}.").Says("That is done.");
            if (chat is null)
            {
                chat = await AskAsync(own.Client, $"Please use {tool}.");
            }
            else
            {
                var id = chat["id"]!.GetValue<Guid>();
                await ReadAsync(await own.Client.PostAsJsonAsync($"{Chats}/{id}/messages", new { text = $"Please use {tool}." }), HttpStatusCode.Accepted);
                chat = await ReadOnceAnsweredAsync(own.Client, id);
            }

            var proposed = Results(script.Requests[^1])[^1];
            Assert.True(proposed.IsProposal, $"{tool}: {proposed.Content}");
            var decided = await ReadAsync(await ConfirmAsync(own.Client, chat, call, $"Step {step}"), HttpStatusCode.Accepted);
            Assert.False(decided["decisions"]![0]!["isError"]!.GetValue<bool>(), $"{tool}: {decided["decisions"]![0]!["content"]}");
            chat = await ReadOnceAnsweredAsync(own.Client, chat["id"]!.GetValue<Guid>());
            return await ReadAsync(await own.Client.GetAsync("/api/references/countries"), tool == "reference_drop" ? HttpStatusCode.NotFound : HttpStatusCode.OK);
        }

        var reference = await MakeAsync(
            "reference_create",
            """{"id":"countries","description":"Countries.","columns":[{"name":"code","dataKind":"String","isNullable":false,"maxLength":10},{"name":"label","dataKind":"String","maxLength":100},{"name":"region","dataKind":"String","maxLength":450}],"keyColumns":["code"]}""");
        Assert.Equal(["code", "label", "region"], reference["columns"]!.AsArray().Select(column => column!["name"]!.GetValue<string>()));
        Assert.Equal("Countries.", reference["description"]!.GetValue<string>());

        reference = await MakeAsync("reference_set_description", """{"id":"countries","description":"The countries we sell in."}""");
        Assert.Equal("The countries we sell in.", reference["description"]!.GetValue<string>());

        reference = await MakeAsync(
            "reference_change_columns",
            """{"id":"countries","add":[{"name":"rank","dataKind":"Int32","comment":"The order they are listed in."}],"change":[{"column":"label","to":{"name":"name","dataKind":"String","maxLength":120}}]}""");
        Assert.Equal(["code", "name", "region", "rank"], reference["columns"]!.AsArray().Select(column => column!["name"]!.GetValue<string>()));

        reference = await MakeAsync("reference_add_index", """{"id":"countries","columns":[{"name":"name"},{"name":"rank","isDescending":true}],"isUnique":true}""");
        var index = Assert.Single(reference["indexes"]!.AsArray())!["name"]!.GetValue<string>();

        reference = await MakeAsync("reference_add_foreign_key", """{"id":"countries","columns":["region"],"referencedReference":"regions"}""");
        var foreignKey = Assert.Single(reference["foreignKeys"]!.AsArray())!["name"]!.GetValue<string>();

        reference = await MakeAsync(
            "reference_add_check", """{"id":"countries","condition":{"kind":"Compare","column":"rank","comparison":"GreaterThan","values":["0"]}}""");
        var check = Assert.Single(reference["checks"]!.AsArray())!["name"]!.GetValue<string>();

        async Task<string?[]> NamesAsync() =>
            Column(await ReadAsync(await own.Client.GetAsync("/api/references/countries/rows?sort=code"), HttpStatusCode.OK), "name");

        await MakeAsync(
            "reference_add_rows",
            """{"id":"countries","rows":[{"code":"NO","name":"Norway","region":"N","rank":1},{"code":"SE","name":"Sweden","region":"N","rank":2}]}""");
        Assert.Equal(["Norway", "Sweden"], await NamesAsync());

        await MakeAsync(
            "reference_add_or_change_rows",
            """{"id":"countries","rows":[{"code":"NO","name":"Norge","region":"N","rank":1},{"code":"DK","name":"Denmark","region":"N","rank":3}]}""");
        Assert.Equal(["Denmark", "Norge", "Sweden"], await NamesAsync());

        await MakeAsync("reference_change_row", """{"id":"countries","key":{"code":"SE"},"values":{"name":"Sverige"}}""");
        Assert.Equal(["Denmark", "Norge", "Sverige"], await NamesAsync());

        await MakeAsync("reference_delete_row", """{"id":"countries","key":{"code":"DK"}}""");
        Assert.Equal(["Norge", "Sverige"], await NamesAsync());

        await MakeAsync(
            "reference_import_rows",
            """{"id":"countries","mode":"Replace","csv":{"text":"code;name;region;rank\nFI;Finland;N;4\nNO;Norway;N;1"}}""");
        Assert.Equal(["Finland", "Norway"], await NamesAsync());

        reference = await MakeAsync("reference_drop_check", $$"""{"id":"countries","check":"{{check}}"}""");
        Assert.Empty(reference["checks"]!.AsArray());
        reference = await MakeAsync("reference_drop_foreign_key", $$"""{"id":"countries","foreignKey":"{{foreignKey}}"}""");
        Assert.Empty(reference["foreignKeys"]!.AsArray());
        reference = await MakeAsync("reference_drop_index", $$"""{"id":"countries","index":"{{index}}"}""");
        Assert.Empty(reference["indexes"]!.AsArray());

        // Every change of the definition is in its history under the user's name, with why they said it was made.
        var history = await ReadAsync(await own.Client.GetAsync("/api/references/countries/definition-changes"), HttpStatusCode.OK);
        Assert.All(history.AsArray(), change => Assert.Equal(ApiFixture.UserName, change!["changedBy"]!.GetValue<string>()));
        Assert.Equal(
            ["Step 14", "Step 13", "Step 12", "Step 6", "Step 5", "Step 4", "Step 3", "Step 2", "Step 1"],
            history.AsArray().Select(change => change!["comment"]!.GetValue<string>()));

        await MakeAsync("reference_drop", """{"id":"countries"}""");
        Assert.Equal(ChangingTools.Length, step);
        Assert.Equal(
            ChangingTools.Order(StringComparer.Ordinal),
            script.Requests.SelectMany(request => request.Messages).SelectMany(message => message.ToolCalls)
                .Select(call => JsonNode.Parse(call.Input)!["tool"]!.GetValue<string>()).Distinct().Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task OnlyAUserWhoseRoleChangesReferenceDataIsListedTheToolsThatDoAndHasAChangeMade()
    {
        var script = Script()
            .Says(null, List("c1"), Use("c2", "reference_add_rows", """{"id":"countries","rows":[{"code":"FI","label":"Finland","rank":4}]}"""))
            .Says("That takes an engineer.")
            .Says(null, List("c3", "reference_data"), Use("c4", "reference_add_rows", """{"id":"countries","rows":[{"code":"FI","label":"Finland","rank":4}]}"""))
            .Says("I have proposed adding Finland.");
        await using var own = await StartAsync(script);
        await CreateCountriesAsync(own.Client);
        var consumer = await own.SignedInAsAsync(UserRole.Consumer, "carla");
        var engineer = await own.SignedInAsAsync(UserRole.Engineer, "erik");

        // A consumer's agent is listed no tool that changes reference data, and proposes nothing of it. What a consumer
        // may change is a report, which is of another area, so their agent is told how a change is made as an engineer's is.
        await AskAsync(consumer, "Add Finland.");
        var forConsumer = Results(script.Requests[1]);
        Assert.Equal(ReadingTools, Listed(forConsumer[0].Content));
        Assert.Equal((true, false), (forConsumer[1].IsError, forConsumer[1].IsProposal));
        Assert.Equal("There is no tool 'reference_add_rows'. Call list_tools for the tools there are.", forConsumer[1].Content);
        Assert.DoesNotContain("You cannot change anything for this person", script.Requests[0].Instructions);
        Assert.Contains("In manual mode you never make a change yourself", script.Requests[0].Instructions);

        // An engineer's agent is listed them, marked as changing, and proposes.
        var chat = await AskAsync(engineer, "Add Finland.");
        var forEngineer = Results(script.Requests[3]);
        Assert.Equal([.. ReadingTools, .. ChangingTools], Listed(forEngineer[0].Content));
        Assert.True(forEngineer[1].IsProposal);
        Assert.Contains("In manual mode you never make a change yourself", script.Requests[2].Instructions);

        // The proposal is the engineer's to decide: to anyone else the chat is not there.
        foreach (var other in new[] { consumer, own.Client })
        {
            await AssertProblemAsync(await ConfirmAsync(other, chat, "c4"), HttpStatusCode.NotFound, "You have no such chat.");
            await AssertProblemAsync(await DismissAsync(other, chat, "c4"), HttpStatusCode.NotFound, "You have no such chat.");
        }

        // Made a consumer before they confirm, the change is not theirs to make any more, and is not made.
        await ReadAsync(
            await own.Client.PutAsJsonAsync("/api/administration/users/erik", new { role = "Consumer", isEnabled = true }), HttpStatusCode.OK);
        var demoted = await own.SignedInAsAsync(UserRole.Consumer, "erik");
        await AssertProblemAsync(
            await ConfirmAsync(demoted, chat, "c4"), HttpStatusCode.Conflict, "The tool 'reference_add_rows' takes the role Engineer");
        Assert.Equal(["Denmark", "Norge", "Sweden"], await LabelsAsync(own.Client));
        Assert.Equal(0, script.Remaining);
    }
}
