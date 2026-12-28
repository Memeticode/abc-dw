using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// The agent's tools for transformations and for refreshing them, through the API: what the
/// agent is listed, that what a tool reads is what the API answers the chat's user, that SQL
/// is looked at and tried without anything being proposed, and that each tool that changes
/// something proposes, and makes its change once the chat's user confirms it. What answers is
/// a script, which makes the calls a model would: nobody is asked over the network.
/// </summary>
[Collection(AgentToolTests.Name)]
public sealed class TransformationAgentToolApiTests(ApiFixture api) : AgentApiTests(api)
{
    private static Task<HttpResponseMessage> ConfirmAsync(
        HttpClient client, JsonNode chat, string call, string? comment = null, bool? acceptWarnings = null) =>
        client.PostAsJsonAsync($"{Chats}/{chat["id"]!.GetValue<Guid>()}/proposals/{call}", new { comment, acceptWarnings });

    private static string[] Names(JsonNode? tools) => tools!.AsArray().Select(tool => tool!["name"]!.GetValue<string>()).ToArray();

    /// <summary>
    /// One database and one host for all of it, since each costs the server the tests share:
    /// first every change, from a dataset to a transformation that is removed again, then
    /// what is read of one that is registered and refreshed, then what is refused and to whom.
    /// </summary>
    [Fact]
    public async Task TheAgentChangesReadsAndTriesTransformationsAsItsUserMay()
    {
        var script = Script();
        await using var own = await StartAsync(script);
        await CreateOrdersDatasetAsync(own);

        await EveryToolThatChangesTransformationsMakesItsChangeOnceItIsConfirmedAsync(own, script);
        var run = (await RegisterSalesAsync(own))["id"]!.GetValue<string>();
        await TheAgentReadsWhatTheApiAnswersItsUserAndTriesSqlWithoutProposingAnythingAsync(own, script, run);
        await SqlIsTriedAndTransformationsAreChangedOnlyForAnEngineerAndWhatCannotBeDoneIsToldToTheAgentAsync(own, script);
    }

