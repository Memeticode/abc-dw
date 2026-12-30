using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// The entities of a population as AbcDw lists them by itself, asked through the API: one
/// request that says the population and nothing of its fields, answered with a page of every
/// field that can be read, and with the fields that cannot, each with why. Each test runs an
/// API over a database of its own, with the customers and the orders the core's tests keep.
/// </summary>
public sealed class MemberListApiTests(ApiFixture api) : ApiTests(api)
{
    private const string Path = "/api/semantic/members/pages";

    /// <summary>
    /// An API over a database of its own, with the customers and the orders the core's tests
    /// keep, and two more fields of a customer: twice what it spent, which a calculation works
    /// out, and whether its name holds its name, a search for a text that is not written out,
    /// which the data is not asked for yet.
    /// </summary>
    private async Task<(TestApi Own, string Database)> StartShopAsync()
    {
        var connection = await Api.CreateDatabaseAsync();
        var own = await Api.StartApiAsync(connection);
        await ReadAsync(await own.Client.PostAsync("/api/administration/database/setup", null), HttpStatusCode.OK);
        var database = new NpgsqlConnectionStringBuilder(connection).Database!;
        await CustomerOrders.DefineAsync(own);
        await CustomerOrders.SeedAsync(Api, own, database);

        var layer = await ReadAsync(await own.Client.GetAsync("/api/semantic?expressions=text"), HttpStatusCode.OK);
        var customers = layer["populations"]!.AsArray().Single(population => population!["pluralId"]!.GetValue<string>() == "customers")!.DeepClone().AsObject();
        customers["entityAttributeFields"]!.AsArray().Add(new JsonObject { ["id"] = "twice", ["kind"] = "number", ["expression"] = "add(spend, spend)" });
        customers["entityAttributeFields"]!.AsArray().Add(new JsonObject { ["id"] = "echo", ["kind"] = "boolean", ["expression"] = "contains(name, name)" });
        await ReadAsync(await own.Client.PutAsJsonAsync("/api/semantic/populations/customers", new { definition = customers }), HttpStatusCode.OK);
        return (own, database);
    }

    /// <summary>What is asked of the entities of a population, named by its plural ID, with how many there are in all.</summary>
    private static JsonObject Asked(string population, Action<JsonObject>? more = null)
    {
        var asked = new JsonObject { ["source"] = new JsonObject { ["population"] = population }, ["total"] = true };
        more?.Invoke(asked);
        return asked;
    }

    private static string?[] Of(JsonNode page, string output) =>
        page["rows"]!.AsArray().Select(row => row!["values"]![output]?.ToString()).ToArray();

    private static string[] Columns(JsonNode page) => page["columns"]!.AsArray().Select(column => column!["id"]!.GetValue<string>()).ToArray();

    private static (string Field, string Code)[] LeftOut(JsonNode page) =>
        page["leftOut"]!.AsArray().Select(left => (left!["field"]!.GetValue<string>(), left["code"]!.GetValue<string>())).ToArray();

