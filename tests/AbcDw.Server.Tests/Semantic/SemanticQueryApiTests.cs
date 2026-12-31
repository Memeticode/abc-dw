using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// A query of the semantic layer asked through the API: a page of its answer, how many rows
/// there are in all when that is asked for, and what is said when it cannot be read. Each test
/// runs an API over a database of its own, with the people, the calls, and their rows, or with
/// the customers and the orders the core's tests keep.
/// </summary>
public sealed class SemanticQueryApiTests(ApiFixture api) : ApiTests(api)
{
    private const string Path = "/api/semantic/queries/pages";

    private async Task<TestApi> StartAsync()
    {
        var connection = await Api.CreateDatabaseAsync();
        var own = await Api.StartApiAsync(connection);
        await ReadAsync(await own.Client.PostAsync("/api/administration/database/setup", null), HttpStatusCode.OK);
        await CallReport.DefineAsync(own);
        await CallReport.SeedAsync(Api, own, new NpgsqlConnectionStringBuilder(connection).Database!);
        return own;
    }

    /// <summary>All calls, each with its number and who was called, the latest number first, narrowed when a condition is given.</summary>
    private static JsonObject Calls(string? filter = null)
    {
        var root = new JsonObject
        {
            ["id"] = "calls",
            ["kind"] = "members",
            ["source"] = new JsonObject { ["population"] = "calls" },
            ["fields"] = new JsonArray(
                new JsonObject { ["id"] = "id", ["path"] = "id" }, new JsonObject { ["id"] = "who", ["path"] = "person.name" }),
            ["sorts"] = new JsonArray(new JsonObject { ["output"] = "id", ["direction"] = "descending" }),
        };
        if (filter is not null)
        {
            root["filter"] = filter;
        }

        return new JsonObject { ["root"] = root };
    }

    private static string?[] Of(JsonNode page, string output) =>
        page["rows"]!.AsArray().Select(row => row!["values"]![output]?.ToString()).ToArray();

    [Fact]
    public async Task APageOfAQueryIsReadWithHowManyRowsThereAreInAllWhenThatIsAsked()
    {
        await using var own = await StartAsync();

        // The root is read when no node is named. The ten calls of the fixture, three to a page.
        var first = await ReadAsync(await own.Client.PostAsJsonAsync(Path, new { query = Calls(), limit = 3, total = true }), HttpStatusCode.OK);
        Assert.Equal("calls", first["node"]!.GetValue<string>());
        Assert.Equal(["10", "9", "8"], Of(first, "id"));
        Assert.Equal(10, first["total"]!.GetValue<long>());
        Assert.True(first["hasMore"]!.GetValue<bool>());

        var last = await ReadAsync(
            await own.Client.PostAsJsonAsync(Path, new { query = Calls(), node = "calls", limit = 3, offset = 9, total = true }),
            HttpStatusCode.OK);
        Assert.Equal(["1"], Of(last, "id"));
        Assert.Equal(10, last["total"]!.GetValue<long>());
        Assert.False(last["hasMore"]!.GetValue<bool>());

        // What is not asked for is not counted, and is not said.
        var notCounted = await ReadAsync(await own.Client.PostAsJsonAsync(Path, new { query = Calls(), limit = 3 }), HttpStatusCode.OK);
        Assert.Null(notCounted["total"]);

        // Narrowed by a search that takes no notice of capitals, and counted as what is left.
        var searched = await ReadAsync(
            await own.Client.PostAsJsonAsync(Path, new { query = Calls("contains(person.name, \"OF nh\")"), total = true }), HttpStatusCode.OK);
        Assert.Equal(["5", "4"], Of(searched, "id"));
        Assert.Equal(["Person of NH", "Person of NH"], Of(searched, "who"));
        Assert.Equal(2, searched["total"]!.GetValue<long>());
        var nobody = await ReadAsync(
            await own.Client.PostAsJsonAsync(Path, new { query = Calls("is-empty(person)"), total = true }), HttpStatusCode.OK);
        Assert.Equal(0, nobody["total"]!.GetValue<long>());
        Assert.Empty(nobody["rows"]!.AsArray());
    }

