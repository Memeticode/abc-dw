using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// Shared helpers for tests of the agent's tools through the API. A deployment has one agent,
/// so each test runs an API over a database of its own, and what answers is a script, which
/// makes the calls a model would: nobody is asked over the network.
/// </summary>
public abstract class AgentApiTests(ApiFixture api) : ApiTests(api), IDisposable
{
    protected const string Chats = "/api/agent/chats";

    protected static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    /// <summary>The tools for reference data that read, which every role has.</summary>
    protected static readonly string[] ReadingTools =
    [
        "reference_list", "reference_get", "reference_rows", "reference_row_history", "reference_changes",
        "reference_definition_changes",
    ];

    /// <summary>The tools for reference data that change something, which take an engineer.</summary>
    protected static readonly string[] ChangingTools =
    [
        "reference_create", "reference_drop", "reference_set_description", "reference_change_columns", "reference_add_index",
        "reference_drop_index", "reference_add_foreign_key", "reference_drop_foreign_key", "reference_add_check",
        "reference_drop_check", "reference_add_rows", "reference_add_or_change_rows", "reference_change_row",
        "reference_delete_row", "reference_import_rows",
    ];

    /// <summary>The tools for data sources that read, which every role has.</summary>
    protected static readonly string[] SourceReadingTools =
    [
        "data_source_list", "data_source_get", "data_source_state", "data_source_diagram", "data_source_description_history",
        "data_source_relations", "data_source_relation_columns", "data_source_relation_constraints",
        "data_source_relation_indexes", "data_source_relation_rows", "dataset_get", "dataset_rows",
        "dataset_description_history", "dataset_column_comment_history",
    ];

    /// <summary>The tools for data sources that change something, which take an engineer.</summary>
    protected static readonly string[] SourceChangingTools =
    [
        "data_source_create", "data_source_set_description", "data_source_drop", "dataset_register", "dataset_register_many",
        "dataset_set_description", "dataset_set_column_comment", "dataset_remove",
    ];

    private readonly string _folder = Directory.CreateTempSubdirectory("abcdw-agent-tools-").FullName;

    public void Dispose()
    {
        Directory.Delete(_folder, recursive: true);
        GC.SuppressFinalize(this);
    }

    protected static ScriptedAgentProvider Script() => new(AgentProviderKind.Claude);

    /// <summary>An API over a database of its own that has been set up and offers the agent, with what answers for it.</summary>
    protected async Task<TestApi> StartAsync(IAgentProvider agent)
    {
        File.WriteAllText(Path.Combine(_folder, "claude_key"), "sk-ant-not-for-showing");
        var own = await Api.StartApiAsync(
            await Api.CreateDatabaseAsync(),
            new SecretStoreSettings { Key = SecretKey.Create(), Provided = new ProvidedSecrets(_folder) },
            agent: agent);
        await ReadAsync(await own.Client.PostAsync("/api/administration/database/setup", null), HttpStatusCode.OK);
        await ReadAsync(
            await own.Client.PutAsJsonAsync(
                "/api/administration/agent",
                new { isEnabled = true, provider = "Claude", model = "claude-opus-5-5", secret = "claude_key" }),
            HttpStatusCode.OK);
        return own;
    }

    /// <summary>A reference of three countries, one of which was changed after it was added.</summary>
    protected static async Task CreateCountriesAsync(HttpClient client)
    {
        await ReadAsync(await client.PostAsJsonAsync("/api/references", Countries("countries")), HttpStatusCode.Created);
        var rows = new[]
        {
            new { code = "NO", label = "Norway", rank = 1 }, new { code = "SE", label = "Sweden", rank = 2 },
            new { code = "DK", label = "Denmark", rank = 3 },
        };
        await ReadAsync(await client.PostAsJsonAsync("/api/references/countries/rows", new { rows }), HttpStatusCode.OK);
        await ReadAsync(
            await client.PutAsJsonAsync("/api/references/countries/rows", new { rows = new[] { new { code = "NO", label = "Norge", rank = 1 } } }),
            HttpStatusCode.OK);
    }

