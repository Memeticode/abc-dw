using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// The agent's tools for the semantic layer: it defines by proposing, which is made when the
/// person confirms it, and reads what the API answers its user.
/// </summary>
public sealed class SemanticAgentToolApiTests(ApiFixture api) : AgentApiTests(api)
{
    private const string Customer =
        """{"id":"customer","definition":{"id":"customer","name":"Customer","attributeFields":[{"id":"customer-number","kind":"integer"}],"keyFields":["customer-number"]}}""";

    private static readonly string[] SemanticReadingTools =
    [
        "semantic_get", "semantic_functions", "semantic_entity_history", "semantic_population_history",
        "semantic_entity_mapping_history", "semantic_population_mapping_history",
        "semantic_query_page", "semantic_members_page", "semantic_population_values", "semantic_segment_values",
    ];

    private static readonly string[] SemanticChangingTools =
    [
        "semantic_entity_save", "semantic_population_save", "semantic_entity_map", "semantic_population_map",
        "semantic_entity_remove", "semantic_population_remove", "semantic_entity_unmap", "semantic_population_unmap",
    ];

    [Fact]
    public async Task TheAgentDefinesByProposingAndReadsWhatTheApiAnswersItsUser()
    {
        var script = Script();
        await using var own = await StartAsync(script);

        // The agent is told what the area covers, lists its tools, and proposes an entity. Nothing is made yet.
        script
            .Says(null, List("l1", "semantic_layer"))
            .Says(null, Use("c1", "semantic_entity_save", Customer))
            .Says("I have proposed the entity.")
            .Says("That is done.");
        var chat = await AskAsync(own.Client, "Please define a customer.");

        var first = script.Requests[0];
        Assert.Contains("- The semantic layer: what the data means, said apart from where it is kept.", first.Instructions);
        var listed = JsonNode.Parse(Assert.Single(Results(script.Requests[1])).Content)!["tools"]!.AsArray();
        Assert.Equal(
            SemanticReadingTools.Concat(SemanticChangingTools).Order(StringComparer.Ordinal),
            listed.Select(tool => tool!["name"]!.GetValue<string>()).Order(StringComparer.Ordinal));
        Assert.Equal(
            SemanticChangingTools.Order(StringComparer.Ordinal),
            listed.Where(tool => tool!["changes"]?.GetValue<bool>() == true).Select(tool => tool!["name"]!.GetValue<string>()).Order(StringComparer.Ordinal));
        Assert.True(Results(script.Requests[2])[^1].IsProposal);
        Assert.Empty((await ReadAsync(await own.Client.GetAsync("/api/semantic"), HttpStatusCode.OK))["entities"]!.AsArray());

        // Confirmed, it is made under the person's name, with why they said it is.
        var id = chat["id"]!.GetValue<Guid>();
        var decided = await ReadAsync(
            await own.Client.PostAsJsonAsync($"{Chats}/{id}/proposals/c1", new { comment = "First cut of sales." }), HttpStatusCode.Accepted);
        Assert.False(decided["decisions"]![0]!["isError"]!.GetValue<bool>(), decided["decisions"]![0]!["content"]!.ToString());
        await ReadOnceAnsweredAsync(own.Client, id);
        var history = await ReadAsync(await own.Client.GetAsync("/api/semantic/entities/customer/history"), HttpStatusCode.OK);
        Assert.Equal(
            ("Registered", ApiFixture.UserName, "First cut of sales."),
            (history[0]!["change"]!.GetValue<string>(), history[0]!["changedBy"]!.GetValue<string>(), history[0]!["comment"]!.GetValue<string>()));

        // What a tool reads is what the API answers the same user, to the letter.
        var before = script.Requests.Count;
        script
            .Says(
                null,
                Use("r1", "semantic_get"),
                Use("r2", "semantic_functions"),
                Use("r3", "semantic_entity_history", """{"id":"customer"}"""),
                Use("r4", "semantic_query_page", """{"query":{"root":{"id":"customers","kind":"members","source":{"universalOf":"customer"},"fields":[{"id":"number","path":"customer-number"}]}},"limit":5}"""),
                Use("r5", "semantic_members_page", """{"source":{"universalOf":"customer"},"limit":5}"""))
            .Says("There is one entity, which is not mapped yet.");
        await ReadAsync(await own.Client.PostAsJsonAsync($"{Chats}/{id}/messages", new { text = "What is there?" }), HttpStatusCode.Accepted);
        await ReadOnceAnsweredAsync(own.Client, id);

        var read = Results(script.Requests[before + 1]);
        string[] paths = ["/api/semantic", "/api/semantic/functions", "/api/semantic/entities/customer/history"];
        for (var at = 0; at < paths.Length; at++)
        {
            Assert.False(read[at].IsError, read[at].Content);
            Assert.Equal(
                (await ReadAsync(await own.Client.GetAsync(paths[at]), HttpStatusCode.OK)).ToJsonString(),
                JsonNode.Parse(read[at].Content)!.ToJsonString());
        }

        // What the API refuses its user is told to the agent as it is told to them: by a query it wrote, and by the
        // list of the customers that is made for it.
        Assert.All(read.Skip(3), refused =>
        {
            Assert.True(refused.IsError);
            Assert.Contains("Entity 'customer' has no mapping, so its things cannot be read. Map the entity to a dataset.", refused.Content);
        });
        Assert.Equal(5, read.Length);
    }

