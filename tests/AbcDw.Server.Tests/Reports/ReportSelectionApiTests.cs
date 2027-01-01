using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using AbcDw.Core.Tests.Reporting;
using AbcDw.Core.Tests.Semantic;
using AbcDw.Reporting;
using AbcDw.Semantic;
using Npgsql;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// A report of version 3 through the API: what a reader chose travels with each page, what
/// can be chosen is listed, and the cases a selection is routed along a path in give the rows
/// their file says through a definition that is not saved, a kept report, and the agent's
/// tools alike.
/// </summary>
/// <remarks>
/// The customers, orders, lines, and products are those the core's and the engines' tests
/// keep (<see cref="PathFilterFixture"/>), and the report is <see cref="SalesReport"/>. Each
/// test runs an API over a database of its own.
/// </remarks>
[Collection(AgentToolTests.Name)]
public sealed class ReportSelectionApiTests(ApiFixture api) : AgentApiTests(api)
{
    private const string Reports = "/api/reports";

    /// <summary>An API that offers the agent over a database of its own, with the four populations defined, mapped, and filled.</summary>
    private async Task<(TestApi Own, string Database)> StartWithSalesAsync(IAgentProvider script, bool named = false)
    {
        var connection = await Api.CreateSetUpDatabaseAsync();
        var own = await StartAsync(script, connection);
        var database = new NpgsqlConnectionStringBuilder(connection).Database!;
        await SalesData.DefineAsync(own, named);
        await SalesData.SeedAsync(Api, own, database);
        return (own, database);
    }

    /// <summary>A report as it travels, under an ID of its own.</summary>
    private static JsonObject Written(ReportDefinition report, string? id = null)
    {
        var written = JsonNode.Parse(ReportDocument.Write(report))!.AsObject();
        if (id is not null)
        {
            written["id"] = id;
        }

        return written;
    }

    private static JsonObject Chosen(string values) => JsonNode.Parse(values)!.AsObject();

    /// <summary>A request for a page of a report that is not saved, or of a kept one at a revision.</summary>
    private static JsonObject Page(JsonObject source, string query, string node, JsonObject? values = null, JsonArray? ancestors = null, string? version = null)
    {
        var request = source.DeepClone().AsObject();
        request["query"] = query;
        request["node"] = node;
        if (values is not null)
        {
            request["values"] = values.DeepClone();
        }

        if (ancestors is not null)
        {
            request["ancestors"] = ancestors;
        }

        if (version is not null)
        {
            request["version"] = version;
        }

        return request;
    }

    private static JsonObject Unsaved(JsonObject definition) => new() { ["definition"] = definition.DeepClone() };

    private static JsonObject Kept(string id, int revision) => new() { ["report"] = id, ["revision"] = revision };

    private static Task<HttpResponseMessage> PageAsync(HttpClient client, JsonObject request) => client.PostAsJsonAsync($"{Reports}/pages", request);

    private static Task<HttpResponseMessage> OptionsAsync(HttpClient client, JsonObject source, string? parameter, Action<JsonObject>? also = null)
    {
        var request = source.DeepClone().AsObject();
        if (parameter is not null)
        {
            request["parameter"] = parameter;
        }

        also?.Invoke(request);
        return client.PostAsJsonAsync($"{Reports}/options", request);
    }

    private static async Task<int> SaveAsync(HttpClient client, JsonObject definition) =>
        (await ReadAsync(
            await client.PutAsJsonAsync($"{Reports}/{definition["id"]!.GetValue<string>()}", new { definition }), HttpStatusCode.OK))["revision"]!.GetValue<int>();

    private static (string Code, string Path)[] Errors(JsonNode answer) =>
        answer["errors"]!.AsArray().Select(error => (error!["code"]!.GetValue<string>(), error["path"]!.GetValue<string>())).ToArray();

    private static string?[] Of(JsonNode page, string output) => page["rows"]!.AsArray().Select(row => row!["values"]![output]?.ToString()).ToArray();