    [Fact]
    public async Task ASegmentIsDefinedByAPartOfADateOrARankAndAQueryTellsTheMembersApartByIt()
    {
        await using var own = await StartAsync();

        // The functions there are say what each does, the new ones among them.
        var functions = (await ReadAsync(await own.Client.GetAsync("/api/semantic/functions"), HttpStatusCode.OK)).AsArray();
        Assert.Superset(
            new HashSet<string> { "year", "month", "ntile", "decile", "quartile" },
            functions.Select(function => function!["id"]!.GetValue<string>()).ToHashSet());

        // All calls are told apart by the year they were placed in and by the quarter their duration falls in.
        var layer = await ReadAsync(await own.Client.GetAsync("/api/semantic?expressions=text"), HttpStatusCode.OK);
        var calls = layer["populations"]!.AsArray().Single(population => population!["pluralId"]!.GetValue<string>() == "calls")!.DeepClone().AsObject();
        JsonObject Segment(string id, string expression) => new() { ["id"] = id, ["kind"] = "integer", ["expression"] = expression };
        var segments = calls["populationSegmentFields"]!.AsArray();
        segments.Add(Segment("placed-in", "year(placed-on)"));
        segments.Add(Segment("duration-quarter", "quartile(duration)"));
        segments.Add(Segment("duration-third", "ntile(duration, 3)"));
        await ReadAsync(await own.Client.PutAsJsonAsync("/api/semantic/populations/calls", new { definition = calls }), HttpStatusCode.OK);

        JsonObject By(string segment, string? filter = null)
        {
            var root = new JsonObject
            {
                ["id"] = "groups",
                ["kind"] = "aggregate",
                ["source"] = new JsonObject { ["population"] = "calls" },
                ["segments"] = new JsonArray(new JsonObject { ["id"] = "group", ["segment"] = segment }),
                ["attributes"] = new JsonArray(new JsonObject { ["id"] = "calls", ["attribute"] = "total-calls" }),
            };
            if (filter is not null)
            {
                root["filter"] = filter;
            }

            return new() { ["root"] = root };
        }

        // Ten calls with durations of 10 to 100: quarters of three, three, two, and two, thirds of four, three, and three.
        var quarters = await ReadAsync(await own.Client.PostAsJsonAsync(Path, new { query = By("duration-quarter") }), HttpStatusCode.OK);
        Assert.Equal(["1", "2", "3", "4"], Of(quarters, "group"));
        Assert.Equal(["3", "3", "2", "2"], Of(quarters, "calls"));
        Assert.Equal("integer", quarters["columns"]![0]!["kind"]!.GetValue<string>());
        var thirds = await ReadAsync(await own.Client.PostAsJsonAsync(Path, new { query = By("duration-third") }), HttpStatusCode.OK);
        Assert.Equal(["4", "3", "3"], Of(thirds, "calls"));

        // The hot leads, by a filter of the node, are ranked among themselves: one to a quarter.
        var ofHotLeads = await ReadAsync(
            await own.Client.PostAsJsonAsync(Path, new { query = By("duration-quarter", "equals(status, \"hot\")") }), HttpStatusCode.OK);
        Assert.Equal(["1", "1", "1", "1"], Of(ofHotLeads, "calls"));
        var years = await ReadAsync(await own.Client.PostAsJsonAsync(Path, new { query = By("placed-in") }), HttpStatusCode.OK);
        Assert.Equal(["2026"], Of(years, "group"));
        Assert.Equal(["10"], Of(years, "calls"));

        // A rank is for a segment: it is no field of one call, no condition a field takes some of the calls by, and no filter of a query.
        var asAField = calls.DeepClone().AsObject();
        asAField["entityAttributeFields"]!.AsArray().Add(new JsonObject { ["id"] = "tenth", ["kind"] = "integer", ["expression"] = "decile(duration)" });
        var noField = await ReadAsync(
            await own.Client.PutAsJsonAsync("/api/semantic/populations/calls", new { definition = asAField }), HttpStatusCode.BadRequest);
        Assert.StartsWith(
            "The expression of field 'tenth' of entity 'call' ranks each one among the members of a population",
            noField["detail"]!.GetValue<string>());
        var people = layer["populations"]!.AsArray().Single(population => population!["pluralId"]!.GetValue<string>() == "people")!.DeepClone().AsObject();
        people["entityPopulationFields"] = new JsonArray(
            new JsonObject { ["id"] = "calls-placed", ["target"] = "calls", ["relation"] = "person" },
            new JsonObject { ["id"] = "long-calls", ["target"] = "calls", ["expression"] = "calls-placed.where(equals(decile(duration), 10))" });
        var noCondition = await ReadAsync(
            await own.Client.PutAsJsonAsync("/api/semantic/populations/people", new { definition = people }), HttpStatusCode.BadRequest);
        Assert.Equal(
            "The expression of field 'long-calls' of entity 'person' cannot be read. The operation 'where' was given the rank of each " +
            "member among the others, and it is the condition that says which entities there are. A rank is what a segment tells the " +
            "members apart by. (At character 20.)",
            noCondition["detail"]!.GetValue<string>());
        var noFilter = await ReadAsync(
            await own.Client.PostAsJsonAsync(Path, new { query = Calls("equals(quartile(duration), 4)") }), HttpStatusCode.BadRequest);
        Assert.Equal("InvalidQuery", noFilter["code"]!.GetValue<string>());
        Assert.Contains("ranks each member among the others", noFilter["errors"]![0]!["message"]!.GetValue<string>());

        // A filter asks a part of a date as it stands.
        var inMarch = await ReadAsync(
            await own.Client.PostAsJsonAsync(Path, new { query = Calls("and(equals(month(placed-on), 3), less-than(duration, 25))") }),
            HttpStatusCode.OK);
        Assert.Equal(["2", "1"], Of(inMarch, "id"));

        // And a number that is worked out: the calls whose duration and one more come to over fifty.
        var worked = await ReadAsync(
            await own.Client.PostAsJsonAsync(Path, new { query = Calls("greater-than(add(duration, 1), 50)") }), HttpStatusCode.OK);
        Assert.Equal(["10", "9", "8", "7", "6", "5"], Of(worked, "id"));
    }

