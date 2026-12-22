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
}
