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

    private static readonly object Customers = new
    {
        singularId = "customer",
        pluralId = "customers",
        entityAttributeFields = new object[] { new { id = "customer-number", kind = "integer" } },
        keyFields = new[] { "customer-number" },
    };

    private static readonly object SalesOrders = new
    {
        singularId = "sales-order",
        pluralId = "sales-orders",
        singularName = "Sales Order",
        entityAttributeFields = new object[]
        {
            new { id = "order-number", kind = "text" },
            new { id = "status", kind = "text" },
            new { id = "amount", kind = "number" },
        },
        entityRelationFields = new object[] { new { id = "customer", target = "customer" } },
        keyFields = new[] { "order-number" },
    };

    /// <summary>The sales orders, saying of all of them that they are told apart by status, counted, and added up.</summary>
    private static readonly object SalesOrdersWithAll = new
    {
        singularId = "sales-order",
        pluralId = "sales-orders",
        singularName = "Sales Order",
        entityAttributeFields = new object[]
        {
            new { id = "order-number", kind = "text" },
            new { id = "status", kind = "text" },
            new { id = "amount", kind = "number" },
        },
        entityRelationFields = new object[] { new { id = "customer", target = "customer" } },
        keyFields = new[] { "order-number" },
        populationSegmentFields = new object[] { new { id = "status", kind = "text", expression = new { piece = "field", path = new[] { "status" } } } },
        populationAttributeFields = new object[] { new { id = "count", kind = "integer" }, new { id = "total-amount", kind = "number", expression = "sum(amount)" } },
    };

    /// <summary>The customers, each with its orders, and with those of them a filter lets in when one is given.</summary>
    private static object CustomersWithOrders(string? openFilter = null) => new
    {
        singularId = "customer",
        pluralId = "customers",
        entityAttributeFields = new object[] { new { id = "customer-number", kind = "integer" } },
        entityPopulationFields = openFilter is null
            ? new object[] { new { id = "orders", target = "sales-orders", relation = "customer" } }
            : [new { id = "orders", target = "sales-orders", relation = "customer" }, new { id = "open-orders", target = "sales-orders", relation = "customer", filter = openFilter }],
        keyFields = new[] { "customer-number" },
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

    /// <summary>The IDs of fields.</summary>
    private static string[] Ids(JsonNode? list) => list!.AsArray().Select(each => each!["id"]!.GetValue<string>()).ToArray();

    /// <summary>The plural IDs of populations, which is what each is addressed by.</summary>
    private static string[] PluralIds(JsonNode? list) => list!.AsArray().Select(each => each!["pluralId"]!.GetValue<string>()).ToArray();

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

        var registered = await ReadAsync(await PutAsync(own, "/populations/customers", Customers, "First cut of sales."), HttpStatusCode.OK);
        await ReadAsync(await PutAsync(own, "/populations/sales-orders", SalesOrdersWithAll), HttpStatusCode.OK);
        await ReadAsync(await PutAsync(own, "/populations/customers", Customers), HttpStatusCode.OK);

        Assert.Equal((1, "Registered", "First cut of sales."), (
            registered["revision"]!.GetValue<int>(), registered["change"]!.GetValue<string>(), registered["comment"]!.GetValue<string>()));
        Assert.NotNull(registered["changedBy"]);
        var layer = await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK);
        Assert.Equal(["customers", "sales-orders"], PluralIds(layer["populations"]));
        Assert.Equal("integer", layer["populations"]![0]!["entityAttributeFields"]![0]!["kind"]!.GetValue<string>());
        Assert.Equal("field", layer["populations"]![1]!["populationSegmentFields"]![0]!["expression"]!["piece"]!.GetValue<string>());
        Assert.Empty(layer["populationMappings"]!.AsArray());

        // The layer is its populations and their mappings: there is no other kind of thing in it.
        Assert.Equal(["populations", "populationMappings"], layer.AsObject().Select(pair => pair.Key));

        var history = (await ReadAsync(await own.Client.GetAsync(Path + "/populations/customers/history"), HttpStatusCode.OK)).AsArray();
        Assert.Single(history);
        Assert.Equal(("customer", "customers"), (
            history[0]!["definition"]!["singularId"]!.GetValue<string>(), history[0]!["definition"]!["pluralId"]!.GetValue<string>()));
        await ReadAsync(await own.Client.GetAsync(Path + "/populations/products/history"), HttpStatusCode.NotFound);

        var functions = (await ReadAsync(await own.Client.GetAsync(Path + "/functions"), HttpStatusCode.OK)).AsArray();
        Assert.Contains(functions, function => function!["id"]!.GetValue<string>() == "sum" && function["isOfMany"]!.GetValue<bool>());
    }

    [Fact]
    public async Task APopulationGoesByTwoIdsWhichTravelAndComeBack()
    {
        await using var own = await StartApiOverSetUpDatabaseAsync();
        var people = new
        {
            singularId = "person",
            pluralId = "people",
            singularName = "Person",
            pluralName = "People",
            entityAttributeFields = new object[] { new { id = "id", kind = "integer" } },
            keyFields = new[] { "id" },
        };

        // The plural ID is the address. What is saved says both, as the definition gave them, and both names.
        var saved = await ReadAsync(await PutAsync(own, "/populations/people", people), HttpStatusCode.OK);

        Assert.Equal(
            ["singularId", "pluralId", "singularName", "pluralName", "keyFields"],
            saved["definition"]!.AsObject().Select(pair => pair.Key).Take(5));
        var kept = (await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK))["populations"]![0]!;
        Assert.Equal(("person", "people", "Person", "People"), (
            kept["singularId"]!.GetValue<string>(), kept["pluralId"]!.GetValue<string>(),
            kept["singularName"]!.GetValue<string>(), kept["pluralName"]!.GetValue<string>()));

        // A field that leads to one of them names them by the singular ID, and a field that leads to many by the plural ID.
        object Calls(string target) => new
        {
            singularId = "call",
            pluralId = "calls",
            entityAttributeFields = new object[] { new { id = "id", kind = "integer" } },
            entityRelationFields = new object[] { new { id = "person", target } },
            keyFields = new[] { "id" },
        };
        object PeopleWithCalls(string target) => new
        {
            singularId = "person",
            pluralId = "people",
            entityAttributeFields = new object[] { new { id = "id", kind = "integer" } },
            entityPopulationFields = new object[] { new { id = "calls", target, relation = "person" } },
            keyFields = new[] { "id" },
        };
        var byPlural = await ReadAsync(await PutAsync(own, "/populations/calls", Calls("people")), HttpStatusCode.BadRequest);
        Assert.Equal("Field 'person' of entity 'call' leads to entity 'people', which the model does not have.", byPlural["detail"]!.GetValue<string>());
        await ReadAsync(await PutAsync(own, "/populations/calls", Calls("person")), HttpStatusCode.OK);
        var bySingular = await ReadAsync(await PutAsync(own, "/populations/people", PeopleWithCalls("call")), HttpStatusCode.BadRequest);
        Assert.Equal("Field 'calls' of entity 'person' leads to population 'call', which the model does not have.", bySingular["detail"]!.GetValue<string>());
        await ReadAsync(await PutAsync(own, "/populations/people", PeopleWithCalls("calls")), HttpStatusCode.OK);

        // The two IDs of one population can be the same word.
        var series = new
        {
            singularId = "series",
            pluralId = "series",
            entityAttributeFields = new object[] { new { id = "id", kind = "integer" } },
            keyFields = new[] { "id" },
        };
        await ReadAsync(await PutAsync(own, "/populations/series", series), HttpStatusCode.OK);
        Assert.Equal(["calls", "people", "series"], PluralIds((await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK))["populations"]));
    }

    [Fact]
    public async Task APopulationIsAddressedByItsPluralIdAndByNothingElse()
    {
        await using var own = await StartApiOverSetUpDatabaseAsync();
        await ReadAsync(await PutAsync(own, "/populations/customers", Customers), HttpStatusCode.OK);

        // The singular ID is no address: a definition is of the population its plural ID names.
        var bySingular = await ReadAsync(await PutAsync(own, "/populations/customer", Customers), HttpStatusCode.BadRequest);
        Assert.Equal("The definition is of 'customers', and the address names 'customer'.", bySingular["detail"]!.GetValue<string>());
        await ReadAsync(await own.Client.GetAsync(Path + "/populations/customer/history"), HttpStatusCode.NotFound);
        var removal = await ReadAsync(await own.Client.DeleteAsync(Path + "/populations/customer"), HttpStatusCode.BadRequest);
        Assert.Equal("The semantic layer has no population 'customer'.", removal["detail"]!.GetValue<string>());

        // Where an entity was addressed before, there is nothing.
        Assert.Equal(HttpStatusCode.NotFound, (await PutAsync(own, "/entities/customers", Customers)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PutAsync(own, "/entities/customer", Customers)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await own.Client.GetAsync(Path + "/entities/customer/history")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await own.Client.GetAsync(Path + "/entities/customer/mapping/history")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await own.Client.DeleteAsync(Path + "/entities/customer")).StatusCode);

        // Nothing of it changed anything.
        var layer = await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK);
        Assert.Equal(["customers"], PluralIds(layer["populations"]));
        Assert.Single((await ReadAsync(await own.Client.GetAsync(Path + "/populations/customers/history"), HttpStatusCode.OK)).AsArray());
    }

    [Fact]
    public async Task AnIdStaysAsItWasGivenAndNamesOnePopulation()
    {
        await using var own = await StartApiOverSetUpDatabaseAsync();
        await ReadAsync(await PutAsync(own, "/populations/customers", Customers), HttpStatusCode.OK);
        object Named(string singularId, string pluralId) => new
        {
            singularId,
            pluralId,
            entityAttributeFields = new object[] { new { id = "customer-number", kind = "integer" } },
            keyFields = new[] { "customer-number" },
        };

        // A later definition cannot give the population another singular ID: fields that lead to one of them name it.
        var renamed = await ReadAsync(await PutAsync(own, "/populations/customers", Named("client", "customers")), HttpStatusCode.BadRequest);
        Assert.Equal(
            "One of population 'customers' goes by the ID 'customer', and the definition says 'client'. An ID stays as it was " +
            "given, since fields that lead to one of them name it.",
            renamed["detail"]!.GetValue<string>());

        // Another population cannot take either ID, as either of its own.
        const string onePopulation = " An ID names one population, whether it names all of its entities or one of them.";
        var sameSingular = await ReadAsync(await PutAsync(own, "/populations/clients", Named("customer", "clients")), HttpStatusCode.BadRequest);
        Assert.Equal(
            "'customer' is an ID of population 'customers' and of population 'clients'." + onePopulation, sameSingular["detail"]!.GetValue<string>());
        var singularAsPlural = await ReadAsync(await PutAsync(own, "/populations/customer", Named("client", "customer")), HttpStatusCode.BadRequest);
        Assert.Equal(
            "'customer' is an ID of population 'customers' and of population 'customer'." + onePopulation, singularAsPlural["detail"]!.GetValue<string>());
        var pluralAsSingular = await ReadAsync(await PutAsync(own, "/populations/buyers", Named("customers", "buyers")), HttpStatusCode.BadRequest);
        Assert.Equal(
            "'customers' is an ID of population 'customers' and of population 'buyers'." + onePopulation, pluralAsSingular["detail"]!.GetValue<string>());

        // What an ID looks like is the same rule for both.
        var noId = await ReadAsync(await PutAsync(own, "/populations/clients", Named("A Client", "clients")), HttpStatusCode.BadRequest);
        Assert.StartsWith("'A Client' cannot be the ID of an entity of population 'clients'.", noId["detail"]!.GetValue<string>());

        // Nothing was saved, and the population is as it was.
        var layer = await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK);
        var kept = Assert.Single(layer["populations"]!.AsArray());
        Assert.Equal(("customer", "customers"), (kept!["singularId"]!.GetValue<string>(), kept["pluralId"]!.GetValue<string>()));
        Assert.Single((await ReadAsync(await own.Client.GetAsync(Path + "/populations/customers/history"), HttpStatusCode.OK)).AsArray());
    }

    [Fact]
    public async Task AnExpressionIsTakenAsALineOfTextAndGivenAsOneWhenAsked()
    {
        await using var own = await StartApiOverSetUpDatabaseAsync();
        await ReadAsync(await PutAsync(own, "/populations/customers", Customers), HttpStatusCode.OK);
        await ReadAsync(await PutAsync(own, "/populations/sales-orders", SalesOrdersWithAll), HttpStatusCode.OK);

        // The open orders of a customer are its orders whose status is open: the filter of a field, typed as a line.
        var saved = await ReadAsync(await PutAsync(own, "/populations/customers", CustomersWithOrders("equals(status, \"open\")")), HttpStatusCode.OK);

        // What is saved, and given when nothing else is asked, is the tree.
        Assert.Equal("function", saved["definition"]!["entityPopulationFields"]![1]!["filter"]!["piece"]!.GetValue<string>());
        var asTree = (await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK))["populations"]!;
        Assert.Equal("equals", asTree[0]!["entityPopulationFields"]![1]!["filter"]!["function"]!.GetValue<string>());
        Assert.Null(asTree[0]!["entityPopulationFields"]![0]!["filter"]);
        Assert.Equal("sum", asTree[1]!["populationAttributeFields"]![1]!["expression"]!["function"]!.GetValue<string>());

        var asText = (await ReadAsync(await own.Client.GetAsync(Path + "?expressions=text"), HttpStatusCode.OK))["populations"]!;
        Assert.Equal("equals(status, \"open\")", asText[0]!["entityPopulationFields"]![1]!["filter"]!.GetValue<string>());
        Assert.Equal("sum(amount)", asText[1]!["populationAttributeFields"]![1]!["expression"]!.GetValue<string>());

        // Its history gives each revision the same two ways.
        var historyPath = Path + "/populations/customers/history";
        var revision = (await ReadAsync(await own.Client.GetAsync(historyPath), HttpStatusCode.OK))[0]!;
        Assert.Equal("function", revision["definition"]!["entityPopulationFields"]![1]!["filter"]!["piece"]!.GetValue<string>());
        var revisionAsText = (await ReadAsync(await own.Client.GetAsync(historyPath + "?expressions=text"), HttpStatusCode.OK))[0]!;
        Assert.Equal("equals(status, \"open\")", revisionAsText["definition"]!["entityPopulationFields"]![1]!["filter"]!.GetValue<string>());
        Assert.Equal(revision["revision"]!.GetValue<int>(), revisionAsText["revision"]!.GetValue<int>());
        await ReadAsync(await own.Client.GetAsync(historyPath + "?expressions=words"), HttpStatusCode.BadRequest);

        var noExpression = await ReadAsync(await PutAsync(own, "/populations/customers", CustomersWithOrders("status = open")), HttpStatusCode.BadRequest);
        Assert.Equal(
            "'status = open' is not an expression. The expression ends before that, and more follows. (At character 8.)",
            noExpression["detail"]!.GetValue<string>());
        var noField = await ReadAsync(await PutAsync(own, "/populations/customers", CustomersWithOrders("equals(state, \"open\")")), HttpStatusCode.BadRequest);
        Assert.Equal(
            "The expression of the filter of field 'open-orders' of entity 'customer' cannot be read. The path 'state' cannot be " +
            "followed: entity 'sales-order' has no field 'state'.",
            noField["detail"]!.GetValue<string>());
        var noSuchWay = await ReadAsync(await own.Client.GetAsync(Path + "?expressions=words"), HttpStatusCode.BadRequest);
        Assert.Equal("Expressions are given as 'tree' or as 'text', not as 'words'.", noSuchWay["detail"]!.GetValue<string>());
    }

    [Fact]
    public async Task WhatDoesNotHoldTogetherIsRefusedWithWhy()
    {
        await using var own = await StartApiOverSetUpDatabaseAsync();

        var noPopulation = await ReadAsync(await PutAsync(own, "/populations/customers", CustomersWithOrders()), HttpStatusCode.BadRequest);
        var otherId = await ReadAsync(await PutAsync(own, "/populations/clients", Customers), HttpStatusCode.BadRequest);
        var notOne = await ReadAsync(
            await PutAsync(own, "/populations/customers", new { singularId = "customer", pluralId = "customers", colour = "red" }), HttpStatusCode.BadRequest);
        var nothing = await ReadAsync(await own.Client.PutAsJsonAsync(Path + "/populations/customers", new { comment = "No definition." }), HttpStatusCode.BadRequest);

        Assert.Equal(
            "Field 'orders' of entity 'customer' leads to population 'sales-orders', which the model does not have.",
            noPopulation["detail"]!.GetValue<string>());
        Assert.Equal("The definition is of 'customers', and the address names 'clients'.", otherId["detail"]!.GetValue<string>());
        Assert.StartsWith("The text is not a population.", notOne["detail"]!.GetValue<string>());
        Assert.Equal("The request carries no definition.", nothing["detail"]!.GetValue<string>());

        // What a definition was written as while it was an entity is not what a population is written as.
        var asAnEntity = await ReadAsync(
            await PutAsync(own, "/populations/customers", new
            {
                id = "customer",
                attributeFields = new object[] { new { id = "customer-number", kind = "integer" } },
                keyFields = new[] { "customer-number" },
            }),
            HttpStatusCode.BadRequest);
        Assert.StartsWith("The text is not a population.", asAnEntity["detail"]!.GetValue<string>());
        var withoutPlural = await ReadAsync(
            await PutAsync(own, "/populations/customers", new
            {
                singularId = "customer",
                entityAttributeFields = new object[] { new { id = "customer-number", kind = "integer" } },
                keyFields = new[] { "customer-number" },
            }),
            HttpStatusCode.BadRequest);
        Assert.StartsWith("The text is not a population.", withoutPlural["detail"]!.GetValue<string>());
        Assert.Empty((await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK))["populations"]!.AsArray());
    }

    [Fact]
    public async Task AnObjectIsRemovedOnlyWhenNothingNamesItAndItsHistoryStays()
    {
        await using var own = await StartApiOverSetUpDatabaseAsync();
        await ReadAsync(await PutAsync(own, "/populations/customers", Customers), HttpStatusCode.OK);
        await ReadAsync(await PutAsync(own, "/populations/sales-orders", SalesOrders), HttpStatusCode.OK);

        var named = await ReadAsync(await own.Client.DeleteAsync(Path + "/populations/customers"), HttpStatusCode.BadRequest);
        var removed = await own.Client.DeleteAsync(Path + "/populations/sales-orders?comment=Not%20yet.");

        Assert.StartsWith("Population 'customers' cannot be removed while something names it.", named["detail"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        var history = (await ReadAsync(await own.Client.GetAsync(Path + "/populations/sales-orders/history"), HttpStatusCode.OK)).AsArray();
        Assert.Equal(["Removed", "Registered"], history.Select(entry => entry!["change"]!.GetValue<string>()));
        Assert.Equal("Not yet.", history[0]!["comment"]!.GetValue<string>());
        Assert.Null(history[0]!["definition"]);
        Assert.Equal(["customers"], PluralIds((await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK))["populations"]));
    }

    [Fact]
    public async Task APopulationKeepsTheOrderItsFieldsAreShownInAtEachOfItsTwoLevels()
    {
        await using var own = await StartApiOverSetUpDatabaseAsync();
        object Orders(string[]? order, string[]? orderOfAll = null) => new
        {
            singularId = "sales-order",
            pluralId = "sales-orders",
            entityAttributeFields = new object[] { new { id = "order-number", kind = "integer" }, new { id = "status", kind = "text" } },
            entityRelationFields = new object[] { new { id = "customer", target = "customer" } },
            keyFields = new[] { "order-number" },
            entityFieldOrder = order,
            populationSegmentFields = new object[] { new { id = "status", kind = "text", expression = "status" } },
            populationAttributeFields = new object[] { new { id = "order-count", kind = "integer", expression = "count()" } },
            populationFieldOrder = orderOfAll,
        };
        await ReadAsync(await PutAsync(own, "/populations/customers", Customers), HttpStatusCode.OK);

        // A relation can stand between two values, and a count before a segment.
        await ReadAsync(
            await PutAsync(own, "/populations/sales-orders", Orders(["order-number", "customer", "status"], ["order-count", "status"])),
            HttpStatusCode.OK);
        var kept = (await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK))["populations"]![1]!;
        Assert.Equal(["order-number", "customer", "status"], kept["entityFieldOrder"]!.AsArray().Select(id => id!.GetValue<string>()));
        Assert.Equal(["order-count", "status"], kept["populationFieldOrder"]!.AsArray().Select(id => id!.GetValue<string>()));
        Assert.Equal(["order-number", "status"], Ids(kept["entityAttributeFields"]));

        // It names fields there are at its level, each once.
        var noSuchField = await ReadAsync(await PutAsync(own, "/populations/sales-orders", Orders(["status", "amount"])), HttpStatusCode.BadRequest);
        Assert.Equal("The field order of entity 'sales-order' lists 'amount', which is no field of it.", noSuchField["detail"]!.GetValue<string>());
        var ofTheOtherLevel = await ReadAsync(
            await PutAsync(own, "/populations/sales-orders", Orders(null, ["order-count", "customer"])), HttpStatusCode.BadRequest);
        Assert.Equal(
            "The field order of population 'sales-orders' lists 'customer', which is no field of it.", ofTheOtherLevel["detail"]!.GetValue<string>());
        var twice = await ReadAsync(
            await PutAsync(own, "/populations/sales-orders", Orders(null, ["status", "status"])), HttpStatusCode.BadRequest);
        Assert.Equal(
            "The field order of population 'sales-orders' lists field 'status' more than once.",
            twice["detail"]!.GetValue<string>());

        // Left out, it is taken away, and the fields stand one type after the other again.
        await ReadAsync(await PutAsync(own, "/populations/sales-orders", Orders(null)), HttpStatusCode.OK);
        kept = (await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK))["populations"]![1]!;
        Assert.Null(kept["entityFieldOrder"]);
        Assert.Null(kept["populationFieldOrder"]);
    }

    [Fact]
    public async Task AFieldOfAnEntityCanBeWorkedOutByAFormulaAndOneCanStandForTheEntity()
    {
        await using var own = await StartApiOverSetUpDatabaseAsync();
        object Lines(string kindOfAmount, string representation = "number") => new
        {
            singularId = "line",
            pluralId = "lines",
            entityAttributeFields = new object[]
            {
                new { id = "number", kind = "integer" },
                new { id = "quantity", kind = "integer" },
                new { id = "unit-price", kind = "number" },
                new { id = "amount", kind = kindOfAmount, expression = "multiply(quantity, unit-price)" },
            },
            keyFields = new[] { "number" },
            representationField = representation,
        };

        await ReadAsync(await PutAsync(own, "/populations/lines", Lines("number")), HttpStatusCode.OK);

        // Kept as its tree, and given as the line it is written as when that is asked for.
        var asTree = (await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK))["populations"]![0]!;
        var asText = (await ReadAsync(await own.Client.GetAsync(Path + "?expressions=text"), HttpStatusCode.OK))["populations"]![0]!;
        Assert.Equal("multiply", asTree["entityAttributeFields"]![3]!["expression"]!["function"]!.GetValue<string>());
        Assert.Equal("multiply(quantity, unit-price)", asText["entityAttributeFields"]![3]!["expression"]!.GetValue<string>());
        Assert.Equal("number", asText["representationField"]!.GetValue<string>());
        Assert.Null(asText["entityAttributeFields"]![0]!["expression"]);

        // What a formula gives has to be what its field is, and what stands for the entity one of its values.
        var misfit = await ReadAsync(await PutAsync(own, "/populations/lines", Lines("integer")), HttpStatusCode.BadRequest);
        Assert.Equal(
            "Field 'amount' of entity 'line' is Integer for each one, and its expression gives Number for each member.",
            misfit["detail"]!.GetValue<string>());
        var noSuchField = await ReadAsync(await PutAsync(own, "/populations/lines", Lines("number", "title")), HttpStatusCode.BadRequest);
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
            await own.Client.PutAsJsonAsync(Path + "/populations/lines", new
            {
                definition = Lines("number"),
                mapping = new
                {
                    population = "lines",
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
        Assert.Equal(
            "The mapping of population 'lines' names field 'amount', which an expression works out. A field has one source: it is " +
            "worked out, or it is read from a dataset.",
            twice["detail"]!.GetValue<string>());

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
            singularId = "customer",
            pluralId = "customers",
            entityAttributeFields = new object[] { new { id = "customer-number", kind = "integer" }, new { id = more, kind = "text" } },
            keyFields = new[] { "customer-number" },
        };
        object Mapping(string field, string column, string population = "customers") => new
        {
            population,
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
            own.Client.PutAsJsonAsync(Path + "/populations/customers", new { definition, mapping, comment });
        async Task<(int Definition, int Mapping)> EntriesAsync() =>
        (
            (await ReadAsync(await own.Client.GetAsync(Path + "/populations/customers/history"), HttpStatusCode.OK)).AsArray().Count,
            (await ReadAsync(await own.Client.GetAsync(Path + "/populations/customers/mapping/history"), HttpStatusCode.OK)).AsArray().Count
        );

        // Defined and mapped in one request, and then one field and its column swapped for another, which
        // neither a definition nor a mapping saved first would be let through.
        await ReadAsync(await PutBothAsync(Definition("name"), Mapping("name", "name"), "The customers as kept."), HttpStatusCode.OK);
        await ReadAsync(await PutBothAsync(Definition("country"), Mapping("country", "country")), HttpStatusCode.OK);
        var layer = await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK);
        Assert.Equal("country", layer["populations"]![0]!["entityAttributeFields"]![1]!["id"]!.GetValue<string>());
        Assert.Equal("customers", layer["populationMappings"]![0]!["population"]!.GetValue<string>());
        Assert.Equal("country", layer["populationMappings"]![0]!["core"]!["fields"]![1]!["column"]!["name"]!.GetValue<string>());
        Assert.Equal((2, 2), await EntriesAsync());

        // What does not agree with the table is refused as a whole, and a mapping of something else too.
        var noColumn = await ReadAsync(await PutBothAsync(Definition("name"), Mapping("name", "full_name")), HttpStatusCode.BadRequest);
        Assert.Contains("reads field 'name' from column 'full_name'", noColumn["detail"]!.GetValue<string>());
        var bySingular = await ReadAsync(
            await PutBothAsync(Definition("country"), Mapping("country", "country", population: "customer")), HttpStatusCode.BadRequest);
        Assert.Equal(
            "The mapping is of population 'customer', and the definition is of population 'customers'.", bySingular["detail"]!.GetValue<string>());
        var withAMapping = await ReadAsync(
            await own.Client.PutAsJsonAsync(Path + "/populations/customers/mapping", new { definition = Mapping("country", "country"), mapping = new { } }),
            HttpStatusCode.BadRequest);
        Assert.Equal(
            "Only the definition of a population carries a mapping with it.", withAMapping["detail"]!.GetValue<string>());
        Assert.Equal((2, 2), await EntriesAsync());

        // A definition without a word of its mapping leaves it as it is, and one that says null takes it away.
        await ReadAsync(await PutAsync(own, "/populations/customers", Definition("country")), HttpStatusCode.OK);
        Assert.Single((await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK))["populationMappings"]!.AsArray());
        await ReadAsync(await PutBothAsync(Definition("country"), null, "Read from nowhere for now."), HttpStatusCode.OK);
        Assert.Empty((await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK))["populationMappings"]!.AsArray());
        var history = await ReadAsync(await own.Client.GetAsync(Path + "/populations/customers/mapping/history"), HttpStatusCode.OK);
        Assert.Equal(("Removed", "Read from nowhere for now."), (history[0]!["change"]!.GetValue<string>(), history[0]!["comment"]!.GetValue<string>()));

        // Removed with its mapping in one request, where it is refused alone while it has one.
        await ReadAsync(await PutBothAsync(Definition("country"), Mapping("country", "country")), HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.BadRequest, (await own.Client.DeleteAsync(Path + "/populations/customers")).StatusCode);
        var mappingWithMapping = await ReadAsync(
            await own.Client.DeleteAsync(Path + "/populations/customers/mapping?withMapping=true"), HttpStatusCode.BadRequest);
        Assert.Equal("Only a population is removed together with its mapping.", mappingWithMapping["detail"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.NoContent, (await own.Client.DeleteAsync(Path + "/populations/customers?withMapping=true&comment=Gone.")).StatusCode);
        layer = await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK);
        Assert.Empty(layer["populations"]!.AsArray());
        Assert.Empty(layer["populationMappings"]!.AsArray());
    }

    [Fact]
    public async Task AMappingNamesDataOfTheWarehouseAndNoTableAbcDwKeepsOfItself()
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
        await ReadAsync(await PutAsync(own, "/populations/customers", Customers), HttpStatusCode.OK);
        await ReadAsync(await PutAsync(own, "/populations/sales-orders", SalesOrders), HttpStatusCode.OK);
        object OfSalesOrders(string population) => new
        {
            population,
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
        };

        var ownTable = await ReadAsync(
            await PutAsync(own, "/populations/customers/mapping", new
            {
                population = "customers",
                core = new { dataset = new { schema = "access_registry", name = "user_account" }, fields = new object[] { new { field = "customer-number", column = new { name = "user_id" } } } },
            }),
            HttpStatusCode.BadRequest);

        // A mapping names its population by the plural ID, as its address does.
        var bySingular = await ReadAsync(await PutAsync(own, "/populations/sales-orders/mapping", OfSalesOrders("sales-order")), HttpStatusCode.BadRequest);
        await ReadAsync(await PutAsync(own, "/populations/sales-orders/mapping", OfSalesOrders("sales-orders")), HttpStatusCode.OK);

        Assert.Contains("which is in a schema AbcDw keeps for itself", ownTable["detail"]!.GetValue<string>());
        Assert.Equal("The definition is of 'sales-order', and the address names 'sales-orders'.", bySingular["detail"]!.GetValue<string>());
        var mapping = Assert.Single((await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK))["populationMappings"]!.AsArray());
        Assert.Equal(("sales-orders", "sales_orders"), (mapping!["population"]!.GetValue<string>(), mapping["core"]!["dataset"]!["name"]!.GetValue<string>()));
        Assert.Equal(["population", "core"], mapping.AsObject().Select(pair => pair.Key));
    }

    // What a population says of all its entities

    private static readonly object People = new
    {
        singularId = "person",
        pluralId = "people",
        entityAttributeFields = new object[] { new { id = "id", kind = "integer" }, new { id = "state", kind = "text" } },
        keyFields = new[] { "id" },
    };

    /// <summary>The calls with nothing said of all of them: what is known of each call alone.</summary>
    private static JsonObject Calls(string? singularName = null)
    {
        var calls = JsonNode.Parse(
            """
            {
              "singularId": "call",
              "pluralId": "calls",
              "entityAttributeFields": [{ "id": "id", "kind": "integer" }, { "id": "status", "kind": "text" }, { "id": "duration", "kind": "number" }],
              "entityRelationFields": [{ "id": "person", "target": "person" }],
              "keyFields": ["id"]
            }
            """)!.AsObject();
        if (singularName is not null)
        {
            calls["singularName"] = singularName;
        }

        return calls;
    }

    /// <summary>The calls with what is said of all calls, each expression as a line of text.</summary>
    private static JsonObject CallsWithAllCalls(string? singularName = null)
    {
        var calls = Calls(singularName);
        calls["pluralName"] = "All Calls";
        calls["populationSegmentFields"] = JsonNode.Parse("""[{ "id": "state", "kind": "text", "expression": "person.state" }]""");
        calls["populationAttributeFields"] = JsonNode.Parse(
            """
            [
              { "id": "total-calls", "kind": "integer", "expression": "count()" },
              { "id": "average-duration", "kind": "number", "expression": "average(duration)" }
            ]
            """);
        return calls;
    }

    [Fact]
    public async Task WhatAPopulationSaysOfAllItsEntitiesIsSavedWithItAndGivenWithItsExpressionsEitherWay()
    {
        await using var own = await StartApiOverSetUpDatabaseAsync();
        await ReadAsync(await PutAsync(own, "/populations/people", People), HttpStatusCode.OK);

        var saved = await ReadAsync(await PutAsync(own, "/populations/calls", CallsWithAllCalls(), "With what is said of all calls."), HttpStatusCode.OK);

        // What is saved, and given when nothing else is asked, is the tree.
        Assert.Equal("function", saved["definition"]!["populationAttributeFields"]![0]!["expression"]!["piece"]!.GetValue<string>());
        var layer = await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK);
        Assert.Equal(["calls", "people"], PluralIds(layer["populations"]));
        var asTree = layer["populations"]![0]!;
        Assert.Equal("All Calls", asTree["pluralName"]!.GetValue<string>());
        Assert.Equal(["person", "state"], asTree["populationSegmentFields"]![0]!["expression"]!["path"]!.AsArray().Select(step => step!.GetValue<string>()));
        Assert.Equal("count", asTree["populationAttributeFields"]![0]!["expression"]!["function"]!.GetValue<string>());

        // A population that says nothing of all its entities is given with the two lists empty, and no name it was not given.
        var plain = layer["populations"]![1]!;
        Assert.Empty(plain["populationSegmentFields"]!.AsArray());
        Assert.Empty(plain["populationAttributeFields"]!.AsArray());
        Assert.Equal(
            [
                "singularId", "pluralId", "keyFields", "entityAttributeFields", "entityRelationFields", "entityPopulationFields",
                "populationSegmentFields", "populationAttributeFields",
            ],
            plain.AsObject().Select(pair => pair.Key));

        var asText = (await ReadAsync(await own.Client.GetAsync(Path + "?expressions=text"), HttpStatusCode.OK))["populations"]![0]!;
        Assert.Equal("person.state", asText["populationSegmentFields"]![0]!["expression"]!.GetValue<string>());
        Assert.Equal("count()", asText["populationAttributeFields"]![0]!["expression"]!.GetValue<string>());
        Assert.Equal("average(duration)", asText["populationAttributeFields"]![1]!["expression"]!.GetValue<string>());

        // Its history gives each revision the same two ways.
        var historyPath = Path + "/populations/calls/history";
        var revision = (await ReadAsync(await own.Client.GetAsync(historyPath), HttpStatusCode.OK))[0]!;
        Assert.Equal("function", revision["definition"]!["populationAttributeFields"]![0]!["expression"]!["piece"]!.GetValue<string>());
        var revisionAsText = (await ReadAsync(await own.Client.GetAsync(historyPath + "?expressions=text"), HttpStatusCode.OK))[0]!;
        Assert.Equal("count()", revisionAsText["definition"]!["populationAttributeFields"]![0]!["expression"]!.GetValue<string>());
        Assert.Equal("With what is said of all calls.", revisionAsText["comment"]!.GetValue<string>());
        await ReadAsync(await own.Client.GetAsync(historyPath + "?expressions=words"), HttpStatusCode.BadRequest);

        // What does not hold is refused with why: a field that is said twice, and an expression of another kind.
        var twice = CallsWithAllCalls();
        twice["populationAttributeFields"]!.AsArray().Add(new JsonObject { ["id"] = "total-calls", ["kind"] = "integer" });
        Assert.StartsWith(
            "Population 'calls' has more than one field with the ID 'total-calls'.",
            (await ReadAsync(await PutAsync(own, "/populations/calls", twice), HttpStatusCode.BadRequest))["detail"]!.GetValue<string>());
        var wrongKind = CallsWithAllCalls();
        wrongKind["populationAttributeFields"]![0]!["kind"] = "text";
        Assert.Equal(
            "Field 'total-calls' of population 'calls' is Text for all the members together, and its " +
            "expression gives Integer for all the members together.",
            (await ReadAsync(await PutAsync(own, "/populations/calls", wrongKind), HttpStatusCode.BadRequest))["detail"]!.GetValue<string>());

        // A field of each entity and a field of all of them can share an ID: they are two levels.
        var shared = CallsWithAllCalls();
        shared["populationSegmentFields"]!.AsArray().Add(new JsonObject { ["id"] = "status", ["kind"] = "text", ["expression"] = "status" });
        await ReadAsync(await PutAsync(own, "/populations/calls", shared), HttpStatusCode.OK);
        Assert.Equal(2, (await ReadAsync(await own.Client.GetAsync(historyPath), HttpStatusCode.OK)).AsArray().Count);
    }

    [Fact]
    public async Task ADefinitionIsTheWholeOfAPopulationSoWhatItLeavesOutIsTakenAway()
    {
        await using var own = await StartApiOverSetUpDatabaseAsync();
        await ReadAsync(await PutAsync(own, "/populations/people", People), HttpStatusCode.OK);
        await ReadAsync(await PutAsync(own, "/populations/calls", CallsWithAllCalls()), HttpStatusCode.OK);

        // A definition that gives the calls a name and says nothing of all of them leaves nothing said of all of them.
        var renamed = await ReadAsync(await PutAsync(own, "/populations/calls", Calls("Call"), "Give it a name."), HttpStatusCode.OK);

        Assert.Equal((2, "Changed", "Give it a name."), (
            renamed["revision"]!.GetValue<int>(), renamed["change"]!.GetValue<string>(), renamed["comment"]!.GetValue<string>()));
        Assert.Equal("Call", renamed["definition"]!["singularName"]!.GetValue<string>());
        Assert.Null(renamed["definition"]!["pluralName"]);
        Assert.Empty(renamed["definition"]!["populationSegmentFields"]!.AsArray());
        Assert.Empty(renamed["definition"]!["populationAttributeFields"]!.AsArray());

        // The same again changes nothing, and is no entry.
        var again = await ReadAsync(await PutAsync(own, "/populations/calls", Calls("Call")), HttpStatusCode.OK);
        Assert.Equal(2, again["revision"]!.GetValue<int>());

        // What is said of all of them is no part to be left as it is, and has no name of its own to be said by.
        var underOneName = Calls("Call");
        underOneName["universalPopulation"] = new JsonObject();
        var refused = await ReadAsync(await PutAsync(own, "/populations/calls", underOneName), HttpStatusCode.BadRequest);
        Assert.StartsWith("The text is not a population.", refused["detail"]!.GetValue<string>());

        // Stated again, it is there again.
        var restored = await ReadAsync(await PutAsync(own, "/populations/calls", CallsWithAllCalls("Call"), "Counted again."), HttpStatusCode.OK);
        Assert.Equal((3, "Changed"), (restored["revision"]!.GetValue<int>(), restored["change"]!.GetValue<string>()));
        var layer = await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK);
        Assert.Equal("Call", layer["populations"]![0]!["singularName"]!.GetValue<string>());
        Assert.Equal("All Calls", layer["populations"]![0]!["pluralName"]!.GetValue<string>());
        Assert.Equal(["total-calls", "average-duration"], Ids(layer["populations"]![0]!["populationAttributeFields"]));

        // Its history has what it said after each change.
        var history = (await ReadAsync(await own.Client.GetAsync(Path + "/populations/calls/history"), HttpStatusCode.OK)).AsArray();
        Assert.Equal([3, 2, 1], history.Select(entry => entry!["revision"]!.GetValue<int>()));
        Assert.Equal([2, 0, 2], history.Select(entry => entry!["definition"]!["populationAttributeFields"]!.AsArray().Count));
    }
}
