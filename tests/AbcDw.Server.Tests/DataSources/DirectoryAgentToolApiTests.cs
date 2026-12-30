using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// The agent's tools for files, through the API: what the agent is listed, that what a tool
/// reads is what the API answers the chat's user, by the endpoint itself, and that each tool
/// that changes something proposes, and makes its change once the chat's user confirms it.
/// What answers is a script, which makes the calls a model would: nobody is asked over the
/// network.
/// </summary>
[Collection(AgentToolTests.Name)]
public sealed class DirectoryAgentToolApiTests(ApiFixture api) : AgentApiTests(api)
{
    private const string Header = "Order ID,Customer,Amount,Ordered On\n";

    private const string Orders = """{"id":"exports","datasetId":"orders"}""";

    private const string RegisterOrders =
        """
        {"id":"exports","datasetId":"orders","pattern":"orders_*.csv","description":"What finance exports.","columns":[
          {"name":"order_id","dataKind":"Int64","isNullable":false,"header":"Order ID"},
          {"name":"customer","dataKind":"String","header":"Customer"},
          {"name":"amount","dataKind":"Decimal","header":"Amount"}]}
        """;

    private static Task<HttpResponseMessage> ConfirmAsync(HttpClient client, JsonNode chat, string call, string? comment = null) =>
        client.PostAsJsonAsync($"{Chats}/{chat["id"]!.GetValue<Guid>()}/proposals/{call}", new { comment });

    /// <summary>A directory of its own under the one the API lets be read, with a file of two orders in its directory <c>exports</c>.</summary>
    private string CreateDirectory()
    {
        var path = Path.Combine(Api.AllowedDirectory, Unique("share"));
        Directory.CreateDirectory(Path.Combine(path, "exports"));
        File.WriteAllText(Path.Combine(path, "exports", "orders_01.csv"), Header + "1,acme,10.5,2026-01-02\n2,globex,20,2026-01-03\n");
        return path;
    }

    /// <summary>A connection to a directory, a source that is its directory <c>exports</c>, and the orders registered and loaded once.</summary>
    private async Task CreateExportsAsync(TestApi own)
    {
        var path = CreateDirectory();
        await ReadAsync(await own.Client.PostAsJsonAsync("/api/directory-connections", new { id = "share", path }), HttpStatusCode.Created);
        await ReadAsync(
            await own.Client.PostAsJsonAsync("/api/data-sources", new { id = "exports", connectionId = "share", directory = "exports" }),
            HttpStatusCode.Created);
        var register = JsonNode.Parse(RegisterOrders)!.AsObject();
        register["id"] = "orders";
        register.Remove("datasetId");
        await ReadAsync(await own.Client.PostAsJsonAsync("/api/data-sources/exports/file-datasets", register), HttpStatusCode.Created);
        await ReadAsync(
            await own.Client.PostAsJsonAsync("/api/data-sources/exports/datasets/orders/loads", new { comment = "First load" }),
            HttpStatusCode.OK);
    }

