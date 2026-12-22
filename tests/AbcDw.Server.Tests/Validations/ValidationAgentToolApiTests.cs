using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// The agent's tools for the validations of transformations, through the API: that what a
/// tool reads is what the API answers the chat's user, that the SQL of a validation is looked
/// at and tried without anything being proposed, and that adding, changing, removing, and
/// checking are proposed, and made once the chat's user confirms them. What answers is a
/// script, which makes the calls a model would: nobody is asked over the network.
/// </summary>
[Collection(AgentToolTests.Name)]
public sealed class ValidationAgentToolApiTests(ApiFixture api) : AgentApiTests(api)
{
    /// <summary>What fails: an order of less than 15, of which there is one.</summary>
    private const string SmallOrders = "SELECT order_id, amount FROM warehouse.sales WHERE amount < 15";

    private static Task<HttpResponseMessage> ConfirmAsync(HttpClient client, JsonNode chat, string call, string? comment = null) =>
        client.PostAsJsonAsync($"{Chats}/{chat["id"]!.GetValue<Guid>()}/proposals/{call}", new { comment });

    /// <summary>
    /// One database and one host for all of it, since each costs the server the tests share:
    /// first every change, to a validation that is removed again, then what is read of the one
    /// a transformation starts with, then what is refused.
    /// </summary>
    [Fact]
    public async Task TheAgentChangesReadsAndTriesValidationsAsItsUserMay()
    {
        var script = Script();
        await using var own = await StartAsync(script);
        var run = await CreateSalesAsync(own);

        await EveryToolThatChangesValidationsMakesItsChangeOnceItIsConfirmedAsync(own, script);
        await TheAgentReadsWhatTheApiAnswersItsUserAndTriesSqlWithoutProposingAnythingAsync(own, script, run);
        await AValidationThatCannotBeOneIsToldToTheAgentWhenItIsTriedOrProposedAsync(own, script);
    }

    private static async Task TheAgentReadsWhatTheApiAnswersItsUserAndTriesSqlWithoutProposingAnythingAsync(
        TestApi own, ScriptedAgentProvider script, JsonNode run)
    {
        var first = script.Requests.Count;
        var execution = run["executions"]![0]!["id"]!.GetValue<string>();
        const string First = """{"id":"sales","number":1}""";
        script
            .Says(null, List("c1", "validations"))
            .Says(
                null,
                Use("r1", "validation_list", """{"id":"sales","removed":true}"""),
                Use("r2", "validation_get", First),
                Use("r3", "validation_rows", """{"id":"sales","number":1,"limit":5}"""),
                Use("r4", "validation_checks", """{"id":"sales","number":1,"limit":5}"""),
                Use("r5", "validation_changes", First),
                Use("r6", "validation_checks_of_execution", $$"""{"id":"sales","executionId":"{{execution}}"}"""),
                Use("t1", "validation_inspect_sql", $$"""{"id":"sales","sql":"{{SmallOrders}}"}"""),
                Use("t2", "validation_try_sql", $$"""{"id":"sales","sql":"{{SmallOrders}}","level":"Row","limit":1}"""))
            .Says("It has one validation, which passed.");

        var chat = await AskAsync(own.Client, "How do the validations of sales stand?");

        // The agent is told what the area covers, and is listed every tool of it. Those that change something are marked.
        Assert.Contains("- Validations: the checks people wrote on the rows of a transformation's table", script.Requests[first].Instructions);
        var inFull = JsonNode.Parse(Assert.Single(Results(script.Requests[first + 1])).Content)!["tools"]!.AsArray();
        Assert.Equal(
            ValidationReadingTools.Concat(ValidationSqlTools).Concat(ValidationChangingTools).Order(StringComparer.Ordinal),
            inFull.Select(tool => tool!["name"]!.GetValue<string>()).Order(StringComparer.Ordinal));
        Assert.Equal(
            ValidationChangingTools.Order(StringComparer.Ordinal),
            inFull.Where(tool => tool!["changes"]?.GetValue<bool>() == true).Select(tool => tool!["name"]!.GetValue<string>()).Order(StringComparer.Ordinal));

        // What a tool reads is what the API answers the same user for the same request, to the letter.
        var read = Results(script.Requests[first + 2]);
        string[] paths =
        [
            "/api/transformations/sales/validations?removed=true",
            "/api/transformations/sales/validations/1",
            "/api/transformations/sales/validations/1/rows?limit=5",
            "/api/transformations/sales/validations/1/checks?limit=5",
            "/api/transformations/sales/validations/1/changes",
            $"/api/transformations/sales/executions/{execution}/validations",
        ];
        for (var at = 0; at < paths.Length; at++)
        {
            Assert.False(read[at].IsError, $"{ValidationReadingTools[at]}: {read[at].Content}");
            Assert.Equal(await own.Client.GetStringAsync(paths[at]), read[at].Content);
        }

        Assert.Equal("Passed", JsonNode.Parse(read[1].Content)!["check"]!["outcome"]!.GetValue<string>());
        Assert.Single(JsonNode.Parse(read[5].Content)!.AsArray());

        // The SQL of a validation is looked at and tried as the API does it for the same user, and nothing is proposed.
        async Task<string> PostAsync(string path, object body) =>
            await (await own.Client.PostAsJsonAsync(path, body)).Content.ReadAsStringAsync();

        Assert.Equal((false, false), (read[6].IsError, read[6].IsProposal));
        Assert.Equal(await PostAsync("/api/transformations/sales/validations/inspect", new { sql = SmallOrders }), read[6].Content);
        Assert.Equal((false, false), (read[7].IsError, read[7].IsProposal));
        Assert.Equal(
            await PostAsync("/api/transformations/sales/validations/inspect/rows?limit=1", new { sql = SmallOrders, level = "Row" }),
            read[7].Content);
        Assert.Equal(["1"], Column(JsonNode.Parse(read[7].Content)!, "order_id"));
        Assert.Single((await ReadAsync(await own.Client.GetAsync("/api/transformations/sales/validations"), HttpStatusCode.OK))["items"]!.AsArray());
        Assert.All(chat["messages"]![3]!["calls"]!.AsArray(), call => Assert.False(call!["changes"]!.GetValue<bool>()));
    }