    private static async Task TheAgentReadsWhatTheApiAnswersItsUserAndTriesSqlWithoutProposingAnythingAsync(
        TestApi own, ScriptedAgentProvider script, string run)
    {
        var first = script.Requests.Count;
        const string Sql = "SELECT customer, count(*) AS orders FROM warehouse.sales GROUP BY customer";
        script
            .Says(null, List("c1"), List("c2", "transformations"))
            .Says(
                null,
                Use("r1", "transformation_list"),
                Use("r2", "transformation_get", """{"id":"sales"}"""),
                Use("r3", "transformation_readable"),
                Use("r4", "transformation_graph", """{"id":"sales"}"""),
                Use("r5", "transformation_graph_all"),
                Use("r6", "transformation_revisions", """{"id":"sales"}"""),
                Use("r7", "transformation_changes", """{"id":"sales"}"""),
                Use("r8", "transformation_rows", """{"id":"sales","limit":2,"sort":"-amount","filter":["customer:Equal:globex"]}"""),
                Use("r9", "transformation_executions", """{"id":"sales","limit":5}"""),
                Use("r10", "refresh_list", """{"limit":5}"""),
                Use("r11", "refresh_get", $$"""{"id":"{{run}}"}"""),
                Use("t1", "transformation_inspect_sql", $$"""{"sql":"{{Sql}}"}"""),
                Use("t2", "transformation_try_sql", $$"""{"sql":"{{Sql}}","limit":1}"""),
                Use("s1", "refresh_schedule_list"),
                Use("s2", "refresh_schedule_get", """{"id":"new_year"}"""),
                Use("s3", "refresh_schedule_times", """{"cron":"0 0 1 1 *","timeZone":"Europe/Oslo"}"""),
                Use("d1", "transformation_graph_of_dataset", """{"sourceId":"erp","datasetId":"orders"}"""),
                Use("d2", "transformation_graph_of_source", """{"sourceId":"erp"}"""),
                Use("d3", "transformation_graph_of_reference", """{"id":"countries"}"""),
                Use("g1", "transformation_tag_list"))
            .Says("There is one transformation, and it was refreshed.");

        // A schedule that is next due at the turn of the year, so that it says the same whenever it is asked.
        await new DataRefreshScheduleController(own.Sql).CreateAsync(
            new DataRefreshSchedule { Id = "new_year", Cron = "0 0 1 1 *", TimeZone = "Europe/Oslo", All = true },
            new SqlContext { User = ApiFixture.UserName });

        // A tag that the one transformation is marked with, to read with the tags.
        var gold = await new DataTransformationTagController(own.Sql).CreateAsync(
            new DataTransformationTag { Name = "gold" }, new SqlContext { User = ApiFixture.UserName });
        await new DataTransformationController(own.Sql).SetTagsAsync("sales", [gold.Id]);

        // A reference that nothing reads, to ask what is built on it.
        await ReadAsync(await own.Client.PostAsJsonAsync("/api/references", Countries("countries")), HttpStatusCode.Created);

        var chat = await AskAsync(own.Client, "What transformations are there?");

        // The agent is told what the area covers, and is listed every tool of it. Those that change something are marked.
        Assert.Contains("- Transformations: each one SELECT statement whose result is kept as a table", script.Requests[first].Instructions);
        Assert.Contains("such as warehouse.customer_orders", script.Requests[first].Instructions);
        var listed = Results(script.Requests[first + 1]);
        Assert.Equal(Areas, JsonNode.Parse(listed[0].Content)!["areas"]!.AsArray().Select(area => area!["area"]!.GetValue<string>()));
        var inFull = JsonNode.Parse(listed[1].Content)!["tools"]!.AsArray();
        Assert.Equal(
            TransformationReadingTools.Concat(TransformationSqlTools).Concat(TransformationChangingTools).Order(StringComparer.Ordinal),
            Names(inFull).Order(StringComparer.Ordinal));
        Assert.Equal(Names(inFull), Listed(listed[0].Content, "transformations"));
        Assert.Equal(
            TransformationChangingTools.Order(StringComparer.Ordinal),
            Names(new JsonArray(inFull.Where(tool => tool!["changes"]?.GetValue<bool>() == true).Select(tool => tool!.DeepClone()).ToArray()))
                .Order(StringComparer.Ordinal));

        // A change takes neither why it is made nor that tables may be cleared: both are for whoever confirms it to say.
        var changes = inFull.Single(tool => tool!["name"]!.GetValue<string>() == "transformation_change")!["input"]!["properties"]!.AsObject();
        Assert.Equal(
            ["id", "name", "description", "sql", "columns", "mergeKeyColumns", "identityColumn", "incremental", "tagIds"],
            changes.Select(property => property.Key));

        // SQL that is kept is to be written over lines, which the tools that keep it say.
        Assert.All(
            inFull.Where(tool => tool!["name"]!.GetValue<string>() is "transformation_register" or "transformation_change"),
            tool => Assert.Contains("Write the SQL laid out over lines, never as one long line", tool!["how"]!.GetValue<string>()));

        // What a tool reads is what the API answers the same user for the same request, to the letter.
        var read = Results(script.Requests[first + 2]);
        string[] paths =
        [
            "/api/transformations",
            "/api/transformations/sales",
            "/api/transformations/inspect/readable",
            "/api/transformations/sales/graph",
            "/api/transformation-graph",
            "/api/transformations/sales/revisions",
            "/api/transformations/sales/changes",
            "/api/transformations/sales/rows?limit=2&sort=-amount&filter=customer:Equal:globex",
            "/api/transformations/sales/executions?limit=5",
            "/api/refreshes?limit=5",
            $"/api/refreshes/{run}",
        ];
        for (var at = 0; at < paths.Length; at++)
        {
            Assert.False(read[at].IsError, $"{TransformationReadingTools[at]}: {read[at].Content}");
            Assert.Equal(await own.Client.GetStringAsync(paths[at]), read[at].Content);
        }

        Assert.Equal(["globex"], Column(JsonNode.Parse(read[7].Content)!, "customer"));
        Assert.Equal("Succeeded", JsonNode.Parse(read[10].Content)!["status"]!.GetValue<string>());

        // SQL is looked at and tried as the API does it for the same user, and nothing is proposed: it changes nothing.
        async Task<string> PostAsync(string path, object body) =>
            await (await own.Client.PostAsJsonAsync(path, body)).Content.ReadAsStringAsync();

        Assert.Equal((false, false), (read[11].IsError, read[11].IsProposal));
        Assert.Equal(await PostAsync("/api/transformations/inspect", new { sql = Sql }), read[11].Content);
        Assert.Equal(["customer", "orders"], Names(JsonNode.Parse(read[11].Content)!["columns"]));
        Assert.Equal((false, false), (read[12].IsError, read[12].IsProposal));
        Assert.Equal(await PostAsync("/api/transformations/inspect/rows?limit=1", new { sql = Sql }), read[12].Content);
        var tried = JsonNode.Parse(read[12].Content)!;
        Assert.Equal((1, 2), (tried["rows"]!.AsArray().Count, tried["totalRowCount"]!.GetValue<int>()));

        // The schedules are read as the API answers them, and an expression is said in words without keeping anything.
        string[] schedulePaths =
        [
            "/api/refresh-schedules",
            "/api/refresh-schedules/new_year",
            "/api/refresh-schedule-times?cron=0%200%201%201%20*&timeZone=Europe/Oslo",
        ];
        for (var at = 0; at < schedulePaths.Length; at++)
        {
            Assert.False(read[13 + at].IsError, $"{schedulePaths[at]}: {read[13 + at].Content}");
            Assert.Equal(await own.Client.GetStringAsync(schedulePaths[at]), read[13 + at].Content);
        }

        // What is built on a dataset is read from the dataset's side: the dataset, and the transformation that reads it.
        Assert.False(read[16].IsError, read[16].Content);
        Assert.Equal(await own.Client.GetStringAsync("/api/transformation-graph/datasets/erp/orders"), read[16].Content);
        Assert.Equal(
            ["SourceDataset orders", "Transformation sales"],
            JsonNode.Parse(read[16].Content)!["nodes"]!.AsArray().Select(node => $"{node!["kind"]} {node["id"]}"));

        // And from the side of the source as a whole, which has that one dataset.
        Assert.False(read[17].IsError, read[17].Content);
        Assert.Equal(await own.Client.GetStringAsync("/api/transformation-graph/sources/erp"), read[17].Content);
        Assert.Equal(read[16].Content, read[17].Content);

        // And of a reference, here one that no transformation reads: its table alone.
        Assert.False(read[18].IsError, read[18].Content);
        Assert.Equal(await own.Client.GetStringAsync("/api/transformation-graph/references/countries"), read[18].Content);
        Assert.Equal(
            ["Reference countries"],
            JsonNode.Parse(read[18].Content)!["nodes"]!.AsArray().Select(node => $"{node!["kind"]} {node["id"]}"));

        // The tags are read as the API answers them, each with how many transformations it marks, and the list says which.
        Assert.False(read[19].IsError, read[19].Content);
        Assert.Equal(await own.Client.GetStringAsync("/api/transformation-tags"), read[19].Content);
        Assert.Equal(("gold", 1), (
            JsonNode.Parse(read[19].Content)![0]!["name"]!.GetValue<string>(),
            JsonNode.Parse(read[19].Content)![0]!["transformationCount"]!.GetValue<int>()));
        Assert.Equal(["gold"], JsonNode.Parse(read[0].Content)![0]!["tags"]!.AsArray().Select(tag => tag!["name"]!.GetValue<string>()));

        Assert.EndsWith("(Europe/Oslo)", JsonNode.Parse(read[15].Content)!["says"]!.GetValue<string>());
        Assert.Equal(5, JsonNode.Parse(read[15].Content)!["nextDueAt"]!.AsArray().Count);

        // The chat shows them as tools that were used, not as changes to decide.
        var shown = chat["messages"]![3]!["calls"]!.AsArray();
        Assert.Equal("transformation_try_sql", shown[12]!["tool"]!.GetValue<string>());
        Assert.All(shown, call => Assert.False(call!["changes"]!.GetValue<bool>()));
        Assert.Equal("Finished", chat["messages"]!.AsArray()[^1]!["end"]!.GetValue<string>());
    }

