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

    private static readonly Entity Customer = new()
    {
        Id = "customer",
        AttributeFields = [new() { Id = "customer-number", Kind = ValueKind.Integer }],
        PopulationFields =
        [
            new() { Id = "orders", Target = "sales-order", Relation = "customer" },
            new() { Id = "open-orders", Target = "sales-order", Relation = "customer", Filter = IsOpen },
        ],
        KeyFields = ["customer-number"],
    };

    private static readonly Entity CustomerAlone = new()
    {
        Id = "customer",
        AttributeFields = [new() { Id = "customer-number", Kind = ValueKind.Integer }],
        KeyFields = ["customer-number"],
    };

    private static readonly Entity SalesOrder = new()
    {
        Id = "sales-order",
        Name = "Sales Order",
        AttributeFields = [new() { Id = "order-number", Kind = ValueKind.Text }, new() { Id = "status", Kind = ValueKind.Text }],
        RelationFields = [new() { Id = "customer", Target = "customer" }],
        KeyFields = ["order-number"],
    };

    /// <summary>The sales order, saying of all sales orders that they are told apart by status and counted.</summary>
    private static readonly Entity SalesOrderWithAll = SalesOrder.With(new UniversalPopulation
    {
        SegmentFields = [new() { Id = "status", Kind = ValueKind.Text, Expression = new FieldExpression { Path = ["status"] } }],
        AttributeFields = [new() { Id = "count", Kind = ValueKind.Integer }],
    });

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
        Assert.Empty((await semantic.GetAsync()).Model.Entities);

        await semantic.SaveAsync(CustomerAlone, ByAda);
        await semantic.SaveAsync(SalesOrderWithAll, ByAda);
        await semantic.SaveAsync(Customer, ByAda);

        var layer = await semantic.GetAsync();
        layer.Check();
        Assert.Equal(["customer", "sales-order"], layer.Model.Entities.Select(entity => entity.Id));
        Assert.Equal(SemanticDocument.Write(Customer), SemanticDocument.Write(layer.Model.FindEntity("customer")!));
        Assert.Equal(SemanticDocument.Write(SalesOrderWithAll), SemanticDocument.Write(layer.Model.FindEntity("sales-order")!));
        Assert.Equal("equals", Assert.IsType<FunctionExpression>(layer.Model.FindEntity("customer")!.PopulationFields[1].Filter).Function);
        Assert.Empty(layer.EntityMappings);
    });

    [Fact]
    public Task EveryObjectKeepsItsHistoryWithWhoWhenAndWhy() => WithDatabaseAsync(async (_, semantic) =>
    {
        var before = DateTimeOffset.UtcNow.AddSeconds(-5);
        await semantic.SaveAsync(CustomerAlone, ByAda);
        await semantic.SaveAsync(CustomerAlone, new SqlContext { User = "grace" });
        var named = new Entity { Id = "customer", Name = "Customer", AttributeFields = CustomerAlone.AttributeFields, KeyFields = ["customer-number"] };
        await semantic.SaveAsync(named, new SqlContext { User = "grace", Comment = "Give it a name." });

        var history = await semantic.GetRevisionsAsync(SemanticObjectKind.Entity, "customer");

        Assert.Equal([2, 1], history.Select(entry => entry.Revision));
        Assert.Equal([SemanticChange.Changed, SemanticChange.Registered], history.Select(entry => entry.Change));
        Assert.Equal(("grace", "Give it a name."), (history[0].ChangedBy, history[0].Comment));
        Assert.Equal(("ada", "First cut of sales."), (history[1].ChangedBy, history[1].Comment));
        Assert.Equal(SemanticDocument.Write(named), history[0].Document);
        Assert.Equal(SemanticDocument.Write(CustomerAlone), history[1].Document);
        Assert.InRange(history[1].ChangedAt, before, DateTimeOffset.UtcNow.AddSeconds(5));
        Assert.Empty(await semantic.GetRevisionsAsync(SemanticObjectKind.EntityMapping, "customer"));
    });

    [Fact]
    public Task NothingIsKeptThatDoesNotHoldTogether() => WithDatabaseAsync(async (_, semantic) =>
    {
        var noEntity = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveAsync(Customer));
        var brokenRule = await Assert.ThrowsAsync<ArgumentException>(
            () => semantic.SaveAsync(new Entity { Id = "product", KeyFields = [] }));
        await semantic.SaveAsync(CustomerAlone);
        await semantic.SaveAsync(SalesOrder);
        await semantic.SaveAsync(Customer);
        var withoutStatus = new Entity
        {
            Id = "sales-order",
            AttributeFields = [new() { Id = "order-number", Kind = ValueKind.Text }],
            RelationFields = SalesOrder.RelationFields,
            KeyFields = ["order-number"],
        };
        var leavesAFilterHanging = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveAsync(withoutStatus));

        Assert.Equal("Field 'orders' of entity 'customer' leads to entity 'sales-order', which the model does not have.", noEntity.Message);
        Assert.StartsWith("Entity 'product' needs at least one key field", brokenRule.Message);
        Assert.Equal(
            "The expression of the filter of field 'open-orders' of entity 'customer' cannot be read. The path 'status' cannot be " +
            "followed: entity 'sales-order' has no field 'status'.",
            leavesAFilterHanging.Message);
        Assert.Equal(2, (await semantic.GetAsync()).Model.FindEntity("sales-order")!.AttributeFields.Count);
        Assert.Single(await semantic.GetRevisionsAsync(SemanticObjectKind.Entity, "sales-order"));
    });

    [Fact]
    public Task AnObjectIsRemovedOnlyWhenNothingNamesItAndItsHistoryStays() => WithDatabaseAsync(async (_, semantic) =>
    {
        await semantic.SaveAsync(CustomerAlone);
        await semantic.SaveAsync(SalesOrder);
        await semantic.SaveAsync(Customer);

        var named = await Assert.ThrowsAsync<ArgumentException>(() => semantic.RemoveAsync(SemanticObjectKind.Entity, "sales-order"));
        var missing = await Assert.ThrowsAsync<ArgumentException>(() => semantic.RemoveAsync(SemanticObjectKind.Entity, "product"));
        await semantic.SaveAsync(CustomerAlone);
        await semantic.RemoveAsync(SemanticObjectKind.Entity, "sales-order", ByAda);
        var gone = await Assert.ThrowsAsync<ArgumentException>(() => semantic.RemoveAsync(SemanticObjectKind.Entity, "sales-order"));
        Assert.Null((await semantic.GetAsync()).Model.FindEntity("sales-order"));
        await semantic.SaveAsync(SalesOrder);

        Assert.Equal(
            "Entity 'sales-order' cannot be removed while something names it. Field 'orders' of entity 'customer' leads to entity " +
            "'sales-order', which the model does not have.",
            named.Message);
        Assert.Equal("The semantic layer has no entity 'product'.", missing.Message);
        Assert.Equal("The semantic layer has no entity 'sales-order'.", gone.Message);
        var history = await semantic.GetRevisionsAsync(SemanticObjectKind.Entity, "sales-order");
        Assert.Equal(
            [(3, SemanticChange.Registered), (2, SemanticChange.Removed), (1, SemanticChange.Registered)],
            history.Select(entry => (entry.Revision, entry.Change)));
        Assert.Null(history[1].Document);
        Assert.Equal(("ada", "First cut of sales."), (history[1].ChangedBy, history[1].Comment));
    });

    [Fact]
    public Task AMappingIsKeptWhenItAgreesWithItsTableAndHoldsItsEntityInPlace() => WithDatabaseAsync(async (database, semantic) =>
    {
        var table = new SqlObjectName("warehouse", SqlEngineFixture.Unique("customers"));
        await database.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = table,
            Columns = [new SqlColumn { Name = new("customer_id"), DataKind = SqlDataKind.Int32, IsNullable = false }],
            KeyColumns = [new("customer_id")],
        }));
        await semantic.SaveAsync(CustomerAlone);
        var mapping = new EntityMapping
        {
            Entity = "customer", Core = new() { Dataset = table, Fields = [new("customer-number", new("customer_id"))] },
        };

        var noColumn = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveAsync(new EntityMapping
        {
            Entity = "customer", Core = new() { Dataset = table, Fields = [new("customer-number", new("number"))] },
        }));
        await semantic.SaveAsync(mapping, ByAda);
        var mapped = await Assert.ThrowsAsync<ArgumentException>(() => semantic.RemoveAsync(SemanticObjectKind.Entity, "customer"));

        Assert.Contains("reads field 'customer-number' from column 'number', which dataset", noColumn.Message);
        Assert.StartsWith("Entity 'customer' cannot be removed while something names it. A mapping names entity 'customer'", mapped.Message);
        var layer = await semantic.GetAsync();
        Assert.Equal(SemanticDocument.Write(mapping), SemanticDocument.Write(Assert.Single(layer.EntityMappings)));
        Assert.Equal(
            [SemanticChange.Registered], (await semantic.GetRevisionsAsync(SemanticObjectKind.EntityMapping, "customer")).Select(entry => entry.Change));

        await semantic.RemoveAsync(SemanticObjectKind.EntityMapping, "customer");
        await semantic.RemoveAsync(SemanticObjectKind.Entity, "customer");
        Assert.Empty((await semantic.GetAsync()).Model.Entities);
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
        Entity Order(params EntityAttributeField[] more) => new()
        {
            Id = "order", AttributeFields = [new() { Id = "order-number", Kind = ValueKind.Text }, .. more], KeyFields = ["order-number"],
        };
        static FieldColumn At(string field, string column) => new(field, new(column));
        EntityMapping Reading(params FieldColumn[] more) => new()
        {
            Entity = "order", Core = new() { Dataset = table, Fields = [At("order-number", "order_id"), .. more] },
        };
        var status = new EntityAttributeField { Id = "status", Kind = ValueKind.Text };
        var orderedOn = new EntityAttributeField { Id = "ordered-on", Kind = ValueKind.Date };
        async Task<int[]> EntriesAsync() =>
        [
            (await semantic.GetRevisionsAsync(SemanticObjectKind.Entity, "order")).Count,
            (await semantic.GetRevisionsAsync(SemanticObjectKind.EntityMapping, "order")).Count,
        ];

        // Defined and mapped at once, each with its own first entry, by the same person for the same reason.
        await semantic.SaveWithMappingAsync(Order(status), Reading(At("status", "status")), ByAda);
        Assert.Equal(new[] { 1, 1 }, await EntriesAsync());
        Assert.Equal("ada", (await semantic.GetRevisionsAsync(SemanticObjectKind.EntityMapping, "order"))[0].ChangedBy);

        // One field goes and another comes, each with its column: neither the definition nor the mapping could be saved first.
        var definitionFirst = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveAsync(Order(orderedOn)));
        var mappingFirst = await Assert.ThrowsAsync<ArgumentException>(
            () => semantic.SaveAsync(Reading(At("ordered-on", "ordered_on"))));
        await semantic.SaveWithMappingAsync(Order(orderedOn), Reading(At("ordered-on", "ordered_on")));
        Assert.Contains("names field 'status', which the entity does not have", definitionFirst.Message);
        Assert.Contains("names field 'ordered-on', which the entity does not have", mappingFirst.Message);
        Assert.Equal(new[] { 2, 2 }, await EntriesAsync());
        var layer = await semantic.GetAsync();
        Assert.Equal(["order-number", "ordered-on"], layer.Model.FindEntity("order")!.AttributeFields.Select(field => field.Id));
        Assert.Equal(["order-number", "ordered-on"], Assert.Single(layer.EntityMappings).Core.Fields.Select(field => field.Field));

        // What does not agree with the table is refused as a whole: the definition is not saved without its mapping.
        var wrongColumn = await Assert.ThrowsAsync<ArgumentException>(
            () => semantic.SaveWithMappingAsync(Order(orderedOn, status), Reading(At("ordered-on", "ordered_on"), At("status", "state"))));
        var ofAnother = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveWithMappingAsync(CustomerAlone, Reading()));
        Assert.Contains("reads field 'status' from column 'state', which dataset", wrongColumn.Message);
        Assert.Equal("The mapping is of entity 'order', and the definition is of entity 'customer'.", ofAnother.Message);
        Assert.Equal(new[] { 2, 2 }, await EntriesAsync());
        Assert.Equal(2, (await semantic.GetAsync()).Model.FindEntity("order")!.AttributeFields.Count);

        // Saying the same again is no entry for either, and a change to one alone is an entry for that one.
        await semantic.SaveWithMappingAsync(Order(orderedOn), Reading(At("ordered-on", "ordered_on")));
        Assert.Equal(new[] { 2, 2 }, await EntriesAsync());
        await semantic.SaveWithMappingAsync(Order(orderedOn, status), Reading(At("ordered-on", "ordered_on")));
        Assert.Equal(new[] { 3, 2 }, await EntriesAsync());

        // Read from nowhere: the mapping goes with an entry that says so, and the definition stays.
        await semantic.SaveWithMappingAsync(Order(orderedOn, status), null);
        Assert.Empty((await semantic.GetAsync()).EntityMappings);
        Assert.Equal(SemanticChange.Removed, (await semantic.GetRevisionsAsync(SemanticObjectKind.EntityMapping, "order"))[0].Change);
        Assert.Equal(new[] { 3, 3 }, await EntriesAsync());
        await semantic.SaveWithMappingAsync(Order(orderedOn, status), null);
        Assert.Equal(new[] { 3, 3 }, await EntriesAsync());

        // Removed with its mapping at once, where removing it alone is refused while it has one.
        await semantic.SaveWithMappingAsync(Order(orderedOn, status), Reading());
        await Assert.ThrowsAsync<ArgumentException>(() => semantic.RemoveAsync(SemanticObjectKind.Entity, "order"));
        var notSuch = await Assert.ThrowsAsync<ArgumentException>(() => semantic.RemoveWithMappingAsync("product"));
        await semantic.RemoveWithMappingAsync("order", ByAda);
        Assert.Equal("The semantic layer has no entity 'product'.", notSuch.Message);
        layer = await semantic.GetAsync();
        Assert.Empty(layer.Model.Entities);
        Assert.Empty(layer.EntityMappings);
        Assert.Equal(SemanticChange.Removed, (await semantic.GetRevisionsAsync(SemanticObjectKind.Entity, "order"))[0].Change);
        Assert.Equal(SemanticChange.Removed, (await semantic.GetRevisionsAsync(SemanticObjectKind.EntityMapping, "order"))[0].Change);

        // An entity that something else names is not removed, and neither is its mapping.
        await semantic.SaveWithMappingAsync(Order(), Reading());
        await semantic.SaveAsync(new Entity
        {
            Id = "shipment",
            AttributeFields = [new() { Id = "number", Kind = ValueKind.Integer }],
            RelationFields = [new() { Id = "order", Target = "order" }],
            KeyFields = ["number"],
        });
        var named = await Assert.ThrowsAsync<ArgumentException>(() => semantic.RemoveWithMappingAsync("order"));
        Assert.Equal(
            "Entity 'order' cannot be removed while something names it. Field 'order' of entity 'shipment' leads to entity 'order', " +
            "which the model does not have.",
            named.Message);
        Assert.Single((await semantic.GetAsync()).EntityMappings);
    });

    // What an entity says of all its things together

    private static FunctionExpression Apply(string function, params Expression[] arguments) =>
        new() { Function = function, Arguments = arguments };

    private static readonly Entity Person = new()
    {
        Id = "person",
        AttributeFields = [new() { Id = "id", Kind = ValueKind.Integer }, new() { Id = "state", Kind = ValueKind.Text }],
        KeyFields = ["id"],
    };

    /// <summary>The call, saying of all calls what is given: nothing unless something is, as an entity kept before there was such a thing.</summary>
    private static Entity Call(UniversalPopulation? ofAll = null, string? name = null) => new()
    {
        Id = "call",
        Name = name,
        AttributeFields =
        [
            new() { Id = "id", Kind = ValueKind.Integer },
            new() { Id = "status", Kind = ValueKind.Text },
            new() { Id = "duration", Kind = ValueKind.Number },
        ],
        RelationFields = [new() { Id = "person", Target = "person" }],
        KeyFields = ["id"],
        UniversalPopulation = ofAll,
    };

    /// <summary>What is said of all calls: their state, how many there are, how long they are on average, and more attributes when given.</summary>
    private static UniversalPopulation OfAllCalls(params PopulationAttributeField[] more) => new()
    {
        Name = "All Calls",
        SegmentFields = [new() { Id = "state", Kind = ValueKind.Text, Expression = new FieldExpression { Path = ["person", "state"] } }],
        AttributeFields =
        [
            new() { Id = "total-calls", Kind = ValueKind.Integer, Expression = Apply("count") },
            new() { Id = "average-duration", Kind = ValueKind.Number, Expression = Apply("average", new FieldExpression { Path = ["duration"] }) },
            .. more,
        ],
    };

    /// <summary>What says that a call is a hot lead: its status is hot.</summary>
    private static FunctionExpression IsHot =>
        Apply("equals", new FieldExpression { Path = ["status"] }, new ValueExpression { Kind = ValueKind.Text, Text = "hot" });

    /// <summary>The person, with every call to them and the hot ones among those, and the fields given that are worked out for each person.</summary>
    private static Entity PersonWithCalls(params EntityAttributeField[] worked) => new()
    {
        Id = "person",
        AttributeFields = [.. Person.AttributeFields, .. worked],
        PopulationFields =
        [
            new() { Id = "calls", Target = "call", Relation = "person" },
            new() { Id = "hot-calls", Target = "call", Relation = "person", Filter = IsHot },
        ],
        KeyFields = ["id"],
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
    public Task AnEntityThatSaysNothingOfAllItsThingsIsReadWithNothingWritten() => WithDatabaseAsync(async (_, semantic) =>
    {
        await semantic.SaveAsync(Person, ByAda);
        await semantic.SaveAsync(Call(), ByAda);
        (SemanticObjectKind, string)[] kept = [(SemanticObjectKind.Entity, "person"), (SemanticObjectKind.Entity, "call")];
        var before = await HistoryAsync(semantic, kept);

        var layer = await semantic.GetAsync();
        layer.Check();

        // Every entity has its population, also one that says nothing of it.
        var universal = layer.Model.ResolvePopulation(PopulationRef.Universal("call"));
        Assert.Empty(universal.SegmentFields);
        Assert.Empty(universal.AttributeFields);
        Assert.Null(layer.Model.FindEntity("call")!.UniversalPopulation);

        // What is kept says nothing of it, and reading wrote nothing.
        Assert.Equal(2, before.Length);
        Assert.DoesNotContain(before, entry => entry.Contains("universalPopulation"));
        Assert.Equal(before, await HistoryAsync(semantic, kept));

        // Saving what is kept again is no entry either.
        await semantic.SaveAsync(Call(), new SqlContext { User = "grace" });
        Assert.Equal(before, await HistoryAsync(semantic, kept));
    });

    [Fact]
    public Task WhatWasKeptOfPopulationsWithAnIdOfTheirOwnIsPassedOver() => WithDatabaseAsync(async (database, semantic) =>
    {
        // A database that was set up while a population could be defined under an ID of its own, and mapped to a
        // dataset, still holds rows of those kinds.
        await semantic.SaveAsync(Person, ByAda);
        await semantic.SaveAsync(Call(OfAllCalls()), ByAda);
        await database.ExecuteAsync(new InsertRowsCommand(
            new SqlObjectName("semantic_registry", "object"),
            [new("kind"), new("id"), new("revision"), new("document")],
            [
                ["population", "hot-leads", 1, """{ "id": "hot-leads", "comprisedOf": "call", "condition": "equals(status, \"hot\")" }"""],
                ["population_mapping", "hot-leads", 1, """{ "population": "hot-leads", "dataset": { "schema": "warehouse", "name": "hot_leads_cube" } }"""],
            ]));

        // The layer is its entities and their mappings, and holds together without the rest.
        var layer = await semantic.GetAsync();
        layer.Check();
        Assert.Equal(["call", "person"], layer.Model.Entities.Select(entity => entity.Id));
        Assert.Empty(layer.EntityMappings);

        // It is changed as ever: what is passed over is in the way of nothing, also not of an entity of the same ID.
        await semantic.SaveAsync(PersonWithCalls(), new SqlContext { User = "grace" });
        await semantic.SaveAsync(new Entity { Id = "hot-leads", AttributeFields = [new() { Id = "id", Kind = ValueKind.Integer }], KeyFields = ["id"] });
        await semantic.RemoveAsync(SemanticObjectKind.Entity, "hot-leads");
        Assert.Equal(["call", "person"], (await semantic.GetAsync()).Model.Entities.Select(entity => entity.Id));
        Assert.Equal(2, (await semantic.GetRevisionsAsync(SemanticObjectKind.Entity, "person")).Count);
    });

    [Fact]
    public Task WhatAnEntitySaysOfAllItsThingsIsKeptWithItAndGainsItARevision() => WithDatabaseAsync(async (_, semantic) =>
    {
        await semantic.SaveAsync(Person);
        await semantic.SaveAsync(Call());

        await semantic.SaveAsync(Call(OfAllCalls()), ByAda);

        var model = (await semantic.GetAsync()).Model;
        model.Check();
        var allCalls = model.ResolvePopulation(PopulationRef.Universal("call"));
        Assert.Equal("All Calls", allCalls.Label);
        Assert.Equal(["state"], allCalls.SegmentFields.Select(each => each.Field.Id));
        Assert.Equal(["total-calls", "average-duration"], allCalls.AttributeFields.Select(each => each.Field.Id));
        Assert.Equal(PopulationRef.Universal("call"), allCalls.FindAttribute("total-calls")!.DeclaredBy);

        // The entity says more, which is there the next time the layer is read, for whichever calls are asked.
        var longest = new PopulationAttributeField
        {
            Id = "longest", Kind = ValueKind.Number, Expression = Apply("maximum", new FieldExpression { Path = ["duration"] }),
        };
        await semantic.SaveAsync(Call(OfAllCalls(longest)), new SqlContext { User = "grace", Comment = "The longest call." });
        await semantic.SaveAsync(PersonWithCalls(new EntityAttributeField
        {
            Id = "longest-hot-call", Kind = ValueKind.Number, Expression = new FieldExpression { Path = ["hot-calls", "longest"] },
        }));

        var after = (await semantic.GetAsync()).Model;
        after.Check();
        Assert.Equal(
            ["total-calls", "average-duration", "longest"],
            after.ResolvePopulation(PopulationRef.Universal("call")).AttributeFields.Select(each => each.Field.Id));
        Assert.Equal(
            [(3, SemanticChange.Changed), (2, SemanticChange.Changed), (1, SemanticChange.Registered)],
            (await semantic.GetRevisionsAsync(SemanticObjectKind.Entity, "call")).Select(entry => (entry.Revision, entry.Change)));
        Assert.Equal(2, (await semantic.GetRevisionsAsync(SemanticObjectKind.Entity, "person")).Count);
    });

    [Fact]
    public Task NothingOfARefusedChangeIsKept() => WithDatabaseAsync(async (_, semantic) =>
    {
        await semantic.SaveAsync(Person);
        await semantic.SaveAsync(Call(OfAllCalls()));
        (SemanticObjectKind, string)[] kept = [(SemanticObjectKind.Entity, "call"), (SemanticObjectKind.Entity, "person")];
        var before = await HistoryAsync(semantic, kept);

        // A field said twice of all calls.
        var twice = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveAsync(
            Call(OfAllCalls(new PopulationAttributeField { Id = "total-calls", Kind = ValueKind.Integer }))));

        // A field that is said to hold another kind of value than its expression gives.
        var wrongKind = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveAsync(
            Call(OfAllCalls(new PopulationAttributeField { Id = "shortest", Kind = ValueKind.Text, Expression = Apply("minimum", new FieldExpression { Path = ["duration"] }) }))));

        // A filter that is no condition on a call.
        var noCondition = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveAsync(new Entity
        {
            Id = "person",
            AttributeFields = Person.AttributeFields,
            PopulationFields = [new() { Id = "hot-calls", Target = "call", Relation = "person", Filter = new FieldExpression { Path = ["status"] } }],
            KeyFields = ["id"],
        }));

        Assert.StartsWith("The universal population of entity 'call' has more than one field with the ID 'total-calls'.", twice.Message);
        Assert.Equal(
            "Field 'shortest' of the universal population of entity 'call' is Text for all the members together, and its " +
            "expression gives Number for all the members together.",
            wrongKind.Message);
        Assert.Equal(
            "The filter of field 'hot-calls' of entity 'person' must be true or false for each thing the field leads to, and its " +
            "expression gives Text for each member.",
            noCondition.Message);

        // Neither what is kept nor its history has anything of the three.
        Assert.Equal(before, await HistoryAsync(semantic, kept));
        var model = (await semantic.GetAsync()).Model;
        model.Check();
        Assert.Equal(["total-calls", "average-duration"], model.FindEntity("call")!.UniversalPopulation!.AttributeFields.Select(field => field.Id));
        Assert.Empty(model.FindEntity("person")!.PopulationFields);
    });

    [Fact]
    public Task ADefinitionThatLeavesTheUniversalPopulationOutKeepsItAndOneThatSaysNothingOfItClearsIt() => WithDatabaseAsync(async (_, semantic) =>
    {
        await semantic.SaveAsync(Person);
        await semantic.SaveAsync(Call(OfAllCalls()), ByAda);

        // A definition by someone who does not know of what an entity says of all its things: it gives the call a name, and says no more.
        await semantic.SaveAsync(Call(name: "Call"), new SqlContext { User = "grace", Comment = "Give it a name." });

        var renamed = (await semantic.GetAsync()).Model.FindEntity("call")!;
        Assert.Equal("Call", renamed.Name);
        Assert.Equal(SemanticDocument.Write(Call(OfAllCalls(), "Call")), SemanticDocument.Write(renamed));
        var history = await semantic.GetRevisionsAsync(SemanticObjectKind.Entity, "call");
        Assert.Equal(2, history.Count);
        Assert.Equal(("grace", "Give it a name."), (history[0].ChangedBy, history[0].Comment));
        Assert.Contains("\"universalPopulation\"", history[0].Document);

        // The same again changes nothing, and is no entry.
        await semantic.SaveAsync(Call(name: "Call"));
        Assert.Equal(2, (await semantic.GetRevisionsAsync(SemanticObjectKind.Entity, "call")).Count);

        // Saying it anew puts it in the place of what was kept.
        await semantic.SaveAsync(Call(new UniversalPopulation { Name = "Every Call", AttributeFields = OfAllCalls().AttributeFields }, "Call"));
        var restated = (await semantic.GetAsync()).Model;
        var said = restated.FindEntity("call")!.UniversalPopulation!;
        Assert.Equal(("Every Call", 0, 2), (said.Name, said.SegmentFields.Count, said.AttributeFields.Count));

        // Its name is for showing: it is named as before, by its entity.
        Assert.Equal("Every Call", restated.ResolvePopulation(PopulationRef.Universal("call")).Label);

        // Saying that it says nothing clears it, and what is kept then says nothing of it at all.
        await semantic.SaveAsync(Call(new UniversalPopulation(), "Call"), new SqlContext { User = "grace", Comment = "Not yet." });
        var cleared = await semantic.GetAsync();
        cleared.Check();
        Assert.Null(cleared.Model.FindEntity("call")!.UniversalPopulation);
        Assert.Empty(cleared.Model.ResolvePopulation(PopulationRef.Universal("call")).AttributeFields);
        var latest = (await semantic.GetRevisionsAsync(SemanticObjectKind.Entity, "call"))[0];
        Assert.Equal((4, SemanticChange.Changed, "Not yet."), (latest.Revision, latest.Change, latest.Comment));
        Assert.DoesNotContain("universalPopulation", latest.Document);
    });

    [Fact]
    public Task WhatSomethingElseReadsOfAllTheThingsOfAnEntityCannotBeCleared() => WithDatabaseAsync(async (_, semantic) =>
    {
        // How many hot calls there were to a person, counted by what all calls say of themselves.
        await semantic.SaveAsync(Person);
        await semantic.SaveAsync(Call(OfAllCalls()));
        await semantic.SaveAsync(PersonWithCalls(new EntityAttributeField
        {
            Id = "hot-count", Kind = ValueKind.Integer, Expression = new FieldExpression { Path = ["hot-calls", "total-calls"] },
        }));

        var named = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveAsync(Call(new UniversalPopulation())));

        Assert.Equal(
            "The expression of field 'hot-count' of entity 'person' cannot be read. The path 'hot-calls.total-calls' " +
            "cannot be followed: the universal population of entity 'call' has no field 'total-calls'.",
            named.Message);
        Assert.NotNull((await semantic.GetAsync()).Model.FindEntity("call")!.UniversalPopulation);
        Assert.Single(await semantic.GetRevisionsAsync(SemanticObjectKind.Entity, "call"));
    });

    // One change at a time

    [Fact]
    public Task OfTwoChangesMadeAtOnceThatCannotBothHoldOnlyOneIsKept() => WithDatabaseAsync(async (database, semantic) =>
    {
        await semantic.SaveAsync(Person);
        await semantic.SaveAsync(Call(OfAllCalls()));
        await semantic.SaveAsync(PersonWithCalls());

        // Each round, all calls come to say one thing more. Then a person comes to read it of the calls to them, while
        // the calls stop saying it. Each of the two holds alone, and the two together do not.
        for (var round = 1; round <= 6; round++)
        {
            var extra = new PopulationAttributeField { Id = $"extra-{round}", Kind = ValueKind.Integer, Expression = Apply("count") };
            var kept = (await semantic.GetAsync()).Model;
            var said = kept.FindEntity("call")!.UniversalPopulation!;
            await semantic.SaveAsync(Call(new UniversalPopulation
            {
                Name = said.Name, SegmentFields = said.SegmentFields, AttributeFields = [.. said.AttributeFields, extra],
            }));
            var person = kept.FindEntity("person")!;
            var reading = new Entity
            {
                Id = person.Id,
                AttributeFields =
                [
                    .. person.AttributeFields,
                    new() { Id = $"count-{round}", Kind = ValueKind.Integer, Expression = new FieldExpression { Path = ["calls", extra.Id] } },
                ],
                PopulationFields = person.PopulationFields,
                KeyFields = person.KeyFields,
            };
            var without = Call(new UniversalPopulation { Name = said.Name, SegmentFields = said.SegmentFields, AttributeFields = said.AttributeFields });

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
                $"followed: the universal population of entity 'call' has no field 'extra-{round}'.",
                refused.Message);
            var after = await semantic.GetAsync();
            after.Check();
            var isRead = after.Model.FindEntity("person")!.AttributeFields.Any(each => each.Id == $"count-{round}");
            var isSaid = after.Model.FindEntity("call")!.UniversalPopulation!.AttributeFields.Any(each => each.Id == extra.Id);
            Assert.True(isRead == isSaid, "Exactly one of the two changes is kept.");
        }

        // Each object has one entry for each change of it that was kept, and none for one that was refused.
        var model = (await semantic.GetAsync()).Model;
        var read = model.FindEntity("person")!.AttributeFields.Count(each => each.Id.StartsWith("count-", StringComparison.Ordinal));
        var stillSaid = model.FindEntity("call")!.UniversalPopulation!.AttributeFields.Count(each => each.Id.StartsWith("extra-", StringComparison.Ordinal));
        Assert.Equal(read, stillSaid);
        Assert.Equal(2 + read, (await semantic.GetRevisionsAsync(SemanticObjectKind.Entity, "person")).Count);
        Assert.Equal(1 + 6 + (6 - read), (await semantic.GetRevisionsAsync(SemanticObjectKind.Entity, "call")).Count);
    });

    [Fact]
    public Task AChangeWaitsForAnotherThatIsUnderWayAndGivesUpWhenItDoesNotEnd() => WithDatabaseAsync(async (database, semantic) =>
    {
        await semantic.SaveAsync(Person);

        // Another change holds the lock for a moment: this one waits for it, and is then made.
        var held = await database.TryLockAsync(SemanticController.Lock);
        Assert.NotNull(held);
        var waiting = semantic.SaveAsync(Call());
        await Task.Delay(TimeSpan.FromMilliseconds(400));
        Assert.False(waiting.IsCompleted);
        await held.DisposeAsync();
        await waiting;
        Assert.NotNull((await semantic.GetAsync()).Model.FindEntity("call"));

        // Another change holds it for longer than a change waits: this one says so, and nothing of it is kept.
        await using (var stuck = await database.TryLockAsync(SemanticController.Lock))
        {
            Assert.NotNull(stuck);
            var busy = await Assert.ThrowsAsync<InvalidOperationException>(() => semantic.SaveAsync(CustomerAlone));
            var busyToo = await Assert.ThrowsAsync<InvalidOperationException>(() => semantic.RemoveAsync(SemanticObjectKind.Entity, "call"));

            Assert.Equal(
                "The semantic layer is being changed by someone else at this moment. Nothing was changed: try again.", busy.Message);
            Assert.Equal(busy.Message, busyToo.Message);

            // Reading waits for nobody.
            Assert.Null((await semantic.GetAsync()).Model.FindEntity("customer"));
        }

        await semantic.SaveAsync(CustomerAlone);
        Assert.NotNull((await semantic.GetAsync()).Model.FindEntity("customer"));
    });
}