    [Fact]
    public async Task ARequestThatIsWrongIsRefusedAndSaysWhatIsWrong()
    {
        await using var own = await StartAsync();

        // What a request does not take, a query that is not written as one, and one that asks for what is not there.
        var unknown = await ReadAsync(await own.Client.PostAsJsonAsync(Path, new { query = Calls(), restrictions = "none" }), HttpStatusCode.BadRequest);
        Assert.StartsWith("A page is asked for with 'query'", unknown["detail"]!.GetValue<string>());
        var noQuery = await ReadAsync(await own.Client.PostAsJsonAsync(Path, new { limit = 3 }), HttpStatusCode.BadRequest);
        Assert.StartsWith("A page is asked for with 'query'", noQuery["detail"]!.GetValue<string>());

        var unread = await ReadAsync(
            await own.Client.PostAsJsonAsync(Path, new { query = new { root = new { id = "calls", kind = "everything" } } }), HttpStatusCode.BadRequest);
        Assert.Equal("The query is not written as a query is.", unread["detail"]!.GetValue<string>());
        Assert.NotEmpty(unread["errors"]!.AsArray());

        var notThere = Calls();
        notThere["root"]!["fields"]![1]!["path"] = "person.nickname";
        var invalid = await ReadAsync(await own.Client.PostAsJsonAsync(Path, new { query = notThere }), HttpStatusCode.BadRequest);
        Assert.Equal("InvalidQuery", invalid["code"]!.GetValue<string>());
        Assert.NotEmpty(invalid["errors"]!.AsArray());

        // A population is asked by its plural ID. The ID of one of its entities names none, and neither does what an
        // entity's things were asked by: what is said then shows how a population is named.
        var bySingular = Calls();
        bySingular["root"]!["source"] = new JsonObject { ["population"] = "call" };
        var noPopulation = await ReadAsync(await own.Client.PostAsJsonAsync(Path, new { query = bySingular }), HttpStatusCode.BadRequest);
        Assert.Equal("InvalidQuery", noPopulation["code"]!.GetValue<string>());
        Assert.Equal(
            ("UnknownPopulation", "$.root.source", "Node 'calls' cannot ask population 'call'. A reference names population 'call', which the model does not have."),
            (noPopulation["errors"]![0]!["code"]!.GetValue<string>(), noPopulation["errors"]![0]!["path"]!.GetValue<string>(),
                noPopulation["errors"]![0]!["message"]!.GetValue<string>()));
        var asBefore = Calls();
        asBefore["root"]!["source"] = new JsonObject { ["universalOf"] = "call" };
        var noSource = await ReadAsync(await own.Client.PostAsJsonAsync(Path, new { query = asBefore }), HttpStatusCode.BadRequest);
        Assert.Equal("The query is not written as a query is.", noSource["detail"]!.GetValue<string>());
        var said = Assert.Single(noSource["errors"]!.AsArray())!;
        Assert.Equal(("InvalidSource", "$.root.source.universalOf"), (said["code"]!.GetValue<string>(), said["path"]!.GetValue<string>()));
        Assert.EndsWith("It is written as {\"population\": \"the plural ID of a population\"}.", said["message"]!.GetValue<string>());

        var noNode = await ReadAsync(await own.Client.PostAsJsonAsync(Path, new { query = Calls(), node = "people" }), HttpStatusCode.BadRequest);
        Assert.Equal("NodeNotFound", noNode["code"]!.GetValue<string>());
        var notANumber = await ReadAsync(await own.Client.PostAsJsonAsync(Path, new { query = Calls(), limit = "three" }), HttpStatusCode.BadRequest);
        Assert.Equal("'limit' is a whole number.", notANumber["detail"]!.GetValue<string>());

        // What stands between a query that is asked rightly and the data is how things are, and is told with what is in the way.
        var searched = Calls("contains(status, status)");
        var notRead = await ReadAsync(await own.Client.PostAsJsonAsync(Path, new { query = searched }), HttpStatusCode.Conflict);
        Assert.Equal("NotBound", notRead["code"]!.GetValue<string>());
        Assert.Contains("searches a text for another that is not stated", notRead["diagnostics"]![0]!["message"]!.GetValue<string>());
    }

