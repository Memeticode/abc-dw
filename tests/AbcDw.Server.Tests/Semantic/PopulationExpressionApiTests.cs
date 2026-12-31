using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using AbcDw.Core.Tests.Semantic;
using AbcDw.Semantic;
using Npgsql;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// Many entities as something an expression gives, through the API. The open orders are said
/// once, as a subset of the orders, and what they come to is read through four doors: the
/// list of the customers the server makes by itself, a query, a report that is not saved, and
/// the agent's tools. Each gives the same figures. Then the one place that says which orders
/// are open is changed, and every door gives the new figures, with nothing else defined anew.
/// </summary>
/// <remarks>
/// The customers, the orders, and the tickets are the ones the core's and the engines' tests
/// keep (<see cref="OpenOrderFixture"/>): six orders, four of them Ada's, one Grace's, one
/// nobody's, and Edsger with none, so that no order, an order of nobody, and an order whose
/// status is not known each show by themselves.
/// </remarks>
[Collection(AgentToolTests.Name)]
public sealed class PopulationExpressionApiTests(ApiFixture api) : AgentApiTests(api)
{
    private const string Queries = "/api/semantic/queries/pages";
    private const string Members = "/api/semantic/members/pages";
    private const string Reports = "/api/reports";

    /// <summary>
    /// What all orders say: how many there are, how many are open, what the open ones come to,
    /// and which part is open, beside how many of them the subset holds.
    /// </summary>
    private const string AllOrders =
        """
        {"root":{"id":"all","kind":"aggregate","source":{"population":"orders"},
          "attributes":[{"id":"orders","attribute":"order-count"},{"id":"open","attribute":"open-count"},
            {"id":"open-amount","attribute":"open-amount"},{"id":"open-rate","attribute":"open-rate"}],
          "subsets":[{"id":"held","subset":"open-orders"}]}}
        """;

    /// <summary>
    /// Each customer with what it has of its open orders, by the subset and by a condition
    /// that is written out where it stands, and under each customer the open orders themselves.
    /// </summary>
    private const string Customers =
        """
        {"root":{"id":"customers","kind":"members","source":{"population":"customers"},
          "fields":[{"id":"name","path":"name"},{"id":"open","path":"open-count"},{"id":"open-spend","path":"open-spend"},
            {"id":"at-once","path":"open-spend-at-once"}],
          "children":[{"scope":"related","through":"open-orders","node":{"id":"open-orders","kind":"members","source":{"population":"orders"},
            "fields":[{"id":"id","path":"id"},{"id":"amount","path":"amount"}]}}]}}
        """;

    /// <summary>The customers of each region taken together: how many open orders they have between them.</summary>
    private const string Regions =
        """
        {"root":{"id":"regions","kind":"aggregate","source":{"population":"customers"},
          "segments":[{"id":"region","segment":"region"}],
          "attributes":[{"id":"open","attribute":"open-count-total"}]}}
        """;

    /// <summary>A report of the same: two numbers of all orders, and a table of the customers that opens into their open orders.</summary>
    private static readonly string Report =
        $$$"""
        {"schemaVersion":1,"id":"open-orders","title":"Open orders",
         "queries":[{"id":"orders","query":{{{AllOrders}}}},{"id":"customers","query":{{{Customers}}}}],
         "root":{"id":"body","kind":"flow","children":[
           {"id":"open","kind":"metric","title":"Open orders","query":"orders","node":"all","output":"open","format":"integer"},
           {"id":"open-amount","kind":"metric","title":"What they come to","query":"orders","node":"all","output":"open-amount"},
           {"id":"by-customer","kind":"table","title":"By customer","query":"customers","levels":[
             {"node":"customers","columns":[{"output":"name","label":"Customer"},{"output":"open","label":"Open orders","format":"integer"},
               {"output":"open-spend","label":"Open amount"}]},
             {"node":"open-orders","columns":[{"output":"id","label":"Order"},{"output":"amount","label":"Amount"}]}]}]}}
        """;