    [Fact]
    public async Task TheAgentWritesAnExpressionAsALineOfTextAndReadsItBackAsOne()
    {
        var script = Script();
        await using var own = await StartAsync(script);
        await ReadAsync(
            await own.Client.PutAsJsonAsync("/api/semantic/entities/sales-order", new
            {
                definition = new
                {
                    id = "sales-order",
                    attributeFields = new object[] { new { id = "order-number", kind = "text" }, new { id = "status", kind = "text" } },
                    keyFields = new[] { "order-number" },
                },
            }),
            HttpStatusCode.OK);

        // The tool says an expression is a line of text, and that is what the agent sends.
        script
            .Says(null, List("l1", "semantic_layer"))
            .Says(null, Use(
                "p1",
                "semantic_population_save",
                """{"id":"open-sales-orders","definition":{"id":"open-sales-orders","comprisedOf":"sales-order","condition":"equals(status, \"open\")"}}"""))
            .Says("I have proposed the population.")
            .Says("That is done.");
        var chat = await AskAsync(own.Client, "Please define the open sales orders.");
        var save = JsonNode.Parse(Assert.Single(Results(script.Requests[1])).Content)!["tools"]!.AsArray()
            .Single(tool => tool!["name"]!.GetValue<string>() == "semantic_population_save")!;
        Assert.Contains("An expression is written as a line of text.", save.ToJsonString());

        var id = chat["id"]!.GetValue<Guid>();
        var decided = await ReadAsync(await own.Client.PostAsJsonAsync($"{Chats}/{id}/proposals/p1", new { }), HttpStatusCode.Accepted);
        Assert.False(decided["decisions"]![0]!["isError"]!.GetValue<bool>(), decided["decisions"]![0]!["content"]!.ToString());
        await ReadOnceAnsweredAsync(own.Client, id);

        // What is saved is the tree, and the agent reads the line back when it asks for text.
        var saved = (await ReadAsync(await own.Client.GetAsync("/api/semantic"), HttpStatusCode.OK))["populations"]![0]!;
        Assert.Equal("equals", saved["condition"]!["function"]!.GetValue<string>());
        var before = script.Requests.Count;
        script
            .Says(
                null,
                Use("g1", "semantic_get", """{"expressions":"text"}"""),
                Use("g2", "semantic_population_history", """{"id":"open-sales-orders","expressions":"text"}"""))
            .Says("It is the orders whose status is open.");
        await ReadAsync(await own.Client.PostAsJsonAsync($"{Chats}/{id}/messages", new { text = "What does it say?" }), HttpStatusCode.Accepted);
        await ReadOnceAnsweredAsync(own.Client, id);

        var read = Results(script.Requests[before + 1]);
        Assert.False(read[0].IsError, read[0].Content);
        Assert.Equal("equals(status, \"open\")", JsonNode.Parse(read[0].Content)!["populations"]![0]!["condition"]!.GetValue<string>());
        Assert.False(read[1].IsError, read[1].Content);
        Assert.Equal("equals(status, \"open\")", JsonNode.Parse(read[1].Content)![0]!["definition"]!["condition"]!.GetValue<string>());
    }
}