    // What a customer has of its orders

    /// <summary>An API over a database of its own, with the customers and the orders the core's tests keep: defined, mapped, and as rows.</summary>
    private async Task<(TestApi Own, string Database)> StartShopAsync()
    {
        var connection = await Api.CreateDatabaseAsync();
        var own = await Api.StartApiAsync(connection);
        await ReadAsync(await own.Client.PostAsync("/api/administration/database/setup", null), HttpStatusCode.OK);
        var database = new NpgsqlConnectionStringBuilder(connection).Database!;
        await CustomerOrders.DefineAsync(own);
        await CustomerOrders.SeedAsync(Api, own, database);
        return (own, database);
    }

    /// <summary>
    /// Everything the semantic layer keeps of the customers and the orders, to the letter: what
    /// it holds, with expressions both ways they are given, and the history of each definition
    /// and of each mapping.
    /// </summary>
    private static async Task<string> KeptAsync(HttpClient client)
    {
        string[] addresses =
        [
            "", "?expressions=text", "/populations/customers/history", "/populations/orders/history", "/populations/customers/mapping/history",
            "/populations/orders/mapping/history",
        ];
        var kept = new StringBuilder();
        foreach (var address in addresses)
        {
            kept.AppendLine((await ReadAsync(await client.GetAsync("/api/semantic" + address), HttpStatusCode.OK)).ToJsonString());
        }

        return kept.ToString();
    }

    /// <summary>
    /// A value the core's tests keep, as a page sends it: a text as it is, a number as the text
    /// of its digits with no zero after the last of them, and nothing as nothing.
    /// </summary>
    private static string? Sent(JsonNode? kept) =>
        kept is null ? null
        : kept.GetValueKind() is JsonValueKind.String ? kept.GetValue<string>()
        : kept.GetValue<decimal>().ToString("0.############################", CultureInfo.InvariantCulture);