    /// <summary>The row of a page that shows an ID, as a row to open the rows under it.</summary>
    private static JsonObject Above(JsonNode page, string node, string id) => new()
    {
        ["node"] = node,
        ["identity"] = page["rows"]!.AsArray().Single(row => row!["values"]!["id"]!.ToString() == id)!["identity"]!.DeepClone(),
    };

    private static (string Key, string? Label)[] Options(JsonNode answer) =>
        answer["options"]!.AsArray().Select(option => (option!["key"]!.ToString(), option["label"]?.GetValue<string>())).ToArray();

    // The cases

    [Fact]
    public async Task TheCasesOfTheFileGiveTheSameRowsThroughAPreviewAKeptReportAndTheAgent()
    {
        var script = Script();
        var (own, database) = await StartWithSalesAsync(script);
        await using var disposal = own;
        var consumer = await own.SignedInAsAsync(UserRole.Consumer, "carla");

        // Thirteen of the fifteen cases are said as a report and asked over HTTP: one narrows the lines by their amount, which
        // no parameter says, and one needs what the host restricts a person to, of which it says nothing yet.
        var cases = PathFilterFixture.CaseIds.Where(caseId => caseId is not ("same-line" or "trusted-root")).ToArray();
        Assert.Equal(13, cases.Length);

        // Two cases give a line another amount. The cases are read in the order of the amounts the lines have.
        Guid? chat = null;
        foreach (var sameAmounts in cases.GroupBy(caseId => string.Join(";", PathFilterFixture.ReplacedAmounts(caseId).Select(each => $"{each.Key}={each.Value}"))))
        {
            await SalesData.SetAmountsAsync(Api, database, sameAmounts.First());
            var asked = new List<AgentToolCall>();
            foreach (var caseId in sameAmounts)
            {
                var (report, values) = Assert.NotNull(SalesReport.OfCase(caseId));
                var definition = Written(report, $"sales-{caseId}");
                var chosen = Chosen(SalesReport.AsRequest(values));
                var customers = SalesData.ExpectedCustomers(caseId);
                var totals = SalesData.ExpectedTotals(caseId);

                // A definition that is not saved, as whoever writes a report looks at it.
                var unsaved = Unsaved(definition);
                Assert.Equal(
                    customers,
                    SalesData.Rows(await ReadAsync(await PageAsync(consumer, Page(unsaved, "sales", "customers", chosen)), HttpStatusCode.OK), SalesData.CustomerColumns));
                Assert.Equal(totals, SalesData.Totals(await ReadAsync(await PageAsync(consumer, Page(unsaved, "totals", "all", chosen)), HttpStatusCode.OK)));

                // The same report kept, read at the revision it was saved as.
                var kept = Kept(definition["id"]!.GetValue<string>(), await SaveAsync(own.Client, definition));
                Assert.Equal(
                    customers,
                    SalesData.Rows(await ReadAsync(await PageAsync(consumer, Page(kept, "sales", "customers", chosen)), HttpStatusCode.OK), SalesData.CustomerColumns));
                Assert.Equal(totals, SalesData.Totals(await ReadAsync(await PageAsync(consumer, Page(kept, "totals", "all", chosen)), HttpStatusCode.OK)));

                // And what the agent is to read of it, by its tool.
                asked.Add(Use($"c-{caseId}", "report_page", Page(unsaved, "sales", "customers", chosen).ToJsonString()));
                asked.Add(Use($"t-{caseId}", "report_page", Page(kept, "totals", "all", chosen).ToJsonString()));
            }

            var before = script.Requests.Count;
            script.Says(null, List("l1", "reports")).Says(null, [.. asked]).Says("Those are the sales.");
            if (chat is null)
            {
                chat = (await AskAsync(own.Client, "What did the customers buy?"))["id"]!.GetValue<Guid>();
            }
            else
            {
                await ReadAsync(await own.Client.PostAsJsonAsync($"{Chats}/{chat}/messages", new { text = "And now?" }), HttpStatusCode.Accepted);
                await ReadOnceAnsweredAsync(own.Client, chat.Value);
            }

            var read = Results(script.Requests[before + 2]);
            Assert.Equal(asked.Count, read.Length);
            Assert.All(read, result => Assert.False(result.IsError, result.Content));
            foreach (var (caseId, at) in sameAmounts.Select((caseId, at) => (caseId, at)))
            {
                Assert.Equal(SalesData.ExpectedCustomers(caseId), SalesData.Rows(JsonNode.Parse(read[2 * at].Content)!, SalesData.CustomerColumns));
                Assert.Equal(SalesData.ExpectedTotals(caseId), SalesData.Totals(JsonNode.Parse(read[2 * at + 1].Content)!));
            }
        }
    }

