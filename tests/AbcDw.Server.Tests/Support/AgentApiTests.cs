using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// The classes that test the agent's tools area by area. Every test of theirs starts a
/// database and a host of its own, and several register sources and refresh transformations in
/// them. Run all at once, beside the rest of the project, they ask more of the one PostgreSQL
/// server the tests share than it answers in time, and tests of other classes time out. So
/// these classes run one after another.
/// </summary>
[CollectionDefinition(Name)]
public sealed class AgentToolTests
{
    public const string Name = "The agent's tools";
}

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

    /// <summary>The areas the tools fall into, in the order they are listed.</summary>
    protected static readonly string[] Areas =
        ["reference_data", "data_sources", "files", "transformations", "validations", "semantic_layer", "reports"];

    /// <summary>The tools for files that read, in the order they are listed.</summary>
    protected static readonly string[] FileReadingTools =
    [
        "directory_connection_list", "directory_connection_state", "directories_allowed", "directory_contents",
        "directory_file_preview", "file_source_files", "file_source_check", "file_source_loads",
    ];

    /// <summary>The tools for files that change something, in the order they are listed.</summary>
    protected static readonly string[] FileChangingTools =
    [
        "directory_connection_create", "directory_connection_change", "directory_connection_drop", "file_source_create",
        "file_source_folders_change", "file_source_load_start",
    ];

    /// <summary>The tools for transformations and refreshes that read, which every role has.</summary>
    protected static readonly string[] TransformationReadingTools =
    [
        "transformation_list", "transformation_get", "transformation_readable", "transformation_graph", "transformation_graph_all",
        "transformation_revisions", "transformation_changes", "transformation_rows", "transformation_executions",
        "refresh_list", "refresh_get", "refresh_schedule_list", "refresh_schedule_get", "refresh_schedule_times",
        "transformation_graph_of_dataset", "transformation_graph_of_source", "transformation_graph_of_reference",
        "transformation_tag_list", "environment_variable_list",
    ];

    /// <summary>The tools that carry SQL to look at or to try, which change nothing and take an engineer.</summary>
    protected static readonly string[] TransformationSqlTools = ["transformation_inspect_sql", "transformation_try_sql"];

    /// <summary>The tools for transformations and refreshes that change something, which take an engineer.</summary>
    protected static readonly string[] TransformationChangingTools =
    [
        "transformation_register", "transformation_change", "transformation_remove", "transformation_add_index",
        "transformation_drop_index", "transformation_add_constraint", "transformation_drop_constraint", "refresh_start",
        "refresh_cancel", "refresh_schedule_create", "refresh_schedule_change", "refresh_schedule_remove",
        "transformation_tag_create", "transformation_tag_change", "transformation_tag_delete", "transformation_set_tags",
    ];

    /// <summary>The tools for validations that read, which every role has.</summary>
    protected static readonly string[] ValidationReadingTools =
    [
        "validation_list", "validation_get", "validation_rows", "validation_checks", "validation_changes",
        "validation_checks_of_execution",
    ];

    /// <summary>The tools that carry the SQL of a validation to look at or to try, which change nothing and take an engineer.</summary>
    protected static readonly string[] ValidationSqlTools = ["validation_inspect_sql", "validation_try_sql"];

    /// <summary>The tools for validations that change something, which take an engineer.</summary>
    protected static readonly string[] ValidationChangingTools =
    [
        "validation_add", "validation_change", "validation_remove", "validation_check", "validation_check_all",
    ];

    /// <summary>The SQL of the transformation the tests register: every order, as the dataset has it.</summary>
    protected const string SalesSql = "SELECT order_id, customer, amount FROM source_erp.orders";

    /// <summary>The columns that SQL returns, as a transformation is registered with them.</summary>
    protected const string SalesColumns =
        """[{"name":"order_id","dataKind":"Int64"},{"name":"customer","dataKind":"String","maxLength":40},{"name":"amount","dataKind":"Decimal","precision":12,"scale":2}]""";

    private readonly string _folder = Directory.CreateTempSubdirectory("abcdw-agent-tools-").FullName;

    public void Dispose()
    {
        Directory.Delete(_folder, recursive: true);
        GC.SuppressFinalize(this);
    }

    protected static ScriptedAgentProvider Script() => new(AgentProviderKind.Claude);

    /// <summary>An API over a database of its own that has been set up and offers the agent, with what answers for it.</summary>
    /// <param name="agent">What answers for the agent.</param>
    /// <param name="database">The settings that connect to a database that is set up, for a test that also writes to it itself. Left out, a new one.</param>
    protected async Task<TestApi> StartAsync(IAgentProvider agent, string? database = null)
    {
        File.WriteAllText(Path.Combine(_folder, "claude_key"), "sk-ant-not-for-showing");
        var own = await Api.StartApiAsync(
            database ?? await Api.CreateSetUpDatabaseAsync(),
            new SecretStoreSettings { Key = SecretKey.Create(), Provided = new ProvidedSecrets(_folder) },
            agent: agent);
        await ReadAsync(
            await own.Client.PutAsJsonAsync(
                "/api/administration/agent",
                new
                {
                    isEnabled = true,
                    providers = new[] { new { kind = "Claude", secret = "claude_key", models = new[] { "claude-opus-5-5" } } },
                    @default = new { provider = "Claude", model = "claude-opus-5-5" },
                }),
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

    /// <summary>The two tables of an outside system, and a source <c>erp</c> that reads this database with the orders registered as a dataset.</summary>
    protected static async Task CreateOrdersDatasetAsync(TestApi own)
    {
        await CreateLandedTablesAsync(own);
        await ReadAsync(await own.Client.PostAsJsonAsync("/api/data-sources", new { id = "erp" }), HttpStatusCode.Created);
        await ReadAsync(
            await own.Client.PostAsJsonAsync(
                "/api/data-sources/erp/datasets",
                new
                {
                    id = "orders",
                    backingRelation = new { schema = "landed", name = "orders" },
                    columns = new[] { "order_id", "customer", "amount" },
                }),
            HttpStatusCode.Created);
    }

    /// <summary>
    /// That dataset, a transformation <c>sales</c> that holds its rows, and a refresh of it
    /// that has ended. Answers with the run as it ended.
    /// </summary>
    protected static async Task<JsonNode> CreateSalesAsync(TestApi own)
    {
        await CreateOrdersDatasetAsync(own);
        return await RegisterSalesAsync(own);
    }

    /// <summary>A transformation <c>sales</c> that holds the rows of the dataset, and a refresh of it that has ended. Answers with the run as it ended.</summary>
    protected static async Task<JsonNode> RegisterSalesAsync(TestApi own)
    {
        await ReadAsync(
            await own.Client.PostAsJsonAsync(
                "/api/transformations",
                JsonNode.Parse($$"""{"id":"sales","name":"Sales","sql":"{{SalesSql}}","columns":{{SalesColumns}},"mergeKeyColumns":["order_id"]}""")),
            HttpStatusCode.Created);
        var started = await ReadAsync(await own.Client.PostAsJsonAsync("/api/refreshes", new { all = true }), HttpStatusCode.Accepted);
        var run = await ReadRunOnceEndedAsync(own.Client, started["id"]!.GetValue<string>());
        Assert.Equal("Succeeded", run["status"]!.GetValue<string>());
        return run;
    }

    /// <summary>Reads a refresh run again and again until it is no longer running, which the host sees to after it has answered.</summary>
    protected static async Task<JsonNode> ReadRunOnceEndedAsync(HttpClient client, string runId)
    {
        for (var started = DateTime.UtcNow; ; await Task.Delay(100))
        {
            var run = await ReadAsync(await client.GetAsync($"/api/refreshes/{runId}"), HttpStatusCode.OK);
            if (run["status"]!.GetValue<string>() != "Running")
            {
                return run;
            }

            Assert.True(DateTime.UtcNow - started < Patience, "The run was still running after half a minute.");
        }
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