    [Fact]
    public async Task WhatACustomerHasOfItsOrdersIsReadAsTheCoreKeepsItZeroForNoOrderAndNothingForNoAmount()
    {
        var (own, database) = await StartShopAsync();
        await using var disposal = own;
        var consumer = await own.SignedInAsAsync(UserRole.Consumer, "carla");
        var definitions = await KeptAsync(own.Client);
        async Task<JsonNode> AskAsync(Action<JsonObject>? change = null) =>
            await ReadAsync(await consumer.PostAsJsonAsync(Path, new { query = CustomerOrders.Query(change), total = true }), HttpStatusCode.OK);

        // The query the core's tests keep, asked by someone who only reads: the rows kept with it, each value as it travels.
        var page = await AskAsync();
        var kept = CustomerOrders.Kept()["rows"]!.AsArray();
        Assert.All(
            new[] { "name", "orders", "direct", "spend", "open-orders", "open-amount" },
            output => Assert.Equal(kept.Select(row => Sent(row![output])), Of(page, output)));
        Assert.Equal(3, page["total"]!.GetValue<long>());
        Assert.Equal(["1", "2", "3"], page["rows"]!.AsArray().Select(row => row!["identity"]!["id"]!.GetValue<string>()));

        // Said outright: Ada's three orders come to fifty and her two open ones to thirty, by the way through the field
        // that leads to her orders and by the customer's own field alike.
        Assert.Equal(["Ada", "Grace", "Edsger"], Of(page, "name"));
        Assert.Equal(["3", "1", "0"], Of(page, "orders"));
        Assert.Equal(["50", "5", null], Of(page, "direct"));
        Assert.Equal(Of(page, "direct"), Of(page, "spend"));
        Assert.Equal(["2", "1", "0"], Of(page, "open-orders"));
        Assert.Equal(["30", "5", null], Of(page, "open-amount"));

        // No order is a count of zero, which is a value. No amount is nothing: the output is there, and holds none.
        var edsger = page["rows"]![2]!["values"]!.AsObject();
        Assert.Equal(JsonValueKind.String, edsger["orders"]!.GetValueKind());
        Assert.Equal("0", edsger["orders"]!.GetValue<string>());
        Assert.True(edsger.ContainsKey("spend") && edsger["spend"] is null, "What no order comes to is sent, as nothing.");
        Assert.Equal(
            [
                ("name", "text", true), ("orders", "integer", false), ("direct", "number", true), ("spend", "number", true),
                ("open-orders", "integer", false), ("open-amount", "number", true),
            ],
            page["columns"]!.AsArray().Select(column => (
                column!["id"]!.GetValue<string>(), column["kind"]!.GetValue<string>(), column["nullable"]!.GetValue<bool>())));

        // It is a value of the customer: a condition is asked of it and the rows are put in its order, as a page that
        // lists members asks. A condition says which customers there are, and takes no order from one: Ada still has three.
        var spent = await AskAsync(root => root["filter"] = "greater-than(spend, 10)");
        Assert.Equal(["Ada"], Of(spent, "name"));
        Assert.Equal(["3"], Of(spent, "orders"));
        Assert.Equal(1, spent["total"]!.GetValue<long>());
        Assert.Equal(["Edsger"], Of(await AskAsync(root => root["filter"] = "equals(purchases, 0)"), "name"));
        var smallestFirst = await AskAsync(root => root["sorts"] = new JsonArray(new JsonObject { ["output"] = "spend", ["direction"] = "ascending" }));
        Assert.Equal(["Grace", "Ada", "Edsger"], Of(smallestFirst, "name"));

        // A number travels as the text of its digits, so that none is lost on the way. What Katherine's two orders come
        // to has more digits than a number of a browser holds: read as one, it would be another number.
        await Api.ExecuteAsync(
            """
            INSERT INTO reference.account VALUES (4, 'Katherine');
            INSERT INTO reference.sale VALUES (106, 'open', 1234567890123456.78, NULL, 4), (107, 'shipped', 0.01, NULL, 4);
            """,
            database);
        var exact = await AskAsync(root => root["fields"]!.AsArray().Add(new JsonObject { ["id"] = "average", ["path"] = "orders.average-amount" }));
        Assert.Equal(["50", "5", null, "1234567890123456.79"], Of(exact, "spend"));
        Assert.Equal(["30", "5", null, "1234567890123456.78"], Of(exact, "open-amount"));
        Assert.Equal(["16.6666666667", "5", null, "617283945061728.395"], Of(exact, "average"));
        Assert.All(
            exact["rows"]!.AsArray().SelectMany(row => row!["values"]!.AsObject()),
            value => Assert.True(value.Value is null || value.Value.GetValueKind() is JsonValueKind.String, $"'{value.Key}' is sent as text."));
        Assert.NotEqual(1234567890123456.79m, (decimal)(double)1234567890123456.79m);

        // Asking changed nothing that is kept: the definitions, the mappings, and the history of each are what they
        // were, to the letter, and the spend of a customer is still the way to what its orders say.
        Assert.Equal(definitions, await KeptAsync(own.Client));
        var customers = (await ReadAsync(await own.Client.GetAsync("/api/semantic?expressions=text"), HttpStatusCode.OK))["populations"]!.AsArray()
            .Single(population => population!["pluralId"]!.GetValue<string>() == "customers")!;
        Assert.Equal(
            [("spend", "orders.total-amount"), ("purchases", "orders.order-count")],
            customers["entityAttributeFields"]!.AsArray().Where(field => field!["expression"] is not null)
                .Select(field => (field!["id"]!.GetValue<string>(), field["expression"]!.GetValue<string>())));
    }