    private static async Task EveryToolThatChangesTransformationsMakesItsChangeOnceItIsConfirmedAsync(TestApi own, ScriptedAgentProvider script)
    {
        // The agent is asked for one change after another, proposes each, and each is confirmed.
        JsonNode? chat = null;
        var step = 0;

        // Has the agent use a tool, which proposes, and answers with the call and what the chat shows of it.
        async Task<(string Call, JsonNode Shown, JsonNode Proposed)> ProposeAsync(string tool, string input)
        {
            var call = $"c{++step}";
            script.Says(null, Use(call, tool, input)).Says($"I have proposed {tool}.").Says("I have noted what you decided.");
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
            return (call, shown, JsonNode.Parse(proposed.Content)!);
        }

        // Confirms a proposal, and answers with what was decided once the agent has gone on.
        async Task<JsonNode> DecideAsync(string call, bool? acceptWarnings = null)
        {
            var decided = await ReadAsync(await ConfirmAsync(own.Client, chat!, call, $"Step {step}", acceptWarnings), HttpStatusCode.Accepted);
            chat = await ReadOnceAnsweredAsync(own.Client, chat!["id"]!.GetValue<Guid>());
            return decided["decisions"]![0]!;
        }

        async Task<JsonNode> MakeAsync(string tool, string input)
        {
            var (call, shown, proposed) = await ProposeAsync(tool, input);
            if (shown["preview"]!.GetValue<string>() == "Plan")
            {
                Assert.NotEmpty(proposed["wouldDo"]!.AsArray());
            }

            var decision = await DecideAsync(call);
            Assert.False(decision["isError"]!.GetValue<bool>(), $"{tool}: {decision["content"]}");
            return shown;
        }

        async Task<JsonNode> ReadOkAsync(string path) => await ReadAsync(await own.Client.GetAsync(path), HttpStatusCode.OK);
        Task<JsonNode> ReadSalesAsync() => ReadOkAsync("/api/transformations/sales");

        // A transformation is registered, with why the person said it is.
        var registered = await MakeAsync(
            "transformation_register",
            $$"""{"id":"sales","name":"Sales","description":"Every order.","sql":"{{SalesSql}}","columns":{{SalesColumns}},"mergeKeyColumns":["order_id"]}""");
        Assert.Equal(("Plan", true), (registered["preview"]!.GetValue<string>(), registered["keepsWhy"]!.GetValue<bool>()));
        var sales = await ReadSalesAsync();
        Assert.Equal(("Sales", "Every order.", 1), (
            sales["name"]!.GetValue<string>(), sales["description"]!.GetValue<string>(), sales["revision"]!.GetValue<int>()));
        Assert.Null(sales["publication"]);
        var history = await ReadOkAsync("/api/transformations/sales/changes");
        Assert.Equal(("Registered", ApiFixture.UserName, "Step 1"), (
            history[0]!["kind"]!.GetValue<string>(), history[0]!["changedBy"]!.GetValue<string>(), history[0]!["comment"]!.GetValue<string>()));

        // A refresh has no steps to lay out. Confirmed, it is started as the person's own, and goes on by itself.
        var (refreshing, refreshShown, _) = await ProposeAsync("refresh_start", """{"transformationIds":["sales"]}""");
        Assert.Equal(("None", true), (refreshShown["preview"]!.GetValue<string>(), refreshShown["keepsWhy"]!.GetValue<bool>()));
        Assert.Empty((await ReadOkAsync("/api/refreshes"))["items"]!.AsArray());
        var started = JsonNode.Parse((await DecideAsync(refreshing))["content"]!.GetValue<string>())!;
        var ended = await ReadRunOnceEndedAsync(own.Client, started["id"]!.GetValue<string>());
        Assert.Equal(("Succeeded", ApiFixture.UserName, "Step 2"), (
            ended["status"]!.GetValue<string>(), ended["requestedBy"]!.GetValue<string>(), ended["comment"]!.GetValue<string>()));
        Assert.Equal(2, (await ReadOkAsync("/api/transformations/sales/rows"))["totalRowCount"]!.GetValue<int>());
        Assert.Contains(
            $"confirmed the change you proposed with refresh_start (call {refreshing}), and it was made.", script.Requests[^1].Messages[^1].Text);

        // Its table is given an index and a constraint, and both are taken away again by the names it reports.
        await MakeAsync("transformation_add_index", """{"id":"sales","columns":[{"name":"customer"},{"name":"amount","isDescending":true}]}""");
        var index = Assert.Single((await ReadSalesAsync())["indexes"]!.AsArray())!["name"]!.GetValue<string>();
        await MakeAsync(
            "transformation_add_constraint",
            """{"id":"sales","kind":"Check","condition":{"kind":"Compare","column":"amount","comparison":"GreaterThanOrEqual","values":["0"]}}""");
        var constraint = Assert.Single((await ReadSalesAsync())["constraints"]!.AsArray())!["name"]!.GetValue<string>();
        await MakeAsync("transformation_drop_constraint", $$"""{"id":"sales","constraint":"{{constraint}}"}""");
        await MakeAsync("transformation_drop_index", $$"""{"id":"sales","index":"{{index}}"}""");
        sales = await ReadSalesAsync();
        Assert.Empty(sales["indexes"]!.AsArray());
        Assert.Empty(sales["constraints"]!.AsArray());
        history = await ReadOkAsync("/api/transformations/sales/changes");
        Assert.Equal(
            ["IndexDropped", "ConstraintDropped", "ConstraintAdded", "IndexAdded", "Registered"],
            history.AsArray().Select(change => change!["kind"]!.GetValue<string>()));
        Assert.Equal(
            ["Step 6", "Step 5", "Step 4", "Step 3", "Step 1"], history.AsArray().Select(change => change!["comment"]!.GetValue<string>()));

        // A change that takes a column away clears the table. The agent is told so, and cannot accept that for the person.
        const string Narrowed =
            """{"id":"sales","name":"Sales","sql":"SELECT order_id, customer FROM source_erp.orders","columns":[{"name":"order_id","dataKind":"Int64"},{"name":"customer","dataKind":"String","maxLength":40}],"mergeKeyColumns":["order_id"]}""";
        var (narrowing, _, wouldNarrow) = await ProposeAsync("transformation_change", Narrowed);
        Assert.Contains("Its table is cleared", Assert.Single(wouldNarrow["warnings"]!.AsArray())!.GetValue<string>());
        var refused = await DecideAsync(narrowing);
        Assert.True(refused["isError"]!.GetValue<bool>(), refused["content"]!.GetValue<string>());
        Assert.Equal(3, (await ReadSalesAsync())["columns"]!.AsArray().Count);
        Assert.Equal(2, (await ReadOkAsync("/api/transformations/sales/rows"))["totalRowCount"]!.GetValue<int>());

        // Proposed again, and confirmed by a person who accepts what it costs, the change is made and the table is empty.
        (narrowing, _, _) = await ProposeAsync("transformation_change", Narrowed);
        var narrowed = await DecideAsync(narrowing, acceptWarnings: true);
        Assert.False(narrowed["isError"]!.GetValue<bool>(), narrowed["content"]!.GetValue<string>());
        sales = await ReadSalesAsync();
        Assert.Equal(["order_id", "customer"], Names(sales["columns"]));
        Assert.Equal((2, ApiFixture.UserName), (sales["revision"]!.GetValue<int>(), sales["cleared"]!["by"]!.GetValue<string>()));
        Assert.Equal(0, (await ReadOkAsync("/api/transformations/sales/rows"))["totalRowCount"]!.GetValue<int>());

        // A run that is going on is cancelled. The load waits for a row that is held, which has an ID it is about to add.
        var table = new SqlObjectName("warehouse", "sales");
        (refreshing, _, _) = await ProposeAsync("refresh_start", """{"all":true}""");
        JsonNode cancelled;
        var held = await own.Sql.BeginBatchAsync();
        try
        {
            await held.ExecuteAsync(new InsertRowsCommand(table, [new("order_id"), new("customer")], [[1L, "held up"]]));
            started = JsonNode.Parse((await DecideAsync(refreshing))["content"]!.GetValue<string>())!;
            var runId = started["id"]!.GetValue<string>();
            Assert.Equal("Running", started["status"]!.GetValue<string>());
            var cancel = await MakeAsync("refresh_cancel", $$"""{"id":"{{runId}}"}""");
            Assert.Equal(("None", false), (cancel["preview"]!.GetValue<string>(), cancel["keepsWhy"]!.GetValue<bool>()));
            cancelled = await ReadRunOnceEndedAsync(own.Client, runId);
        }
        finally
        {
            await held.DisposeAsync();
        }

        Assert.Equal("Cancelled", cancelled["status"]!.GetValue<string>());
        Assert.NotNull(cancelled["cancelRequestedAt"]);

        // A schedule is created for it, with why, and is whoever confirmed it's. Changed, it becomes what is given, whole.
        var scheduled = await MakeAsync(
            "refresh_schedule_create",
            """{"id":"sales_mornings","description":"Before work.","cron":"0 6 * * MON-FRI","timeZone":"Europe/Oslo","transformationIds":["sales"],"withDownstream":true}""");
        Assert.Equal(("Plan", true), (scheduled["preview"]!.GetValue<string>(), scheduled["keepsWhy"]!.GetValue<bool>()));
        var schedule = await ReadOkAsync("/api/refresh-schedules/sales_mornings");
        Assert.Equal(
            ("Monday to Friday at 06:00 (Europe/Oslo)", ApiFixture.UserName, "Before work.", true),
            (schedule["schedule"]!["says"]!.GetValue<string>(), schedule["schedule"]!["owner"]!.GetValue<string>(),
                schedule["schedule"]!["description"]!.GetValue<string>(), schedule["schedule"]!["withDownstream"]!.GetValue<bool>()));
        Assert.StartsWith("Step ", Assert.Single(schedule["changes"]!.AsArray())!["comment"]!.GetValue<string>());
        await MakeAsync("refresh_schedule_change", """{"id":"sales_mornings","cron":"30 7 * * *","all":true,"isEnabled":false}""");
        schedule = await ReadOkAsync("/api/refresh-schedules/sales_mornings");
        Assert.Equal(
            ("Every day at 07:30 (UTC)", true, false, false),
            (schedule["schedule"]!["says"]!.GetValue<string>(), schedule["schedule"]!["all"]!.GetValue<bool>(),
                schedule["schedule"]!["isEnabled"]!.GetValue<bool>(), schedule["schedule"]!["withDownstream"]!.GetValue<bool>()));
        Assert.Null(schedule["schedule"]!["description"]);
        Assert.Equal(["Changed", "Created"], schedule["changes"]!.AsArray().Select(change => change!["kind"]!.GetValue<string>()));
        var unscheduled = await MakeAsync("refresh_schedule_remove", """{"id":"sales_mornings"}""");
        Assert.Equal(("Plan", false), (unscheduled["preview"]!.GetValue<string>(), unscheduled["keepsWhy"]!.GetValue<bool>()));
        await ReadAsync(await own.Client.GetAsync("/api/refresh-schedules/sales_mornings"), HttpStatusCode.NotFound);

        // A tag is created, which keeps no reason, and the transformation is marked with it, which does.
        var tagging = await MakeAsync("transformation_tag_create", """{"name":"gold","description":"Ready for reports.","color":"Yellow"}""");
        Assert.Equal(("Plan", false), (tagging["preview"]!.GetValue<string>(), tagging["keepsWhy"]!.GetValue<bool>()));
        var tag = (await ReadOkAsync("/api/transformation-tags"))[0]!;
        var tagId = tag["id"]!.GetValue<int>();
        Assert.Equal(("gold", "Yellow", 0), (
            tag["name"]!.GetValue<string>(), tag["color"]!.GetValue<string>(), tag["transformationCount"]!.GetValue<int>()));
        var marking = await MakeAsync("transformation_set_tags", $$"""{"id":"sales","tagIds":[{{tagId}}]}""");
        Assert.Equal(("Plan", true), (marking["preview"]!.GetValue<string>(), marking["keepsWhy"]!.GetValue<bool>()));
        Assert.Equal(["gold"], (await ReadSalesAsync())["tags"]!.AsArray().Select(each => each!["name"]!.GetValue<string>()));
        var marked = (await ReadOkAsync("/api/transformations/sales/changes"))[0]!;
        Assert.Equal("TagsChanged", marked["kind"]!.GetValue<string>());
        Assert.Equal(["gold"], marked["tagsAdded"]!.AsArray().Select(each => each!.GetValue<string>()));
        Assert.StartsWith("Step ", marked["comment"]!.GetValue<string>());

        // The tag is given another name and stays on the transformation. Deleted, it is taken from it, which the proposal warns of.
        await MakeAsync("transformation_tag_change", $$"""{"id":{{tagId}},"name":"Gold layer"}""");
        Assert.Equal(["Gold layer"], (await ReadSalesAsync())["tags"]!.AsArray().Select(each => each!["name"]!.GetValue<string>()));
        Assert.Null((await ReadOkAsync($"/api/transformation-tags/{tagId}"))["color"]);
        var (deleting, _, wouldDelete) = await ProposeAsync("transformation_tag_delete", $$"""{"id":{{tagId}}}""");
        Assert.Contains("1 transformation is marked with it, and loses it: sales.", wouldDelete.ToJsonString());
        Assert.False((await DecideAsync(deleting))["isError"]!.GetValue<bool>());
        Assert.Empty((await ReadSalesAsync())["tags"]!.AsArray());
        Assert.Empty((await ReadOkAsync("/api/transformation-tags")).AsArray());

        // The transformation is removed, which keeps no reason.
        var removed = await MakeAsync("transformation_remove", """{"id":"sales"}""");
        Assert.False(removed["keepsWhy"]!.GetValue<bool>());
        await ReadAsync(await own.Client.GetAsync("/api/transformations/sales"), HttpStatusCode.NotFound);
        Assert.Equal(
            TransformationChangingTools.Order(StringComparer.Ordinal),
            script.Requests.SelectMany(request => request.Messages).SelectMany(message => message.ToolCalls)
                .Select(call => JsonNode.Parse(call.Input)!["tool"]!.GetValue<string>()).Distinct().Order(StringComparer.Ordinal));
    }

