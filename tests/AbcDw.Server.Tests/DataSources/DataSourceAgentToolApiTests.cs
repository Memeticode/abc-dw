using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// The agent's tools for data sources, through the API: what the agent is listed, that what a
/// tool reads is what the API answers the chat's user, by the endpoint itself, and that each
/// tool that changes something proposes, and makes its change once the chat's user confirms
/// it. What answers is a script, which makes the calls a model would: nobody is asked over
/// the network.
/// </summary>
public sealed class DataSourceAgentToolApiTests(ApiFixture api) : AgentApiTests(api)
{
    private const string Orders = """{"id":"erp","datasetId":"orders"}""";

    private const string OrdersTable = """{"id":"erp","schema":"landed","name":"orders"}""";

    private static Task<HttpResponseMessage> ConfirmAsync(HttpClient client, JsonNode chat, string call, string? comment = null) =>
        client.PostAsJsonAsync($"{Chats}/{chat["id"]!.GetValue<Guid>()}/proposals/{call}", new { comment });

    /// <summary>A source that reads this database, with the orders registered as a dataset that is described and commented.</summary>
    private static async Task CreateErpAsync(TestApi own)
    {
        await CreateLandedTablesAsync(own);
        await ReadAsync(
            await own.Client.PostAsJsonAsync("/api/data-sources", new { id = "erp", description = "The ERP system." }), HttpStatusCode.Created);
        await ReadAsync(
            await own.Client.PostAsJsonAsync(
                "/api/data-sources/erp/datasets",
                new
                {
                    id = "orders",
                    backingRelation = new { schema = "landed", name = "orders" },
                    columns = new[] { "order_id", "customer", "amount" },
                    description = "Every order.",
                }),
            HttpStatusCode.Created);
        var commented = await own.Client.PutAsJsonAsync(
            "/api/data-sources/erp/datasets/orders/columns/amount/comment", new { text = "What was paid.", comment = "Asked by finance" });
        Assert.Equal(HttpStatusCode.NoContent, commented.StatusCode);
    }