    [Fact]
    public async Task TheEntitiesOfAPopulationAreListedInOneRequestWithEveryFieldThatCanBeRead()
    {
        var (own, database) = await StartShopAsync();
        await using var disposal = own;
        var consumer = await own.SignedInAsAsync(UserRole.Consumer, "carla");
        async Task<JsonNode> ListAsync(JsonObject asked) => await ReadAsync(await consumer.PostAsJsonAsync(Path, asked), HttpStatusCode.OK);

        // Someone who only reads asks for the customers, and says nothing of their fields. The answer is a page of
        // the node that lists them, with a column for each field that has something to be read from, in their order.
        var page = await ListAsync(Asked("customers"));
        Assert.Equal("members", page["node"]!.GetValue<string>());
        Assert.Equal(["id", "name", "spend", "purchases", "twice"], Columns(page));
        Assert.Equal(3, page["total"]!.GetValue<long>());
        Assert.Equal(["Ada", "Grace", "Edsger"], Of(page, "name"));
        Assert.Equal(["50", "5", null], Of(page, "spend"));
        Assert.Equal(["3", "1", "0"], Of(page, "purchases"));

        // A field a calculation works out is read as any other: twice what each spent, and nothing for the customer
        // with no order, who spent nothing to double.
        Assert.Equal(["100", "10", null], Of(page, "twice"));
        Assert.Equal(["1", "2", "3"], page["rows"]!.AsArray().Select(row => row!["identity"]!["id"]!.GetValue<string>()));

        // Each column says what a page of a query says of it, and what the list knows of its field: whether it tells
        // a customer apart, the formula that works it out, and what a condition on it compares.
        Assert.Equal(
            [
                ("id", "integer", false, true, null, "id", "integer"), ("name", "text", true, false, null, "name", "text"),
                ("spend", "number", true, false, "orders.total-amount", "spend", "number"),
                ("purchases", "integer", false, false, "orders.order-count", "purchases", "integer"),
                ("twice", "number", true, false, "add(spend, spend)", "twice", "number"),
            ],
            page["columns"]!.AsArray().Select(column => (
                column!["id"]!.GetValue<string>(), column["kind"]!.GetValue<string>(), column["nullable"]!.GetValue<bool>(),
                column["key"]?.GetValue<bool>() ?? false, column["formula"]?.GetValue<string>(), column["comparedBy"]!["path"]!.GetValue<string>(),
                column["comparedBy"]!["kind"]!.GetValue<string>())));

        // The field a query cannot work out yet is left out, and named with why. Nothing else of the list is held up by it.
        var left = Assert.Single(page["leftOut"]!.AsArray())!;
        Assert.Equal(("echo", "UnsupportedExpression"), (left["field"]!.GetValue<string>(), left["code"]!.GetValue<string>()));
        Assert.Equal(
            "Field 'echo' of entity 'customer' searches a text for another that is not stated. A query searches only for a text " +
            "that is written out yet.",
            left["message"]!.GetValue<string>());

        // It is ordered by and narrowed by as a field read from a column is.
        var byTwice = await ListAsync(Asked("customers", asked =>
        {
            asked["sorts"] = new JsonArray(new JsonObject { ["output"] = "twice", ["direction"] = "descending" });
            asked["filter"] = "greater-than(twice, 5)";
        }));
        Assert.Equal(["Ada", "Grace"], Of(byTwice, "name"));

        // What a person chose is said with the request: a condition, an order, and a page.
        var spent = await ListAsync(Asked("customers", asked => asked["filter"] = "greater-than(spend, 10)"));
        Assert.Equal(["Ada"], Of(spent, "name"));
        Assert.Equal(1, spent["total"]!.GetValue<long>());
        var smallestFirst = await ListAsync(Asked(
            "customers", asked => asked["sorts"] = new JsonArray(new JsonObject { ["output"] = "spend", ["direction"] = "ascending" })));
        Assert.Equal(["Grace", "Ada", "Edsger"], Of(smallestFirst, "name"));
        var second = await ListAsync(Asked("customers", asked =>
        {
            asked["limit"] = 1;
            asked["offset"] = 1;
        }));
        Assert.Equal(["Grace"], Of(second, "name"));
        Assert.Equal((3L, true), (second["total"]!.GetValue<long>(), second["hasMore"]!.GetValue<bool>()));

        // Some of them are listed with a filter: the buyers are the customers that spent more than ten.
        Assert.Equal(["Ada"], Of(await ListAsync(Asked("customers", asked => asked["filter"] = "greater-than(spend, 10)")), "name"));

        // With the value of a segment chosen, the members are those that have it. The customers are put in quarters by
        // what they spent among all customers: Grace in the first, Ada in the second, and Edsger, who spent nothing, in none.
        JsonObject InBand(JsonNode? band, string? filter = null) => Asked("customers", asked =>
        {
            asked["chosen"] = new JsonObject { ["spend-band"] = band };
            if (filter is not null)
            {
                asked["filter"] = filter;
            }
        });
        Assert.Equal(["Ada"], Of(await ListAsync(InBand("2")), "name"));
        Assert.Equal(["Grace"], Of(await ListAsync(InBand("1")), "name"));
        Assert.Equal(["Edsger"], Of(await ListAsync(InBand(null)), "name"));

        // A filter narrows the members of that quarter and moves no rank: Ada is still in the second, where a filter
        // to her alone leaves her, and a filter to Grace leaves nobody.
        Assert.Equal(["Ada"], Of(await ListAsync(InBand("2", "equals(name, \"Ada\")")), "name"));
        Assert.Empty((await ListAsync(InBand("2", "equals(name, \"Grace\")")))["rows"]!.AsArray());
        var noSuchBand = await ReadAsync(await consumer.PostAsJsonAsync(Path, InBand("4")), HttpStatusCode.Conflict);
        Assert.Equal("PathNotFound", noSuchBand["code"]!.GetValue<string>());

        // The orders: a field that leads to a customer is a column, compared by what tells the customer apart, since
        // the customer names nothing to stand for it.
        var orders = await ListAsync(Asked("orders"));
        Assert.Equal(["id", "status", "amount", "placed-on", "customer"], Columns(orders));
        Assert.Equal(["1", "1", "1", "2", null], Of(orders, "customer"));
        Assert.Equal("customer.id", orders["columns"]![4]!["comparedBy"]!["path"]!.GetValue<string>());
        Assert.Empty(orders["leftOut"]!.AsArray());
        Assert.Equal(
            ["101", "102", "103"], Of(await ListAsync(Asked("orders", asked => asked["filter"] = "equals(customer.id, 1)")), "id"));

        // The orders are read from nowhere: what a customer has of them is left out, each field with why, and so is
        // what is calculated from it. No customer is shown with no order because the orders were not read: the fields
        // are not there at all.
        Assert.Equal(HttpStatusCode.NoContent, (await own.Client.DeleteAsync("/api/semantic/populations/orders/mapping")).StatusCode);
        var alone = await ListAsync(Asked("customers"));
        Assert.Equal(["id", "name"], Columns(alone));
        Assert.Equal(
            [("spend", "PopulationNotMapped"), ("purchases", "PopulationNotMapped"), ("twice", "PopulationNotMapped"), ("echo", "UnsupportedExpression")],
            LeftOut(alone));
        Assert.Equal(["Ada", "Grace", "Edsger"], Of(alone, "name"));
        Assert.All(alone["rows"]!.AsArray(), row => Assert.Equal(["id", "name"], row!["values"]!.AsObject().Select(value => value.Key)));

        // A column the dataset no longer has is left out the same way. Where it was to be read is said to those who
        // may know where data is kept, and to nobody else.
        await Api.ExecuteAsync("ALTER TABLE reference.account RENAME COLUMN title TO label;", database);
        var renamed = await ListAsync(Asked("customers"));
        Assert.Equal(["id"], Columns(renamed));
        Assert.Equal(("name", "ColumnMissing"), LeftOut(renamed)[0]);
        Assert.Null(renamed["leftOut"]![0]!["physical"]);
        var toAnEngineer = await ReadAsync(await own.Client.PostAsJsonAsync(Path, Asked("customers")), HttpStatusCode.OK);
        Assert.Equal("reference.account.title", toAnEngineer["leftOut"]![0]!["physical"]!.GetValue<string>());
    }