    [Fact]
    public async Task TheAgentIsListedTheToolsForFilesAndReadsWithThemWhatTheApiAnswersItsUser()
    {
        var script = Script()
            .Says(null, List("c1"), List("c2", "files"))
            .Says(
                null,
                Use("r1", "directory_connection_list"),
                Use("r2", "directory_connection_state", """{"id":"share"}"""),
                Use("r3", "directories_allowed"),
                Use("r4", "data_source_files", """{"id":"exports"}"""),
                Use("r5", "data_source_file_preview", """{"id":"exports","name":"orders_01.csv","limit":1,"hasHeader":true}"""),
                Use("r6", "dataset_files", Orders),
                Use("r7", "dataset_loads", Orders))
            .Says("There is one dataset of files, loaded once.");
        await using var own = await StartAsync(script);
        await CreateExportsAsync(own);

        var chat = await AskAsync(own.Client, "What files are there?");

        // The agent is told what the area covers, and is listed it after the data sources, with every tool of it.
        Assert.Contains("- Files: data that arrives as files in a directory of the host", script.Requests[0].Instructions);
        var listed = Results(script.Requests[1]);
        Assert.Equal(Areas, JsonNode.Parse(listed[0].Content)!["areas"]!.AsArray().Select(area => area!["area"]!.GetValue<string>()));
        Assert.Equal([.. FileReadingTools, .. FileChangingTools], Listed(listed[0].Content, "files"));
        var inFull = JsonNode.Parse(listed[1].Content)!["tools"]!.AsArray();
        Assert.Equal([.. FileReadingTools, .. FileChangingTools], inFull.Select(tool => tool!["name"]!.GetValue<string>()));
        Assert.All(inFull.Take(FileReadingTools.Length), tool => Assert.Null(tool!["changes"]));
        Assert.All(inFull.Skip(FileReadingTools.Length), tool => Assert.True(tool!["changes"]!.GetValue<bool>()));
        var registers = inFull.Single(tool => tool!["name"]!.GetValue<string>() == "file_dataset_register")!["input"]!;
        Assert.Equal(
            ["id", "datasetId", "pattern", "delimiter", "quote", "hasHeader", "columns", "description"],
            registers["properties"]!.AsObject().Select(property => property.Key));
        Assert.Equal(
            ["id", "datasetId", "pattern", "columns"], registers["required"]!.AsArray().Select(name => name!.GetValue<string>()));

        // What a tool reads is what the API answers the same user for the same request, to the letter.
        var read = Results(script.Requests[2]);
        string[] paths =
        [
            "/api/directory-connections",
            "/api/directory-connections/share/state",
            "/api/administration/directories",
            "/api/data-sources/exports/files",
            "/api/data-sources/exports/files/orders_01.csv/preview?limit=1&hasHeader=true",
            "/api/data-sources/exports/datasets/orders/files",
            "/api/data-sources/exports/datasets/orders/loads",
        ];
        Assert.Equal(paths.Length, read.Length);
        for (var at = 0; at < paths.Length; at++)
        {
            Assert.False(read[at].IsError, $"{FileReadingTools[at]}: {read[at].Content}");
            Assert.Equal(await own.Client.GetStringAsync(paths[at]), read[at].Content);
        }

        // And it is what was put there.
        Assert.Equal("share", JsonNode.Parse(read[0].Content)![0]!["id"]!.GetValue<string>());
        Assert.Equal("exports", JsonNode.Parse(read[1].Content)!["directories"]![0]!.GetValue<string>());
        Assert.Equal("orders", JsonNode.Parse(read[3].Content)![0]!["datasetId"]!.GetValue<string>());
        Assert.Equal("order_id", JsonNode.Parse(read[4].Content)!["columns"]![0]!["name"]!.GetValue<string>());
        Assert.Equal("Loaded", JsonNode.Parse(read[5].Content)!["files"]![0]!["state"]!.GetValue<string>());
        Assert.Equal("First load", JsonNode.Parse(read[6].Content)![0]!["comment"]!.GetValue<string>());
        Assert.Equal(FileReadingTools, chat["messages"]![3]!["calls"]!.AsArray().Select(call => call!["tool"]!.GetValue<string>()));
    }

    [Fact]
    public async Task EveryToolThatChangesFilesMakesItsChangeOnceItIsConfirmed()
    {
        // The agent is asked for one change after another, proposes each, and each is confirmed.
        var script = Script();
        await using var own = await StartAsync(script);
        var path = CreateDirectory();
        JsonNode? chat = null;
        var step = 0;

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

            // Using the tool changed nothing: it was proposed.
            var proposed = Results(script.Requests[^1])[^1];
            Assert.True(proposed.IsProposal, $"{tool}: {proposed.Content}");
            var shown = chat["messages"]!.AsArray().SelectMany(message => message!["calls"]!.AsArray()).Single(each => each!["id"]!.GetValue<string>() == call)!;
            Assert.True(shown["changes"]!.GetValue<bool>());
            if (shown["preview"]!.GetValue<string>() == "Plan")
            {
                Assert.NotEmpty(JsonNode.Parse(proposed.Content)!["wouldDo"]!.AsArray());
            }

            var decided = await ReadAsync(await ConfirmAsync(own.Client, chat, call, $"Step {step}"), HttpStatusCode.Accepted);
            var decision = decided["decisions"]![0]!;
            Assert.False(decision["isError"]!.GetValue<bool>(), $"{tool}: {decision["content"]}");
            chat = await ReadOnceAnsweredAsync(own.Client, chat["id"]!.GetValue<Guid>());
            return (shown, decision);
        }

        async Task<JsonNode> ReadOkAsync(string address) => await ReadAsync(await own.Client.GetAsync(address), HttpStatusCode.OK);

        // A connection to a directory is made, which takes no password and so can be made from a chat.
        var (connected, _) = await MakeAsync("directory_connection_create", JsonSerializer.Serialize(new { id = "share", path }));
        Assert.Equal(("Plan", false), (connected["preview"]!.GetValue<string>(), connected["keepsWhy"]!.GetValue<bool>()));
        Assert.Equal(path, (await ReadOkAsync("/api/directory-connections/share"))["path"]!.GetValue<string>());

        // A source is made its directory, with the tool every source is made with.
        await MakeAsync("data_source_create", """{"id":"exports","connectionId":"share","directory":"exports"}""");
        Assert.Equal("Directory", (await ReadOkAsync("/api/data-sources/exports"))["type"]!.GetValue<string>());

        // Its files are registered under the ID the tool was given for the dataset, and no row is copied.
        await MakeAsync("file_dataset_register", RegisterOrders);
        var files = await ReadOkAsync("/api/data-sources/exports/datasets/orders/files");
        Assert.Equal(("orders_*.csv", "New"), (files["pattern"]!.GetValue<string>(), files["files"]![0]!["state"]!.GetValue<string>()));
        Assert.Equal(0, (await ReadOkAsync("/api/data-sources/exports/datasets/orders/rows"))["totalRowCount"]!.GetValue<int>());

