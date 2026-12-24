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

    /// <summary>Runs a test over a database of its own that has been set up with the semantic layer's tables too.</summary>
    private async Task WithDatabaseAsync(Func<ISqlDbController, SemanticController, Task> test, bool withTables = true)
    {
        var database = await engine.CreateSetUpDatabaseAsync();
        await using var disposal = database as IAsyncDisposable;
        if (withTables)
        {
            await new AbcDwDatabase(database, [SemanticController.OwnSchema], SemanticController.OwnTables).SetUpAsync();
        }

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
}
