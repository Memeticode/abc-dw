using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// The semantic layer through the API: defining it, its history, mapping it to tables, and
/// asking of the data through it. Each test runs an API over a database of its own.
/// </summary>
public sealed class SemanticApiTests(ApiFixture api) : ApiTests(api)
{
    private const string Path = "/api/semantic";

    private static readonly object Customer = new
    {
        id = "customer",
        attributeFields = new object[] { new { id = "customer-number", kind = "integer" } },
        keyFields = new[] { "customer-number" },
    };

    private static readonly object SalesOrder = new
    {
        id = "sales-order",
        name = "Sales Order",
        attributeFields = new object[]
        {
            new { id = "order-number", kind = "text" },
            new { id = "status", kind = "text" },
            new { id = "amount", kind = "number" },
        },
        relationFields = new object[] { new { id = "customer", target = "customer" } },
        keyFields = new[] { "order-number" },
    };

    private static readonly object SalesOrders = new
    {
        id = "sales-orders",
        comprisedOf = "sales-order",
        segmentFields = new object[] { new { id = "status", kind = "text", expression = new { piece = "field", path = new[] { "status" } } } },
        attributeFields = new object[] { new { id = "count", kind = "integer" }, new { id = "total-amount", kind = "number" } },
    };

    /// <summary>An API over a database of its own that has been set up.</summary>
    private async Task<TestApi> StartApiOverSetUpDatabaseAsync()
    {
        var own = await Api.StartApiAsync(await Api.CreateDatabaseAsync());
        await ReadAsync(await own.Client.PostAsync("/api/administration/database/setup", null), HttpStatusCode.OK);
        return own;
    }

    private static Task<HttpResponseMessage> PutAsync(TestApi own, string path, object definition, string? comment = null) =>
        own.Client.PutAsJsonAsync(Path + path, new { definition, comment });

    private static string[] Ids(JsonNode? list) => list!.AsArray().Select(each => each!["id"]!.GetValue<string>()).ToArray();

    [Fact]
    public async Task ADatabaseThatWasNotSetUpSaysSo()
    {
        await using var own = await Api.StartApiAsync(await Api.CreateDatabaseAsync());

        var problem = await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.Conflict);

