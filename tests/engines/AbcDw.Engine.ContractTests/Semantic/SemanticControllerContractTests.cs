using AbcDw.Core.Tests.Semantic;
using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// The semantic layer as its database keeps it: what is saved is read back, nothing is kept
/// that does not hold together, and every object has its history. Each test has a database
/// of its own.
/// </summary>
public abstract class SemanticControllerContractTests(SqlEngineFixture engine)
{
    private static readonly SqlContext ByAda = new() { User = "ada", Comment = "First cut of sales." };

    /// <summary>What says that a sales order is open: its status is open.</summary>
    private static FunctionExpression IsOpen => new()
    {
        Function = "equals",
        Arguments = [new FieldExpression { Path = ["status"] }, new ValueExpression { Kind = ValueKind.Text, Text = "open" }],
    };

    private static readonly Population Customer = new()
    {
        SingularId = "customer",
        PluralId = "customers",
        EntityAttributeFields = [new() { Id = "customer-number", Kind = ValueKind.Integer }],
        EntityPopulationFields =
        [
            new() { Id = "orders", Target = "sales-orders", Relation = "customer" },
            new() { Id = "open-orders", Target = "sales-orders", Expression = CallFixture.Where("orders", IsOpen) },
        ],
        KeyFields = ["customer-number"],
    };

    private static readonly Population CustomerAlone = new()
    {
        SingularId = "customer",
        PluralId = "customers",
        EntityAttributeFields = [new() { Id = "customer-number", Kind = ValueKind.Integer }],
        KeyFields = ["customer-number"],
    };

    private static readonly Population SalesOrder = new()
    {
        SingularId = "sales-order",
        PluralId = "sales-orders",
        SingularName = "Sales Order",
        EntityAttributeFields = [new() { Id = "order-number", Kind = ValueKind.Text }, new() { Id = "status", Kind = ValueKind.Text }],
        EntityRelationFields = [new() { Id = "customer", Target = "customer" }],
        KeyFields = ["order-number"],
    };

    /// <summary>The sales order, saying of all sales orders that they are told apart by status and counted.</summary>
    private static readonly Population SalesOrderWithAll = SalesOrder with
    {
        PopulationSegmentFields = [new() { Id = "status", Kind = ValueKind.Text, Expression = new FieldExpression { Path = ["status"] } }],
        PopulationAttributeFields = [new() { Id = "count", Kind = ValueKind.Integer }],
    };

    /// <summary>Runs a test over a database of its own, set up unless the test is of one that is not, and disposes it afterwards.</summary>
    private async Task WithDatabaseAsync(Func<ISqlDbController, SemanticController, Task> test, bool withTables = true)
    {
        var database = withTables ? await engine.CreateSetUpDatabaseAsync() : await engine.CreateEmptyDatabaseAsync();
        await using var disposal = database as IAsyncDisposable;
        await test(database, new SemanticController(database));
    }