    [Fact]
    public async Task WhatAllOrdersSayByAFormulaOfSeveralTotalsIsReadForEachRowAndForEachCustomer()
    {
        var (own, _) = await StartShopAsync();
        await using var disposal = own;
        var client = own.Client;
        var consumer = await own.SignedInAsAsync(UserRole.Consumer, "carla");
        static JsonObject Said(string id, string kind, string expression) => new() { ["id"] = id, ["kind"] = kind, ["expression"] = expression };
        async Task<HttpResponseMessage> SaveAsync(params JsonObject[] more)
        {
            var orders = (await ReadAsync(await client.GetAsync("/api/semantic?expressions=text"), HttpStatusCode.OK))["populations"]!.AsArray()
                .Single(population => population!["pluralId"]!.GetValue<string>() == "orders")!.DeepClone().AsObject();
            foreach (var each in more)
            {
                orders["populationAttributeFields"]!.AsArray().Add(each);
            }

            return await client.PutAsJsonAsync("/api/semantic/populations/orders", new { definition = orders });
        }

        // What each order has is not set beside what all orders have, and nothing is worked out from itself: each is
        // refused when the population is saved, in words that say which field and why.
        var mixed = await ReadAsync(await SaveAsync(Said("share", "number", "divide(amount, total-amount)")), HttpStatusCode.BadRequest);
        Assert.Equal(
            "The expression of field 'share' of population 'orders' cannot be read. The function 'divide' cannot set something each " +
            "member has beside something of all the members together.",
            mixed["detail"]!.GetValue<string>());
        var circle = await ReadAsync(
            await SaveAsync(Said("one", "integer", "add(other, 1)"), Said("other", "integer", "add(one, 1)")), HttpStatusCode.BadRequest);
        Assert.Equal(
            "Nothing can be worked out from itself: field 'one' of population 'orders', which reads field 'other' of population 'orders', " +
            "which reads field 'one' of population 'orders'.",
            circle["detail"]!.GetValue<string>());

        // What all orders say by more than one thing they come to, by what else they say, and by a condition of that.
        // The first names an attribute that is declared after it.
        await ReadAsync(
            await SaveAsync(
                Said("twice-mean", "number", "multiply(mean-amount, 2)"),
                Said("mean-amount", "number", "divide(total-amount, order-count)"),
                Said("spread", "number", "subtract(members().maximum(amount), members().minimum(amount))"),
                Said("is-busy", "boolean", "greater-than(order-count, 2)")),
            HttpStatusCode.OK);

        // For each status it is of the orders of that status: the four open orders come to 42, so 10.5 each, and the
        // one that shipped is all there is of its kind. A measure with a filter of its own narrows the total and the
        // count alike, and over all rows it is the 62 of all five orders over the five.
        var byStatus = await ReadAsync(
            await consumer.PostAsJsonAsync(Path, new
            {
                query = JsonNode.Parse(
                    """
                    {
                      "root": {
                        "id": "statuses", "kind": "aggregate", "source": { "population": "orders" },
                        "segments": [{ "id": "status", "segment": "status" }],
                        "attributes": [
                          { "id": "orders", "attribute": "order-count" }, { "id": "mean", "attribute": "mean-amount" },
                          { "id": "twice", "attribute": "twice-mean" }, { "id": "spread", "attribute": "spread" },
                          { "id": "busy", "attribute": "is-busy" }
                        ],
                        "calculations": [
                          { "id": "open-mean", "measure": { "attribute": "mean-amount", "filter": "equals(status, \"open\")" } },
                          { "id": "mean-of-all", "measure": { "attribute": "mean-amount", "scope": "total" } }
                        ]
                      }
                    }
                    """),
            }),
            HttpStatusCode.OK);
        Assert.Equal(["open", "shipped"], Of(byStatus, "status"));
        Assert.Equal(["4", "1"], Of(byStatus, "orders"));
        Assert.Equal(["10.5", "20"], Of(byStatus, "mean"));
        Assert.Equal(["21", "40"], Of(byStatus, "twice"));
        Assert.Equal(["15", "0"], Of(byStatus, "spread"));
        Assert.Equal(["true", "false"], Of(byStatus, "busy"));
        Assert.Equal(["10.5", null], Of(byStatus, "open-mean"));
        Assert.Equal(["12.4", "12.4"], Of(byStatus, "mean-of-all"));
        Assert.Equal(
            [
                ("status", "text"), ("orders", "integer"), ("mean", "number"), ("twice", "number"), ("spread", "number"), ("busy", "boolean"),
                ("open-mean", "number"), ("mean-of-all", "number"),
            ],
            byStatus["columns"]!.AsArray().Select(column => (column!["id"]!.GetValue<string>(), column["kind"]!.GetValue<string>())));

        // A condition travels as true or false, and a number as the text of its digits.
        Assert.Equal(
            [JsonValueKind.True, JsonValueKind.False],
            byStatus["rows"]!.AsArray().Select(row => row!["values"]!["busy"]!.GetValueKind()));
        Assert.All(byStatus["rows"]!.AsArray(), row => Assert.Equal(JsonValueKind.String, row!["values"]!["mean"]!.GetValueKind()));

        // For each customer it is of that customer's own orders, through the field that leads to them: a value of the
        // customer, shown, compared, and ordered by. A customer with no order has none, so nothing for what an order of
        // it comes to, and is not busy.
        JsonObject Customers(string? filter = null)
        {
            var query = JsonNode.Parse(
                """
                {
                  "root": {
                    "id": "customers", "kind": "members", "source": { "population": "customers" },
                    "fields": [
                      { "id": "name", "path": "name" }, { "id": "mean", "path": "orders.mean-amount" }, { "id": "spread", "path": "orders.spread" },
                      { "id": "busy", "path": "orders.is-busy" }, { "id": "open-mean", "path": "open-orders.mean-amount" }
                    ],
                    "sorts": [{ "output": "mean", "direction": "descending" }]
                  }
                }
                """)!.AsObject();
            if (filter is not null)
            {
                query["root"]!["filter"] = filter;
            }

            return query;
        }

        var customers = await ReadAsync(await consumer.PostAsJsonAsync(Path, new { query = Customers() }), HttpStatusCode.OK);
        Assert.Equal(["Ada", "Grace", "Edsger"], Of(customers, "name"));
        Assert.Equal(["16.6666666667", "5", null], Of(customers, "mean"));
        Assert.Equal(["10", "0", null], Of(customers, "spread"));
        Assert.Equal(["true", "false", "false"], Of(customers, "busy"));
        Assert.Equal(["15", "5", null], Of(customers, "open-mean"));
        var above = await ReadAsync(
            await consumer.PostAsJsonAsync(Path, new { query = Customers("greater-than(orders.mean-amount, 10)") }), HttpStatusCode.OK);
        Assert.Equal(["Ada"], Of(above, "name"));
    }

