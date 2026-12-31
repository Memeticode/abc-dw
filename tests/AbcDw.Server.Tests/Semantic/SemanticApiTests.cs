using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Npgsql;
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
        populationAttributeFields = new object[] { new { id = "count", kind = "integer" }, new { id = "total-amount", kind = "number", expression = "members().sum(amount)" } },
    };

    /// <summary>The customers, each with its orders, and with those of them an expression takes when one is given.</summary>
    /// <param name="openOrders">The expression of the field that leads to the open orders, or null for no such field.</param>
    private static object CustomersWithOrders(string? openOrders = null) => new
    {
        singularId = "customer",
        pluralId = "customers",
        entityAttributeFields = new object[] { new { id = "customer-number", kind = "integer" } },
        entityPopulationFields = openOrders is null
            ? new object[] { new { id = "orders", target = "sales-orders", relation = "customer" } }
            : [new { id = "orders", target = "sales-orders", relation = "customer" }, new { id = "open-orders", target = "sales-orders", expression = openOrders }],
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

        // What an expression can do with many entities is listed too, each with how it is written after the dot.
        var operations = (await ReadAsync(await own.Client.GetAsync(Path + "/operations"), HttpStatusCode.OK)).AsArray();
        Assert.Equal(
            ["where(condition)", "count()", "sum(number)", "average(number)", "minimum(value)", "maximum(value)"],
            operations.Select(operation => operation!["written"]!.GetValue<string>()));
        Assert.Equal(["where", "count", "sum", "average", "minimum", "maximum"], operations.Select(operation => operation!["id"]!.GetValue<string>()));
        Assert.All(operations, operation => Assert.False(string.IsNullOrWhiteSpace(operation!["does"]!.GetValue<string>())));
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

        // The open orders of a customer are those of its orders whose status is open: the expression of a field, typed as a line.
        const string open = "orders.where(equals(status, \"open\"))";
        var saved = await ReadAsync(await PutAsync(own, "/populations/customers", CustomersWithOrders(open)), HttpStatusCode.OK);

        // What is saved, and given when nothing else is asked, is the tree.
        Assert.Equal("operation", saved["definition"]!["entityPopulationFields"]![1]!["expression"]!["piece"]!.GetValue<string>());
        var asTree = (await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK))["populations"]!;
        Assert.Equal("where", asTree[0]!["entityPopulationFields"]![1]!["expression"]!["operation"]!.GetValue<string>());
        Assert.Null(asTree[0]!["entityPopulationFields"]![0]!["expression"]);
        Assert.Equal("sum", asTree[1]!["populationAttributeFields"]![1]!["expression"]!["operation"]!.GetValue<string>());
        Assert.Equal("members", asTree[1]!["populationAttributeFields"]![1]!["expression"]!["receiver"]!["piece"]!.GetValue<string>());

        var asText = (await ReadAsync(await own.Client.GetAsync(Path + "?expressions=text"), HttpStatusCode.OK))["populations"]!;
        Assert.Equal(open, asText[0]!["entityPopulationFields"]![1]!["expression"]!.GetValue<string>());
        Assert.Equal("members().sum(amount)", asText[1]!["populationAttributeFields"]![1]!["expression"]!.GetValue<string>());

        // Its history gives each revision the same two ways.
        var historyPath = Path + "/populations/customers/history";
        var revision = (await ReadAsync(await own.Client.GetAsync(historyPath), HttpStatusCode.OK))[0]!;
        Assert.Equal("operation", revision["definition"]!["entityPopulationFields"]![1]!["expression"]!["piece"]!.GetValue<string>());
        var revisionAsText = (await ReadAsync(await own.Client.GetAsync(historyPath + "?expressions=text"), HttpStatusCode.OK))[0]!;
        Assert.Equal(open, revisionAsText["definition"]!["entityPopulationFields"]![1]!["expression"]!.GetValue<string>());
        Assert.Equal(revision["revision"]!.GetValue<int>(), revisionAsText["revision"]!.GetValue<int>());
        await ReadAsync(await own.Client.GetAsync(historyPath + "?expressions=words"), HttpStatusCode.BadRequest);

        var noExpression = await ReadAsync(await PutAsync(own, "/populations/customers", CustomersWithOrders("status = open")), HttpStatusCode.BadRequest);
        Assert.Equal(
            "'status = open' is not an expression. The expression ends before that, and more follows. (At character 8.)",
            noExpression["detail"]!.GetValue<string>());
        var noField = await ReadAsync(
            await PutAsync(own, "/populations/customers", CustomersWithOrders("orders.where(equals(state, \"open\"))")), HttpStatusCode.BadRequest);
        Assert.Equal(
            "The expression of field 'open-orders' of entity 'customer' cannot be read. The path 'state' cannot be " +
            "followed: entity 'sales-order' has no field 'state'.",
            noField["detail"]!.GetValue<string>());
        var noSuchWay = await ReadAsync(await own.Client.GetAsync(Path + "?expressions=words"), HttpStatusCode.BadRequest);
        Assert.Equal("Expressions are given as 'tree' or as 'text', not as 'words'.", noSuchWay["detail"]!.GetValue<string>());
    }

    [Fact]
    public async Task SomeOfAPopulationAreSaidOnceAsASubsetAndAnExpressionThatIsRefusedSaysWhereAndWhatToWrite()
    {
        await using var own = await StartApiOverSetUpDatabaseAsync();
        await ReadAsync(await PutAsync(own, "/populations/customers", Customers), HttpStatusCode.OK);

        // The open orders are said once, by the members at hand and a condition, and counted by what stands after them.
        object Orders(string openCount) => new
        {
            singularId = "sales-order",
            pluralId = "sales-orders",
            entityAttributeFields = new object[]
            {
                new { id = "order-number", kind = "text" },
                new { id = "status", kind = "text" },
                new { id = "amount", kind = "number" },
                new { id = "is-open", kind = "boolean", expression = "equals(status, \"open\")" },
            },
            entityRelationFields = new object[] { new { id = "customer", target = "customer" } },
            keyFields = new[] { "order-number" },
            populationSubsetFields = new object[]
            {
                new { id = "open-orders", name = "Open Orders", target = "sales-orders", expression = "members().where(is-open)" },
            },
            populationAttributeFields = new object[]
            {
                new { id = "order-count", kind = "integer", expression = "members().count()" },
                new { id = "open-count", kind = "integer", expression = openCount },
                new { id = "open-amount", kind = "number", expression = "members().open-orders.sum(amount)" },
            },
            populationFieldOrder = new[] { "open-orders", "open-count", "order-count", "open-amount" },
        };
        var saved = await ReadAsync(await PutAsync(own, "/populations/sales-orders", Orders("members().open-orders.count()")), HttpStatusCode.OK);

        // What is saved is the tree, with the members at hand and what is done with them as pieces of their own.
        var subset = saved["definition"]!["populationSubsetFields"]![0]!;
        Assert.Equal(("open-orders", "Open Orders", "sales-orders"), (subset["id"]!.GetValue<string>(), subset["name"]!.GetValue<string>(), subset["target"]!.GetValue<string>()));
        Assert.Equal(("operation", "where"), (subset["expression"]!["piece"]!.GetValue<string>(), subset["expression"]!["operation"]!.GetValue<string>()));
        Assert.Equal("members", subset["expression"]!["receiver"]!["piece"]!.GetValue<string>());

        // It is given back either way, in the order it was said in, and a population that has no subset says nothing of any.
        var asText = (await ReadAsync(await own.Client.GetAsync(Path + "?expressions=text"), HttpStatusCode.OK))["populations"]!;
        Assert.Equal(["customers", "sales-orders"], PluralIds(asText));
        Assert.Null(asText[0]!["populationSubsetFields"]);
        Assert.Equal("members().where(is-open)", asText[1]!["populationSubsetFields"]![0]!["expression"]!.GetValue<string>());
        Assert.Equal(
            ["members().count()", "members().open-orders.count()", "members().open-orders.sum(amount)"],
            asText[1]!["populationAttributeFields"]!.AsArray().Select(each => each!["expression"]!.GetValue<string>()));
        Assert.Equal(
            ["open-orders", "open-count", "order-count", "open-amount"],
            asText[1]!["populationFieldOrder"]!.AsArray().Select(each => each!.GetValue<string>()));

        // A subset that is named with nothing before it is refused, with where it stands and what to write there.
        var bare = await ReadAsync(await PutAsync(own, "/populations/sales-orders", Orders("open-orders.count()")), HttpStatusCode.BadRequest);
        Assert.Equal(
            "The expression of field 'open-count' of population 'sales-orders' cannot be read. 'open-orders' is a subset of " +
            "population 'sales-orders': some of its members. Say which members it is taken of, as in members().open-orders. " +
            "(At character 1.)",
            bare["detail"]!.GetValue<string>());
        Assert.Equal(
            ("SubsetWithoutMembers", 0, 11, "members().open-orders", "field 'open-count' of population 'sales-orders'"),
            (bare["code"]!.GetValue<string>(), bare["position"]!.GetValue<int>(), bare["length"]!.GetValue<int>(),
                bare["suggestion"]!.GetValue<string>(), bare["reference"]!.GetValue<string>()));

        // So is a total that does not say whose members it is of, as one was written before the members at hand were
        // written out: nothing is read as it was then.
        var implied = await ReadAsync(await PutAsync(own, "/populations/sales-orders", Orders("count()")), HttpStatusCode.BadRequest);
        Assert.Equal(
            "The expression of field 'open-count' of population 'sales-orders' cannot be read. count() does not say which members " +
            "it is of. The members at hand are written out, as in members().count(). (At character 1.)",
            implied["detail"]!.GetValue<string>());
        Assert.Equal(
            ("ImplicitMembers", 0, 7, "members().count()"),
            (implied["code"]!.GetValue<string>(), implied["position"]!.GetValue<int>(), implied["length"]!.GetValue<int>(),
                implied["suggestion"]!.GetValue<string>()));

        // So is a line that is no expression, which has a place and nothing to write there.
        var cut = await ReadAsync(await PutAsync(own, "/populations/sales-orders", Orders("members().where(")), HttpStatusCode.BadRequest);
        Assert.Equal(
            "'members().where(' is not an expression. A field, a value or a function is missing at the end. (At character 17.)",
            cut["detail"]!.GetValue<string>());
        Assert.Equal(("NotAnExpression", 16), (cut["code"]!.GetValue<string>(), cut["position"]!.GetValue<int>()));
        Assert.Null(cut["suggestion"]);
        Assert.Null(cut["reference"]);

        // What was refused changed nothing.
        var history = await ReadAsync(await own.Client.GetAsync(Path + "/populations/sales-orders/history"), HttpStatusCode.OK);
        Assert.Single(history.AsArray());
    }

    [Fact]
    public async Task AFieldLeadsToManyByARelationFieldThatLeadsBackOrByAFormulaAndNeverBoth()
    {
        await using var own = await StartApiOverSetUpDatabaseAsync();
        await ReadAsync(await PutAsync(own, "/populations/customers", Customers), HttpStatusCode.OK);
        await ReadAsync(
            await PutAsync(own, "/populations/sales-orders", new
            {
                singularId = "sales-order",
                pluralId = "sales-orders",
                entityAttributeFields = new object[]
                {
                    new { id = "order-number", kind = "text" },
                    new { id = "status", kind = "text" },
                    new { id = "amount", kind = "number" },
                    new { id = "is-open", kind = "boolean", expression = "equals(status, \"open\")" },
                },
                entityRelationFields = new object[] { new { id = "customer", target = "customer" } },
                keyFields = new[] { "order-number" },
                populationSubsetFields = new object[] { new { id = "open-orders", target = "sales-orders", expression = "members().where(is-open)" } },
                populationAttributeFields = new object[] { new { id = "total-amount", kind = "number", expression = "members().sum(amount)" } },
            }),
            HttpStatusCode.OK);

        // The orders of a customer lead back by a relation field. The open ones are what the subset takes of those,
        // and the large ones what a condition does: each a field of its own, with a formula in place of a relation.
        object CustomersLedTo(params object[] more) => new
        {
            singularId = "customer",
            pluralId = "customers",
            entityAttributeFields = new object[]
            {
                new { id = "customer-number", kind = "integer" },
                new { id = "open-spend", kind = "number", expression = "open-orders.total-amount" },
            },
            entityPopulationFields = (object[])
            [
                new { id = "orders", target = "sales-orders", relation = "customer" },
                new { id = "open-orders", name = "Open Orders", target = "sales-orders", expression = "orders.open-orders" },
                new { id = "large-orders", target = "sales-orders", expression = "orders.where(greater-than(amount, 100))" },
                .. more,
            ],
            keyFields = new[] { "customer-number" },
        };
        var saved = await ReadAsync(await PutAsync(own, "/populations/customers", CustomersLedTo()), HttpStatusCode.OK);

        // What is saved names one source for each: the relation field, or the expression as its tree.
        var fields = saved["definition"]!["entityPopulationFields"]!;
        Assert.Equal("customer", fields[0]!["relation"]!.GetValue<string>());
        Assert.Null(fields[0]!["expression"]);
        Assert.Null(fields[1]!["relation"]);
        Assert.Equal(["orders", "open-orders"], fields[1]!["expression"]!["path"]!.AsArray().Select(step => step!.GetValue<string>()));
        Assert.Equal(("operation", "where"), (fields[2]!["expression"]!["piece"]!.GetValue<string>(), fields[2]!["expression"]!["operation"]!.GetValue<string>()));

        var asText = (await ReadAsync(await own.Client.GetAsync(Path + "?expressions=text"), HttpStatusCode.OK))["populations"]![0]!;
        Assert.Equal(
            [null, "orders.open-orders", "orders.where(greater-than(amount, 100))"],
            asText["entityPopulationFields"]!.AsArray().Select(each => each!["expression"]?.GetValue<string>()));
        Assert.Equal("open-orders.total-amount", asText["entityAttributeFields"]![1]!["expression"]!.GetValue<string>());

        // A field says one of the two, and what its formula gives is many entities of the population it names.
        async Task<JsonNode> RefusedAsync(object field) =>
            await ReadAsync(await PutAsync(own, "/populations/customers", CustomersLedTo(field)), HttpStatusCode.BadRequest);
        const string oneSource =
            " of entity 'customer' must say where the entities it leads to come from: either the relation field that leads " +
            "back to it or an expression, and not both.";
        Assert.Equal(
            "Field 'both'" + oneSource,
            (await RefusedAsync(new { id = "both", target = "sales-orders", relation = "customer", expression = "orders" }))["detail"]!.GetValue<string>());
        Assert.Equal(
            "Field 'neither'" + oneSource,
            (await RefusedAsync(new { id = "neither", target = "sales-orders" }))["detail"]!.GetValue<string>());

        // A filter beside the relation field is how some of them were said before a field could be a formula. It is
        // refused with what to write in its place, and is never read as a field that leads to all of them.
        Assert.Equal(
            "Field 'paid-orders' of population 'customers' has a filter, which a field that leads to many no longer takes: it says " +
            "which entities it leads to by an expression that takes some of what another field leads to. In place of its relation " +
            "and its filter, give it the expression orders.where(equals(status, \"paid\")): field 'orders' leads to all the " +
            "entities that lead back by 'customer'.",
            (await RefusedAsync(new { id = "paid-orders", target = "sales-orders", relation = "customer", filter = "equals(status, \"paid\")" }))
                ["detail"]!.GetValue<string>());
        Assert.Equal(
            "Field 'counted' of entity 'customer' leads to many entities of population 'sales-orders' for each one, and its " +
            "expression gives Integer for each member.",
            (await RefusedAsync(new { id = "counted", target = "sales-orders", expression = "orders.count()" }))["detail"]!.GetValue<string>());

        // What was refused changed nothing.
        Assert.Equal(2, (await ReadAsync(await own.Client.GetAsync(Path + "/populations/customers/history"), HttpStatusCode.OK)).AsArray().Count);
    }

    [Fact]
    public async Task ALayerAnEarlierVersionKeptWithAFilterOnAFieldIsNotReadAndItsHistoryShowsItAsItWasWritten()
    {
        var connection = await Api.CreateDatabaseAsync();
        var database = new NpgsqlConnectionStringBuilder(connection).Database!;
        await using var own = await Api.StartApiAsync(connection);
        await ReadAsync(await own.Client.PostAsync("/api/administration/database/setup", null), HttpStatusCode.OK);
        await ReadAsync(await PutAsync(own, "/populations/customers", Customers), HttpStatusCode.OK);
        await ReadAsync(await PutAsync(own, "/populations/sales-orders", SalesOrdersWithAll), HttpStatusCode.OK);
        await ReadAsync(await PutAsync(own, "/populations/customers", CustomersWithOrders()), HttpStatusCode.OK);

        // What an earlier version kept: the open orders of a customer as the other side of the relation field with a
        // filter, and the total of the orders as a sum that does not say whose members it is of.
        const string customersThen =
            """
            {"singularId":"customer","pluralId":"customers","keyFields":["customer-number"],"entityAttributeFields":[{"id":"customer-number","kind":"integer"}],"entityRelationFields":[],"entityPopulationFields":[{"id":"orders","target":"sales-orders","relation":"customer"},{"id":"open-orders","target":"sales-orders","relation":"customer","filter":{"piece":"function","function":"equals","arguments":[{"piece":"field","path":["status"]},{"piece":"value","kind":"text","text":"open"}]}}],"populationSegmentFields":[],"populationAttributeFields":[]}
            """;
        const string totalThen = """{"piece":"function","function":"sum","arguments":[{"piece":"field","path":["amount"]}]}""";
        async Task KeepAsync(string id, int revision, string document)
        {
            var text = document.Trim().Replace("'", "''");
            await Api.ExecuteAsync($"UPDATE semantic_registry.object SET document = '{text}' WHERE kind = 'population' AND id = '{id}'", database);
            await Api.ExecuteAsync(
                $"UPDATE semantic_registry.object_revision SET document = '{text}' WHERE kind = 'population' AND id = '{id}' AND revision = {revision}",
                database);
        }

        var orders = (await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK))["populations"]![1]!.DeepClone();
        orders["populationAttributeFields"]![1]!["expression"] = JsonNode.Parse(totalThen);
        await KeepAsync("sales-orders", 1, orders.ToJsonString());
        await KeepAsync("customers", 2, customersThen);

        // The layer is not read, and nothing of it is taken for something else: it is told why, with what the field
        // would be written as now, and where it says what to do with such a layer.
        const string told =
            "The semantic layer this database keeps holds a definition that is not written as one is now, so the layer is not " +
            "read. Field 'open-orders' of population 'customers' has a filter, which a field that leads to many no longer takes: it " +
            "says which entities it leads to by an expression that takes some of what another field leads to. In place of its " +
            "relation and its filter, give it the expression orders.where(equals(status, \"open\")): field 'orders' leads to all the " +
            "entities that lead back by 'customer'. An earlier version of AbcDw kept it that way. The README says, under 'An older " +
            "development database', how such a layer is cleared.";
        Assert.Equal(told, (await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.Conflict))["detail"]!.GetValue<string>());
        Assert.Equal(
            told,
            (await ReadAsync(await PutAsync(own, "/populations/customers", CustomersWithOrders("orders.where(equals(status, \"open\"))")), HttpStatusCode.Conflict))
                ["detail"]!.GetValue<string>());
        var listed = await own.Client.PostAsJsonAsync(Path + "/members/pages", new { source = new { population = "customers" } });
        Assert.Equal(told, (await ReadAsync(listed, HttpStatusCode.Conflict))["detail"]!.GetValue<string>());

        // Its history is shown as it was written, the filter and the sum as the lines they were, and as the trees that were kept.
        var historyPath = Path + "/populations/customers/history";
        var then = (await ReadAsync(await own.Client.GetAsync(historyPath + "?expressions=text"), HttpStatusCode.OK))[0]!["definition"]!;
        var open = then["entityPopulationFields"]![1]!;
        Assert.Equal(("open-orders", "customer", "equals(status, \"open\")"), (open["id"]!.GetValue<string>(), open["relation"]!.GetValue<string>(), open["filter"]!.GetValue<string>()));
        var asTree = (await ReadAsync(await own.Client.GetAsync(historyPath), HttpStatusCode.OK))[0]!["definition"]!;
        Assert.Equal("equals", asTree["entityPopulationFields"]![1]!["filter"]!["function"]!.GetValue<string>());
        var ordersThen = (await ReadAsync(await own.Client.GetAsync(Path + "/populations/sales-orders/history?expressions=text"), HttpStatusCode.OK))[0]!;
        Assert.Equal("sum(amount)", ordersThen["definition"]!["populationAttributeFields"]![1]!["expression"]!.GetValue<string>());

        // Cleared as the README says, the database keeps a layer with nothing in it, which is entered again.
        await Api.ExecuteAsync("DELETE FROM semantic_registry.object_revision; DELETE FROM semantic_registry.object;", database);
        Assert.Empty((await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK))["populations"]!.AsArray());
        await ReadAsync(await PutAsync(own, "/populations/customers", Customers), HttpStatusCode.OK);
        await ReadAsync(await PutAsync(own, "/populations/sales-orders", SalesOrdersWithAll), HttpStatusCode.OK);
        await ReadAsync(await PutAsync(own, "/populations/customers", CustomersWithOrders("orders.where(equals(status, \"open\"))")), HttpStatusCode.OK);
        Assert.Equal(2, (await ReadAsync(await own.Client.GetAsync(historyPath), HttpStatusCode.OK)).AsArray().Count);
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
            populationAttributeFields = new object[] { new { id = "order-count", kind = "integer", expression = "members().count()" } },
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
              { "id": "total-calls", "kind": "integer", "expression": "members().count()" },
              { "id": "average-duration", "kind": "number", "expression": "members().average(duration)" }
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
        Assert.Equal("operation", saved["definition"]!["populationAttributeFields"]![0]!["expression"]!["piece"]!.GetValue<string>());
        var layer = await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK);
        Assert.Equal(["calls", "people"], PluralIds(layer["populations"]));
        var asTree = layer["populations"]![0]!;
        Assert.Equal("All Calls", asTree["pluralName"]!.GetValue<string>());
        Assert.Equal(["person", "state"], asTree["populationSegmentFields"]![0]!["expression"]!["path"]!.AsArray().Select(step => step!.GetValue<string>()));
        Assert.Equal("count", asTree["populationAttributeFields"]![0]!["expression"]!["operation"]!.GetValue<string>());
        Assert.Equal("members", asTree["populationAttributeFields"]![0]!["expression"]!["receiver"]!["piece"]!.GetValue<string>());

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
        Assert.Equal("members().count()", asText["populationAttributeFields"]![0]!["expression"]!.GetValue<string>());
        Assert.Equal("members().average(duration)", asText["populationAttributeFields"]![1]!["expression"]!.GetValue<string>());

        // Its history gives each revision the same two ways.
        var historyPath = Path + "/populations/calls/history";
        var revision = (await ReadAsync(await own.Client.GetAsync(historyPath), HttpStatusCode.OK))[0]!;
        Assert.Equal("operation", revision["definition"]!["populationAttributeFields"]![0]!["expression"]!["piece"]!.GetValue<string>());
        var revisionAsText = (await ReadAsync(await own.Client.GetAsync(historyPath + "?expressions=text"), HttpStatusCode.OK))[0]!;
        Assert.Equal("members().count()", revisionAsText["definition"]!["populationAttributeFields"]![0]!["expression"]!.GetValue<string>());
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