    /// <summary>What is read of the open orders, each value as the API gives it.</summary>
    /// <param name="AllOrders">Of all orders: how many there are, how many are open, what the open ones come to, and which part is open.</param>
    /// <param name="EachCustomer">Of each customer: its name, how many open orders it has, and what they come to.</param>
    /// <param name="EachRegion">Of each region: its name, and how many open orders its customers have between them.</param>
    /// <param name="AdasOpenOrders">The open orders of Ada themselves, by their numbers.</param>
    private sealed record Figures(string?[] AllOrders, string?[][] EachCustomer, string?[][] EachRegion, string?[] AdasOpenOrders);

    /// <summary>An order is open when its status is open: three are, two of them Ada's.</summary>
    private static readonly Figures WhileOpenIsOpen = new(
        ["6", "3", "37", "0.5"],
        [["Ada", "2", "30"], ["Grace", "0", null], ["Edsger", "0", null]],
        [["East", "2"], ["West", "0"]],
        ["101", "102"]);

    /// <summary>An overdue order no longer counts as open: one is left, which is Ada's.</summary>
    private static readonly Figures OnceOverdueIsNotOpen = new(
        ["6", "1", "20", "0.1666666667"],
        [["Ada", "1", "20"], ["Grace", "0", null], ["Edsger", "0", null]],
        [["East", "1"], ["West", "0"]],
        ["102"]);

    /// <summary>The values of the rows of a page for some of its outputs, each as it is written.</summary>
    private static string?[][] Rows(JsonNode page, params string[] outputs) =>
        page["rows"]!.AsArray().Select(row => outputs.Select(output => row!["values"]![output]?.ToString()).ToArray()).ToArray();

    /// <summary>An API that offers the agent over a database of its own, with the customers, the orders, and the tickets defined, filled, and mapped.</summary>
    private async Task<TestApi> StartShopAsync(IAgentProvider script)
    {
        var connection = await Api.CreateSetUpDatabaseAsync();
        var own = await StartAsync(script, connection);

        // A customer is there before the orders and the tickets that name it, and has them only once they are.
        var semantic = new SemanticController(own.Sql);
        await semantic.SaveAsync(OpenOrderFixture.CustomerAlone);
        await semantic.SaveAsync(OpenOrderFixture.Orders);
        await semantic.SaveAsync(OpenOrderFixture.Tickets);
        await semantic.SaveAsync(OpenOrderFixture.Customers);

        await Api.ExecuteAsync(
            """
            CREATE TABLE reference.account (account_no int NOT NULL PRIMARY KEY, title varchar(40), area varchar(10));
            CREATE TABLE reference.sale (sale_no int NOT NULL PRIMARY KEY, state varchar(10), net decimal(12, 2), late boolean, account_ref int);
            CREATE TABLE reference.ticket (ticket_no int NOT NULL PRIMARY KEY, urgent boolean, account_ref int);
            GRANT SELECT ON reference.account, reference.sale, reference.ticket TO abcdw_consumer;
            INSERT INTO reference.account VALUES (1, 'Ada', 'East'), (2, 'Grace', 'East'), (3, 'Edsger', 'West');
            INSERT INTO reference.sale VALUES
                (101, 'open', 10, true, 1), (102, 'open', 20, false, 1), (103, 'paid', 20, false, 1),
                (104, 'paid', 5, false, 2), (105, 'open', 7, true, NULL), (106, NULL, NULL, false, 1);
            INSERT INTO reference.ticket VALUES (1, true, 1), (2, false, 1), (3, true, NULL);
            """,
            new NpgsqlConnectionStringBuilder(connection).Database!);

        static PopulationMapping Mapped(string population, string table, params (string Field, string Column)[] fields) => new()
        {
            Population = population,
            Core = new() { Dataset = new("reference", table), Fields = fields.Select(field => new FieldColumn(field.Field, new(field.Column))).ToArray() },
        };
        await semantic.SaveAsync(Mapped("customers", "account", ("id", "account_no"), ("name", "title"), ("region", "area")));
        await semantic.SaveAsync(Mapped(
            "orders", "sale", ("id", "sale_no"), ("status", "state"), ("amount", "net"), ("is-overdue", "late"), ("customer", "account_ref")));
        await semantic.SaveAsync(Mapped("tickets", "ticket", ("id", "ticket_no"), ("is-urgent", "urgent"), ("customer", "account_ref")));
        return own;
    }