    [Fact]
    public async Task WhatIsAskedForByNameIsNeverLeftOutAndARequestThatIsWrongSaysWhatIsWrong()
    {
        var (own, _) = await StartShopAsync();
        await using var disposal = own;
        var client = own.Client;
        async Task<JsonNode> RefusedAsync(object asked, HttpStatusCode status) => await ReadAsync(await client.PostAsJsonAsync(Path, asked), status);

        // The rows are to be ordered by the field that cannot be read, or narrowed by it: it was asked for by name, so
        // the list is not read without it. What is in the way is told where it stands in the query the list is asked as.
        var ordered = await RefusedAsync(
            Asked("customers", asked => asked["sorts"] = new JsonArray(new JsonObject { ["output"] = "echo" })), HttpStatusCode.Conflict);
        Assert.Equal("NotBound", ordered["code"]!.GetValue<string>());
        Assert.Equal(
            [("UnsupportedExpression", "$.root.fields[5].path", "members")],
            ordered["diagnostics"]!.AsArray().Select(each => (each!["code"]!.GetValue<string>(), each["path"]!.GetValue<string>(), each["node"]!.GetValue<string>())));
        Assert.Null(ordered["rows"]);
        var narrowed = await RefusedAsync(Asked("customers", asked => asked["filter"] = "not(echo)"), HttpStatusCode.Conflict);
        Assert.Equal("NotBound", narrowed["code"]!.GetValue<string>());
        Assert.Contains("$.root.filter", narrowed["diagnostics"]!.AsArray().Select(each => each!["path"]!.GetValue<string>()));

        // A population there is not, and one asked for by the ID of one of its entities, which is no name of all of them.
        var noPopulation = await RefusedAsync(Asked("suppliers"), HttpStatusCode.NotFound);
        Assert.Equal("The semantic layer has no population 'suppliers'.", noPopulation["detail"]!.GetValue<string>());
        var bySingular = await RefusedAsync(Asked("customer"), HttpStatusCode.NotFound);
        Assert.Equal("The semantic layer has no population 'customer'.", bySingular["detail"]!.GetValue<string>());

        // A population named as the things of an entity were, which is no way to name one any longer.
        var named = await RefusedAsync(new { source = new { universalOf = "customer" } }, HttpStatusCode.BadRequest);
        Assert.Equal("What is asked of the members is not written as a query writes it.", named["detail"]!.GetValue<string>());
        Assert.Equal(
            [("InvalidSource", "$.source.universalOf")],
            named["errors"]!.AsArray().Select(error => (error!["code"]!.GetValue<string>(), error["path"]!.GetValue<string>())));
        Assert.EndsWith(
            "It is written as {\"population\": \"the plural ID of a population\"}.", named["errors"]![0]!["message"]!.GetValue<string>());

        // What a request does not take: which fields are shown is not for it to say.
        const string shape = "The entities of a population are asked for with 'source'";
        Assert.StartsWith(shape, (await RefusedAsync(new { total = true }, HttpStatusCode.BadRequest))["detail"]!.GetValue<string>());
        Assert.StartsWith(
            shape,
            (await RefusedAsync(Asked("customers", asked => asked["fields"] = new JsonArray()), HttpStatusCode.BadRequest))["detail"]!.GetValue<string>());
        Assert.StartsWith(
            shape,
            (await RefusedAsync(Asked("customers", asked => asked["chosen"] = new JsonArray("spend-band")), HttpStatusCode.BadRequest))["detail"]!.GetValue<string>());
        Assert.Equal(
            "'limit' is a whole number.",
            (await RefusedAsync(Asked("customers", asked => asked["limit"] = "three"), HttpStatusCode.BadRequest))["detail"]!.GetValue<string>());

        // What is said of the members is said as a node of a query says it, and what is wrong with it is told where it
        // stands in the request.
        var unread = await RefusedAsync(
            Asked("customers", asked => asked["sorts"] = new JsonArray(new JsonObject { ["output"] = "spend", ["direction"] = "sideways" })),
            HttpStatusCode.BadRequest);
        Assert.Equal("What is asked of the members is not written as a query writes it.", unread["detail"]!.GetValue<string>());
        Assert.Equal("$.sorts[0].direction", Assert.Single(unread["errors"]!.AsArray())!["path"]!.GetValue<string>());
        var noSource = await RefusedAsync(new { source = new { entity = "customer" } }, HttpStatusCode.BadRequest);
        Assert.StartsWith("$.source", noSource["errors"]![0]!["path"]!.GetValue<string>());

        // What the model does not have: a field to order by, a field of a condition, and a segment to choose a value of.
        foreach (var asked in new[]
                 {
                     Asked("customers", asked => asked["sorts"] = new JsonArray(new JsonObject { ["output"] = "margin" })),
                     Asked("customers", asked => asked["filter"] = "greater-than(margin, 10)"),
                     Asked("customers", asked => asked["chosen"] = new JsonObject { ["region"] = "north" }),
                 })
        {
            var invalid = await RefusedAsync(asked, HttpStatusCode.BadRequest);
            Assert.Equal("InvalidQuery", invalid["code"]!.GetValue<string>());
            Assert.NotEmpty(invalid["errors"]!.AsArray());
        }

        // A value that is not of the kind its segment is tells no row apart.
        var notAKind = await RefusedAsync(
            Asked("customers", asked => asked["chosen"] = new JsonObject { ["spend-band"] = "second" }), HttpStatusCode.BadRequest);
        Assert.Equal("InvalidPath", notAKind["code"]!.GetValue<string>());

        // Nobody reads without signing in.
        using var nobody = own.Anonymous();
        Assert.Equal(HttpStatusCode.Unauthorized, (await nobody.PostAsJsonAsync(Path, Asked("customers"))).StatusCode);
    }
}