    // What a reader chose

    [Fact]
    public async Task WhatAReaderChoseTravelsWithEveryPageAndRowsReadUnderOneSelectionAreNotOpenedUnderAnother()
    {
        var (own, _) = await StartWithSalesAsync(Script());
        await using var disposal = own;
        var consumer = await own.SignedInAsAsync(UserRole.Consumer, "carla");
        var definition = Written(SalesReport.SideBySide);
        var report = Kept("customer-sales", await SaveAsync(own.Client, definition));
        var widget = Chosen("""{"product":["W"]}""");

        // One control, two queries: the product narrows the whole hierarchy of one, and leaves out who bought none, and only
        // the open orders of the other, and leaves every customer in.
        var sales = await ReadAsync(await PageAsync(consumer, Page(report, "sales", "customers", widget)), HttpStatusCode.OK);
        Assert.Equal(["1", "2"], Of(sales, "id"));
        Assert.Equal(["1", "1"], Of(sales, "order-count"));
        Assert.Equal(["100", "150"], Of(sales, "revenue"));
        var comparison = await ReadAsync(await PageAsync(consumer, Page(report, "comparison", "customers", widget)), HttpStatusCode.OK);
        Assert.Equal(["1", "2", "3", "4"], Of(comparison, "id"));
        Assert.Equal(["2", "1", "1", "0"], Of(comparison, "order-count"));
        Assert.Equal(["1", "0", "0", "0"], Of(comparison, "open-count"));
        Assert.Equal(["100", null, null, null], Of(comparison, "open-revenue"));

        // The rows under a row are asked for with the same values and with the mark of its page: the orders a customer has
        // left, and the lines each of them has left.
        var mark = sales["version"]!.GetValue<string>();
        var alice = Above(sales, "customers", "1");
        var orders = await ReadAsync(await PageAsync(consumer, Page(report, "sales", "orders", widget, [alice], mark)), HttpStatusCode.OK);
        Assert.Equal(["101"], Of(orders, "id"));
        Assert.Equal(["1"], Of(orders, "line-count"));
        var lines = await ReadAsync(
            await PageAsync(consumer, Page(report, "sales", "lines", widget, [alice.DeepClone(), Above(orders, "orders", "101")], mark)), HttpStatusCode.OK);
        Assert.Equal(["1"], Of(lines, "id"));

        // In the other query the orders of a customer are as they are, and its open orders are those with such a line.
        var compared = Above(comparison, "customers", "1");
        var all = await ReadAsync(
            await PageAsync(consumer, Page(report, "comparison", "orders", widget, [compared], comparison["version"]!.GetValue<string>())), HttpStatusCode.OK);
        Assert.Equal(["101", "102"], Of(all, "id"));
        Assert.Equal(["2", "1"], Of(all, "line-count"));
        var open = await ReadAsync(
            await PageAsync(consumer, Page(report, "comparison", "open-orders", widget, [compared.DeepClone()], comparison["version"]!.GetValue<string>())), HttpStatusCode.OK);
        Assert.Equal(["101"], Of(open, "id"));
        Assert.Equal(["1"], Of(open, "line-count"));

        // The same keys are the same selection, in whatever order and however often they are given: the same mark.
        async Task<string> MarkAsync(string values) =>
            (await ReadAsync(await PageAsync(consumer, Page(report, "sales", "customers", Chosen(values))), HttpStatusCode.OK))["version"]!.GetValue<string>();
        Assert.Equal(mark, await MarkAsync("""{"product":["W","W"]}"""));
        var both = await MarkAsync("""{"product":["G","W"]}""");
        Assert.Equal(both, await MarkAsync("""{"product":["W","G","W"]}"""));
        Assert.NotEqual(mark, both);
        Assert.NotEqual(mark, await MarkAsync("{}"));

        // Rows that were read under one selection are not opened under another, nor with none: the orders would be others.
        foreach (var other in new[] { Chosen("""{"product":["G"]}"""), Chosen("""{"product":["W","G"]}"""), null })
        {
            var stale = await ReadAsync(await PageAsync(consumer, Page(report, "sales", "orders", other, [alice.DeepClone()], mark)), HttpStatusCode.Conflict);
            Assert.Equal("StaleRequest", stale["code"]!.GetValue<string>());
        }

        // A key that no product has is no fault: it narrows to nothing. A text that differs in capitals is such a key.
        foreach (var unknown in new[] { """{"product":["ZZZ"]}""", """{"product":["w"]}""" })
        {
            Assert.Empty((await ReadAsync(await PageAsync(consumer, Page(report, "sales", "customers", Chosen(unknown))), HttpStatusCode.OK))["rows"]!.AsArray());
            var none = await ReadAsync(await PageAsync(consumer, Page(report, "comparison", "customers", Chosen(unknown))), HttpStatusCode.OK);
            Assert.Equal(["0", "0", "0", "0"], Of(none, "open-count"));
        }

        // Both controls at once: the orders of December with such a line.
        var december = await ReadAsync(
            await PageAsync(consumer, Page(report, "sales", "customers", Chosen("""{"product":["W"],"period":{"from":"2026-12-01","through":"2026-12-31"}}"""))),
            HttpStatusCode.OK);
        Assert.Equal(["2"], Of(december, "id"));

        // Values that are not of the report, or not of the kind or the type a parameter takes, are refused as what the request got wrong.
        async Task RefusedAsync(string values, params (string Code, string Path)[] expected)
        {
            foreach (var source in new[] { report, Unsaved(definition) })
            {
                var answer = await ReadAsync(await PageAsync(consumer, Page(source, "totals", "all", Chosen(values))), HttpStatusCode.BadRequest);
                Assert.Equal(expected, Errors(answer));
            }
        }

        await RefusedAsync("""{"product":[]}""", ("EmptySelection", "$.values.product"));
        await RefusedAsync("""{"product":["W",7]}""", ("InvalidKey", "$.values.product[1]"));
        await RefusedAsync("""{"product":["W",null]}""", ("InvalidValue", "$.values.product[1]"));
        await RefusedAsync("""{"product":{"from":"2026-12-01","through":"2026-12-31"}}""", ("IncompatibleValue", "$.values.product"));
        await RefusedAsync("""{"period":["2026-12-01"]}""", ("IncompatibleValue", "$.values.period"));
        await RefusedAsync("""{"colour":["red"]}""", ("UnknownParameter", "$.values.colour"));
        await RefusedAsync(
            $$"""{"product":[{{string.Join(",", Enumerable.Range(0, SelectionParameter.MaxKeys + 1).Select(key => $"\"K{key}\""))}}]}""", ("TooManyKeys", "$.values.product"));

        // Nothing in a value says where to look or what to compare: a selection is keys and no more.
        await RefusedAsync("""{"product":[{"path":"orders.lines.product","equals":"W"}]}""", ("InvalidValue", "$.values.product[0]"));
        await RefusedAsync("""{"product":{"keys":["W"],"path":"large-orders.lines.product"}}""",
            ("UnknownProperty", "$.values.product.keys"), ("UnknownProperty", "$.values.product.path"),
            ("MissingProperty", "$.values.product.from"), ("MissingProperty", "$.values.product.through"));
    }