    [Fact]
    public async Task WhatCannotBeReadOfTheOrdersIsRefusedWithTheFieldThatAsksForItAndIsNeverReadAsNone()
    {
        var (own, _) = await StartShopAsync();
        await using var disposal = own;
        var client = own.Client;
        JsonObject With(params string[] fields) => CustomerOrders.Query(root =>
            root["fields"] = new JsonArray([.. fields.Select(field => (JsonNode)new JsonObject { ["id"] = field, ["path"] = field })]));
        static (string Code, string Path, string Node)[] InTheWay(JsonNode refused) => refused["diagnostics"]!.AsArray()
            .Select(each => (each!["code"]!.GetValue<string>(), each["path"]!.GetValue<string>(), each["node"]!.GetValue<string>()))
            .ToArray();

        // Fields of the customer that an expression works out are defined as any other: twice what it spent, whether it
        // is a buyer, and whether its name holds its name, which searches for a text that is not written out.
        var layer = await ReadAsync(await client.GetAsync("/api/semantic?expressions=text"), HttpStatusCode.OK);
        var customers = layer["populations"]!.AsArray().Single(population => population!["pluralId"]!.GetValue<string>() == "customers")!.DeepClone().AsObject();
        customers["entityAttributeFields"]!.AsArray().Add(new JsonObject { ["id"] = "twice", ["kind"] = "number", ["expression"] = "add(spend, spend)" });
        customers["entityAttributeFields"]!.AsArray().Add(new JsonObject { ["id"] = "is-buyer", ["kind"] = "boolean", ["expression"] = "greater-than(spend, 10)" });
        customers["entityAttributeFields"]!.AsArray().Add(new JsonObject { ["id"] = "echo", ["kind"] = "boolean", ["expression"] = "contains(name, name)" });
        await ReadAsync(await client.PutAsJsonAsync("/api/semantic/populations/customers", new { definition = customers }), HttpStatusCode.OK);

        // What a calculation or a condition works out is read as a field read from a column is: a number, and true,
        // false, or nothing where it cannot be told, as for the customer with no order.
        var worked = await ReadAsync(await client.PostAsJsonAsync(Path, new { query = With("name", "spend", "twice", "is-buyer") }), HttpStatusCode.OK);
        Assert.Equal(["100", "10", null], Of(worked, "twice"));
        Assert.Equal(["true", "false", null], Of(worked, "is-buyer"));
        Assert.Equal(
            [JsonValueKind.True, JsonValueKind.False, JsonValueKind.Null],
            worked["rows"]!.AsArray().Select(row => row!["values"]!["is-buyer"]?.GetValueKind() ?? JsonValueKind.Null));

        // What a query does not work out yet is refused with where the query asks for it, so that a page can leave
        // that field out and say why.
        var searched = await ReadAsync(await client.PostAsJsonAsync(Path, new { query = With("name", "spend", "echo") }), HttpStatusCode.Conflict);
        Assert.Equal("NotBound", searched["code"]!.GetValue<string>());
        Assert.Equal([("UnsupportedExpression", "$.root.fields[2].path", "customers")], InTheWay(searched));
        Assert.Contains(
            "searches a text for another that is not stated", searched["diagnostics"]![0]!["message"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Null(searched["rows"]);
        Assert.Equal(["50", "5", null], Of(await ReadAsync(await client.PostAsJsonAsync(Path, new { query = With("name", "spend") }), HttpStatusCode.OK), "spend"));

        // With the orders read from nowhere, every field that is of the orders is refused, each where it is asked
        // for, and the name of a customer is not. No customer is shown with no order because the orders were not read.
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/api/semantic/populations/orders/mapping")).StatusCode);
        var unmapped = await ReadAsync(await client.PostAsJsonAsync(Path, new { query = CustomerOrders.Query() }), HttpStatusCode.Conflict);
        Assert.Equal("NotBound", unmapped["code"]!.GetValue<string>());
        Assert.Equal(Enumerable.Range(1, 5).Select(at => ("PopulationNotMapped", $"$.root.fields[{at}].path", "customers")), InTheWay(unmapped));
        Assert.Null(unmapped["rows"]);
        Assert.Equal(["Ada", "Grace", "Edsger"], Of(await ReadAsync(await client.PostAsJsonAsync(Path, new { query = With("name") }), HttpStatusCode.OK), "name"));
    }
}