    [Fact]
    public async Task TheAgentIsListedTheDataSourceToolsAndReadsWithThemWhatTheApiAnswersItsUser()
    {
        var script = Script()
            .Says(null, List("c1"), List("c2", "data_sources"))
            .Says(
                null,
                Use("r1", "data_source_list"),
                Use("r2", "data_source_get", """{"id":"erp"}"""),
                Use("r3", "data_source_state", """{"id":"erp"}"""),
                Use("r4", "data_source_diagram", """{"id":"erp"}"""),
                Use("r5", "data_source_description_history", """{"id":"erp"}"""),
                Use("r6", "data_source_relations", """{"id":"erp"}"""),
                Use("r7", "data_source_relation_columns", OrdersTable),
                Use("r8", "data_source_relation_constraints", OrdersTable),
                Use("r9", "data_source_relation_indexes", OrdersTable),
                Use("r10", "data_source_relation_rows", """{"id":"erp","schema":"landed","name":"orders","limit":1,"sort":"-order_id"}"""),
                Use("r11", "dataset_get", Orders),
                Use("r12", "dataset_rows", """{"id":"erp","datasetId":"orders","limit":5,"sort":"-amount","filter":["customer:Contains:glo"]}"""),
                Use("r13", "dataset_description_history", Orders),
                Use("r14", "dataset_column_comment_history", Orders))
            .Says("There is one source with one dataset.");
        await using var own = await StartAsync(script);
        await CreateErpAsync(own);

        var chat = await AskAsync(own.Client, "What data sources are there?");

        // The agent is told what the area covers, and is listed it after reference data, with every tool of it.
        Assert.Contains("- Data sources: where the data that transformations read comes from.", script.Requests[0].Instructions);
        Assert.Contains("such as source_erp.orders", script.Requests[0].Instructions);
        var listed = Results(script.Requests[1]);
        Assert.Equal(
            ["reference_data", "data_sources"],
            JsonNode.Parse(listed[0].Content)!["areas"]!.AsArray().Select(area => area!["area"]!.GetValue<string>()));
        Assert.Equal([.. SourceReadingTools, .. SourceChangingTools], Listed(listed[0].Content, "data_sources"));
        var inFull = JsonNode.Parse(listed[1].Content)!["tools"]!.AsArray();
        Assert.Equal([.. SourceReadingTools, .. SourceChangingTools], inFull.Select(tool => tool!["name"]!.GetValue<string>()));
        Assert.All(inFull.Take(SourceReadingTools.Length), tool => Assert.Null(tool!["changes"]));
        Assert.All(inFull.Skip(SourceReadingTools.Length), tool => Assert.True(tool!["changes"]!.GetValue<bool>()));

        // A tool that registers a dataset takes the ID of the source and that of the dataset, each under a name of its own.
        var registers = inFull.Single(tool => tool!["name"]!.GetValue<string>() == "dataset_register")!["input"]!;
        Assert.Equal(
            ["id", "datasetId", "backingRelation", "columns", "description", "readings"],
            registers["properties"]!.AsObject().Select(property => property.Key));
        Assert.Equal(
            ["id", "datasetId", "backingRelation", "columns"], registers["required"]!.AsArray().Select(name => name!.GetValue<string>()));
        var relationRows = inFull.Single(tool => tool!["name"]!.GetValue<string>() == "data_source_relation_rows")!;
        Assert.Equal(100, relationRows["input"]!["properties"]!["limit"]!["maximum"]!.GetValue<int>());
        Assert.Null(relationRows["input"]!["properties"]!["filter"]);

        // What a tool reads is what the API answers the same user for the same request, to the letter.
        var read = Results(script.Requests[2]);
        Assert.Equal(SourceReadingTools.Length, read.Length);
        string[] paths =
        [
            "/api/data-sources",
            "/api/data-sources/erp",
            "/api/data-sources/erp/state",
            "/api/data-sources/erp/diagram",
            "/api/data-sources/erp/descriptions",
            "/api/data-sources/erp/relations",
            "/api/data-sources/erp/relations/landed/orders/columns",
            "/api/data-sources/erp/relations/landed/orders/constraints",
            "/api/data-sources/erp/relations/landed/orders/indexes",
            "/api/data-sources/erp/relations/landed/orders/rows?limit=1&sort=-order_id",
            "/api/data-sources/erp/datasets/orders",
            "/api/data-sources/erp/datasets/orders/rows?limit=5&sort=-amount&filter=customer:Contains:glo",
            "/api/data-sources/erp/datasets/orders/descriptions",
            "/api/data-sources/erp/datasets/orders/column-comments",
        ];
        for (var at = 0; at < paths.Length; at++)
        {
            Assert.False(read[at].IsError, $"{SourceReadingTools[at]}: {read[at].Content}");
            Assert.Equal(await own.Client.GetStringAsync(paths[at]), read[at].Content);
        }

        // And it is what was put there: the source, its tables, the rows asked for, and what was said of them.
        Assert.Equal("The ERP system.", JsonNode.Parse(read[1].Content)!["description"]!.GetValue<string>());
        Assert.True(JsonNode.Parse(read[2].Content)!["reached"]!.GetValue<bool>());
        Assert.Contains(
            ("landed", "customers"),
            JsonNode.Parse(read[5].Content)!.AsArray().Select(relation => (relation!["schema"]!.GetValue<string>(), relation["name"]!.GetValue<string>())));
        Assert.Equal(["2"], Column(JsonNode.Parse(read[9].Content)!, "order_id"));
        Assert.Equal(["globex"], Column(JsonNode.Parse(read[11].Content)!, "customer"));
        Assert.Equal("Every order.", JsonNode.Parse(read[12].Content)![0]!["description"]!.GetValue<string>());
        Assert.Equal("Asked by finance", JsonNode.Parse(read[13].Content)![0]!["comment"]!.GetValue<string>());

        // The chat shows each use as the tool it used.
        Assert.Equal(SourceReadingTools, chat["messages"]![3]!["calls"]!.AsArray().Select(call => call!["tool"]!.GetValue<string>()));
        Assert.Equal("Finished", chat["messages"]!.AsArray()[^1]!["end"]!.GetValue<string>());
    }

    [Fact]
    public async Task EveryToolThatChangesDataSourcesMakesItsChangeOnceItIsConfirmed()
    {
        // The agent is asked for one change after another, proposes each, and each is confirmed.
        var script = Script();
        await using var own = await StartAsync(script);
        await CreateLandedTablesAsync(own);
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

            // Using the tool changed nothing: the agent was told what the change would do, and that it was proposed.
            var proposed = Results(script.Requests[^1])[^1];
            Assert.True(proposed.IsProposal, $"{tool}: {proposed.Content}");
            Assert.NotEmpty(JsonNode.Parse(proposed.Content)!["wouldDo"]!.AsArray());
            var shown = chat["messages"]!.AsArray().SelectMany(message => message!["calls"]!.AsArray()).Single(each => each!["id"]!.GetValue<string>() == call)!;
            Assert.Equal((true, "Plan"), (shown["changes"]!.GetValue<bool>(), shown["preview"]!.GetValue<string>()));

            var decided = await ReadAsync(await ConfirmAsync(own.Client, chat, call, $"Step {step}"), HttpStatusCode.Accepted);
            Assert.False(decided["decisions"]![0]!["isError"]!.GetValue<bool>(), $"{tool}: {decided["decisions"]![0]!["content"]}");
            chat = await ReadOnceAnsweredAsync(own.Client, chat["id"]!.GetValue<Guid>());
            return shown;
        }