    [Fact]
    public async Task TheOpenOrdersAreReadTheSameThroughTheListAQueryAReportAndTheAgentBeforeAndAfterTheSubsetIsChanged()
    {
        var script = Script();
        await using var own = await StartShopAsync(script);
        Guid? chat = null;

        // Reads the same figures through each of the four doors, and answers with the page of customers a query gave,
        // which says which row is Ada's and what it was read from.
        async Task<JsonNode> ReadThroughEveryDoorAsync(Figures expected)
        {
            async Task<JsonNode> PostAsync(string path, object asked) => await ReadAsync(await own.Client.PostAsJsonAsync(path, asked), HttpStatusCode.OK);

            // The list of the customers, which the server makes by itself: nobody wrote a query, and each field of a
            // customer that an expression works out is a column of it.
            var listed = await PostAsync(Members, new { source = new { population = "customers" } });
            Assert.Equal<string?[]>(expected.EachCustomer, Rows(listed, "name", "open-count", "open-spend"));

            // A query: what all orders say, with how many the subset holds beside the count that is made of it, what
            // each customer has, the open orders a customer's row opens into, and the customers taken together by region.
            var all = await PostAsync(Queries, new { query = JsonNode.Parse(AllOrders) });
            Assert.Equal<string?[]>([expected.AllOrders], Rows(all, "orders", "open", "open-amount", "open-rate"));
            Assert.Equal<string?[]>([[expected.AllOrders[1]]], Rows(all, "held"));
            var customers = await PostAsync(Queries, new { query = JsonNode.Parse(Customers) });
            Assert.Equal<string?[]>(expected.EachCustomer, Rows(customers, "name", "open", "open-spend"));
            var ada = new { node = "customers", identity = customers["rows"]![0]!["identity"]!.DeepClone() };
            var hers = await PostAsync(
                Queries, new { query = JsonNode.Parse(Customers), node = "open-orders", ancestors = new[] { ada }, version = customers["version"]!.GetValue<string>() });
            Assert.Equal<string?>(expected.AdasOpenOrders, Rows(hers, "id").Select(row => row[0]));

            // What a customer has of them is what the rows its row opens into come to.
            Assert.Equal(
                expected.EachCustomer[0][2],
                hers["rows"]!.AsArray()
                    .Sum(row => decimal.Parse(row!["values"]!["amount"]!.ToString(), CultureInfo.InvariantCulture))
                    .ToString("0.##########", CultureInfo.InvariantCulture));
            var regions = await PostAsync(Queries, new { query = JsonNode.Parse(Regions) });
            Assert.Equal<string?[]>(expected.EachRegion, Rows(regions, "region", "open"));

            // A report that is not saved: it holds, and its pages are read from its definition, the numbers, the
            // table, and the rows a row of the table opens into.
            var report = JsonNode.Parse(Report)!;
            var held = await PostAsync($"{Reports}/describe", new { definition = report });
            Assert.True(held["holds"]!.GetValue<bool>(), held.ToJsonString());
            var numbers = await PostAsync($"{Reports}/pages", new { definition = report, query = "orders", node = "all" });
            Assert.Equal<string?[]>([expected.AllOrders], Rows(numbers, "orders", "open", "open-amount", "open-rate"));
            var table = await PostAsync($"{Reports}/pages", new { definition = report, query = "customers", node = "customers" });
            Assert.Equal<string?[]>(expected.EachCustomer, Rows(table, "name", "open", "open-spend"));
            var opened = await PostAsync(
                $"{Reports}/pages",
                new
                {
                    definition = report,
                    query = "customers",
                    node = "open-orders",
                    ancestors = new[] { new { node = "customers", identity = table["rows"]![0]!["identity"]!.DeepClone() } },
                    version = table["version"]!.GetValue<string>(),
                });
            Assert.Equal<string?>(expected.AdasOpenOrders, Rows(opened, "id").Select(row => row[0]));

            // The agent's tools: it lists what there is, and reads the list, the two queries, and the page of the
            // report. What a tool reads is what the API answers its user.
            var before = script.Requests.Count;
            script
                .Says(null, List("l1", "semantic_layer"), List("l2", "reports"))
                .Says(
                    null,
                    Use("m1", "semantic_members_page", """{"source":{"population":"customers"}}"""),
                    Use("q1", "semantic_query_page", $$"""{"query":{{AllOrders}}}"""),
                    Use("q2", "semantic_query_page", $$"""{"query":{{Regions}}}"""),
                    Use("r1", "report_page", $$"""{"definition":{{Report}},"query":"customers","node":"customers"}"""))
                .Says("Those are the open orders.");
            if (chat is null)
            {
                chat = (await AskAsync(own.Client, "How many orders are open, and whose are they?"))["id"]!.GetValue<Guid>();
            }
            else
            {
                await ReadAsync(await own.Client.PostAsJsonAsync($"{Chats}/{chat}/messages", new { text = "And now?" }), HttpStatusCode.Accepted);
                await ReadOnceAnsweredAsync(own.Client, chat.Value);
            }

            var read = Results(script.Requests[before + 2]);
            Assert.Equal(4, read.Length);
            Assert.All(read, result => Assert.False(result.IsError, result.Content));
            Assert.Equal<string?[]>(expected.EachCustomer, Rows(JsonNode.Parse(read[0].Content)!, "name", "open-count", "open-spend"));
            Assert.Equal<string?[]>([expected.AllOrders], Rows(JsonNode.Parse(read[1].Content)!, "orders", "open", "open-amount", "open-rate"));
            Assert.Equal<string?[]>(expected.EachRegion, Rows(JsonNode.Parse(read[2].Content)!, "region", "open"));
            Assert.Equal<string?[]>(expected.EachCustomer, Rows(JsonNode.Parse(read[3].Content)!, "name", "open", "open-spend"));
            return customers;
        }

        var first = await ReadThroughEveryDoorAsync(WhileOpenIsOpen);
        Assert.Equal<string?>(["30", null, null], Rows(first, "at-once").Select(row => row[0]));

        // The one place that says which orders are open is changed as a reviewer would change it: the population is
        // read, the expression of its subset is written otherwise, and it is saved. Nothing else is touched: not the
        // customers, not the queries, and not the report.
        var layer = await ReadAsync(await own.Client.GetAsync("/api/semantic?expressions=text"), HttpStatusCode.OK);
        var orders = layer["populations"]!.AsArray().Single(population => population!["pluralId"]!.GetValue<string>() == "orders")!.DeepClone().AsObject();
        var subset = orders["populationSubsetFields"]!.AsArray().Single(each => each!["id"]!.GetValue<string>() == "open-orders")!;
        Assert.Equal("members().where(is-open)", subset["expression"]!.GetValue<string>());
        subset["expression"] = "members().where(and(is-open, not(is-overdue)))";
        await ReadAsync(
            await own.Client.PutAsJsonAsync(
                "/api/semantic/populations/orders", new { definition = orders, comment = "An order that is overdue no longer counts as open." }),
            HttpStatusCode.OK);

        // A row that was read before the change is not opened as if nothing had happened.
        var stale = await ReadAsync(
            await own.Client.PostAsJsonAsync(
                Queries,
                new
                {
                    query = JsonNode.Parse(Customers),
                    node = "open-orders",
                    ancestors = new[] { new { node = "customers", identity = first["rows"]![0]!["identity"]!.DeepClone() } },
                    version = first["version"]!.GetValue<string>(),
                }),
            HttpStatusCode.Conflict);
        Assert.Equal("StaleRequest", stale["code"]!.GetValue<string>());

        // Every door gives the new figures. What says the condition itself, where it stands, is of the orders whose
        // status is open as before: it never named the subset.
        var second = await ReadThroughEveryDoorAsync(OnceOverdueIsNotOpen);
        Assert.NotEqual(first["version"]!.GetValue<string>(), second["version"]!.GetValue<string>());
        Assert.Equal<string?>(["30", null, null], Rows(second, "at-once").Select(row => row[0]));
    }
}