        // A load has no steps to lay out. Confirmed, it is run as the person's own, with why they said it is, and says how it went.
        var (loading, loaded) = await MakeAsync("dataset_load_start", Orders);
        Assert.Equal(("None", true), (loading["preview"]!.GetValue<string>(), loading["keepsWhy"]!.GetValue<bool>()));
        var load = JsonNode.Parse(loaded["content"]!.GetValue<string>())!;
        Assert.Equal(("Succeeded", 2L, ApiFixture.UserName, "Step 4"), (
            load["status"]!.GetValue<string>(), load["rowsAdded"]!.GetValue<long>(), load["startedBy"]!.GetValue<string>(),
            load["comment"]!.GetValue<string>()));
        Assert.Equal(2, (await ReadOkAsync("/api/data-sources/exports/datasets/orders/rows"))["totalRowCount"]!.GetValue<int>());

        // The connection is pointed at another directory, and dropped once nothing is a directory of it.
        var other = CreateDirectory();
        await MakeAsync("directory_connection_change", JsonSerializer.Serialize(new { id = "share", path = other }));
        Assert.Equal(other, (await ReadOkAsync("/api/directory-connections/share"))["path"]!.GetValue<string>());
        await MakeAsync("dataset_remove", Orders);
        await MakeAsync("data_source_drop", """{"id":"exports"}""");
        await MakeAsync("directory_connection_drop", """{"id":"share"}""");
        await ReadAsync(await own.Client.GetAsync("/api/directory-connections/share"), HttpStatusCode.NotFound);

        var used = script.Requests.SelectMany(request => request.Messages).SelectMany(message => message.ToolCalls)
            .Select(call => JsonNode.Parse(call.Input)!["tool"]!.GetValue<string>())
            .ToHashSet();
        Assert.All(FileChangingTools, tool => Assert.Contains(tool, used));
    }

    [Fact]
    public async Task EachRoleIsListedTheToolsForFilesItMayUseAndWhatCannotBeDoneIsToldToTheAgent()
    {
        var script = Script()
            .Says(null, List("c1"))
            .Says("You can read the files.")
            .Says(
                null,
                List("c2"),
                Use("c3", "file_dataset_register", RegisterOrders),
                Use("c4", "data_source_file_preview", """{"id":"exports","name":"missing.csv"}"""),
                Use("c5", "directory_connection_drop", """{"id":"share"}"""),
                Use("c6", "dataset_load_start", """{"id":"exports","datasetId":"orders","type":"Reload"}"""))
            .Says("I have proposed a reload.");
        await using var own = await StartAsync(script);
        await CreateExportsAsync(own);
        var consumer = await own.SignedInAsAsync(UserRole.Consumer, "carla");
        var engineer = await own.SignedInAsAsync(UserRole.Engineer, "erik");

        // A consumer's agent is listed the tools that read what a consumer reads, and none that changes anything.
        await AskAsync(consumer, "What can you do with files?");
        Assert.Equal(
            FileReadingTools.Except(["directories_allowed"]), Listed(Results(script.Requests[1])[0].Content, "files"));

        // An engineer's agent registers and loads, and makes no connection: that takes an administrator.
        var chat = await AskAsync(engineer, "Reload the orders.");
        var forEngineer = Results(script.Requests[3]);
        Assert.Equal(
            [.. FileReadingTools, "file_dataset_register", "dataset_load_start"], Listed(forEngineer[0].Content, "files"));
        Assert.Equal(
            [
                "Dataset 'orders' of data source 'exports' is already registered.",
                "The directory of data source 'exports' has no file named missing.csv.",
                "There is no tool 'directory_connection_drop'. Call list_tools for the tools there are.",
            ],
            forEngineer.Skip(1).Take(3).Select(result => result.Content));
        Assert.All(forEngineer.Skip(1).Take(3), result => Assert.True(result is { IsError: true, IsProposal: false }, result.Content));

        // What can be done is proposed, and done as the engineer's own once they confirm it.
        Assert.True(forEngineer[4].IsProposal, forEngineer[4].Content);
        script.Says("The orders are reloaded.");
        var decided = await ReadAsync(await ConfirmAsync(engineer, chat, "c6", "Asked by finance"), HttpStatusCode.Accepted);
        Assert.False(decided["decisions"]![0]!["isError"]!.GetValue<bool>(), decided.ToJsonString());
        await ReadOnceAnsweredAsync(engineer, chat["id"]!.GetValue<Guid>());
        var latest = (await own.Client.GetFromJsonAsync<JsonNode>("/api/data-sources/exports/datasets/orders/loads"))![0]!;
        Assert.Equal(("Reload", "Succeeded", "erik", "Asked by finance"), (
            latest["type"]!.GetValue<string>(), latest["status"]!.GetValue<string>(), latest["startedBy"]!.GetValue<string>(),
            latest["comment"]!.GetValue<string>()));
    }
}