    private static async Task SqlIsTriedAndTransformationsAreChangedOnlyForAnEngineerAndWhatCannotBeDoneIsToldToTheAgentAsync(
        TestApi own, ScriptedAgentProvider script)
    {
        var first = script.Requests.Count;
        script
            .Says(
                null,
                List("c1"),
                Use("c2", "transformation_rows", """{"id":"sales","limit":1}"""),
                Use("c3", "transformation_try_sql", $$"""{"sql":"{{SalesSql}}"}"""),
                Use("c4", "refresh_start", """{"all":true}"""))
            .Says("Trying SQL and refreshing take an engineer.")
            .Says(
                null,
                List("c5"),
                Use("c6", "transformation_try_sql", """{"sql":"SELECT order_id FROM landed.orders"}"""),
                Use("c7", "transformation_inspect_sql", """{"sql":"DELETE FROM warehouse.sales"}"""),
                Use("c8", "transformation_try_sql", $$"""{"sql":"{{SalesSql}}","limit":500}"""),
                Use("c9", "transformation_register", $$"""{"id":"sales","sql":"{{SalesSql}}","columns":{{SalesColumns}},"mergeKeyColumns":["order_id"]}"""),
                Use("c10", "transformation_register", """{"id":"raw","sql":"SELECT order_id FROM landed.orders","columns":[{"name":"order_id","dataKind":"Int64"}],"mergeKeyColumns":["order_id"]}"""),
                Use("c11", "transformation_remove", """{"id":"nothing"}"""),
                Use("c12", "refresh_get", """{"id":"not-a-run"}"""),
                Use("c13", "transformation_drop_index", """{"id":"sales","index":"nothing"}"""))
            .Says("None of that can be done.");
        var consumer = await own.SignedInAsAsync(UserRole.Consumer, "carla");
        var engineer = await own.SignedInAsAsync(UserRole.Engineer, "erik");

        // A consumer's agent is listed the tools that read, and reads with them. It has none that carries SQL or changes anything.
        await AskAsync(consumer, "Refresh everything.");
        var forConsumer = Results(script.Requests[first + 1]);
        Assert.Equal(TransformationReadingTools.Order(StringComparer.Ordinal), Listed(forConsumer[0].Content, "transformations").Order(StringComparer.Ordinal));
        Assert.Equal(ValidationReadingTools.Order(StringComparer.Ordinal), Listed(forConsumer[0].Content, "validations").Order(StringComparer.Ordinal));
        Assert.Equal(2, JsonNode.Parse(forConsumer[1].Content)!["totalRowCount"]!.GetValue<int>());
        Assert.Equal(
            [
                "There is no tool 'transformation_try_sql'. Call list_tools for the tools there are.",
                "There is no tool 'refresh_start'. Call list_tools for the tools there are.",
            ],
            forConsumer.Skip(2).Select(result => result.Content));

        // An engineer's agent is listed them all. What the deployment refuses is told to it, and is no proposal.
        await AskAsync(engineer, "Tidy up.");
        var forEngineer = Results(script.Requests[first + 3]);
        Assert.Equal(
            TransformationReadingTools.Concat(TransformationSqlTools).Concat(TransformationChangingTools).Order(StringComparer.Ordinal),
            Listed(forEngineer[0].Content, "transformations").Order(StringComparer.Ordinal));
        Assert.All(forEngineer.Skip(1), result => Assert.True(result is { IsError: true, IsProposal: false }, result.Content));
        Assert.All(forEngineer.Skip(1), result => Assert.False(string.IsNullOrWhiteSpace(result.Content)));
        Assert.Contains("landed.orders", forEngineer[1].Content);
        Assert.Equal("'limit' is from 1 to 100. To read more, read the next page with 'offset'.", forEngineer[3].Content);
        Assert.Contains("landed.orders", forEngineer[5].Content);
        Assert.Equal("There is no transformation 'nothing'.", forEngineer[6].Content);
        Assert.Equal("The table of transformation 'sales' has no index named 'nothing'.", forEngineer[8].Content);

        // Nothing came of any of it.
        Assert.Equal(2, (await ReadAsync(await own.Client.GetAsync("/api/transformations/sales/rows"), HttpStatusCode.OK))["totalRowCount"]!.GetValue<int>());
        Assert.Single((await ReadAsync(await own.Client.GetAsync("/api/transformations"), HttpStatusCode.OK)).AsArray());
    }
}