        Task<JsonNode> ReadSourceAsync() => ReadOkAsync("/api/data-sources/erp");
        async Task<JsonNode> ReadOkAsync(string path) => await ReadAsync(await own.Client.GetAsync(path), HttpStatusCode.OK);

        // A source is created, and nothing keeps why: whoever confirms it is not asked.
        var created = await MakeAsync("data_source_create", """{"id":"erp","description":"The ERP."}""");
        Assert.False(created["keepsWhy"]!.GetValue<bool>());
        var source = await ReadSourceAsync();
        Assert.Equal(("ExistingRelations", "The ERP."), (source["type"]!.GetValue<string>(), source["description"]!.GetValue<string>()));

        // Its description is changed, under the user's name and with why they said it is.
        var described = await MakeAsync("data_source_set_description", """{"id":"erp","description":"The ERP system."}""");
        Assert.True(described["keepsWhy"]!.GetValue<bool>());
        var revision = (await ReadOkAsync("/api/data-sources/erp/descriptions"))[0]!;
        Assert.Equal(("The ERP system.", ApiFixture.UserName, "Step 2"), (
            revision["description"]!.GetValue<string>(), revision["changedBy"]!.GetValue<string>(), revision["comment"]!.GetValue<string>()));

        // A dataset is registered under the ID the tool was given for it, which the request has as its own 'id'.
        await MakeAsync(
            "dataset_register",
            """{"id":"erp","datasetId":"sales_orders","backingRelation":{"schema":"landed","name":"orders"},"columns":["order_id","amount"],"description":"Orders."}""");
        var dataset = await ReadOkAsync("/api/data-sources/erp/datasets/sales_orders");
        Assert.Equal(["order_id", "amount"], dataset["columns"]!.AsArray().Select(column => column!["name"]!.GetValue<string>()));
        Assert.Equal(("erp", "Orders.", "orders"), (
            dataset["sourceId"]!.GetValue<string>(), dataset["description"]!.GetValue<string>(),
            dataset["backingRelation"]!["name"]!.GetValue<string>()));
        Assert.Equal(["1", "2"], Column(await ReadOkAsync("/api/data-sources/erp/datasets/sales_orders/rows?sort=order_id"), "order_id"));

        await MakeAsync("dataset_set_description", """{"id":"erp","datasetId":"sales_orders","description":"Every order."}""");
        revision = (await ReadOkAsync("/api/data-sources/erp/datasets/sales_orders/descriptions"))[0]!;
        Assert.Equal(("Every order.", ApiFixture.UserName, "Step 4"), (
            revision["description"]!.GetValue<string>(), revision["changedBy"]!.GetValue<string>(), revision["comment"]!.GetValue<string>()));

        await MakeAsync("dataset_set_column_comment", """{"id":"erp","datasetId":"sales_orders","column":"amount","text":"What was paid."}""");
        var comment = (await ReadOkAsync("/api/data-sources/erp/datasets/sales_orders/column-comments"))[0]!;
        Assert.Equal(("amount", "What was paid.", ApiFixture.UserName, "Step 5"), (
            comment["column"]!.GetValue<string>(), comment["text"]!.GetValue<string>(), comment["changedBy"]!.GetValue<string>(),
            comment["comment"]!.GetValue<string>()));

        // Several are registered at once, each under its own name.
        await MakeAsync("dataset_register_many", """{"id":"erp","relations":[{"schema":"landed","name":"customers"}]}""");
        source = await ReadSourceAsync();
        Assert.Equal(["customers", "sales_orders"], source["datasets"]!.AsArray().Select(each => each!["id"]!.GetValue<string>()));

        // They are removed again, and the source, left without datasets, is dropped.
        var removed = await MakeAsync("dataset_remove", """{"id":"erp","datasetId":"sales_orders"}""");
        Assert.False(removed["keepsWhy"]!.GetValue<bool>());
        await MakeAsync("dataset_remove", """{"id":"erp","datasetId":"customers"}""");
        Assert.Empty((await ReadSourceAsync())["datasets"]!.AsArray());