    [Fact]
    public async Task AQueryWhoseBindingNoLongerHoldsIsNotReadWhateverIsChosenAndTheRestOfTheReportIs()
    {
        var (own, _) = await StartWithSalesAsync(Script());
        await using var disposal = own;
        var consumer = await own.SignedInAsAsync(UserRole.Consumer, "carla");
        var report = Kept("customer-sales", await SaveAsync(own.Client, Written(SalesReport.SideBySide)));

        // The model moves on under the kept report: an order no longer says the day it was placed on.
        var semantic = new SemanticController(own.Sql);
        await semantic.SaveAsync(new PopulationMapping
        {
            Population = "orders",
            Core = new()
            {
                Dataset = new("reference", "sale"),
                Fields = [new("id", new("sale_no")), new("customer", new("customer_ref")), new("status", new("state")), new("header-amount", new("header_net"))],
            },
        });
        await semantic.SaveAsync(PathFilterFixture.Orders with
        {
            EntityAttributeFields = [.. PathFilterFixture.Orders.EntityAttributeFields.Where(field => field.Id != "placed-on")],
        });

        // The query the period is bound to is not read, whether a period is set, a product is chosen, or nothing is.
        foreach (var values in new[] { null, Chosen("""{"product":["W"]}"""), Chosen("""{"period":{"from":"2026-12-01","through":"2026-12-31"}}""") })
        {
            var refused = await ReadAsync(await PageAsync(consumer, Page(report, "sales", "customers", values)), HttpStatusCode.Conflict);
            Assert.Equal("ParameterNotBound", refused["code"]!.GetValue<string>());
            Assert.Equal([("UnknownBindingField", "$.parameters[1].bindings[0].path")], Errors(refused));
        }

        // The other query is read as ever, narrowed by the product, and what can be chosen is still listed.
        var comparison = await ReadAsync(await PageAsync(consumer, Page(report, "comparison", "customers", Chosen("""{"product":["W"]}"""))), HttpStatusCode.OK);
        Assert.Equal(["1", "0", "0", "0"], Of(comparison, "open-count"));
        Assert.Equal(["G", "W", "X"], Options(await ReadAsync(await OptionsAsync(consumer, report, "product"), HttpStatusCode.OK)).Select(option => option.Key));
    }