    [Fact]
    public Task ADatabaseWithoutItsTablesSaysItIsNotSetUp() => WithDatabaseAsync(
        async (_, semantic) =>
        {
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => semantic.GetAsync());
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => semantic.SaveAsync(CustomerAlone));
        },
        withTables: false);

    [Fact]
    public Task WhatIsSavedIsReadBackAsItWasSaid() => WithDatabaseAsync(async (_, semantic) =>
    {
        Assert.Empty((await semantic.GetAsync()).Model.Populations);

        await semantic.SaveAsync(CustomerAlone, ByAda);
        await semantic.SaveAsync(SalesOrderWithAll, ByAda);
        await semantic.SaveAsync(Customer, ByAda);

        var layer = await semantic.GetAsync();
        layer.Check();
        Assert.Equal(["customers", "sales-orders"], layer.Model.Populations.Select(population => population.PluralId));
        Assert.Equal(SemanticDocument.Write(Customer), SemanticDocument.Write(layer.Model.FindByPlural("customers")!));
        Assert.Equal(SemanticDocument.Write(SalesOrderWithAll), SemanticDocument.Write(layer.Model.FindByPlural("sales-orders")!));
        var open = Assert.IsType<OperationExpression>(layer.Model.FindByPlural("customers")!.EntityPopulationFields[1].Expression);
        Assert.Equal("where", open.Operation);
        Assert.Equal("equals", Assert.IsType<FunctionExpression>(Assert.Single(open.Arguments)).Function);
        Assert.Empty(layer.PopulationMappings);
    });

    [Fact]
    public Task EveryObjectKeepsItsHistoryWithWhoWhenAndWhy() => WithDatabaseAsync(async (_, semantic) =>
    {
        var before = DateTimeOffset.UtcNow.AddSeconds(-5);
        await semantic.SaveAsync(CustomerAlone, ByAda);
        await semantic.SaveAsync(CustomerAlone, new SqlContext { User = "grace" });
        var named = CustomerAlone with { SingularName = "Customer" };
        await semantic.SaveAsync(named, new SqlContext { User = "grace", Comment = "Give it a name." });

        var history = await semantic.GetRevisionsAsync(SemanticObjectKind.Population, "customers");

        Assert.Equal([2, 1], history.Select(entry => entry.Revision));
        Assert.Equal([SemanticChange.Changed, SemanticChange.Registered], history.Select(entry => entry.Change));
        Assert.Equal(("grace", "Give it a name."), (history[0].ChangedBy, history[0].Comment));
        Assert.Equal(("ada", "First cut of sales."), (history[1].ChangedBy, history[1].Comment));
        Assert.Equal(SemanticDocument.Write(named), history[0].Document);
        Assert.Equal(SemanticDocument.Write(CustomerAlone), history[1].Document);
        Assert.InRange(history[1].ChangedAt, before, DateTimeOffset.UtcNow.AddSeconds(5));
        Assert.Empty(await semantic.GetRevisionsAsync(SemanticObjectKind.PopulationMapping, "customers"));
    });

    [Fact]
    public Task NothingIsKeptThatDoesNotHoldTogether() => WithDatabaseAsync(async (_, semantic) =>
    {
        var noPopulation = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveAsync(Customer));
        var brokenRule = await Assert.ThrowsAsync<ArgumentException>(
            () => semantic.SaveAsync(new Population { SingularId = "product", PluralId = "products", KeyFields = [] }));
        await semantic.SaveAsync(CustomerAlone);
        await semantic.SaveAsync(SalesOrder);
        await semantic.SaveAsync(Customer);
        var withoutStatus = new Population
        {
            SingularId = "sales-order",
            PluralId = "sales-orders",
            EntityAttributeFields = [new() { Id = "order-number", Kind = ValueKind.Text }],
            EntityRelationFields = SalesOrder.EntityRelationFields,
            KeyFields = ["order-number"],
        };
        var leavesAConditionHanging = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveAsync(withoutStatus));

        Assert.Equal("Field 'orders' of entity 'customer' leads to population 'sales-orders', which the model does not have.", noPopulation.Message);
        Assert.StartsWith("Entity 'product' needs at least one key field", brokenRule.Message);
        Assert.Equal(
            "The expression of field 'open-orders' of entity 'customer' cannot be read. The path 'status' cannot be " +
            "followed: entity 'sales-order' has no field 'status'.",
            leavesAConditionHanging.Message);
        Assert.Equal(2, (await semantic.GetAsync()).Model.FindByPlural("sales-orders")!.EntityAttributeFields.Count);
        Assert.Single(await semantic.GetRevisionsAsync(SemanticObjectKind.Population, "sales-orders"));
    });

    [Fact]
    public Task AnObjectIsRemovedOnlyWhenNothingNamesItAndItsHistoryStays() => WithDatabaseAsync(async (_, semantic) =>
    {
        await semantic.SaveAsync(CustomerAlone);
        await semantic.SaveAsync(SalesOrder);
        await semantic.SaveAsync(Customer);

        var named = await Assert.ThrowsAsync<ArgumentException>(() => semantic.RemoveAsync(SemanticObjectKind.Population, "sales-orders"));
        var missing = await Assert.ThrowsAsync<ArgumentException>(() => semantic.RemoveAsync(SemanticObjectKind.Population, "products"));

        // A population is removed by its plural ID: the ID of one of its entities names no object.
        var bySingular = await Assert.ThrowsAsync<ArgumentException>(() => semantic.RemoveAsync(SemanticObjectKind.Population, "sales-order"));
        await semantic.SaveAsync(CustomerAlone);
        await semantic.RemoveAsync(SemanticObjectKind.Population, "sales-orders", ByAda);
        var gone = await Assert.ThrowsAsync<ArgumentException>(() => semantic.RemoveAsync(SemanticObjectKind.Population, "sales-orders"));
        Assert.Null((await semantic.GetAsync()).Model.FindByPlural("sales-orders"));
        await semantic.SaveAsync(SalesOrder);

        Assert.Equal(
            "Population 'sales-orders' cannot be removed while something names it. Field 'orders' of entity 'customer' leads to " +
            "population 'sales-orders', which the model does not have.",
            named.Message);
        Assert.Equal("The semantic layer has no population 'products'.", missing.Message);
        Assert.Equal("The semantic layer has no population 'sales-order'.", bySingular.Message);
        Assert.Equal("The semantic layer has no population 'sales-orders'.", gone.Message);
        var history = await semantic.GetRevisionsAsync(SemanticObjectKind.Population, "sales-orders");
        Assert.Equal(
            [(3, SemanticChange.Registered), (2, SemanticChange.Removed), (1, SemanticChange.Registered)],
            history.Select(entry => (entry.Revision, entry.Change)));
        Assert.Null(history[1].Document);
        Assert.Equal(("ada", "First cut of sales."), (history[1].ChangedBy, history[1].Comment));
    });

    [Fact]
    public Task AMappingIsKeptWhenItAgreesWithItsTableAndHoldsItsPopulationInPlace() => WithDatabaseAsync(async (database, semantic) =>
    {
        var table = new SqlObjectName("warehouse", SqlEngineFixture.Unique("customers"));
        await database.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = table,
            Columns = [new SqlColumn { Name = new("customer_id"), DataKind = SqlDataKind.Int32, IsNullable = false }],
            KeyColumns = [new("customer_id")],
        }));
        await semantic.SaveAsync(CustomerAlone);
        var mapping = new PopulationMapping
        {
            Population = "customers", Core = new() { Dataset = table, Fields = [new("customer-number", new("customer_id"))] },
        };

        var noColumn = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveAsync(new PopulationMapping
        {
            Population = "customers", Core = new() { Dataset = table, Fields = [new("customer-number", new("number"))] },
        }));
        await semantic.SaveAsync(mapping, ByAda);
        var mapped = await Assert.ThrowsAsync<ArgumentException>(() => semantic.RemoveAsync(SemanticObjectKind.Population, "customers"));

        Assert.Contains("reads field 'customer-number' from column 'number', which dataset", noColumn.Message);
        Assert.StartsWith("The mapping of population 'customers' reads field 'customer-number'", noColumn.Message);
        Assert.StartsWith(
            "Population 'customers' cannot be removed while something names it. A mapping names population 'customers'", mapped.Message);
        var layer = await semantic.GetAsync();
        Assert.Equal(SemanticDocument.Write(mapping), SemanticDocument.Write(Assert.Single(layer.PopulationMappings)));
        Assert.Equal(
            [SemanticChange.Registered], (await semantic.GetRevisionsAsync(SemanticObjectKind.PopulationMapping, "customers")).Select(entry => entry.Change));

        await semantic.RemoveAsync(SemanticObjectKind.PopulationMapping, "customers");
        await semantic.RemoveAsync(SemanticObjectKind.Population, "customers");
        Assert.Empty((await semantic.GetAsync()).Model.Populations);
    });

    [Fact]
    public Task ADefinitionAndItsMappingAreSavedAndRemovedAsOneChange() => WithDatabaseAsync(async (database, semantic) =>
    {
        var table = new SqlObjectName("warehouse", SqlEngineFixture.Unique("orders"));
        await database.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = table,
            Columns =
            [
                new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.String, MaxLength = 20, IsNullable = false },
                new SqlColumn { Name = new("status"), DataKind = SqlDataKind.String, MaxLength = 20 },
                new SqlColumn { Name = new("ordered_on"), DataKind = SqlDataKind.Date },
            ],
            KeyColumns = [new("order_id")],
        }));
        Population Order(params EntityAttributeField[] more) => new()
        {
            SingularId = "order", PluralId = "orders", EntityAttributeFields = [new() { Id = "order-number", Kind = ValueKind.Text }, .. more], KeyFields = ["order-number"],
        };
        static FieldColumn At(string field, string column) => new(field, new(column));
        PopulationMapping Reading(params FieldColumn[] more) => new()
        {
            Population = "orders", Core = new() { Dataset = table, Fields = [At("order-number", "order_id"), .. more] },
        };
        var status = new EntityAttributeField { Id = "status", Kind = ValueKind.Text };
        var orderedOn = new EntityAttributeField { Id = "ordered-on", Kind = ValueKind.Date };
        async Task<int[]> EntriesAsync() =>
        [
            (await semantic.GetRevisionsAsync(SemanticObjectKind.Population, "orders")).Count,
            (await semantic.GetRevisionsAsync(SemanticObjectKind.PopulationMapping, "orders")).Count,
        ];

        // Defined and mapped at once, each with its own first entry, by the same person for the same reason.
        await semantic.SaveWithMappingAsync(Order(status), Reading(At("status", "status")), ByAda);
        Assert.Equal(new[] { 1, 1 }, await EntriesAsync());
        Assert.Equal("ada", (await semantic.GetRevisionsAsync(SemanticObjectKind.PopulationMapping, "orders"))[0].ChangedBy);

        // One field goes and another comes, each with its column: neither the definition nor the mapping could be saved first.
        var definitionFirst = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveAsync(Order(orderedOn)));
        var mappingFirst = await Assert.ThrowsAsync<ArgumentException>(
            () => semantic.SaveAsync(Reading(At("ordered-on", "ordered_on"))));
        await semantic.SaveWithMappingAsync(Order(orderedOn), Reading(At("ordered-on", "ordered_on")));
        Assert.Contains("names field 'status', which the entity does not have", definitionFirst.Message);
        Assert.Contains("names field 'ordered-on', which the entity does not have", mappingFirst.Message);
        Assert.Equal(new[] { 2, 2 }, await EntriesAsync());
        var layer = await semantic.GetAsync();
        Assert.Equal(["order-number", "ordered-on"], layer.Model.FindByPlural("orders")!.EntityAttributeFields.Select(field => field.Id));
        Assert.Equal(["order-number", "ordered-on"], Assert.Single(layer.PopulationMappings).Core.Fields.Select(field => field.Field));

        // What does not agree with the table is refused as a whole: the definition is not saved without its mapping.
        var wrongColumn = await Assert.ThrowsAsync<ArgumentException>(
            () => semantic.SaveWithMappingAsync(Order(orderedOn, status), Reading(At("ordered-on", "ordered_on"), At("status", "state"))));
        var ofAnother = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveWithMappingAsync(CustomerAlone, Reading()));
        Assert.Contains("reads field 'status' from column 'state', which dataset", wrongColumn.Message);
        Assert.Equal("The mapping is of population 'orders', and the definition is of population 'customers'.", ofAnother.Message);
        Assert.Equal(new[] { 2, 2 }, await EntriesAsync());
        Assert.Equal(2, (await semantic.GetAsync()).Model.FindByPlural("orders")!.EntityAttributeFields.Count);

        // Saying the same again is no entry for either, and a change to one alone is an entry for that one.
        await semantic.SaveWithMappingAsync(Order(orderedOn), Reading(At("ordered-on", "ordered_on")));
        Assert.Equal(new[] { 2, 2 }, await EntriesAsync());
        await semantic.SaveWithMappingAsync(Order(orderedOn, status), Reading(At("ordered-on", "ordered_on")));
        Assert.Equal(new[] { 3, 2 }, await EntriesAsync());

        // Read from nowhere: the mapping goes with an entry that says so, and the definition stays.
        await semantic.SaveWithMappingAsync(Order(orderedOn, status), null);
        Assert.Empty((await semantic.GetAsync()).PopulationMappings);
        Assert.Equal(SemanticChange.Removed, (await semantic.GetRevisionsAsync(SemanticObjectKind.PopulationMapping, "orders"))[0].Change);
        Assert.Equal(new[] { 3, 3 }, await EntriesAsync());
        await semantic.SaveWithMappingAsync(Order(orderedOn, status), null);
        Assert.Equal(new[] { 3, 3 }, await EntriesAsync());

        // Removed with its mapping at once, where removing it alone is refused while it has one.
        await semantic.SaveWithMappingAsync(Order(orderedOn, status), Reading());
        await Assert.ThrowsAsync<ArgumentException>(() => semantic.RemoveAsync(SemanticObjectKind.Population, "orders"));
        var notSuch = await Assert.ThrowsAsync<ArgumentException>(() => semantic.RemoveWithMappingAsync("products"));
        await semantic.RemoveWithMappingAsync("orders", ByAda);
        Assert.Equal("The semantic layer has no population 'products'.", notSuch.Message);
        layer = await semantic.GetAsync();
        Assert.Empty(layer.Model.Populations);
        Assert.Empty(layer.PopulationMappings);
        Assert.Equal(SemanticChange.Removed, (await semantic.GetRevisionsAsync(SemanticObjectKind.Population, "orders"))[0].Change);
        Assert.Equal(SemanticChange.Removed, (await semantic.GetRevisionsAsync(SemanticObjectKind.PopulationMapping, "orders"))[0].Change);

        // A population that something else names is not removed, and neither is its mapping.
        await semantic.SaveWithMappingAsync(Order(), Reading());
        await semantic.SaveAsync(new Population
        {
            SingularId = "shipment",
            PluralId = "shipments",
            EntityAttributeFields = [new() { Id = "number", Kind = ValueKind.Integer }],
            EntityRelationFields = [new() { Id = "order", Target = "order" }],
            KeyFields = ["number"],
        });
        var named = await Assert.ThrowsAsync<ArgumentException>(() => semantic.RemoveWithMappingAsync("orders"));
        Assert.Equal(
            "Population 'orders' cannot be removed while something names it. Field 'order' of entity 'shipment' leads to entity " +
            "'order', which the model does not have.",
            named.Message);
        Assert.Single((await semantic.GetAsync()).PopulationMappings);
    });

    // What a population says of all its entities together

    private static FunctionExpression Apply(string function, params Expression[] arguments) =>
        new() { Function = function, Arguments = arguments };

    private static readonly Population Person = new()
    {
        SingularId = "person",
        PluralId = "people",
        EntityAttributeFields = [new() { Id = "id", Kind = ValueKind.Integer }, new() { Id = "state", Kind = ValueKind.Text }],
        KeyFields = ["id"],
    };

    /// <summary>The calls, with nothing said of all of them: each call, its fields, and the person it leads to.</summary>
    private static readonly Population PlainCalls = new()
    {
        SingularId = "call",
        PluralId = "calls",
        EntityAttributeFields =
        [
            new() { Id = "id", Kind = ValueKind.Integer },
            new() { Id = "status", Kind = ValueKind.Text },
            new() { Id = "duration", Kind = ValueKind.Number },
        ],
        EntityRelationFields = [new() { Id = "person", Target = "person" }],
        KeyFields = ["id"],
    };

    /// <summary>The calls, with what is said of all calls: their state, how many there are, how long they are on average, and more attributes when given.</summary>
    private static Population Calls(params PopulationAttributeField[] more) => PlainCalls with
    {
        PluralName = "All Calls",
        PopulationSegmentFields = [new() { Id = "state", Kind = ValueKind.Text, Expression = new FieldExpression { Path = ["person", "state"] } }],
        PopulationAttributeFields =
        [
            new() { Id = "total-calls", Kind = ValueKind.Integer, Expression = CallFixture.Members("count") },
            new() { Id = "average-duration", Kind = ValueKind.Number, Expression = CallFixture.Members("average", new FieldExpression { Path = ["duration"] }) },
            .. more,
        ],
    };

    /// <summary>What says that a call is a hot lead: its status is hot.</summary>
    private static FunctionExpression IsHot =>
        Apply("equals", new FieldExpression { Path = ["status"] }, new ValueExpression { Kind = ValueKind.Text, Text = "hot" });

    /// <summary>The people, each with every call to them and the hot ones among those, and the fields given that are worked out for each person.</summary>
    private static Population PersonWithCalls(params EntityAttributeField[] worked) => Person with
    {
        EntityAttributeFields = [.. Person.EntityAttributeFields, .. worked],
        EntityPopulationFields =
        [
            new() { Id = "calls", Target = "calls", Relation = "person" },
            new() { Id = "hot-calls", Target = "calls", Expression = CallFixture.Where("calls", IsHot) },
        ],
    };

    /// <summary>The history of every object the layer keeps, as it stands: who is asked changes nothing of it.</summary>
    private static async Task<string[]> HistoryAsync(SemanticController semantic, params (SemanticObjectKind Kind, string Id)[] objects)
    {
        var entries = new List<string>();
        foreach (var (kind, id) in objects)
        {
            entries.AddRange((await semantic.GetRevisionsAsync(kind, id)).Select(entry =>
                $"{kind} {id} {entry.Revision} {entry.Change} {entry.ChangedAt:O} {entry.Document}"));
        }

        return [.. entries];
    }

    [Fact]
    public Task APopulationThatSaysNothingOfAllItsEntitiesIsReadWithNothingWritten() => WithDatabaseAsync(async (_, semantic) =>
    {
        await semantic.SaveAsync(Person, ByAda);
        await semantic.SaveAsync(PlainCalls, ByAda);
        (SemanticObjectKind, string)[] kept = [(SemanticObjectKind.Population, "people"), (SemanticObjectKind.Population, "calls")];
        var before = await HistoryAsync(semantic, kept);

        var layer = await semantic.GetAsync();
        layer.Check();

        // A population that says nothing of all its entities is one all the same: it is asked for by its plural ID,
        // goes by that where it has no name, and has no fields of all of them.
        var calls = layer.Model.ResolvePopulation(PopulationRef.Of("calls"));
        Assert.Empty(calls.PopulationSegmentFields);
        Assert.Empty(calls.PopulationAttributeFields);
        Assert.Equal(("call", "calls"), (calls.SingularLabel, calls.PluralLabel));

        // Reading wrote nothing.
        Assert.Equal(2, before.Length);
        Assert.Equal(before, await HistoryAsync(semantic, kept));

        // Saving what is kept again is no entry either.
        await semantic.SaveAsync(PlainCalls, new SqlContext { User = "grace" });
        Assert.Equal(before, await HistoryAsync(semantic, kept));
    });

    [Fact]
    public Task WhatAPopulationSaysOfAllItsEntitiesIsKeptWithItAndGainsItARevision() => WithDatabaseAsync(async (_, semantic) =>
    {
        await semantic.SaveAsync(Person);
        await semantic.SaveAsync(PlainCalls);

        await semantic.SaveAsync(Calls(), ByAda);

        var model = (await semantic.GetAsync()).Model;
        model.Check();
        var allCalls = model.ResolvePopulation(PopulationRef.Of("calls"));
        Assert.Equal("All Calls", allCalls.PluralLabel);
        Assert.Equal(["state"], allCalls.PopulationSegmentFields.Select(each => each.Id));
        Assert.Equal(["total-calls", "average-duration"], allCalls.PopulationAttributeFields.Select(each => each.Id));
        Assert.Equal(PopulationRef.Of("calls"), allCalls.Reference);

        // The population says more, which is there the next time the layer is read, for whichever calls are asked.
        var longest = new PopulationAttributeField
        {
            Id = "longest", Kind = ValueKind.Number, Expression = CallFixture.Members("maximum", new FieldExpression { Path = ["duration"] }),
        };
        await semantic.SaveAsync(Calls(longest), new SqlContext { User = "grace", Comment = "The longest call." });
        await semantic.SaveAsync(PersonWithCalls(new EntityAttributeField
        {
            Id = "longest-hot-call", Kind = ValueKind.Number, Expression = new FieldExpression { Path = ["hot-calls", "longest"] },
        }));

        var after = (await semantic.GetAsync()).Model;
        after.Check();
        Assert.Equal(
            ["total-calls", "average-duration", "longest"],
            after.ResolvePopulation(PopulationRef.Of("calls")).PopulationAttributeFields.Select(each => each.Id));
        Assert.Equal(
            [(3, SemanticChange.Changed), (2, SemanticChange.Changed), (1, SemanticChange.Registered)],
            (await semantic.GetRevisionsAsync(SemanticObjectKind.Population, "calls")).Select(entry => (entry.Revision, entry.Change)));
        Assert.Equal(2, (await semantic.GetRevisionsAsync(SemanticObjectKind.Population, "people")).Count);
    });

    [Fact]
    public Task SomeOfAPopulationAreKeptAsASubsetAndWhatIsSaidWithTheMembersAtHandIsReadBackAsItWasSaid() => WithDatabaseAsync(async (_, semantic) =>
    {
        static Expression Said(string text) => ExpressionText.Read(text);

        // The open orders are said once, and counted of the members at hand and of the orders of a customer.
        var orders = SalesOrder with
        {
            EntityAttributeFields = [.. SalesOrder.EntityAttributeFields, new() { Id = "is-open", Kind = ValueKind.Boolean, Expression = IsOpen }],
            PopulationSubsetFields = [new() { Id = "open-orders", Name = "Open Orders", Target = "sales-orders", Expression = Said("members().where(is-open)") }],
            PopulationAttributeFields =
            [
                new() { Id = "order-count", Kind = ValueKind.Integer, Expression = Said("members().count()") },
                new() { Id = "open-count", Kind = ValueKind.Integer, Expression = Said("members().open-orders.count()") },
                new() { Id = "open-rate", Kind = ValueKind.Number, Expression = Said("divide(open-count, order-count)") },
            ],
            PopulationFieldOrder = ["open-orders", "open-count", "order-count", "open-rate"],
        };
        var customers = CustomerAlone with
        {
            EntityAttributeFields =
            [
                .. CustomerAlone.EntityAttributeFields,
                new() { Id = "open-count", Kind = ValueKind.Integer, Expression = Said("orders.open-orders.count()") },
                new() { Id = "overdue", Kind = ValueKind.Integer, Expression = Said("orders.where(equals(status, \"overdue\")).count()") },
                new() { Id = "open-by-name", Kind = ValueKind.Integer, Expression = Said("open-orders.order-count") },
            ],

            // Every order of a customer by the relation field that leads back, and the open ones by an expression.
            EntityPopulationFields =
            [
                new() { Id = "orders", Target = "sales-orders", Relation = "customer" },
                new() { Id = "open-orders", Target = "sales-orders", Expression = Said("orders.open-orders") },
            ],
        };

        await semantic.SaveAsync(CustomerAlone, ByAda);
        await semantic.SaveAsync(orders, ByAda);
        await semantic.SaveAsync(customers, ByAda);

        // What is read back says the same, piece for piece, and holds.
        var layer = await semantic.GetAsync();
        layer.Check();
        var kept = layer.Model.FindByPlural("sales-orders")!;
        Assert.Equal(SemanticDocument.Write(orders), SemanticDocument.Write(kept));
        Assert.Equal(SemanticDocument.Write(customers), SemanticDocument.Write(layer.Model.FindByPlural("customers")!));
        var led = layer.Model.FindByPlural("customers")!.EntityPopulationFields;
        Assert.Equal([("orders", "customer", null), ("open-orders", null, "orders.open-orders")],
            led.Select(each => (each.Id, each.Relation, each.Expression is null ? null : ExpressionText.Write(each.Expression))));
        var subset = Assert.Single(kept.PopulationSubsetFields);
        Assert.Equal(("open-orders", "Open Orders", "sales-orders"), (subset.Id, subset.Label, subset.Target));
        Assert.Equal("members().where(is-open)", ExpressionText.Write(subset.Expression));
        Assert.Equal(
            ["members().count()", "members().open-orders.count()", "divide(open-count, order-count)"],
            kept.PopulationAttributeFields.Select(each => ExpressionText.Write(each.Expression!)));

        // Saved again as it is, nothing is recorded: where a piece stood in a line of text is no part of what is kept.
        await semantic.SaveAsync(orders, ByAda);
        await semantic.SaveAsync(kept, ByAda);
        Assert.Single(await semantic.GetRevisionsAsync(SemanticObjectKind.Population, "sales-orders"));

        // A change that the model refuses says where and what to write, and leaves what was kept.
        var bare = orders with
        {
            PopulationSubsetFields = [.. orders.PopulationSubsetFields, new() { Id = "open-again", Target = "sales-orders", Expression = Said("open-orders.where(is-open)") }],
        };
        var refusal = await Assert.ThrowsAsync<ExpressionException>(() => semantic.SaveAsync(bare, ByAda));
        Assert.Equal(
            (ExpressionDiagnosticCode.SubsetWithoutMembers, 0, 11, "members().open-orders", "field 'open-again' of population 'sales-orders'"),
            (refusal.Diagnostic.Code, refusal.Diagnostic.At, refusal.Diagnostic.Length, refusal.Diagnostic.Suggestion, refusal.Diagnostic.Reference));
        Assert.Single(await semantic.GetRevisionsAsync(SemanticObjectKind.Population, "sales-orders"));
    });

    [Fact]
    public Task NothingOfARefusedChangeIsKept() => WithDatabaseAsync(async (_, semantic) =>
    {
        await semantic.SaveAsync(Person);
        await semantic.SaveAsync(Calls());
        (SemanticObjectKind, string)[] kept = [(SemanticObjectKind.Population, "calls"), (SemanticObjectKind.Population, "people")];
        var before = await HistoryAsync(semantic, kept);

        // A field said twice of all calls.
        var twice = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveAsync(
            Calls(new PopulationAttributeField { Id = "total-calls", Kind = ValueKind.Integer })));

        // A field that is said to hold another kind of value than its expression gives.
        var wrongKind = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveAsync(
            Calls(new PopulationAttributeField { Id = "shortest", Kind = ValueKind.Text, Expression = CallFixture.Members("minimum", new FieldExpression { Path = ["duration"] }) })));

        // What a field takes some of the calls by is no condition on a call.
        var noCondition = await Assert.ThrowsAnyAsync<ArgumentException>(() => semantic.SaveAsync(Person with
        {
            EntityPopulationFields =
            [
                new() { Id = "calls", Target = "calls", Relation = "person" },
                new() { Id = "hot-calls", Target = "calls", Expression = CallFixture.Where("calls", new FieldExpression { Path = ["status"] }) },
            ],
        }));

        // A field that leads to many names what it leads to by the plural ID: the ID of one call is no population.
        var bySingular = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveAsync(Person with
        {
            EntityPopulationFields = [new() { Id = "calls", Target = "call", Relation = "person" }],
        }));

        // And a field that leads to one, by the singular ID: the ID of all people is no entity.
        var byPlural = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveAsync(Calls() with
        {
            EntityRelationFields = [new() { Id = "person", Target = "people" }],
        }));

        Assert.StartsWith("Population 'calls' has more than one field with the ID 'total-calls'.", twice.Message);
        Assert.Equal(
            "Field 'shortest' of population 'calls' is Text for all the members together, and its " +
            "expression gives Number for all the members together.",
            wrongKind.Message);
        Assert.Equal(
            "The expression of field 'hot-calls' of entity 'person' cannot be read. The operation 'where' takes a condition, which " +
            "is true or false for one of the entities, and was given Text. (At character 13.)",
            noCondition.Message);
        Assert.Equal("Field 'calls' of entity 'person' leads to population 'call', which the model does not have.", bySingular.Message);
        Assert.Equal("Field 'person' of entity 'call' leads to entity 'people', which the model does not have.", byPlural.Message);

        // Neither what is kept nor its history has anything of them.
        Assert.Equal(before, await HistoryAsync(semantic, kept));
        var model = (await semantic.GetAsync()).Model;
        model.Check();
        Assert.Equal(["total-calls", "average-duration"], model.FindByPlural("calls")!.PopulationAttributeFields.Select(field => field.Id));
        Assert.Empty(model.FindByPlural("people")!.EntityPopulationFields);
    });

    [Fact]
    public Task WhatWasKeptAsEntitiesIsPassedOver() => WithDatabaseAsync(async (database, semantic) =>
    {
        // A database that was set up while a definition was kept as an entity, under one ID, and whose rows were not
        // brought over, still holds rows of that kind and of the mappings they had.
        await semantic.SaveAsync(Person, ByAda);
        await semantic.SaveAsync(Calls(), ByAda);
        await database.ExecuteAsync(new InsertRowsCommand(
            new SqlObjectName("semantic_registry", "object"),
            [new("kind"), new("id"), new("revision"), new("document")],
            [
                ["entity", "lead", 1, """{ "id": "lead", "attributeFields": [{ "id": "id", "kind": "integer", "forms": [] }], "keyFields": ["id"] }"""],
                ["entity_mapping", "lead", 1, """{ "entity": "lead", "core": { "dataset": { "schema": "warehouse", "name": "leads" }, "fields": [] } }"""],
            ]));

        // The layer is its populations and their mappings, and holds together without the rest.
        var layer = await semantic.GetAsync();
        layer.Check();
        Assert.Equal(["calls", "people"], layer.Model.Populations.Select(population => population.PluralId));
        Assert.Empty(layer.PopulationMappings);

        // It is changed as ever: what is passed over is in the way of nothing, also not of a population that takes its ID.
        await semantic.SaveAsync(PersonWithCalls(), new SqlContext { User = "grace" });
        await semantic.SaveAsync(new Population
        {
            SingularId = "lead", PluralId = "leads", EntityAttributeFields = [new() { Id = "id", Kind = ValueKind.Integer }], KeyFields = ["id"],
        });
        await semantic.RemoveAsync(SemanticObjectKind.Population, "leads");
        Assert.Equal(["calls", "people"], (await semantic.GetAsync()).Model.Populations.Select(population => population.PluralId));
        Assert.Equal(2, (await semantic.GetRevisionsAsync(SemanticObjectKind.Population, "people")).Count);
    });

    [Fact]
    public Task ADefinitionIsTheWholeOfAPopulationAndWhatItLeavesOutIsTakenAway() => WithDatabaseAsync(async (_, semantic) =>
    {
        await semantic.SaveAsync(Person);
        await semantic.SaveAsync(Calls(), ByAda);

        // A definition that gives one call a name and says the rest again changes that alone.
        var named = Calls() with { SingularName = "Call" };
        await semantic.SaveAsync(named, new SqlContext { User = "grace", Comment = "Give it a name." });

        var renamed = (await semantic.GetAsync()).Model.FindByPlural("calls")!;
        Assert.Equal(("Call", "All Calls"), (renamed.SingularName, renamed.PluralName));
        Assert.Equal(SemanticDocument.Write(named), SemanticDocument.Write(renamed));
        var history = await semantic.GetRevisionsAsync(SemanticObjectKind.Population, "calls");
        Assert.Equal(2, history.Count);
        Assert.Equal(("grace", "Give it a name."), (history[0].ChangedBy, history[0].Comment));
        Assert.Contains("\"total-calls\"", history[0].Document);

        // The same again changes nothing, and is no entry.
        await semantic.SaveAsync(named);
        Assert.Equal(2, (await semantic.GetRevisionsAsync(SemanticObjectKind.Population, "calls")).Count);

        // What is said of all calls is what the definition says of them: said anew, it stands in the place of what was kept.
        await semantic.SaveAsync(PlainCalls with
        {
            SingularName = "Call", PluralName = "Every Call", PopulationAttributeFields = Calls().PopulationAttributeFields,
        });
        var restated = (await semantic.GetAsync()).Model.ResolvePopulation(PopulationRef.Of("calls"));
        Assert.Equal(("Every Call", 0, 2), (restated.PluralLabel, restated.PopulationSegmentFields.Count, restated.PopulationAttributeFields.Count));

        // A definition that leaves it out takes it away: nothing of a population is kept that its definition does not say.
        await semantic.SaveAsync(PlainCalls with { SingularName = "Call" }, new SqlContext { User = "grace", Comment = "Not yet." });
        var cleared = await semantic.GetAsync();
        cleared.Check();
        var calls = cleared.Model.FindByPlural("calls")!;
        Assert.Empty(calls.PopulationSegmentFields);
        Assert.Empty(calls.PopulationAttributeFields);
        Assert.Null(calls.PluralName);
        Assert.Equal(("Call", "calls"), (calls.SingularLabel, calls.PluralLabel));
        var latest = (await semantic.GetRevisionsAsync(SemanticObjectKind.Population, "calls"))[0];
        Assert.Equal((4, SemanticChange.Changed, "Not yet."), (latest.Revision, latest.Change, latest.Comment));
        Assert.DoesNotContain("total-calls", latest.Document);
        Assert.DoesNotContain("Every Call", latest.Document);
    });

    [Fact]
    public Task WhatSomethingElseReadsOfAllTheEntitiesOfAPopulationCannotBeTakenAway() => WithDatabaseAsync(async (_, semantic) =>
    {
        // How many hot calls there were to a person, counted by what all calls say of themselves.
        await semantic.SaveAsync(Person);
        await semantic.SaveAsync(Calls());
        await semantic.SaveAsync(PersonWithCalls(new EntityAttributeField
        {
            Id = "hot-count", Kind = ValueKind.Integer, Expression = new FieldExpression { Path = ["hot-calls", "total-calls"] },
        }));

        var named = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveAsync(PlainCalls));

        Assert.Equal(
            "The expression of field 'hot-count' of entity 'person' cannot be read. The path 'hot-calls.total-calls' " +
            "cannot be followed: population 'calls' has no field 'total-calls'.",
            named.Message);
        Assert.NotEmpty((await semantic.GetAsync()).Model.FindByPlural("calls")!.PopulationAttributeFields);
        Assert.Single(await semantic.GetRevisionsAsync(SemanticObjectKind.Population, "calls"));
    });

    // The two IDs of a population

    [Fact]
    public Task APopulationIsKeptUnderItsPluralIdAndReadBackWithBothItsIds() => WithDatabaseAsync(async (database, semantic) =>
    {
        await semantic.SaveAsync(CustomerAlone, ByAda);
        await semantic.SaveAsync(SalesOrder, ByAda);

        // Both IDs are read back as they were given. The plural one finds all of them, the singular one the population one of them is of.
        var model = (await semantic.GetAsync()).Model;
        var kept = model.FindByPlural("sales-orders")!;
        Assert.Equal(("sales-order", "sales-orders", "Sales Order"), (kept.SingularId, kept.PluralId, kept.SingularName));
        Assert.Same(kept, model.FindBySingular("sales-order"));
        Assert.Null(model.FindByPlural("sales-order"));
        Assert.Null(model.FindBySingular("sales-orders"));
        Assert.Same(kept, model.ResolvePopulation(PopulationRef.Of("sales-orders")));
        var bySingular = Assert.Throws<ArgumentException>(() => model.ResolvePopulation(PopulationRef.Of("sales-order")));
        Assert.Equal("A reference names population 'sales-order', which the model does not have.", bySingular.Message);

        // The text that is kept says both.
        var history = await semantic.GetRevisionsAsync(SemanticObjectKind.Population, "sales-orders");
        var document = Assert.Single(history).Document!;
        Assert.Contains("\"singularId\": \"sales-order\"", document);
        Assert.Contains("\"pluralId\": \"sales-orders\"", document);
        Assert.Equal(SemanticDocument.Write(SalesOrder), document);

        // The registry keeps it as a population under its plural ID, and nothing under the singular one.
        Assert.Empty(await semantic.GetRevisionsAsync(SemanticObjectKind.Population, "sales-order"));
        var objects = await database.QueryAsync(new GetRowsQuery(new SqlObjectName("semantic_registry", "object"), 10)
        {
            Columns = [new("kind"), new("id")],
            Sorts = [new SqlSort(new("id"))],
        });
        Assert.Equal(
            [("population", "customers"), ("population", "sales-orders")],
            objects.Rows.Select(row => ((string)row[0]!, (string)row[1]!)));

        // Its mapping is kept under the same ID, as a mapping.
        var table = new SqlObjectName("warehouse", SqlEngineFixture.Unique("customers"));
        await database.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = table,
            Columns = [new SqlColumn { Name = new("customer_id"), DataKind = SqlDataKind.Int32, IsNullable = false }],
            KeyColumns = [new("customer_id")],
        }));
        await semantic.SaveAsync(new PopulationMapping
        {
            Population = "customers", Core = new() { Dataset = table, Fields = [new("customer-number", new("customer_id"))] },
        });
        var revisions = await database.QueryAsync(new GetRowsQuery(new SqlObjectName("semantic_registry", "object_revision"), 10)
        {
            Columns = [new("kind"), new("id")],
            Sorts = [new SqlSort(new("kind")), new SqlSort(new("id"))],
        });
        Assert.Equal(
            [("population", "customers"), ("population", "sales-orders"), ("population_mapping", "customers")],
            revisions.Rows.Select(row => ((string)row[0]!, (string)row[1]!)));

        // A mapping that names the population by the ID of one of its entities names none.
        var ofOne = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveAsync(new PopulationMapping
        {
            Population = "customer", Core = new() { Dataset = table, Fields = [new("customer-number", new("customer_id"))] },
        }));
        Assert.Equal("A mapping names population 'customer', which the model does not have.", ofOne.Message);
    });

    [Fact]
    public Task TheSingularIdOfAPopulationStaysAsItWasGiven() => WithDatabaseAsync(async (_, semantic) =>
    {
        await semantic.SaveAsync(CustomerAlone, ByAda);
        await semantic.SaveAsync(SalesOrder, ByAda);
        (SemanticObjectKind, string)[] kept = [(SemanticObjectKind.Population, "customers"), (SemanticObjectKind.Population, "sales-orders")];
        var before = await HistoryAsync(semantic, kept);

        // A later definition of the same population, which its plural ID says it is, gives one of them another ID.
        var renamed = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveAsync(CustomerAlone with { SingularId = "client" }));
        var withItsMapping = await Assert.ThrowsAsync<ArgumentException>(
            () => semantic.SaveWithMappingAsync(CustomerAlone with { SingularId = "client" }, null));

        Assert.Equal(
            "One of population 'customers' goes by the ID 'customer', and the definition says 'client'. An ID stays as it was " +
            "given, since fields that lead to one of them name it.",
            renamed.Message);
        Assert.Equal(renamed.Message, withItsMapping.Message);
        Assert.Equal(before, await HistoryAsync(semantic, kept));
        var model = (await semantic.GetAsync()).Model;
        Assert.Equal("customer", model.FindByPlural("customers")!.SingularId);
        Assert.Null(model.FindBySingular("client"));

        // What they are called is no ID, and changes as ever.
        await semantic.SaveAsync(CustomerAlone with { SingularName = "Client", PluralName = "Clients" }, new SqlContext { User = "grace" });
        var called = (await semantic.GetAsync()).Model.FindBySingular("customer")!;
        Assert.Equal(("Client", "Clients", "customer", "customers"), (called.SingularLabel, called.PluralLabel, called.SingularId, called.PluralId));
        Assert.Equal(2, (await semantic.GetRevisionsAsync(SemanticObjectKind.Population, "customers")).Count);

        // Once the population is removed, its IDs are free to be given again, in another pairing too.
        await semantic.RemoveAsync(SemanticObjectKind.Population, "sales-orders");
        await semantic.RemoveAsync(SemanticObjectKind.Population, "customers");
        await semantic.SaveAsync(CustomerAlone with { SingularId = "client" });
        Assert.Equal("client", (await semantic.GetAsync()).Model.FindByPlural("customers")!.SingularId);
    });

    [Fact]
    public Task AnIdOfOnePopulationIsNoIdOfAnother() => WithDatabaseAsync(async (_, semantic) =>
    {
        await semantic.SaveAsync(CustomerAlone, ByAda);
        static Population Named(string singularId, string pluralId) => new()
        {
            SingularId = singularId,
            PluralId = pluralId,
            EntityAttributeFields = [new() { Id = "number", Kind = ValueKind.Integer }],
            KeyFields = ["number"],
        };

        // Another population whose entities go by the same ID, one whose entities go by the ID of all customers, and
        // one that is itself named as one customer is.
        var sameSingular = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveAsync(Named("customer", "clients")));
        var pluralAsSingular = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveAsync(Named("customers", "client-list")));
        var singularAsPlural = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveAsync(Named("client", "customer")));

        const string rule = " An ID names one population, whether it names all of its entities or one of them.";
        Assert.Equal("'customer' is an ID of population 'customers' and of population 'clients'." + rule, sameSingular.Message);
        Assert.Equal("'customers' is an ID of population 'customers' and of population 'client-list'." + rule, pluralAsSingular.Message);
        Assert.Equal("'customer' is an ID of population 'customers' and of population 'customer'." + rule, singularAsPlural.Message);

        // Nothing of the three is kept, and none of them has a history.
        Assert.Equal(["customers"], (await semantic.GetAsync()).Model.Populations.Select(population => population.PluralId));
        foreach (var id in new[] { "clients", "client-list", "customer" })
        {
            Assert.Empty(await semantic.GetRevisionsAsync(SemanticObjectKind.Population, id));
        }

        // The two IDs of one population can be the same word, as with a series, and IDs that are free are taken as ever.
        await semantic.SaveAsync(Named("series", "series"));
        await semantic.SaveAsync(Named("client", "clients"));
        var model = (await semantic.GetAsync()).Model;
        model.Check();
        Assert.Equal(["clients", "customers", "series"], model.Populations.Select(population => population.PluralId));
        Assert.Same(model.FindByPlural("series"), model.FindBySingular("series"));
    });

    // One change at a time

    [Fact]
    public Task OfTwoChangesMadeAtOnceThatCannotBothHoldOnlyOneIsKept() => WithDatabaseAsync(async (database, semantic) =>
    {
        await semantic.SaveAsync(Person);
        await semantic.SaveAsync(Calls());
        await semantic.SaveAsync(PersonWithCalls());

        // Each round, all calls come to say one thing more. Then a person comes to read it of the calls to them, while
        // the calls stop saying it. Each of the two holds alone, and the two together do not.
        for (var round = 1; round <= 6; round++)
        {
            var extra = new PopulationAttributeField { Id = $"extra-{round}", Kind = ValueKind.Integer, Expression = CallFixture.Members("count") };
            var kept = (await semantic.GetAsync()).Model;
            var without = kept.FindByPlural("calls")!;
            await semantic.SaveAsync(without with { PopulationAttributeFields = [.. without.PopulationAttributeFields, extra] });
            var person = kept.FindByPlural("people")!;
            var reading = person with
            {
                EntityAttributeFields =
                [
                    .. person.EntityAttributeFields,
                    new() { Id = $"count-{round}", Kind = ValueKind.Integer, Expression = new FieldExpression { Path = ["calls", extra.Id] } },
                ],
            };

            // Each from a controller of its own, as two hosts would.
            var changes = new[]
            {
                Task.Run(() => new SemanticController(database).SaveAsync(reading)),
                Task.Run(() => new SemanticController(database).SaveAsync(without)),
            };
            var refusals = new List<Exception>();
            foreach (var change in changes)
            {
                try
                {
                    await change;
                }
                catch (ArgumentException refusal)
                {
                    refusals.Add(refusal);
                }
            }

            var refused = Assert.Single(refusals);
            Assert.Equal(
                $"The expression of field 'count-{round}' of entity 'person' cannot be read. The path 'calls.extra-{round}' cannot be " +
                $"followed: population 'calls' has no field 'extra-{round}'.",
                refused.Message);
            var after = await semantic.GetAsync();
            after.Check();
            var isRead = after.Model.FindByPlural("people")!.EntityAttributeFields.Any(each => each.Id == $"count-{round}");
            var isSaid = after.Model.FindByPlural("calls")!.PopulationAttributeFields.Any(each => each.Id == extra.Id);
            Assert.True(isRead == isSaid, "Exactly one of the two changes is kept.");
        }

        // Each object has one entry for each change of it that was kept, and none for one that was refused.
        var model = (await semantic.GetAsync()).Model;
        var read = model.FindByPlural("people")!.EntityAttributeFields.Count(each => each.Id.StartsWith("count-", StringComparison.Ordinal));
        var stillSaid = model.FindByPlural("calls")!.PopulationAttributeFields.Count(each => each.Id.StartsWith("extra-", StringComparison.Ordinal));
        Assert.Equal(read, stillSaid);
        Assert.Equal(2 + read, (await semantic.GetRevisionsAsync(SemanticObjectKind.Population, "people")).Count);
        Assert.Equal(1 + 6 + (6 - read), (await semantic.GetRevisionsAsync(SemanticObjectKind.Population, "calls")).Count);
    });

    [Fact]
    public Task AChangeWaitsForAnotherThatIsUnderWayAndGivesUpWhenItDoesNotEnd() => WithDatabaseAsync(async (database, semantic) =>
    {
        await semantic.SaveAsync(Person);

        // Another change holds the lock for a moment: this one waits for it, and is then made.
        var held = await database.TryLockAsync(SemanticController.Lock);
        Assert.NotNull(held);
        var waiting = semantic.SaveAsync(PlainCalls);
        await Task.Delay(TimeSpan.FromMilliseconds(400));
        Assert.False(waiting.IsCompleted);
        await held.DisposeAsync();
        await waiting;
        Assert.NotNull((await semantic.GetAsync()).Model.FindByPlural("calls"));

        // Another change holds it for longer than a change waits: this one says so, and nothing of it is kept.
        await using (var stuck = await database.TryLockAsync(SemanticController.Lock))
        {
            Assert.NotNull(stuck);
            var busy = await Assert.ThrowsAsync<InvalidOperationException>(() => semantic.SaveAsync(CustomerAlone));
            var busyToo = await Assert.ThrowsAsync<InvalidOperationException>(() => semantic.RemoveAsync(SemanticObjectKind.Population, "calls"));

            Assert.Equal(
                "The semantic layer is being changed by someone else at this moment. Nothing was changed: try again.", busy.Message);
            Assert.Equal(busy.Message, busyToo.Message);

            // Reading waits for nobody.
            Assert.Null((await semantic.GetAsync()).Model.FindByPlural("customers"));
        }

        await semantic.SaveAsync(CustomerAlone);
        Assert.NotNull((await semantic.GetAsync()).Model.FindByPlural("customers"));
    });
}