        // What they read is as it was.
        Assert.Equal(2, (await ReadOkAsync("/api/data-sources/erp/relations/landed/orders/rows"))["totalRowCount"]!.GetValue<int>());
        await MakeAsync("data_source_drop", """{"id":"erp"}""");
        await ReadAsync(await own.Client.GetAsync("/api/data-sources/erp"), HttpStatusCode.NotFound);
        Assert.Equal(
            SourceChangingTools.Order(StringComparer.Ordinal),
            script.Requests.SelectMany(request => request.Messages).SelectMany(message => message.ToolCalls)
                .Select(call => JsonNode.Parse(call.Input)!["tool"]!.GetValue<string>()).Distinct().Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task AChangeToDataSourcesThatCannotBeMadeIsToldToTheAgentAndOnlyAnEngineerIsListedTheToolsThatChange()
    {
        var script = Script()
            .Says(null, List("c1"), Use("c2", "dataset_rows", """{"id":"erp","datasetId":"orders","limit":1}"""), Use("c3", "dataset_remove", Orders))
            .Says("Removing a dataset takes an engineer.")
            .Says(
                null,
                List("c4"),
                Use("c5", "data_source_drop", """{"id":"erp"}"""),
                Use("c6", "dataset_register", """{"id":"erp","datasetId":"again","backingRelation":{"schema":"landed","name":"orders"},"columns":["order_id"]}"""),
                Use("c7", "dataset_register", """{"id":"erp","datasetId":"nothing","backingRelation":{"schema":"landed","name":"nothing"},"columns":["id"]}"""),
                Use("c8", "dataset_register", """{"id":"erp","backingRelation":{"schema":"landed","name":"customers"},"columns":["customer"]}"""),
                Use("c9", "data_source_relation_rows", """{"id":"erp","schema":"landed","name":"orders","limit":500}"""),
                Use("c10", "dataset_get", """{"id":"erp","datasetId":"nothing"}"""),
                Use("c11", "dataset_set_column_comment", """{"id":"erp","datasetId":"orders","column":"colour","text":"x"}"""),
                Use("c12", "dataset_remove", Orders))
            .Says("Most of that cannot be done. I have proposed removing the dataset.");
        await using var own = await StartAsync(script);
        await CreateErpAsync(own);
        var consumer = await own.SignedInAsAsync(UserRole.Consumer, "carla");
        var engineer = await own.SignedInAsAsync(UserRole.Engineer, "erik");

        // A consumer's agent is listed the tools that read, reads with them, and has none that changes anything.
        await AskAsync(consumer, "Remove the orders.");
        var forConsumer = Results(script.Requests[1]);
        Assert.Equal(SourceReadingTools, Listed(forConsumer[0].Content, "data_sources"));
        Assert.False(forConsumer[1].IsError, forConsumer[1].Content);
        Assert.Equal(2, JsonNode.Parse(forConsumer[1].Content)!["totalRowCount"]!.GetValue<int>());
        Assert.Equal((true, false), (forConsumer[2].IsError, forConsumer[2].IsProposal));
        Assert.Equal("There is no tool 'dataset_remove'. Call list_tools for the tools there are.", forConsumer[2].Content);

        // An engineer's agent is listed them all. What the deployment would refuse is told to it, and is no proposal.
        var chat = await AskAsync(engineer, "Tidy the source up.");
        var forEngineer = Results(script.Requests[3]);
        Assert.Equal([.. SourceReadingTools, .. SourceChangingTools], Listed(forEngineer[0].Content, "data_sources"));
        Assert.Equal(
            [
                "Data source 'erp' still has 1 dataset. Remove them first.",
                "landed.orders is already registered as dataset 'orders' of data source 'erp'.",
                "There is no table or view landed.nothing to register.",
                "The tool 'dataset_register' needs 'datasetId'. It takes: id, datasetId, backingRelation, columns, description, readings.",
                "'limit' is from 1 to 100. To read more, read the next page with 'offset'.",
                "Dataset 'nothing' of data source 'erp' is not registered.",
                "Dataset 'orders' of data source 'erp' has no column named 'colour'.",
            ],
            forEngineer.Skip(1).Take(7).Select(result => result.Content));
        Assert.All(forEngineer.Skip(1).Take(7), result => Assert.True(result is { IsError: true, IsProposal: false }, result.Content));

        // What can be made is proposed, and made as the engineer's own once they confirm it.
        Assert.True(forEngineer[8].IsProposal, forEngineer[8].Content);
        await ReadAsync(await own.Client.GetAsync("/api/data-sources/erp/datasets/orders"), HttpStatusCode.OK);
        await AssertProblemAsync(await ConfirmAsync(own.Client, chat, "c12"), HttpStatusCode.NotFound);
        script.Says("The dataset is removed.");
        var decided = await ReadAsync(await ConfirmAsync(engineer, chat, "c12"), HttpStatusCode.Accepted);
        Assert.Equal(("Confirmed", false), (
            decided["decisions"]![0]!["decision"]!.GetValue<string>(), decided["decisions"]![0]!["isError"]!.GetValue<bool>()));
        await ReadOnceAnsweredAsync(engineer, chat["id"]!.GetValue<Guid>());
        await ReadAsync(await own.Client.GetAsync("/api/data-sources/erp/datasets/orders"), HttpStatusCode.NotFound);
    }
}