    /// <summary>
    /// Two tables in a schema of their own, which stands for an outside system: orders, with
    /// two rows, and customers, with one.
    /// </summary>
    protected static async Task CreateLandedTablesAsync(TestApi own)
    {
        await own.Sql.ExecuteAsync(new CreateSchemaCommand("landed"));
        var orders = new SqlObjectName("landed", "orders");
        await own.Sql.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = orders,
            Columns =
            [
                new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.Int64, IsNullable = false },
                new SqlColumn { Name = new("customer"), DataKind = SqlDataKind.String, MaxLength = 40 },
                new SqlColumn { Name = new("amount"), DataKind = SqlDataKind.Decimal, Precision = 12, Scale = 2 },
            ],
            KeyColumns = [new("order_id")],
        }));
        await own.Sql.ExecuteAsync(new InsertRowsCommand(
            orders, [new("order_id"), new("customer"), new("amount")], [[1L, "acme", 10.5m], [2L, "globex", 20m]]));

        var customers = new SqlObjectName("landed", "customers");
        await own.Sql.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = customers,
            Columns =
            [
                new SqlColumn { Name = new("customer"), DataKind = SqlDataKind.String, MaxLength = 40, IsNullable = false },
                new SqlColumn { Name = new("city"), DataKind = SqlDataKind.String, MaxLength = 80 },
            ],
            KeyColumns = [new("customer")],
        }));
        await own.Sql.ExecuteAsync(new InsertRowsCommand(customers, [new("customer"), new("city")], [["acme", "Oslo"]]));
    }

    protected static AgentToolCall List(string id, string? area = null) =>
        new(id, AgentToolCatalog.ListTool, area is null ? "{}" : $$"""{"area":"{{area}}"}""");

    protected static AgentToolCall Use(string id, string tool, string input = "{}") =>
        new(id, AgentToolCatalog.UseTool, $$"""{"tool":"{{tool}}","input":{{input}}}""");

    /// <summary>Starts a chat and writes to it, and answers with the chat once the agent has answered.</summary>
    protected static async Task<JsonNode> AskAsync(HttpClient client, string text)
    {
        var chat = (await ReadAsync(await client.PostAsJsonAsync(Chats, new { }), HttpStatusCode.Created))["id"]!.GetValue<Guid>();
        await ReadAsync(await client.PostAsJsonAsync($"{Chats}/{chat}/messages", new { text }), HttpStatusCode.Accepted);
        return await ReadOnceAnsweredAsync(client, chat);
    }

    /// <summary>Reads a chat again and again until no answer is being written in it.</summary>
    protected static async Task<JsonNode> ReadOnceAnsweredAsync(HttpClient client, Guid chat)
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

    /// <summary>The results the last message of a request holds: what the tools the agent called came to, as the provider is sent them.</summary>
    protected static AgentToolResult[] Results(AgentRequest request) =>
        request.Messages[^1].Parts.OfType<AgentToolResult>().ToArray();

    /// <summary>The names of the tools a listing of one area, or of the first of all areas, holds.</summary>
    protected static string[] Listed(string listing)
    {
        var listed = JsonNode.Parse(listing)!;
        return (listed["tools"] ?? listed["areas"]![0]!["tools"])!.AsArray().Select(tool => tool!["name"]!.GetValue<string>()).ToArray();
    }

    /// <summary>The names of the tools a listing of all areas holds for one of them, or none where the area is not listed.</summary>
    protected static string[] Listed(string listing, string area) =>
        JsonNode.Parse(listing)!["areas"]!.AsArray()
            .Where(each => each!["area"]!.GetValue<string>() == area)
            .SelectMany(each => each!["tools"]!.AsArray())
            .Select(tool => tool!["name"]!.GetValue<string>())
            .ToArray();
}