    // What can be chosen

    [Fact]
    public async Task WhatCanBeChosenOfASelectionIsListedAPageAtATimeByKeyAndLabelAsWhoeverAsksMayReadIt()
    {
        var script = Script();
        var (own, database) = await StartWithSalesAsync(script, named: true);
        await using var disposal = own;
        var consumer = await own.SignedInAsAsync(UserRole.Consumer, "carla");
        var definition = Written(SalesReport.With(
            SalesReport.Products(SalesReport.By("sales", "orders.lines.product"), SalesReport.By("comparison", "open-orders.lines.product", false)),
            SalesReport.Period(SalesReport.By("sales", "orders.placed-on")),
            new SelectionParameter { Id = "customer", Label = "Customer", Population = "customers", Bindings = [SalesReport.By("orders", "customer")] }));
        var unsaved = Unsaved(definition);
        var kept = Kept("customer-sales", await SaveAsync(own.Client, definition));

        // The products as the file has them, each stood for by its name, in the order of the names.
        var products = PathFilterFixture.Data("products")
            .Select(product => (Key: product.GetProperty("code").GetString()!, Label: (string?)product.GetProperty("name").GetString()))
            .OrderBy(product => product.Label, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(3, products.Length);

        foreach (var source in new[] { unsaved, kept })
        {
            var listed = await ReadAsync(await OptionsAsync(consumer, source, "product"), HttpStatusCode.OK);
            Assert.Equal(products, Options(listed));
            Assert.Equal(("product", "products", 0, 50, false), (
                listed["parameter"]!.GetValue<string>(), listed["population"]!.GetValue<string>(), listed["offset"]!.GetValue<int>(),
                listed["limit"]!.GetValue<int>(), listed["hasMore"]!.GetValue<bool>()));

            // A page at a time.
            var first = await ReadAsync(await OptionsAsync(consumer, source, "product", request => request["limit"] = 2), HttpStatusCode.OK);
            Assert.Equal(products[..2], Options(first));
            Assert.True(first["hasMore"]!.GetValue<bool>());
            var rest = await ReadAsync(
                await OptionsAsync(consumer, source, "product", request => (request["limit"], request["offset"]) = (2, 2)), HttpStatusCode.OK);
            Assert.Equal(products[2..], Options(rest));
            Assert.False(rest["hasMore"]!.GetValue<bool>());
        }

        // What was typed finds a product by its name or by its code, whatever its capitals, and what no product has finds none.
        async Task<string[]> FoundAsync(string parameter, string search) =>
            Options(await ReadAsync(await OptionsAsync(consumer, unsaved, parameter, request => request["search"] = search), HttpStatusCode.OK))
                .Select(option => option.Key)
                .ToArray();
        Assert.Equal(["G"], await FoundAsync("product", "GADG"));
        Assert.Equal(["G"], await FoundAsync("product", " gadg "));
        Assert.Equal(["X"], await FoundAsync("product", "x"));
        Assert.Equal(products.Where(product => product.Label!.Contains('d')).Select(product => product.Key), await FoundAsync("product", "D"));
        Assert.Empty(await FoundAsync("product", "zzz"));
        Assert.Equal(products.Select(product => product.Key), await FoundAsync("product", "  "));

        // A key is written as the values of a page take it: a text for the products, a whole number for the customers.
        var customers = await ReadAsync(await OptionsAsync(consumer, unsaved, "customer"), HttpStatusCode.OK);
        Assert.Equal([1L, 2L, 3L, 4L], customers["options"]!.AsArray().Select(option => option!["key"]!.GetValue<long>()));
        Assert.Equal(["Alice", "Bob", "Charlie", "Dana"], customers["options"]!.AsArray().Select(option => option!["label"]!.GetValue<string>()));
        Assert.Equal(["2"], await FoundAsync("customer", "2"));
        Assert.Equal(["3"], await FoundAsync("customer", "charl"));
        Assert.Empty(await FoundAsync("customer", "7"));
        var ofTwo = await ReadAsync(
            await PageAsync(consumer, Page(unsaved, "orders", "orders", new JsonObject { ["customer"] = new JsonArray(customers["options"]![1]!["key"]!.DeepClone()) })),
            HttpStatusCode.OK);
        Assert.Equal(["103"], Of(ofTwo, "id"));

        // A request names a selection the report declares, and nothing else: not a population, a field, or a condition.
        await AssertProblemAsync(await OptionsAsync(consumer, unsaved, null), HttpStatusCode.BadRequest, "'parameter', the ID of a selection");
        await AssertProblemAsync(await OptionsAsync(consumer, unsaved, "product", request => request["population"] = "orders"), HttpStatusCode.BadRequest);
        await AssertProblemAsync(await OptionsAsync(consumer, unsaved, "product", request => request["filter"] = "equals(code, \"W\")"), HttpStatusCode.BadRequest);
        await AssertProblemAsync(await OptionsAsync(consumer, unsaved, "product", request => request["search"] = 7), HttpStatusCode.BadRequest);
        await AssertProblemAsync(await OptionsAsync(consumer, unsaved, "product", request => request["limit"] = 0), HttpStatusCode.BadRequest);
        await AssertProblemAsync(await OptionsAsync(consumer, unsaved, "product", request => request["report"] = "customer-sales"), HttpStatusCode.BadRequest);
        await AssertProblemAsync(await OptionsAsync(consumer, unsaved, "colour"), HttpStatusCode.NotFound, "declares no parameter 'colour'");
        await AssertProblemAsync(await OptionsAsync(consumer, unsaved, "period"), HttpStatusCode.BadRequest, "is a period, which has nothing to choose from");

        // A kept report is asked at the revision it was read at, as its pages are.
        await AssertProblemAsync(await OptionsAsync(consumer, new() { ["report"] = "customer-sales" }, "product"), HttpStatusCode.BadRequest, "say the revision");
        var moved = await ReadAsync(await OptionsAsync(consumer, Kept("customer-sales", 7), "product"), HttpStatusCode.Conflict);
        Assert.Equal(("ReportRevisionChanged", 7, 1), (moved["code"]!.GetValue<string>(), moved["requested"]!.GetValue<int>(), moved["latest"]!.GetValue<int>()));
        await AssertProblemAsync(await OptionsAsync(consumer, Kept("never-kept", 1), "product"), HttpStatusCode.NotFound);

        // A selection that does not hold has nothing to choose from, and says what to change in the report.
        var astray = definition.DeepClone().AsObject();
        astray["parameters"]![0]!["population"] = "product";
        var unbound = await ReadAsync(await OptionsAsync(consumer, Unsaved(astray), "product"), HttpStatusCode.Conflict);
        Assert.Equal("ParameterNotBound", unbound["code"]!.GetValue<string>());
        Assert.Equal([("UnknownSelectionPopulation", "$.parameters[0].population")], Errors(unbound));

        // The agent lists what can be chosen by its tool, and is answered what the API answers its user.
        script
            .Says(null, List("l1", "reports"))
            .Says(
                null,
                Use("o1", "report_options", $$"""{"definition":{{definition.ToJsonString()}},"parameter":"product","search":"gadg"}"""),
                Use("o2", "report_options", """{"report":"customer-sales","revision":1,"parameter":"customer","limit":2,"offset":1}"""),
                Use("o3", "report_options", """{"report":"customer-sales","revision":1,"parameter":"period"}"""))
            .Says("Those can be chosen.");
        await AskAsync(own.Client, "Which products are there?");
        var read = Results(script.Requests[2]);
        Assert.Equal([("G", (string?)"Gadget")], Options(JsonNode.Parse(read[0].Content)!));
        Assert.Equal([("2", (string?)"Bob"), ("3", "Charlie")], Options(JsonNode.Parse(read[1].Content)!));
        Assert.True(read[2].IsError);
        Assert.Contains("is a period, which has nothing to choose from", read[2].Content, StringComparison.Ordinal);

        // What the consumer may not read is not listed, whoever asks: the options are read as a page of the report is. Nor
        // is a page read that a product narrows, with or without one chosen, since the narrowing itself reads the products.
        await Api.ExecuteAsync("REVOKE SELECT ON reference.product FROM abcdw_consumer", database);
        foreach (var asking in new[] { consumer, own.Client })
        {
            var unreadable = await ReadAsync(await OptionsAsync(asking, unsaved, "product"), HttpStatusCode.Conflict);
            Assert.Equal("NotBound", unreadable["code"]!.GetValue<string>());
        }

        var narrowed = await ReadAsync(
            await PageAsync(consumer, Page(unsaved, "sales", "customers", Chosen("""{"product":["W"]}"""))), HttpStatusCode.Conflict);
        Assert.Equal("NotBound", narrowed["code"]!.GetValue<string>());
        Assert.Equal([1L, 2L, 3L, 4L], (await ReadAsync(await OptionsAsync(consumer, unsaved, "customer"), HttpStatusCode.OK))["options"]!.AsArray()
            .Select(option => option!["key"]!.GetValue<long>()));
    }
}
