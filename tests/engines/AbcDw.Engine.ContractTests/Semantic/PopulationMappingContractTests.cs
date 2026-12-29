using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// The mapping of a population, set against the table that holds one row for each of its
/// entities, as the database has it.
/// </summary>
public abstract class PopulationMappingContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private static readonly SemanticModel Model = new()
    {
        Populations =
        [
            new()
            {
                SingularId = "customer",
                PluralId = "customers",
                EntityAttributeFields = [new() { Id = "customer-number", Kind = ValueKind.Integer }],
                KeyFields = ["customer-number"],
            },
            new()
            {
                SingularId = "sales-order",
                PluralId = "sales-orders",
                EntityAttributeFields =
                [
                    new() { Id = "order-number", Kind = ValueKind.Text },
                    new() { Id = "status", Kind = ValueKind.Text },
                    new() { Id = "ordered-on", Kind = ValueKind.Date },
                    new() { Id = "amount", Kind = ValueKind.Number },
                    new() { Id = "is-returned", Kind = ValueKind.Boolean },
                ],
                EntityRelationFields = [new() { Id = "customer", Target = "customer" }],
                KeyFields = ["order-number"],
            },
        ],
    };

    /// <summary>Creates a table of four sales orders, one row for each, and the mapping of the population to it.</summary>
    private async Task<PopulationMapping> CreateSalesOrdersAsync()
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
            Population = "sales-orders",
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

    [Fact]
    public async Task AMappingIsRefusedWhenTheTableOrAColumnIsNotThereOrHoldsAnotherKindOfValue()
    {
        var orders = await CreateSalesOrdersAsync();
        PopulationMapping With(SqlObjectName dataset, params FieldColumn[] fields) =>
            new() { Population = "sales-orders", Core = new() { Dataset = dataset, Fields = fields } };
        var key = new FieldColumn("order-number", new("order_id"));
        var missing = new SqlObjectName("warehouse", Unique("missing"));

        var noTable = await Assert.ThrowsAsync<ArgumentException>(() => With(missing, key).CheckAgainstDatasetAsync(Model, Controller));
        var noColumn = await Assert.ThrowsAsync<ArgumentException>(
            () => With(orders.Core.Dataset, key, new("status", new("state"))).CheckAgainstDatasetAsync(Model, Controller));
        var otherKind = await Assert.ThrowsAsync<ArgumentException>(
            () => With(orders.Core.Dataset, key, new("customer", new("status"))).CheckAgainstDatasetAsync(Model, Controller));

        Assert.Equal(
            $"The mapping of population 'sales-orders' names dataset 'warehouse.{missing.Name}', which the database does not have.",
            noTable.Message);
        Assert.EndsWith(
            $"reads field 'status' from column 'state', which dataset 'warehouse.{orders.Core.Dataset.Name}' does not have.",
            noColumn.Message);
        Assert.EndsWith(
            $"reads field 'customer', which is Integer, from column 'status' of dataset 'warehouse.{orders.Core.Dataset.Name}', " +
            "which holds String values.",
            otherKind.Message);
    }
}
