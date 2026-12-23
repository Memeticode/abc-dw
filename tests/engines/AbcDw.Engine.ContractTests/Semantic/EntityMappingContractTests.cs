using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// The things of an entity, read from the table that holds one row for each, through the
/// mapping and the query of the semantic layer.
/// </summary>
public abstract class EntityMappingContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private static readonly SemanticModel Model = new()
    {
        Entities =
        [
            new()
            {
                Id = "customer",
                AttributeFields = [new() { Id = "customer-number", Kind = ValueKind.WholeNumber }],
                KeyFields = ["customer-number"],
            },
            new()
            {
                Id = "sales-order",
                AttributeFields =
                [
                    new() { Id = "order-number", Kind = ValueKind.Text },
                    new() { Id = "status", Kind = ValueKind.Text },
                    new() { Id = "ordered-on", Kind = ValueKind.Date },
                    new() { Id = "amount", Kind = ValueKind.Number },
                    new() { Id = "is-returned", Kind = ValueKind.Boolean },
                ],
                RelationFields = [new() { Id = "customer", Target = "customer" }],
                KeyFields = ["order-number"],
            },
        ],
    };

    /// <summary>Creates a table of four sales orders, one row for each, and the mapping of the entity to it.</summary>
    private async Task<EntityMapping> CreateSalesOrdersAsync()
    {
        var name = new SqlObjectName("warehouse", Unique("sales_orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = name,
            Columns =
            [
                new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.String, MaxLength = 20, IsNullable = false },
                new SqlColumn { Name = new("status"), DataKind = SqlDataKind.String, MaxLength = 20 },
                new SqlColumn { Name = new("ordered_on"), DataKind = SqlDataKind.Date },
                new SqlColumn { Name = new("amount"), DataKind = SqlDataKind.Decimal, Precision = 12, Scale = 2 },
                new SqlColumn { Name = new("is_returned"), DataKind = SqlDataKind.Boolean },
                new SqlColumn { Name = new("customer_id"), DataKind = SqlDataKind.Int32 },
            ],
            KeyColumns = [new("order_id")],
        }));
        await Engine.InsertRowsAsync(
            name,
            ["order_id", "status", "ordered_on", "amount", "is_returned", "customer_id"],
            ["B-2", "open", new DateOnly(2026, 3, 2), 250.00m, false, 18],
            ["A-1", "open", new DateOnly(2026, 3, 1), 100.00m, false, 17],
            ["A-3", "shipped", new DateOnly(2026, 3, 1), 50.50m, true, 17],
            ["C-4", "open", new DateOnly(2026, 3, 3), null, false, null]);

        return new()
        {
            Entity = "sales-order",
            Core = new()
            {
                Dataset = name,
                Fields =
                [
                    new("order-number", new("order_id")),
                    new("status", new("status")),
                    new("ordered-on", new("ordered_on")),
                    new("amount", new("amount")),
                    new("is-returned", new("is_returned")),
                    new("customer", new("customer_id")),
                ],
            },
        };
    }

    private async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ThingsAsync(EntityMapping mapping, EntityFieldValuesQuery query) =>
        query.Read(mapping, await Controller.QueryAsync(query.ToRowsQuery(Model, mapping)));

    private static object?[] Of(IReadOnlyList<IReadOnlyDictionary<string, object?>> things, string field) =>
        things.Select(thing => thing[field]).ToArray();

    [Fact]
    public async Task TheThingsAreTheRowsOfTheTableInTheOrderOfTheirKey()
    {
        Model.Check();
        var orders = await CreateSalesOrdersAsync();
        await orders.CheckAgainstDatasetAsync(Model, Controller);

        var things = await ThingsAsync(orders, new() { Entity = "sales-order" });

        Assert.Equal(new object?[] { "A-1", "A-3", "B-2", "C-4" }, Of(things, "order-number"));
        Assert.Equal(new object?[] { 100.00m, 50.50m, 250.00m, null }, Of(things, "amount"));
        Assert.Equal(new object?[] { 17, 17, 18, null }, Of(things, "customer"));
        Assert.Equal(new DateOnly(2026, 3, 1), things[0]["ordered-on"]);
        Assert.Equal(true, things[1]["is-returned"]);
    }

    [Fact]
    public async Task TheThingsCanBeNarrowedByWhatTheyHaveAndReadAPageAtATime()
    {
        var orders = await CreateSalesOrdersAsync();

        var open = await ThingsAsync(orders, new()
        {
            Entity = "sales-order", Fields = ["order-number"], Where = new Dictionary<string, string> { ["status"] = "open" },
        });
        var ofCustomerOnADay = await ThingsAsync(orders, new()
        {
            Entity = "sales-order",
            Where = new Dictionary<string, string> { ["customer"] = "17", ["ordered-on"] = "2026-03-01", ["is-returned"] = "true" },
        });
        var one = await ThingsAsync(orders, new() { Entity = "sales-order", Where = new Dictionary<string, string> { ["order-number"] = "B-2" } });
        var secondPage = await ThingsAsync(orders, new() { Entity = "sales-order", Fields = ["order-number"], Limit = 2, Offset = 2 });

        Assert.Equal(new object?[] { "A-1", "B-2", "C-4" }, Of(open, "order-number"));
        Assert.Equal(new object?[] { "A-3" }, Of(ofCustomerOnADay, "order-number"));
        Assert.Equal((250.00m, 18), (Assert.Single(one)["amount"], one[0]["customer"]));
        Assert.Equal(new object?[] { "B-2", "C-4" }, Of(secondPage, "order-number"));
    }

    [Fact]
    public async Task AMappingIsRefusedWhenTheTableOrAColumnIsNotThereOrHoldsAnotherKindOfValue()
    {
        var orders = await CreateSalesOrdersAsync();
        EntityMapping With(SqlObjectName dataset, params FieldColumn[] fields) =>
            new() { Entity = "sales-order", Core = new() { Dataset = dataset, Fields = fields } };
        var key = new FieldColumn("order-number", new("order_id"));
        var missing = new SqlObjectName("warehouse", Unique("missing"));

        var noTable = await Assert.ThrowsAsync<ArgumentException>(() => With(missing, key).CheckAgainstDatasetAsync(Model, Controller));
        var noColumn = await Assert.ThrowsAsync<ArgumentException>(
            () => With(orders.Core.Dataset, key, new("status", new("state"))).CheckAgainstDatasetAsync(Model, Controller));
        var otherKind = await Assert.ThrowsAsync<ArgumentException>(
            () => With(orders.Core.Dataset, key, new("customer", new("status"))).CheckAgainstDatasetAsync(Model, Controller));

        Assert.EndsWith($"names dataset 'warehouse.{missing.Name}', which the database does not have.", noTable.Message);
        Assert.EndsWith(
            $"reads field 'status' from column 'state', which dataset 'warehouse.{orders.Core.Dataset.Name}' does not have.",
            noColumn.Message);
        Assert.EndsWith(
            $"reads field 'customer', which is WholeNumber, from column 'status' of dataset 'warehouse.{orders.Core.Dataset.Name}', " +
            "which holds String values.",
            otherKind.Message);
    }
}
