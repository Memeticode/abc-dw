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
    private const string Customers =
        """{"id":"customers","definition":{"singularId":"customer","pluralId":"customers","singularName":"Customer","entityAttributeFields":[{"id":"customer-number","kind":"integer"}],"keyFields":["customer-number"]}}""";

    private static readonly string[] SemanticReadingTools =
    [
        "semantic_get", "semantic_functions", "semantic_operations", "semantic_population_history",
        "semantic_population_mapping_history", "semantic_query_page", "semantic_members_page",
    ];

    private static readonly string[] SemanticChangingTools =
    [
        "semantic_population_save", "semantic_population_map", "semantic_population_remove", "semantic_population_unmap",
    ];

    [Fact]
    public async Task TheAgentDefinesByProposingAndReadsWhatTheApiAnswersItsUser()
    {
        var script = Script();
        await using var own = await StartAsync(script);

        // The agent is told what the area covers, lists its tools, and proposes a population. Nothing is made yet.
        script
            .Says(null, List("l1", "semantic_layer"))
            .Says(null, Use("c1", "semantic_population_save", Customers))
            .Says("I have proposed the population.")
            .Says("That is done.");
        var chat = await AskAsync(own.Client, "Please define the customers.");

        var first = script.Requests[0];
        Assert.Contains("- The semantic layer: what the data means, said apart from where it is kept.", first.Instructions);
        Assert.Contains("A population goes by two IDs: a plural one for all of them (sales_orders)", first.Instructions);
        var listed = JsonNode.Parse(Assert.Single(Results(script.Requests[1])).Content)!["tools"]!.AsArray();
        Assert.Equal(
            SemanticReadingTools.Concat(SemanticChangingTools).Order(StringComparer.Ordinal),
            listed.Select(tool => tool!["name"]!.GetValue<string>()).Order(StringComparer.Ordinal));
        Assert.Equal(
            SemanticChangingTools.Order(StringComparer.Ordinal),
            listed.Where(tool => tool!["changes"]?.GetValue<bool>() == true).Select(tool => tool!["name"]!.GetValue<string>()).Order(StringComparer.Ordinal));
        Assert.True(Results(script.Requests[2])[^1].IsProposal);
        Assert.Empty((await ReadAsync(await own.Client.GetAsync("/api/semantic"), HttpStatusCode.OK))["populations"]!.AsArray());

        // The tool that saves says both IDs of a population, and that it is addressed by the plural one.
        var save = listed.Single(tool => tool!["name"]!.GetValue<string>() == "semantic_population_save")!.ToJsonString();
        Assert.Contains("\"singularId\"", save);
        Assert.Contains("\"pluralId\"", save);
        Assert.Contains("The plural ID of the population, which is also the pluralId of the definition", save);
        Assert.DoesNotContain("universalPopulation", save);

        // Confirmed, it is made under the person's name, with why they said it is.
        var id = chat["id"]!.GetValue<Guid>();
        var decided = await ReadAsync(
            await own.Client.PostAsJsonAsync($"{Chats}/{id}/proposals/c1", new { comment = "First cut of sales." }), HttpStatusCode.Accepted);
        Assert.False(decided["decisions"]![0]!["isError"]!.GetValue<bool>(), decided["decisions"]![0]!["content"]!.ToString());
        await ReadOnceAnsweredAsync(own.Client, id);
        var history = await ReadAsync(await own.Client.GetAsync("/api/semantic/populations/customers/history"), HttpStatusCode.OK);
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
                Use("r6", "semantic_operations"),
                Use("r3", "semantic_population_history", """{"id":"customers"}"""),
                Use("r4", "semantic_query_page", """{"query":{"root":{"id":"customers","kind":"members","source":{"population":"customers"},"fields":[{"id":"number","path":"customer-number"}]}},"limit":5}"""),
                Use("r5", "semantic_members_page", """{"source":{"population":"customers"},"limit":5}"""))
            .Says("There is one population, which is not mapped yet.");
        await ReadAsync(await own.Client.PostAsJsonAsync($"{Chats}/{id}/messages", new { text = "What is there?" }), HttpStatusCode.Accepted);
        await ReadOnceAnsweredAsync(own.Client, id);

        var read = Results(script.Requests[before + 1]);
        string[] paths = ["/api/semantic", "/api/semantic/functions", "/api/semantic/operations", "/api/semantic/populations/customers/history"];
        for (var at = 0; at < paths.Length; at++)
        {
            Assert.False(read[at].IsError, read[at].Content);
            Assert.Equal(
                (await ReadAsync(await own.Client.GetAsync(paths[at]), HttpStatusCode.OK)).ToJsonString(),
                JsonNode.Parse(read[at].Content)!.ToJsonString());
        }

        // What the API refuses its user is told to the agent as it is told to them: by a query it wrote, and by the
        // list of the customers that is made for it.
        Assert.All(read.Skip(4), refused =>
        {
            Assert.True(refused.IsError);
            Assert.Contains("Population 'customers' has no mapping, so its entities cannot be read. Map the population to a dataset.", refused.Content);
        });
        Assert.Equal(6, read.Length);
    }

    [Fact]
    public async Task TheAgentWritesAnExpressionAsALineOfTextAndReadsItBackAsOne()
    {
        var script = Script();
        await using var own = await StartAsync(script);
        await ReadAsync(
            await own.Client.PutAsJsonAsync("/api/semantic/populations/customers", new
            {
                definition = new
                {
                    singularId = "customer",
                    pluralId = "customers",
                    entityAttributeFields = new object[] { new { id = "customer-number", kind = "integer" } },
                    keyFields = new[] { "customer-number" },
                },
            }),
            HttpStatusCode.OK);
        await ReadAsync(
            await own.Client.PutAsJsonAsync("/api/semantic/populations/sales-orders", new
            {
                definition = new
                {
                    singularId = "sales-order",
                    pluralId = "sales-orders",
                    entityAttributeFields = new object[] { new { id = "order-number", kind = "text" }, new { id = "status", kind = "text" } },
                    entityRelationFields = new object[] { new { id = "customer", target = "customer" } },
                    keyFields = new[] { "order-number" },
                },
            }),
            HttpStatusCode.OK);

        // The tool says an expression is a line of text, and that is what the agent sends: the open orders of a customer
        // are those of its orders whose status is open, said as the expression of the field that leads to them.
        script
            .Says(null, List("l1", "semantic_layer"))
            .Says(null, Use(
                "p1",
                "semantic_population_save",
                """{"id":"customers","definition":{"singularId":"customer","pluralId":"customers","entityAttributeFields":[{"id":"customer-number","kind":"integer"}],"entityPopulationFields":[{"id":"orders","target":"sales-orders","relation":"customer"},{"id":"open-orders","target":"sales-orders","expression":"orders.where(equals(status, \"open\"))"}],"keyFields":["customer-number"]}}"""))
            .Says("I have proposed the field.")
            .Says("That is done.");
        var chat = await AskAsync(own.Client, "Please give a customer its open sales orders.");
        var save = JsonNode.Parse(Assert.Single(Results(script.Requests[1])).Content)!["tools"]!.AsArray()
            .Single(tool => tool!["name"]!.GetValue<string>() == "semantic_population_save")!;
        Assert.Contains("An expression is written as a line of text.", save.ToJsonString());
        Assert.Contains("A field has no filter: which entities it leads to is said this way.", save.ToJsonString());
        Assert.DoesNotContain("\"filter\"", save["input"]!["properties"]!["definition"]!["properties"]!["entityPopulationFields"]!.ToJsonString());
        Assert.Contains("The plural ID of the population whose entities the field leads to, such as sales_orders.", save.ToJsonString());
        Assert.Contains("The singular ID of the population the field leads to one entity of, such as customer.", save.ToJsonString());

        var id = chat["id"]!.GetValue<Guid>();
        var decided = await ReadAsync(await own.Client.PostAsJsonAsync($"{Chats}/{id}/proposals/p1", new { }), HttpStatusCode.Accepted);
        Assert.False(decided["decisions"]![0]!["isError"]!.GetValue<bool>(), decided["decisions"]![0]!["content"]!.ToString());
        await ReadOnceAnsweredAsync(own.Client, id);

        // What is saved is the tree, and the agent reads the line back when it asks for text.
        var saved = (await ReadAsync(await own.Client.GetAsync("/api/semantic"), HttpStatusCode.OK))["populations"]![0]!;
        Assert.Equal("where", saved["entityPopulationFields"]![1]!["expression"]!["operation"]!.GetValue<string>());
        var before = script.Requests.Count;
        script
            .Says(
                null,
                Use("g1", "semantic_get", """{"expressions":"text"}"""),
                Use("g2", "semantic_population_history", """{"id":"customers","expressions":"text"}"""))
            .Says("They are the orders whose status is open.");
        await ReadAsync(await own.Client.PostAsJsonAsync($"{Chats}/{id}/messages", new { text = "What does it say?" }), HttpStatusCode.Accepted);
        await ReadOnceAnsweredAsync(own.Client, id);

        var read = Results(script.Requests[before + 1]);
        Assert.False(read[0].IsError, read[0].Content);
        const string open = "orders.where(equals(status, \"open\"))";
        Assert.Equal(open, JsonNode.Parse(read[0].Content)!["populations"]![0]!["entityPopulationFields"]![1]!["expression"]!.GetValue<string>());
        Assert.False(read[1].IsError, read[1].Content);
        Assert.Equal(open, JsonNode.Parse(read[1].Content)![0]!["definition"]!["entityPopulationFields"]![1]!["expression"]!.GetValue<string>());
    }
}