    private static async Task EveryToolThatChangesValidationsMakesItsChangeOnceItIsConfirmedAsync(TestApi own, ScriptedAgentProvider script)
    {
        // The agent is asked for one change after another, proposes each, and each is confirmed.
        JsonNode? chat = null;
        var step = 0;

        // Has the agent use a tool, which proposes, has the proposal confirmed, and answers with the call as the chat shows it and what was decided.
        async Task<(JsonNode Shown, JsonNode Decision)> MakeAsync(string tool, string input)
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
            var shown = chat["messages"]!.AsArray().SelectMany(message => message!["calls"]!.AsArray()).Single(each => each!["id"]!.GetValue<string>() == call)!;
            Assert.True(shown["changes"]!.GetValue<bool>());
            var decided = await ReadAsync(await ConfirmAsync(own.Client, chat, call, $"Step {step}"), HttpStatusCode.Accepted);
            Assert.False(decided["decisions"]![0]!["isError"]!.GetValue<bool>(), $"{tool}: {decided["decisions"]![0]!["content"]}");
            chat = await ReadOnceAnsweredAsync(own.Client, chat["id"]!.GetValue<Guid>());
            return (shown, decided["decisions"]![0]!);
        }

        async Task<JsonNode> ReadOkAsync(string path) => await ReadAsync(await own.Client.GetAsync(path), HttpStatusCode.OK);
        const string Second = "/api/transformations/sales/validations/2";

        // A validation is added, with why the person said it is, and gets the next number. It has yet to be checked.
        var (added, _) = await MakeAsync(
            "validation_add",
            $$"""{"id":"sales","name":"Small orders","description":"Orders too small to ship.","severity":"Warning","sql":"{{SmallOrders}}"}""");
        Assert.Equal(("Plan", true), (added["preview"]!.GetValue<string>(), added["keepsWhy"]!.GetValue<bool>()));
        var validation = await ReadOkAsync(Second);
        Assert.Equal(("Small orders", "Row", "Warning"), (
            validation["name"]!.GetValue<string>(), validation["level"]!.GetValue<string>(), validation["severity"]!.GetValue<string>()));
        Assert.Null(validation["check"]);
        Assert.Equal(
            (ApiFixture.UserName, "Step 1"),
            ((await ReadOkAsync($"{Second}/changes"))[0]!["changedBy"]!.GetValue<string>(), (await ReadOkAsync($"{Second}/changes"))[0]!["comment"]!.GetValue<string>()));