        Assert.Equal("database-not-set-up", problem["code"]!.GetValue<string>());
    }

    [Fact]
    public async Task WhatIsDefinedIsReadBackWithItsHistory()
    {
        await using var own = await StartApiOverSetUpDatabaseAsync();

        var registered = await ReadAsync(await PutAsync(own, "/entities/customer", Customer, "First cut of sales."), HttpStatusCode.OK);
        await ReadAsync(await PutAsync(own, "/entities/sales-order", SalesOrder), HttpStatusCode.OK);
        await ReadAsync(await PutAsync(own, "/populations/sales-orders", SalesOrders), HttpStatusCode.OK);
        await ReadAsync(await PutAsync(own, "/entities/customer", Customer), HttpStatusCode.OK);

        Assert.Equal((1, "Registered", "First cut of sales."), (
            registered["revision"]!.GetValue<int>(), registered["change"]!.GetValue<string>(), registered["comment"]!.GetValue<string>()));
        Assert.NotNull(registered["changedBy"]);
        var layer = await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK);
        Assert.Equal(["customer", "sales-order"], Ids(layer["entities"]));
        Assert.Equal(["sales-orders"], Ids(layer["populations"]));
        Assert.Equal("integer", layer["entities"]![0]!["attributeFields"]![0]!["kind"]!.GetValue<string>());
        Assert.Equal("field", layer["populations"]![0]!["segmentFields"]![0]!["expression"]!["piece"]!.GetValue<string>());
        Assert.Empty(layer["entityMappings"]!.AsArray());

        var history = (await ReadAsync(await own.Client.GetAsync(Path + "/entities/customer/history"), HttpStatusCode.OK)).AsArray();
        Assert.Single(history);
        Assert.Equal("customer", history[0]!["definition"]!["id"]!.GetValue<string>());
        await ReadAsync(await own.Client.GetAsync(Path + "/entities/product/history"), HttpStatusCode.NotFound);

        var functions = (await ReadAsync(await own.Client.GetAsync(Path + "/functions"), HttpStatusCode.OK)).AsArray();
        Assert.Contains(functions, function => function!["id"]!.GetValue<string>() == "sum" && function["isOfMany"]!.GetValue<bool>());
    }

    [Fact]
    public async Task AnExpressionIsTakenAsALineOfTextAndGivenAsOneWhenAsked()
    {
        await using var own = await StartApiOverSetUpDatabaseAsync();
        await ReadAsync(await PutAsync(own, "/entities/sales-order", new
        {
            id = "sales-order",
            attributeFields = new object[] { new { id = "order-number", kind = "text" }, new { id = "status", kind = "text" }, new { id = "amount", kind = "number" } },
            keyFields = new[] { "order-number" },
        }), HttpStatusCode.OK);

        var saved = await ReadAsync(await PutAsync(own, "/populations/open-sales-orders", new
        {
            id = "open-sales-orders",
            comprisedOf = "sales-order",
            condition = "equals(status, \"open\")",
            attributeFields = new object[] { new { id = "total-amount", kind = "number", expression = "sum(amount)" } },
        }), HttpStatusCode.OK);

        // What is saved, and given when nothing else is asked, is the tree.
        Assert.Equal("function", saved["definition"]!["condition"]!["piece"]!.GetValue<string>());
        var asTree = (await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK))["populations"]![0]!;
        Assert.Equal("equals", asTree["condition"]!["function"]!.GetValue<string>());

        var asText = (await ReadAsync(await own.Client.GetAsync(Path + "?expressions=text"), HttpStatusCode.OK))["populations"]![0]!;
        Assert.Equal("equals(status, \"open\")", asText["condition"]!.GetValue<string>());
        Assert.Equal("sum(amount)", asText["attributeFields"]![0]!["expression"]!.GetValue<string>());

        // Its history gives each revision the same two ways.
        var historyPath = Path + "/populations/open-sales-orders/history";
        var revision = (await ReadAsync(await own.Client.GetAsync(historyPath), HttpStatusCode.OK))[0]!;
        Assert.Equal("function", revision["definition"]!["condition"]!["piece"]!.GetValue<string>());
        var revisionAsText = (await ReadAsync(await own.Client.GetAsync(historyPath + "?expressions=text"), HttpStatusCode.OK))[0]!;
        Assert.Equal("equals(status, \"open\")", revisionAsText["definition"]!["condition"]!.GetValue<string>());
        Assert.Equal(revision["revision"]!.GetValue<int>(), revisionAsText["revision"]!.GetValue<int>());
        await ReadAsync(await own.Client.GetAsync(historyPath + "?expressions=words"), HttpStatusCode.BadRequest);

        var noExpression = await ReadAsync(
            await PutAsync(own, "/populations/open-sales-orders", new { id = "open-sales-orders", comprisedOf = "sales-order", condition = "status = open" }),
            HttpStatusCode.BadRequest);
        Assert.Equal(
            "'status = open' is not an expression. The expression ends before that, and more follows. (At character 8.)",
            noExpression["detail"]!.GetValue<string>());
        var noField = await ReadAsync(
            await PutAsync(own, "/populations/open-sales-orders", new { id = "open-sales-orders", comprisedOf = "sales-order", condition = "equals(state, \"open\")" }),
            HttpStatusCode.BadRequest);
        Assert.Contains("state", noField["detail"]!.GetValue<string>());
        var noSuchWay = await ReadAsync(await own.Client.GetAsync(Path + "?expressions=words"), HttpStatusCode.BadRequest);
        Assert.Equal("Expressions are given as 'tree' or as 'text', not as 'words'.", noSuchWay["detail"]!.GetValue<string>());
    }

    [Fact]
    public async Task WhatDoesNotHoldTogetherIsRefusedWithWhy()
    {
        await using var own = await StartApiOverSetUpDatabaseAsync();

        var noEntity = await ReadAsync(await PutAsync(own, "/populations/sales-orders", SalesOrders), HttpStatusCode.BadRequest);
        var otherId = await ReadAsync(await PutAsync(own, "/entities/client", Customer), HttpStatusCode.BadRequest);
        var notOne = await ReadAsync(await PutAsync(own, "/entities/customer", new { id = "customer", colour = "red" }), HttpStatusCode.BadRequest);
        var nothing = await ReadAsync(await own.Client.PutAsJsonAsync(Path + "/entities/customer", new { comment = "No definition." }), HttpStatusCode.BadRequest);

        Assert.Equal(
            "Population 'sales-orders' is comprised of entity 'sales-order', which the model does not have.",
            noEntity["detail"]!.GetValue<string>());
        Assert.Equal("The definition is of 'customer', and the address names 'client'.", otherId["detail"]!.GetValue<string>());
        Assert.StartsWith("The text is not an entity.", notOne["detail"]!.GetValue<string>());
        Assert.Equal("The request carries no definition.", nothing["detail"]!.GetValue<string>());
    }

    [Fact]
    public async Task AnObjectIsRemovedOnlyWhenNothingNamesItAndItsHistoryStays()
    {
        await using var own = await StartApiOverSetUpDatabaseAsync();
        await ReadAsync(await PutAsync(own, "/entities/customer", Customer), HttpStatusCode.OK);
        await ReadAsync(await PutAsync(own, "/entities/sales-order", SalesOrder), HttpStatusCode.OK);

        var named = await ReadAsync(await own.Client.DeleteAsync(Path + "/entities/customer"), HttpStatusCode.BadRequest);
        var removed = await own.Client.DeleteAsync(Path + "/entities/sales-order?comment=Not%20yet.");

        Assert.StartsWith("Entity 'customer' cannot be removed while something names it.", named["detail"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        var history = (await ReadAsync(await own.Client.GetAsync(Path + "/entities/sales-order/history"), HttpStatusCode.OK)).AsArray();
        Assert.Equal(["Removed", "Registered"], history.Select(entry => entry!["change"]!.GetValue<string>()));
        Assert.Equal("Not yet.", history[0]!["comment"]!.GetValue<string>());
        Assert.Null(history[0]!["definition"]);
        Assert.Equal(["customer"], Ids((await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK))["entities"]));
    }

    [Fact]
    public async Task AnEntityKeepsTheOrderItsFieldsAreShownInAcrossTheirTypes()
    {
        await using var own = await StartApiOverSetUpDatabaseAsync();
        object Order(string[]? order, string[]? orderOfAll = null) => new
        {
            id = "sales-order",
            attributeFields = new object[] { new { id = "order-number", kind = "integer" }, new { id = "status", kind = "text" } },
            relationFields = new object[] { new { id = "customer", target = "customer" } },
            keyFields = new[] { "order-number" },
            fieldOrder = order,
            universalPopulation = new
            {
                segmentFields = new object[] { new { id = "status", kind = "text", expression = "status" } },
                attributeFields = new object[] { new { id = "order-count", kind = "integer", expression = "count()" } },
                fieldOrder = orderOfAll,
            },
        };
        await ReadAsync(await PutAsync(own, "/entities/customer", Customer), HttpStatusCode.OK);

        // A relation can stand between two values, and a count before a segment.
        await ReadAsync(
            await PutAsync(own, "/entities/sales-order", Order(["order-number", "customer", "status"], ["order-count", "status"])),
            HttpStatusCode.OK);
        var kept = (await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK))["entities"]![1]!;
        Assert.Equal(["order-number", "customer", "status"], kept["fieldOrder"]!.AsArray().Select(id => id!.GetValue<string>()));
        Assert.Equal(["order-count", "status"], kept["universalPopulation"]!["fieldOrder"]!.AsArray().Select(id => id!.GetValue<string>()));
        Assert.Equal(["order-number", "status"], Ids(kept["attributeFields"]));

        // It names fields there are, each once.
        var noSuchField = await ReadAsync(await PutAsync(own, "/entities/sales-order", Order(["status", "amount"])), HttpStatusCode.BadRequest);
        Assert.Equal("The field order of entity 'sales-order' lists 'amount', which is no field of it.", noSuchField["detail"]!.GetValue<string>());
        var twice = await ReadAsync(
            await PutAsync(own, "/entities/sales-order", Order(null, ["status", "status"])), HttpStatusCode.BadRequest);
        Assert.Equal(
            "The field order of the universal population of entity 'sales-order' lists field 'status' more than once.",
            twice["detail"]!.GetValue<string>());

        // Left out, it is taken away, and the fields stand one type after the other again.
        await ReadAsync(await PutAsync(own, "/entities/sales-order", Order(null)), HttpStatusCode.OK);
        kept = (await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK))["entities"]![1]!;
        Assert.Null(kept["fieldOrder"]);
        Assert.Null(kept["universalPopulation"]!["fieldOrder"]);
    }

    [Fact]
    public async Task AFieldOfAnEntityCanBeWorkedOutByAFormulaAndOneCanStandForTheEntity()
    {
        await using var own = await StartApiOverSetUpDatabaseAsync();
        object Line(string kindOfAmount, string representation = "number") => new
        {
            id = "line",
            attributeFields = new object[]
            {
                new { id = "number", kind = "integer" },
                new { id = "quantity", kind = "integer" },
                new { id = "unit-price", kind = "number" },
                new { id = "amount", kind = kindOfAmount, expression = "multiply(quantity, unit-price)" },
            },
            keyFields = new[] { "number" },
            representationField = representation,
        };

        await ReadAsync(await PutAsync(own, "/entities/line", Line("number")), HttpStatusCode.OK);

        // Kept as its tree, and given as the line it is written as when that is asked for.
        var asTree = (await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK))["entities"]![0]!;
        var asText = (await ReadAsync(await own.Client.GetAsync(Path + "?expressions=text"), HttpStatusCode.OK))["entities"]![0]!;
        Assert.Equal("multiply", asTree["attributeFields"]![3]!["expression"]!["function"]!.GetValue<string>());
        Assert.Equal("multiply(quantity, unit-price)", asText["attributeFields"]![3]!["expression"]!.GetValue<string>());
        Assert.Equal("number", asText["representationField"]!.GetValue<string>());
        Assert.Null(asText["attributeFields"]![0]!["expression"]);

        // What a formula gives has to be what its field is, and what stands for the entity one of its values.
        var misfit = await ReadAsync(await PutAsync(own, "/entities/line", Line("integer")), HttpStatusCode.BadRequest);
        Assert.Equal(
            "Field 'amount' of entity 'line' is Integer for each one, and its expression gives Number for each member.",
            misfit["detail"]!.GetValue<string>());
        var noSuchField = await ReadAsync(await PutAsync(own, "/entities/line", Line("number", "title")), HttpStatusCode.BadRequest);
        Assert.Equal(
            "Entity 'line' has no field with the ID 'title' to use as its representation field.", noSuchField["detail"]!.GetValue<string>());

        // A field has one source: one that is worked out is not read from a dataset too.
        await own.Sql.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = new("warehouse", "lines"),
            Columns =
            [
                new SqlColumn { Name = new("line_number"), DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = new("amount"), DataKind = SqlDataKind.Decimal, Precision = 12, Scale = 2 },
            ],
            KeyColumns = [new("line_number")],
        }));
        var twice = await ReadAsync(
            await own.Client.PutAsJsonAsync(Path + "/entities/line", new
            {
                definition = Line("number"),
                mapping = new
                {
                    entity = "line",
                    core = new
                    {
                        dataset = new { schema = "warehouse", name = "lines" },
                        fields = new object[]
                        {
                            new { field = "number", column = new { name = "line_number" } },
                            new { field = "amount", column = new { name = "amount" } },
                        },
                    },
                },
            }),
            HttpStatusCode.BadRequest);
        Assert.Contains("names field 'amount', which an expression works out", twice["detail"]!.GetValue<string>());

        // The functions that work numbers out are among those an expression can apply.
        var functions = (await ReadAsync(await own.Client.GetAsync(Path + "/functions"), HttpStatusCode.OK)).AsArray();
        Assert.Contains(functions, function => function!["id"]!.GetValue<string>() == "divide" && !function["isOfMany"]!.GetValue<bool>());
    }

    [Fact]
    public async Task ADefinitionCanCarryItsMappingAndTheTwoAreThenOneChange()
    {
        await using var own = await StartApiOverSetUpDatabaseAsync();
        await own.Sql.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = new("warehouse", "customers"),
            Columns =
            [
                new SqlColumn { Name = new("customer_id"), DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = new("name"), DataKind = SqlDataKind.String, MaxLength = 80 },
                new SqlColumn { Name = new("country"), DataKind = SqlDataKind.String, MaxLength = 2 },
            ],
            KeyColumns = [new("customer_id")],
        }));
        object Definition(string more) => new
        {
            id = "customer",
            attributeFields = new object[] { new { id = "customer-number", kind = "integer" }, new { id = more, kind = "text" } },
            keyFields = new[] { "customer-number" },
        };
        object Mapping(string field, string column) => new
        {
            entity = "customer",
            core = new
            {
                dataset = new { schema = "warehouse", name = "customers" },
                fields = new object[]
                {
                    new { field = "customer-number", column = new { name = "customer_id" } },
                    new { field, column = new { name = column } },
                },
            },
        };
        Task<HttpResponseMessage> PutBothAsync(object definition, object? mapping, string? comment = null) =>
            own.Client.PutAsJsonAsync(Path + "/entities/customer", new { definition, mapping, comment });
        async Task<(int Definition, int Mapping)> EntriesAsync() =>
        (
            (await ReadAsync(await own.Client.GetAsync(Path + "/entities/customer/history"), HttpStatusCode.OK)).AsArray().Count,
            (await ReadAsync(await own.Client.GetAsync(Path + "/entities/customer/mapping/history"), HttpStatusCode.OK)).AsArray().Count
        );

        // Defined and mapped in one request, and then one field and its column swapped for another, which
        // neither a definition nor a mapping saved first would be let through.
        await ReadAsync(await PutBothAsync(Definition("name"), Mapping("name", "name"), "The customers as kept."), HttpStatusCode.OK);
        await ReadAsync(await PutBothAsync(Definition("country"), Mapping("country", "country")), HttpStatusCode.OK);
        var layer = await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK);
        Assert.Equal("country", layer["entities"]![0]!["attributeFields"]![1]!["id"]!.GetValue<string>());
        Assert.Equal("country", layer["entityMappings"]![0]!["core"]!["fields"]![1]!["column"]!["name"]!.GetValue<string>());
        Assert.Equal((2, 2), await EntriesAsync());

        // What does not agree with the table is refused as a whole, and a mapping of something else too.
        var noColumn = await ReadAsync(await PutBothAsync(Definition("name"), Mapping("name", "full_name")), HttpStatusCode.BadRequest);
        Assert.Contains("reads field 'name' from column 'full_name'", noColumn["detail"]!.GetValue<string>());
        var withAMapping = await ReadAsync(
            await own.Client.PutAsJsonAsync(Path + "/entities/customer/mapping", new { definition = Mapping("country", "country"), mapping = new { } }),
            HttpStatusCode.BadRequest);
        Assert.Equal(
            "Only the definition of an entity or of a population carries a mapping with it.", withAMapping["detail"]!.GetValue<string>());
        Assert.Equal((2, 2), await EntriesAsync());

        // A definition without a word of its mapping leaves it as it is, and one that says null takes it away.
        await ReadAsync(await PutAsync(own, "/entities/customer", Definition("country")), HttpStatusCode.OK);
        Assert.Single((await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK))["entityMappings"]!.AsArray());
        await ReadAsync(await PutBothAsync(Definition("country"), null, "Read from nowhere for now."), HttpStatusCode.OK);
        Assert.Empty((await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK))["entityMappings"]!.AsArray());
        var history = await ReadAsync(await own.Client.GetAsync(Path + "/entities/customer/mapping/history"), HttpStatusCode.OK);
        Assert.Equal(("Removed", "Read from nowhere for now."), (history[0]!["change"]!.GetValue<string>(), history[0]!["comment"]!.GetValue<string>()));

        // Removed with its mapping in one request, where it is refused alone while it has one.
        await ReadAsync(await PutBothAsync(Definition("country"), Mapping("country", "country")), HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.BadRequest, (await own.Client.DeleteAsync(Path + "/entities/customer")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await own.Client.DeleteAsync(Path + "/entities/customer?withMapping=true&comment=Gone.")).StatusCode);
        layer = await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK);
        Assert.Empty(layer["entities"]!.AsArray());
        Assert.Empty(layer["entityMappings"]!.AsArray());
    }

    [Fact]
    public async Task TheDataIsAskedThroughTheMappings()
    {
        await using var own = await StartApiOverSetUpDatabaseAsync();
        await own.Sql.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = new("warehouse", "sales_orders"),
            Columns =
            [
                new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.String, MaxLength = 20, IsNullable = false },
                new SqlColumn { Name = new("status"), DataKind = SqlDataKind.String, MaxLength = 20 },
                new SqlColumn { Name = new("amount"), DataKind = SqlDataKind.Decimal, Precision = 12, Scale = 2 },
                new SqlColumn { Name = new("customer_id"), DataKind = SqlDataKind.Int32 },
            ],
            KeyColumns = [new("order_id")],
        }));
        await own.Sql.ExecuteAsync(new InsertRowsCommand(
            new("warehouse", "sales_orders"),
            [new("order_id"), new("status"), new("amount"), new("customer_id")],
            [["A-1", "open", 100.00m, 17], ["A-2", "shipped", 50.50m, 17], ["B-3", "open", 250.00m, 18]]));
        await own.Sql.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = new("warehouse", "sales_orders_cube"),
            Columns =
            [
                new SqlColumn { Name = new("cell_id"), DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = new("status"), DataKind = SqlDataKind.String, MaxLength = 20 },
                new SqlColumn { Name = new("order_count"), DataKind = SqlDataKind.Int64 },
                new SqlColumn { Name = new("total_amount"), DataKind = SqlDataKind.Decimal, Precision = 12, Scale = 2 },
            ],
            KeyColumns = [new("cell_id")],
        }));
        await own.Sql.ExecuteAsync(new InsertRowsCommand(
            new("warehouse", "sales_orders_cube"),
            [new("cell_id"), new("status"), new("order_count"), new("total_amount")],
            [[1, null, 3L, 400.50m], [2, "open", 2L, 350.00m], [3, "shipped", 1L, 50.50m]]));
        await ReadAsync(await PutAsync(own, "/entities/customer", Customer), HttpStatusCode.OK);
        await ReadAsync(await PutAsync(own, "/entities/sales-order", SalesOrder), HttpStatusCode.OK);
        await ReadAsync(await PutAsync(own, "/populations/sales-orders", SalesOrders), HttpStatusCode.OK);

        var ownTable = await ReadAsync(
            await PutAsync(own, "/entities/customer/mapping", new
            {
                entity = "customer",
                core = new { dataset = new { schema = "access_registry", name = "user_account" }, fields = new object[] { new { field = "customer-number", column = new { name = "user_id" } } } },
            }),
            HttpStatusCode.BadRequest);
        await ReadAsync(
            await PutAsync(own, "/entities/sales-order/mapping", new
            {
                entity = "sales-order",
                core = new
                {
                    dataset = new { schema = "warehouse", name = "sales_orders" },
                    fields = new object[]
                    {
                        new { field = "order-number", column = new { name = "order_id" } },
                        new { field = "status", column = new { name = "status" } },
                        new { field = "amount", column = new { name = "amount" } },
                        new { field = "customer", column = new { name = "customer_id" } },
                    },
                },
            }),
            HttpStatusCode.OK);
        await ReadAsync(
            await PutAsync(own, "/populations/sales-orders/mapping", new
            {
                population = "sales-orders",
                dataset = new { schema = "warehouse", name = "sales_orders_cube" },
                segments = new object[] { new { field = "status", column = new { name = "status" } } },
                attributes = new object[]
                {
                    new { field = "count", column = new { name = "order_count" } },
                    new { field = "total-amount", column = new { name = "total_amount" } },
                },
            }),
            HttpStatusCode.OK);

        Assert.Contains("which is in a schema AbcDw keeps for itself", ownTable["detail"]!.GetValue<string>());

        var ofAll = await ReadAsync(await own.Client.GetAsync(Path + "/populations/sales-orders/values"), HttpStatusCode.OK);
        var ofOpen = await ReadAsync(
            await own.Client.GetAsync(Path + "/populations/sales-orders/values?attributes=total-amount&at=status:open"), HttpStatusCode.OK);
        Assert.Equal(("3", "400.5"), (ofAll["count"]!.ToString(), ofAll["total-amount"]!.ToString()));
        Assert.Equal("350", ofOpen["total-amount"]!.ToString());
        Assert.Null(ofOpen["count"]);
        var noRow = await ReadAsync(
            await own.Client.GetAsync(Path + "/populations/sales-orders/values?at=status:cancelled"), HttpStatusCode.BadRequest);
        Assert.Contains("holds no row for population 'sales-orders' at status 'cancelled'", noRow["detail"]!.GetValue<string>());
        var badPair = await ReadAsync(await own.Client.GetAsync(Path + "/populations/sales-orders/values?at=open"), HttpStatusCode.BadRequest);
        Assert.StartsWith("'open' is not a value of a segment to ask with.", badPair["detail"]!.GetValue<string>());

        var statuses = await ReadAsync(
            await own.Client.GetAsync(Path + "/populations/sales-orders/segments/status/values"), HttpStatusCode.OK);
        Assert.Equal(["open", "shipped"], statuses["values"]!.AsArray().Select(value => value!.GetValue<string>()));
        await ReadAsync(await own.Client.GetAsync(Path + "/populations/orders/values"), HttpStatusCode.NotFound);
    }

    // What an entity says of its universal population

    private static readonly object Person = new
    {
        id = "person",
        attributeFields = new object[] { new { id = "id", kind = "integer" }, new { id = "state", kind = "text" } },
        keyFields = new[] { "id" },
    };

    /// <summary>The call as a client writes it that does not know of universal populations: it says nothing of one.</summary>
    private static JsonObject Call(string? name = null)
    {
        var call = JsonNode.Parse(
            """
            {
              "id": "call",
              "attributeFields": [{ "id": "id", "kind": "integer" }, { "id": "status", "kind": "text" }, { "id": "duration", "kind": "number" }],
              "relationFields": [{ "id": "person", "target": "person" }],
              "keyFields": ["id"]
            }
            """)!.AsObject();
        if (name is not null)
        {
            call["name"] = name;
        }

        return call;
    }

    /// <summary>The call with what it says of all calls, each expression as a line of text.</summary>
    private static JsonObject CallWithAllCalls(string? name = null)
    {
        var call = Call(name);
        call["universalPopulation"] = JsonNode.Parse(
            """
            {
              "name": "All Calls",
              "segmentFields": [{ "id": "state", "kind": "text", "expression": "person.state" }],
              "attributeFields": [
                { "id": "total-calls", "kind": "integer", "expression": "count()" },
                { "id": "average-duration", "kind": "number", "expression": "average(duration)" }
              ]
            }
            """);
        return call;
    }

    private static readonly object HotLeads = new { id = "hot-leads", comprisedOf = "call", condition = "equals(status, \"hot\")" };

    [Fact]
    public async Task WhatAnEntitySaysOfAllItsThingsIsSavedWithItAndGivenWithItsExpressionsEitherWay()
    {
        await using var own = await StartApiOverSetUpDatabaseAsync();
        await ReadAsync(await PutAsync(own, "/entities/person", Person), HttpStatusCode.OK);

        var saved = await ReadAsync(await PutAsync(own, "/entities/call", CallWithAllCalls(), "With what is said of all calls."), HttpStatusCode.OK);
        await ReadAsync(await PutAsync(own, "/populations/hot-leads", HotLeads), HttpStatusCode.OK);

        // What is saved, and given when nothing else is asked, is the tree.
        Assert.Equal("function", saved["definition"]!["universalPopulation"]!["attributeFields"]![0]!["expression"]!["piece"]!.GetValue<string>());
        var layer = await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK);
        Assert.Equal(["call", "person"], Ids(layer["entities"]));
        var asTree = layer["entities"]![0]!["universalPopulation"]!;
        Assert.Equal("All Calls", asTree["name"]!.GetValue<string>());
        Assert.Equal(["person", "state"], asTree["segmentFields"]![0]!["expression"]!["path"]!.AsArray().Select(step => step!.GetValue<string>()));
        Assert.Equal("count", asTree["attributeFields"]![0]!["expression"]!["function"]!.GetValue<string>());

        // An entity that says nothing of all its things is given as it always was, with no word of it.
        Assert.Null(layer["entities"]![1]!["universalPopulation"]);
        Assert.Equal(["attributeFields", "id", "keyFields", "populationFields", "relationFields"], layer["entities"]![1]!.AsObject().Select(pair => pair.Key).Order());

        var asText = (await ReadAsync(await own.Client.GetAsync(Path + "?expressions=text"), HttpStatusCode.OK))["entities"]![0]!["universalPopulation"]!;
        Assert.Equal("person.state", asText["segmentFields"]![0]!["expression"]!.GetValue<string>());
        Assert.Equal("count()", asText["attributeFields"]![0]!["expression"]!.GetValue<string>());
        Assert.Equal("average(duration)", asText["attributeFields"]![1]!["expression"]!.GetValue<string>());

        // Its history gives each revision the same two ways.
        var historyPath = Path + "/entities/call/history";
        var revision = (await ReadAsync(await own.Client.GetAsync(historyPath), HttpStatusCode.OK))[0]!;
        Assert.Equal("function", revision["definition"]!["universalPopulation"]!["attributeFields"]![0]!["expression"]!["piece"]!.GetValue<string>());
        var revisionAsText = (await ReadAsync(await own.Client.GetAsync(historyPath + "?expressions=text"), HttpStatusCode.OK))[0]!;
        Assert.Equal("count()", revisionAsText["definition"]!["universalPopulation"]!["attributeFields"]![0]!["expression"]!.GetValue<string>());
        Assert.Equal("With what is said of all calls.", revisionAsText["comment"]!.GetValue<string>());
        await ReadAsync(await own.Client.GetAsync(historyPath + "?expressions=words"), HttpStatusCode.BadRequest);

        // What does not hold is refused with why: a field the hot leads have already, and an expression of another kind.
        var twice = await ReadAsync(
            await PutAsync(own, "/populations/hot-leads", new
            {
                id = "hot-leads", comprisedOf = "call", attributeFields = new object[] { new { id = "total-calls", kind = "integer" } },
            }),
            HttpStatusCode.BadRequest);
        Assert.StartsWith(
            "Field 'total-calls' of population 'hot-leads' has the ID of a field that the universal population of entity 'call' gives",
            twice["detail"]!.GetValue<string>());
        var wrongKind = CallWithAllCalls();
        wrongKind["universalPopulation"]!["attributeFields"]![0]!["kind"] = "text";
        Assert.Equal(
            "Field 'total-calls' of the universal population of entity 'call' is Text for all the members together, and its " +
            "expression gives Integer for all the members together.",
            (await ReadAsync(await PutAsync(own, "/entities/call", wrongKind), HttpStatusCode.BadRequest))["detail"]!.GetValue<string>());
        Assert.Single((await ReadAsync(await own.Client.GetAsync(historyPath), HttpStatusCode.OK)).AsArray());
    }

    [Fact]
    public async Task ADefinitionThatLeavesTheUniversalPopulationOutKeepsItAndOneThatSaysNothingOfItClearsIt()
    {
        await using var own = await StartApiOverSetUpDatabaseAsync();
        await ReadAsync(await PutAsync(own, "/entities/person", Person), HttpStatusCode.OK);
        await ReadAsync(await PutAsync(own, "/entities/call", CallWithAllCalls()), HttpStatusCode.OK);
        await ReadAsync(await PutAsync(own, "/populations/hot-leads", HotLeads), HttpStatusCode.OK);

        // A client that does not know of universal populations gives the call a name, and sends what it knows.
        var renamed = await ReadAsync(await PutAsync(own, "/entities/call", Call("Call"), "Give it a name."), HttpStatusCode.OK);

        Assert.Equal((2, "Changed", "Give it a name."), (
            renamed["revision"]!.GetValue<int>(), renamed["change"]!.GetValue<string>(), renamed["comment"]!.GetValue<string>()));
        Assert.Equal("Call", renamed["definition"]!["name"]!.GetValue<string>());
        Assert.Equal("All Calls", renamed["definition"]!["universalPopulation"]!["name"]!.GetValue<string>());
        Assert.Equal(2, renamed["definition"]!["universalPopulation"]!["attributeFields"]!.AsArray().Count);

        // The same again changes nothing, and is no entry.
        var again = await ReadAsync(await PutAsync(own, "/entities/call", Call("Call")), HttpStatusCode.OK);
        Assert.Equal(2, again["revision"]!.GetValue<int>());

        // Null could be meant either way, and is refused.
        var unsaid = Call("Call");
        unsaid["universalPopulation"] = null;
        var isNull = await ReadAsync(await PutAsync(own, "/entities/call", unsaid), HttpStatusCode.BadRequest);
        Assert.Equal(
            "The text is not an entity. It says universalPopulation is null. Leave it out, or write it as {} for a " +
            "universal population that says nothing.",
            isNull["detail"]!.GetValue<string>());

        // Saying that it says nothing clears it.
        var nothing = Call("Call");
        nothing["universalPopulation"] = new JsonObject();
        var cleared = await ReadAsync(await PutAsync(own, "/entities/call", nothing, "Not yet."), HttpStatusCode.OK);

        Assert.Equal((3, "Changed"), (cleared["revision"]!.GetValue<int>(), cleared["change"]!.GetValue<string>()));
        Assert.Null(cleared["definition"]!["universalPopulation"]);
        var layer = await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK);
        Assert.Null(layer["entities"]![0]!["universalPopulation"]);
        Assert.Equal("Call", layer["entities"]![0]!["name"]!.GetValue<string>());

        // Its history still has what it said before.
        var history = (await ReadAsync(await own.Client.GetAsync(Path + "/entities/call/history"), HttpStatusCode.OK)).AsArray();
        Assert.Equal([3, 2, 1], history.Select(entry => entry!["revision"]!.GetValue<int>()));
        Assert.Null(history[0]!["definition"]!["universalPopulation"]);
        Assert.NotNull(history[1]!["definition"]!["universalPopulation"]);
    }
}
