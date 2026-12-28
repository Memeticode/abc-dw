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

    private static readonly Entity Customer = new()
    {
        Id = "customer",
        AttributeFields = [new() { Id = "customer-number", Kind = ValueKind.Integer }],
        PopulationFields = [new() { Id = "orders", Target = "sales-orders", Relation = "customer" }],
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

    private static readonly Population SalesOrders = new()
    {
        Id = "sales-orders",
        ComprisedOf = "sales-order",
        SegmentFields = [new() { Id = "status", Kind = ValueKind.Text, Expression = new FieldExpression { Path = ["status"] } }],
        AttributeFields = [new() { Id = "count", Kind = ValueKind.Integer }],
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
        Assert.Empty((await semantic.GetAsync()).Model.Entities);

        await semantic.SaveAsync(CustomerAlone, ByAda);
        await semantic.SaveAsync(SalesOrder, ByAda);
        await semantic.SaveAsync(SalesOrders, ByAda);
        await semantic.SaveAsync(Customer, ByAda);

        var layer = await semantic.GetAsync();
        layer.Check();
        Assert.Equal(["customer", "sales-order"], layer.Model.Entities.Select(entity => entity.Id));
        Assert.Equal(SemanticDocument.Write(Customer), SemanticDocument.Write(layer.Model.FindEntity("customer")!));
        Assert.Equal(SemanticDocument.Write(SalesOrder), SemanticDocument.Write(layer.Model.FindEntity("sales-order")!));
        Assert.Equal(SemanticDocument.Write(SalesOrders), SemanticDocument.Write(layer.Model.FindPopulation("sales-orders")!));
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
        Assert.Empty(await semantic.GetRevisionsAsync(SemanticObjectKind.Population, "customer"));
    });

    [Fact]
    public Task NothingIsKeptThatDoesNotHoldTogether() => WithDatabaseAsync(async (_, semantic) =>
    {
        var noEntity = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveAsync(SalesOrders));
        var brokenRule = await Assert.ThrowsAsync<ArgumentException>(
            () => semantic.SaveAsync(new Entity { Id = "product", KeyFields = [] }));
        await semantic.SaveAsync(CustomerAlone);
        await semantic.SaveAsync(SalesOrder);
        await semantic.SaveAsync(SalesOrders);
        var withoutStatus = new Entity
        {
            Id = "sales-order",
            AttributeFields = [new() { Id = "order-number", Kind = ValueKind.Text }],
            RelationFields = SalesOrder.RelationFields,
            KeyFields = ["order-number"],
        };
        var leavesAPopulationHanging = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveAsync(withoutStatus));

        Assert.Equal("Population 'sales-orders' is comprised of entity 'sales-order', which the model does not have.", noEntity.Message);
        Assert.StartsWith("Entity 'product' needs at least one key field", brokenRule.Message);
        Assert.StartsWith("The expression of field 'status' of population 'sales-orders' cannot be read.", leavesAPopulationHanging.Message);
        Assert.Equal(2, (await semantic.GetAsync()).Model.FindEntity("sales-order")!.AttributeFields.Count);
        Assert.Single(await semantic.GetRevisionsAsync(SemanticObjectKind.Entity, "sales-order"));
    });

    [Fact]
    public Task AnObjectIsRemovedOnlyWhenNothingNamesItAndItsHistoryStays() => WithDatabaseAsync(async (_, semantic) =>
    {
        await semantic.SaveAsync(CustomerAlone);
        await semantic.SaveAsync(SalesOrder);
        await semantic.SaveAsync(SalesOrders);

        var named = await Assert.ThrowsAsync<ArgumentException>(() => semantic.RemoveAsync(SemanticObjectKind.Entity, "sales-order"));
        var missing = await Assert.ThrowsAsync<ArgumentException>(() => semantic.RemoveAsync(SemanticObjectKind.Entity, "product"));
        await semantic.RemoveAsync(SemanticObjectKind.Population, "sales-orders", ByAda);
        await semantic.RemoveAsync(SemanticObjectKind.Entity, "sales-order");
        var gone = await Assert.ThrowsAsync<ArgumentException>(() => semantic.RemoveAsync(SemanticObjectKind.Entity, "sales-order"));
        await semantic.SaveAsync(SalesOrder);

        Assert.StartsWith(
            "Entity 'sales-order' cannot be removed while something names it. Population 'sales-orders' is comprised of entity 'sales-order'",
            named.Message);
        Assert.Equal("The semantic layer has no entity 'product'.", missing.Message);
        Assert.Equal("The semantic layer has no entity 'sales-order'.", gone.Message);
        Assert.Null((await semantic.GetAsync()).Model.FindPopulation("sales-orders"));
        var ofPopulation = await semantic.GetRevisionsAsync(SemanticObjectKind.Population, "sales-orders");
        Assert.Equal([SemanticChange.Removed, SemanticChange.Registered], ofPopulation.Select(entry => entry.Change));
        Assert.Null(ofPopulation[0].Document);
        Assert.Equal("ada", ofPopulation[0].ChangedBy);
        Assert.Equal(
            [(3, SemanticChange.Registered), (2, SemanticChange.Removed), (1, SemanticChange.Registered)],
            (await semantic.GetRevisionsAsync(SemanticObjectKind.Entity, "sales-order")).Select(entry => (entry.Revision, entry.Change)));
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
        var notSuch = await Assert.ThrowsAsync<ArgumentException>(() => semantic.RemoveWithMappingAsync(SemanticObjectKind.Entity, "product"));
        var aMapping = await Assert.ThrowsAsync<ArgumentException>(
            () => semantic.RemoveWithMappingAsync(SemanticObjectKind.EntityMapping, "order"));
        await semantic.RemoveWithMappingAsync(SemanticObjectKind.Entity, "order", ByAda);
        Assert.Equal("The semantic layer has no entity 'product'.", notSuch.Message);
        Assert.Equal("Only an entity or a population is removed together with its mapping.", aMapping.Message);
        layer = await semantic.GetAsync();
        Assert.Empty(layer.Model.Entities);
        Assert.Empty(layer.EntityMappings);
        Assert.Equal(SemanticChange.Removed, (await semantic.GetRevisionsAsync(SemanticObjectKind.Entity, "order"))[0].Change);
        Assert.Equal(SemanticChange.Removed, (await semantic.GetRevisionsAsync(SemanticObjectKind.EntityMapping, "order"))[0].Change);

        // An entity that something else names is not removed, and neither is its mapping.
        await semantic.SaveWithMappingAsync(Order(), Reading());
        await semantic.SaveAsync(new Population { Id = "orders", ComprisedOf = "order" });
        var named = await Assert.ThrowsAsync<ArgumentException>(() => semantic.RemoveWithMappingAsync(SemanticObjectKind.Entity, "order"));
        Assert.StartsWith("Entity 'order' cannot be removed while something names it.", named.Message);
        Assert.Single((await semantic.GetAsync()).EntityMappings);
    });

    [Fact]
    public Task APopulationAndItsMappingAreSavedAsOneChange() => WithDatabaseAsync(async (database, semantic) =>
    {
        var cube = new SqlObjectName("warehouse", SqlEngineFixture.Unique("orders_cube"));
        await database.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = cube,
            Columns =
            [
                new SqlColumn { Name = new("cell_id"), DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = new("status"), DataKind = SqlDataKind.String, MaxLength = 20 },
                new SqlColumn { Name = new("order_count"), DataKind = SqlDataKind.Int64 },
                new SqlColumn { Name = new("total"), DataKind = SqlDataKind.Decimal, Precision = 12, Scale = 2 },
            ],
            KeyColumns = [new("cell_id")],
        }));
        await semantic.SaveAsync(CustomerAlone);
        await semantic.SaveAsync(SalesOrder);
        Population Orders(string attribute, ValueKind kind) => new()
        {
            Id = "sales-orders",
            ComprisedOf = "sales-order",
            SegmentFields = SalesOrders.SegmentFields,
            AttributeFields = [new() { Id = attribute, Kind = kind }],
        };
        PopulationAggregateDatasetMapping Reading(string attribute, string column) => new()
        {
            Population = "sales-orders",
            Dataset = cube,
            Segments = [new("status", new("status"))],
            Attributes = [new(attribute, new(column))],
        };

        await semantic.SaveWithMappingAsync(Orders("count", ValueKind.Integer), Reading("count", "order_count"), ByAda);
        // The attribute is replaced by another, read from another column, in one change.
        await semantic.SaveWithMappingAsync(Orders("total-amount", ValueKind.Number), Reading("total-amount", "total"));
        var refused = await Assert.ThrowsAsync<ArgumentException>(
            () => semantic.SaveWithMappingAsync(Orders("count", ValueKind.Integer), Reading("count", "orders")));

        var layer = await semantic.GetAsync();
        Assert.Equal("total-amount", Assert.Single(layer.Model.FindPopulation("sales-orders")!.AttributeFields).Id);
        Assert.Equal("total", Assert.Single(Assert.Single(layer.PopulationMappings).Attributes).Column.Name);
        Assert.Contains("'orders'", refused.Message);
        Assert.Equal(2, (await semantic.GetRevisionsAsync(SemanticObjectKind.Population, "sales-orders")).Count);
        Assert.Equal(2, (await semantic.GetRevisionsAsync(SemanticObjectKind.PopulationMapping, "sales-orders")).Count);

        await semantic.RemoveWithMappingAsync(SemanticObjectKind.Population, "sales-orders");
        layer = await semantic.GetAsync();
        Assert.Empty(layer.Model.Populations);
        Assert.Empty(layer.PopulationMappings);
    });

    // The universal population of an entity, and what its named populations have from it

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

    private static Population HotLeads(params PopulationAttributeField[] attributeFields) => new()
    {
        Id = "hot-leads",
        ComprisedOf = "call",
        Condition = Apply("equals", new FieldExpression { Path = ["status"] }, new ValueExpression { Kind = ValueKind.Text, Text = "hot" }),
        AttributeFields = attributeFields,
    };

    private static readonly PopulationRef TheHotLeads = PopulationRef.Named("hot-leads");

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
    public Task WhatWasKeptBeforeThereWereUniversalPopulationsIsReadWithNothingWritten() => WithDatabaseAsync(async (_, semantic) =>
    {
        // An entity that says nothing of all its things, a population named for all of them, and another with no condition.
        await semantic.SaveAsync(Person, ByAda);
        await semantic.SaveAsync(Call(), ByAda);
        await semantic.SaveAsync(new Population { Id = "all-calls", ComprisedOf = "call", AttributeFields = [new() { Id = "count", Kind = ValueKind.Integer }] }, ByAda);
        await semantic.SaveAsync(new Population { Id = "calls", ComprisedOf = "call" }, ByAda);
        (SemanticObjectKind, string)[] kept =
        [
            (SemanticObjectKind.Entity, "person"), (SemanticObjectKind.Entity, "call"),
            (SemanticObjectKind.Population, "all-calls"), (SemanticObjectKind.Population, "calls"),
        ];
        var before = await HistoryAsync(semantic, kept);

        var layer = await semantic.GetAsync();
        layer.Check();
        var universal = layer.Model.ResolvePopulation(PopulationRef.Universal("call"));
        var allCalls = layer.Model.ResolvePopulation(PopulationRef.Named("all-calls"));
        var calls = layer.Model.ResolvePopulation(PopulationRef.Named("calls"));

        // One universal population for each entity, and the two named ones, each a population of its own.
        Assert.Equal(
            [PopulationRef.Universal("call"), PopulationRef.Universal("person"), PopulationRef.Named("all-calls"), PopulationRef.Named("calls")],
            layer.Model.PopulationRefs);
        Assert.Empty(universal.AttributeFields);
        Assert.Equal("count", Assert.Single(allCalls.AttributeFields).Field.Id);
        Assert.Empty(calls.AttributeFields);
        Assert.Null(layer.Model.FindEntity("call")!.UniversalPopulation);

        // What is kept says nothing of a universal population, and reading wrote nothing.
        Assert.Equal(4, before.Length);
        Assert.DoesNotContain(before, entry => entry.Contains("universalPopulation"));
        Assert.Equal(before, await HistoryAsync(semantic, kept));

        // Saving what is kept again, as an older client would, is no entry either.
        await semantic.SaveAsync(Call(), new SqlContext { User = "grace" });
        Assert.Equal(before, await HistoryAsync(semantic, kept));
    });

    [Fact]
    public Task WhatAnEntitySaysOfAllItsThingsIsHadByItsPopulationsAndOnlyTheEntityGainsARevision() => WithDatabaseAsync(async (_, semantic) =>
    {
        await semantic.SaveAsync(Person);
        await semantic.SaveAsync(Call());
        await semantic.SaveAsync(HotLeads(new PopulationAttributeField { Id = "booked", Kind = ValueKind.Integer }));
        await semantic.SaveAsync(new Population { Id = "cold-leads", ComprisedOf = "call" });

        await semantic.SaveAsync(Call(OfAllCalls()), ByAda);

        var model = (await semantic.GetAsync()).Model;
        model.Check();
        var hotLeads = model.ResolvePopulation(TheHotLeads);
        Assert.Equal(["state"], hotLeads.SegmentFields.Select(each => each.Field.Id));
        Assert.Equal(["total-calls", "average-duration", "booked"], hotLeads.AttributeFields.Select(each => each.Field.Id));
        Assert.Equal([true, true, false], hotLeads.AttributeFields.Select(each => each.IsInherited));
        Assert.Equal(PopulationRef.Universal("call"), hotLeads.FindAttribute("total-calls")!.DeclaredBy);
        Assert.Equal(
            ["total-calls", "average-duration"],
            model.ResolvePopulation(PopulationRef.Named("cold-leads")).AttributeFields.Select(each => each.Field.Id));
        Assert.Equal("All Calls", model.ResolvePopulation(PopulationRef.Universal("call")).Label);

        // The entity says more, and every population of it has that the next time the layer is read.
        var longest = new PopulationAttributeField
        {
            Id = "longest", Kind = ValueKind.Number, Expression = Apply("maximum", new FieldExpression { Path = ["duration"] }),
        };
        await semantic.SaveAsync(Call(OfAllCalls(longest)), new SqlContext { User = "grace", Comment = "The longest call." });

        var after = (await semantic.GetAsync()).Model;
        Assert.Equal(
            ["total-calls", "average-duration", "longest", "booked"],
            after.ResolvePopulation(TheHotLeads).AttributeFields.Select(each => each.Field.Id));

        // Nothing was copied into the populations: they are kept as they were, with the one entry each had.
        Assert.Equal(
            [(3, SemanticChange.Changed), (2, SemanticChange.Changed), (1, SemanticChange.Registered)],
            (await semantic.GetRevisionsAsync(SemanticObjectKind.Entity, "call")).Select(entry => (entry.Revision, entry.Change)));
        var ofHotLeads = Assert.Single(await semantic.GetRevisionsAsync(SemanticObjectKind.Population, "hot-leads"));
        Assert.DoesNotContain("total-calls", ofHotLeads.Document);
        Assert.DoesNotContain("longest", ofHotLeads.Document);
        Assert.Single(await semantic.GetRevisionsAsync(SemanticObjectKind.Population, "cold-leads"));
        Assert.Equal(1, after.FindPopulation("hot-leads")!.AttributeFields.Count);

        // A named population goes, and what the entity says of all its things stays as it is.
        await semantic.RemoveAsync(SemanticObjectKind.Population, "cold-leads");
        var without = (await semantic.GetAsync()).Model;
        Assert.Equal(
            [PopulationRef.Universal("call"), PopulationRef.Universal("person"), TheHotLeads], without.PopulationRefs);
        Assert.Equal(3, without.FindEntity("call")!.UniversalPopulation!.AttributeFields.Count);
        Assert.Equal(3, (await semantic.GetRevisionsAsync(SemanticObjectKind.Entity, "call")).Count);
    });

    [Fact]
    public Task AFieldIsDeclaredOnceWhicheverOfTheTwoComesFirstAndNothingOfARefusedChangeIsKept() => WithDatabaseAsync(async (_, semantic) =>
    {
        const string twice =
            " of population 'hot-leads' has the ID of a field that the universal population of entity 'call' gives every " +
            "population of that entity. A population adds fields and cannot replace one it inherits: give one of the two another ID.";
        await semantic.SaveAsync(Person);
        await semantic.SaveAsync(Call(OfAllCalls()));
        await semantic.SaveAsync(HotLeads(new PopulationAttributeField { Id = "booked", Kind = ValueKind.Integer }));
        (SemanticObjectKind, string)[] kept = [(SemanticObjectKind.Entity, "call"), (SemanticObjectKind.Population, "hot-leads")];
        var before = await HistoryAsync(semantic, kept);

        // The entity says it first, and the population comes to say it too.
        var populationSecond = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveAsync(
            HotLeads(new PopulationAttributeField { Id = "booked", Kind = ValueKind.Integer }, new PopulationAttributeField { Id = "total-calls", Kind = ValueKind.Integer })));

        // The population says it first, and the entity comes to say it for every population.
        var entitySecond = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveAsync(
            Call(OfAllCalls(new PopulationAttributeField { Id = "booked", Kind = ValueKind.Integer }))));

        // A field that is said to hold another kind of value than its expression gives.
        var wrongKind = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveAsync(
            Call(OfAllCalls(new PopulationAttributeField { Id = "shortest", Kind = ValueKind.Text, Expression = Apply("minimum", new FieldExpression { Path = ["duration"] }) }))));

        Assert.Equal("Field 'total-calls'" + twice, populationSecond.Message);
        Assert.Equal("Field 'booked'" + twice, entitySecond.Message);
        Assert.Equal(
            "Field 'shortest' of the universal population of entity 'call' is Text for all the members together, and its " +
            "expression gives Number for all the members together.",
            wrongKind.Message);

        // Neither what is kept nor its history has anything of the three.
        Assert.Equal(before, await HistoryAsync(semantic, kept));
        var model = (await semantic.GetAsync()).Model;
        model.Check();
        Assert.Equal(["total-calls", "average-duration"], model.FindEntity("call")!.UniversalPopulation!.AttributeFields.Select(field => field.Id));
        Assert.Equal(["booked"], model.FindPopulation("hot-leads")!.AttributeFields.Select(field => field.Id));
    });

    [Fact]
    public Task ADefinitionThatLeavesTheUniversalPopulationOutKeepsItAndOneThatSaysNothingOfItClearsIt() => WithDatabaseAsync(async (_, semantic) =>
    {
        await semantic.SaveAsync(Person);
        await semantic.SaveAsync(Call(OfAllCalls()), ByAda);
        await semantic.SaveAsync(HotLeads());

        // A definition by someone who does not know of universal populations: it gives the call a name, and says no more.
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
        Assert.Equal(2, restated.ResolvePopulation(TheHotLeads).AttributeFields.Count);

        // Saying that it says nothing clears it, and what is kept then says nothing of it at all.
        await semantic.SaveAsync(Call(new UniversalPopulation(), "Call"), new SqlContext { User = "grace", Comment = "Not yet." });
        var cleared = await semantic.GetAsync();
        cleared.Check();
        Assert.Null(cleared.Model.FindEntity("call")!.UniversalPopulation);
        Assert.Empty(cleared.Model.ResolvePopulation(TheHotLeads).AttributeFields);
        var latest = (await semantic.GetRevisionsAsync(SemanticObjectKind.Entity, "call"))[0];
        Assert.Equal((4, SemanticChange.Changed, "Not yet."), (latest.Revision, latest.Change, latest.Comment));
        Assert.DoesNotContain("universalPopulation", latest.Document);
    });

    [Fact]
    public Task WhatSomethingElseReadsOfAllTheThingsOfAnEntityCannotBeCleared() => WithDatabaseAsync(async (_, semantic) =>
    {
        // The people with more than two hot leads, counted by what every population of calls has.
        var person = new Entity
        {
            Id = "person",
            AttributeFields = Person.AttributeFields,
            PopulationFields = [new() { Id = "hot-calls", Target = "hot-leads", Relation = "person" }],
            KeyFields = ["id"],
        };
        await semantic.SaveAsync(Person);
        await semantic.SaveAsync(Call(OfAllCalls()));
        await semantic.SaveAsync(HotLeads());
        await semantic.SaveAsync(person);
        await semantic.SaveAsync(new Population
        {
            Id = "often-hot",
            ComprisedOf = "person",
            Condition = Apply("greater-than", new FieldExpression { Path = ["hot-calls", "total-calls"] }, new ValueExpression { Kind = ValueKind.Integer, Text = "2" }),
        });

        var named = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveAsync(Call(new UniversalPopulation())));

        Assert.Equal(
            "The expression of the condition of population 'often-hot' cannot be read. The path 'hot-calls.total-calls' " +
            "cannot be followed: population 'hot-leads' has no field 'total-calls'.",
            named.Message);
        Assert.NotNull((await semantic.GetAsync()).Model.FindEntity("call")!.UniversalPopulation);
        Assert.Single(await semantic.GetRevisionsAsync(SemanticObjectKind.Entity, "call"));
    });

    [Fact]
    public Task AMappingReadsWhatItsPopulationInheritsAndHoldsItInPlace() => WithDatabaseAsync(async (database, semantic) =>
    {
        // All calls have a state and a target that is read from a dataset. The hot leads are cut by state in a cube.
        var target = new PopulationAttributeField { Id = "target", Kind = ValueKind.Integer };
        var cube = new SqlObjectName("warehouse", SqlEngineFixture.Unique("hot_leads_cube"));
        await database.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = cube,
            Columns =
            [
                new SqlColumn { Name = new("cell_id"), DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = new("state"), DataKind = SqlDataKind.String, MaxLength = 20 },
                new SqlColumn { Name = new("target_calls"), DataKind = SqlDataKind.Int32 },
                new SqlColumn { Name = new("total_calls"), DataKind = SqlDataKind.Int64 },
            ],
            KeyColumns = [new("cell_id")],
        }));
        await database.ExecuteAsync(new InsertRowsCommand(
            cube,
            [new("cell_id"), new("state"), new("target_calls"), new("total_calls")],
            [[1, null, 9, 3L], [2, "MA", 4, 1L], [3, "NH", 5, 2L]]));
        await semantic.SaveAsync(Person);
        await semantic.SaveAsync(Call(OfAllCalls(target)));
        await semantic.SaveAsync(HotLeads());
        var mapping = new PopulationAggregateDatasetMapping
        {
            Population = "hot-leads",
            Dataset = cube,
            Segments = [new("state", new("state"))],
            Attributes = [new("target", new("target_calls"))],
        };

        // A field that is worked out has no other source, inherited or not, and a column must hold what the inherited field is.
        var workedOut = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveAsync(new PopulationAggregateDatasetMapping
        {
            Population = "hot-leads", Dataset = cube, Attributes = [new("total-calls", new("total_calls"))],
        }));
        var wrongColumn = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveAsync(new PopulationAggregateDatasetMapping
        {
            Population = "hot-leads", Dataset = cube, Attributes = [new("target", new("state"))],
        }));
        await semantic.SaveAsync(mapping, ByAda);

        Assert.Contains("names field 'total-calls', which is worked out by its expression.", workedOut.Message);
        Assert.Contains("the population has this one from the universal population of entity 'call'", workedOut.Message);
        Assert.Contains("reads field 'target', which is Integer, from column 'state'", wrongColumn.Message);

        // What the cube holds is asked as it always was: one row for an address, and none where it holds none.
        var layer = await semantic.GetAsync();
        layer.Check();
        async Task<IReadOnlyDictionary<string, object?>> ValuesAsync(params (string Segment, string Value)[] at)
        {
            var query = new PopulationAttributeValuesQuery
            {
                Population = "hot-leads", Segments = at.ToDictionary(pair => pair.Segment, pair => pair.Value),
            };
            return query.Read(mapping, await database.QueryAsync(query.ToRowsQuery(layer.Model, mapping)));
        }

        Assert.Equal(9, Convert.ToInt32((await ValuesAsync())["target"]));
        Assert.Equal(5, Convert.ToInt32((await ValuesAsync(("state", "NH")))["target"]));
        var noCell = await Assert.ThrowsAsync<ArgumentException>(() => ValuesAsync(("state", "VT")));
        Assert.Contains("holds no row for population 'hot-leads' at state 'VT'", noCell.Message);
        var states = new PopulationSegmentValuesQuery { Population = "hot-leads", Segment = "state" };
        Assert.Equal(["MA", "NH"], states.Read(await database.QueryAsync(states.ToRowsQuery(layer.Model, mapping))));

        // While the mapping names them, the entity cannot stop saying the target or the state.
        var withoutTarget = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveAsync(Call(OfAllCalls())));
        var withoutState = await Assert.ThrowsAsync<ArgumentException>(() => semantic.SaveAsync(
            Call(new UniversalPopulation { AttributeFields = [target] })));

        Assert.Equal("The mapping of population 'hot-leads' names attribute 'target', which the population does not have.", withoutTarget.Message);
        Assert.Equal("The mapping of population 'hot-leads' names segment 'state', which the population does not have.", withoutState.Message);
        Assert.Single(await semantic.GetRevisionsAsync(SemanticObjectKind.Entity, "call"));

        // A segment the entity comes to say asks nothing of the cube that is mapped already.
        var withChannel = new UniversalPopulation
        {
            SegmentFields = [.. OfAllCalls().SegmentFields, new() { Id = "channel", Kind = ValueKind.Text }],
            AttributeFields = OfAllCalls(target).AttributeFields,
        };
        await semantic.SaveAsync(Call(withChannel));
        var withMore = await semantic.GetAsync();
        withMore.Check();
        Assert.Equal(SemanticDocument.Write(mapping), SemanticDocument.Write(Assert.Single(withMore.PopulationMappings)));
        Assert.Single(await semantic.GetRevisionsAsync(SemanticObjectKind.PopulationMapping, "hot-leads"));
    });

    // One change at a time

    [Fact]
    public Task OfTwoChangesMadeAtOnceThatCannotBothHoldOnlyOneIsKept() => WithDatabaseAsync(async (database, semantic) =>
    {
        await semantic.SaveAsync(Person);
        await semantic.SaveAsync(Call());
        await semantic.SaveAsync(HotLeads());

        // Each round, the entity comes to say a field of all calls while the hot leads come to
        // say a field of the same ID. Each holds alone, and the two together do not.
        for (var round = 1; round <= 6; round++)
        {
            var field = new PopulationAttributeField { Id = $"booked-{round}", Kind = ValueKind.Integer };
            var kept = (await semantic.GetAsync()).Model;
            var entity = Call(new UniversalPopulation
            {
                AttributeFields = [.. kept.FindEntity("call")!.UniversalPopulation?.AttributeFields ?? [], field],
            });
            var population = HotLeads([.. kept.FindPopulation("hot-leads")!.AttributeFields, field]);

            // Each from a controller of its own, as two hosts would.
            var changes = new[]
            {
                Task.Run(() => new SemanticController(database).SaveAsync(entity)),
                Task.Run(() => new SemanticController(database).SaveAsync(population)),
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
            Assert.StartsWith($"Field 'booked-{round}' of population 'hot-leads' has the ID of a field that the universal population", refused.Message);
            var after = await semantic.GetAsync();
            after.Check();
            var saidByEntity = after.Model.FindEntity("call")!.UniversalPopulation?.AttributeFields.Any(each => each.Id == field.Id) ?? false;
            var saidByPopulation = after.Model.FindPopulation("hot-leads")!.AttributeFields.Any(each => each.Id == field.Id);
            Assert.True(saidByEntity ^ saidByPopulation, "Exactly one of the two changes is kept.");
        }

        // Each object has one entry for each change of it that was kept, and none for one that was refused.
        var model = (await semantic.GetAsync()).Model;
        var ofEntity = model.FindEntity("call")!.UniversalPopulation?.AttributeFields.Count ?? 0;
        var ofPopulation = model.FindPopulation("hot-leads")!.AttributeFields.Count;
        Assert.Equal(6, ofEntity + ofPopulation);
        Assert.Equal(1 + ofEntity, (await semantic.GetRevisionsAsync(SemanticObjectKind.Entity, "call")).Count);
        Assert.Equal(1 + ofPopulation, (await semantic.GetRevisionsAsync(SemanticObjectKind.Population, "hot-leads")).Count);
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
            var busy = await Assert.ThrowsAsync<InvalidOperationException>(() => semantic.SaveAsync(HotLeads()));
            var busyToo = await Assert.ThrowsAsync<InvalidOperationException>(() => semantic.RemoveAsync(SemanticObjectKind.Entity, "call"));

            Assert.Equal(
                "The semantic layer is being changed by someone else at this moment. Nothing was changed: try again.", busy.Message);
            Assert.Equal(busy.Message, busyToo.Message);

            // Reading waits for nobody.
            Assert.Null((await semantic.GetAsync()).Model.FindPopulation("hot-leads"));
        }

        await semantic.SaveAsync(HotLeads());
        Assert.NotNull((await semantic.GetAsync()).Model.FindPopulation("hot-leads"));
    });
}