        // A check is a change too: it is proposed, and recorded under the person's name once they confirm it.
        var (checking, found) = await MakeAsync("validation_check", """{"id":"sales","number":2}""");
        Assert.Equal(("None", false), (checking["preview"]!.GetValue<string>(), checking["keepsWhy"]!.GetValue<bool>()));
        var check = JsonNode.Parse(found["content"]!.GetValue<string>())!;
        Assert.Equal(("Failed", 1L, ApiFixture.UserName), (
            check["outcome"]!.GetValue<string>(), check["failingRows"]!.GetValue<long>(), check["checkedBy"]!.GetValue<string>()));
        Assert.Equal("Failed", (await ReadOkAsync(Second))["check"]!["outcome"]!.GetValue<string>());

        // It is changed whole, to an error.
        await MakeAsync(
            "validation_change", $$"""{"id":"sales","number":2,"name":"Small orders","severity":"Error","sql":"{{SmallOrders}}"}""");
        validation = await ReadOkAsync(Second);
        Assert.Equal("Error", validation["severity"]!.GetValue<string>());
        Assert.Null(validation["description"]);

        // Every validation of the transformation is checked.
        var (_, all) = await MakeAsync("validation_check_all", """{"id":"sales"}""");
        var stand = JsonNode.Parse(all["content"]!.GetValue<string>())!;
        Assert.Equal((2, 1, 1), (
            stand["summary"]!["total"]!.GetValue<int>(), stand["summary"]!["passed"]!.GetValue<int>(),
            stand["summary"]!["errors"]!.GetValue<int>()));

        // It is removed, with why, and the record of it stays.
        await MakeAsync("validation_remove", """{"id":"sales","number":2}""");
        validation = await ReadOkAsync(Second);
        Assert.Equal(ApiFixture.UserName, validation["removedBy"]!.GetValue<string>());
        Assert.Equal("Step 5", (await ReadOkAsync($"{Second}/changes"))[0]!["comment"]!.GetValue<string>());
        Assert.Single((await ReadOkAsync("/api/transformations/sales/validations"))["items"]!.AsArray());
        Assert.Equal(
            ValidationChangingTools.Order(StringComparer.Ordinal),
            script.Requests.SelectMany(request => request.Messages).SelectMany(message => message.ToolCalls)
                .Select(call => JsonNode.Parse(call.Input)!["tool"]!.GetValue<string>()).Distinct().Order(StringComparer.Ordinal));
    }

    private static async Task AValidationThatCannotBeOneIsToldToTheAgentWhenItIsTriedOrProposedAsync(TestApi own, ScriptedAgentProvider script)
    {
        var first = script.Requests.Count;
        script
            .Says(
                null,
                Use("c1", "validation_try_sql", """{"id":"sales","sql":"SELECT amount FROM warehouse.sales WHERE amount < 15"}"""),
                Use("c2", "validation_try_sql", """{"id":"sales","sql":"SELECT count(*) AS orders FROM warehouse.sales HAVING count(*) < 5","level":"Aggregate"}"""),
                Use("c3", "validation_add", """{"id":"sales","name":"No key","sql":"SELECT amount FROM warehouse.sales WHERE amount < 15"}"""),
                Use("c4", "validation_add", """{"id":"nothing","name":"Lost","sql":"SELECT 1 AS one"}"""),
                Use("c5", "validation_get", """{"id":"sales","number":7}"""),
                Use("c6", "validation_change", """{"id":"sales","number":7,"name":"Lost","sql":"SELECT 1 AS one"}"""),
                Use("c7", "validation_rows", """{"id":"sales","number":"first"}"""))
            .Says("Only the aggregate one can be a validation.");

        await AskAsync(own.Client, "Try a few validations.");

        // A validation of rows that does not return the key is refused with why, tried or proposed, and an aggregate one runs.
        var results = Results(script.Requests[first + 1]);
        Assert.Equal([true, false, true, true, true, true, true], results.Select(result => result.IsError));
        Assert.All(results, result => Assert.False(result.IsProposal));
        Assert.Contains("order_id", results[0].Content);
        Assert.Equal(["2"], Column(JsonNode.Parse(results[1].Content)!, "orders"));
        Assert.Contains("order_id", results[2].Content);
        Assert.Equal("There is no transformation 'nothing'.", results[3].Content);
        Assert.Equal("Transformation 'sales' has no validation 7.", results[4].Content);
        Assert.Equal("Transformation 'sales' has no validation 7.", results[5].Content);
        Assert.False(string.IsNullOrWhiteSpace(results[6].Content));
    }
}
