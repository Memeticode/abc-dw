using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// A unique constraint on an existing table: it keeps rows apart in some of its columns, counts
/// null as a value, and is judged when a statement ends, on every engine.
/// </summary>
public abstract class UniqueConstraintContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private static readonly SqlColumnName[] Customer = [new("customer")];

    private static readonly SqlColumnName[] OrderColumns = [new("order_id"), new("customer"), new("region")];

    /// <summary>An orders table whose key is <c>order_id</c>, with a customer and a region that can be empty.</summary>
    private async Task<SqlObjectName> CreateOrdersAsync(params object?[][] orders)
    {
        var table = new SqlObjectName("warehouse", Unique("orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = table,
            Columns =
            [
                new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.Int64, IsNullable = false },
                new SqlColumn { Name = new("customer"), DataKind = SqlDataKind.String, MaxLength = 40 },
                new SqlColumn { Name = new("region"), DataKind = SqlDataKind.String, MaxLength = 20 },
            ],
            KeyColumns = [new("order_id")],
        }));
        if (orders.Length > 0)
        {
            await Controller.ExecuteAsync(new InsertRowsCommand(table, OrderColumns, orders));
        }

        return table;
    }

    private async Task<IReadOnlyList<SqlRelationConstraint>> UniqueConstraintsAsync(SqlObjectName table) =>
        (await Controller.QueryAsync(new GetRelationConstraintsQuery(table)))!
            .Where(constraint => constraint.Kind is SqlRelationConstraintKind.Unique)
            .ToArray();

    private Task<object?[][]> CustomersAsync(SqlObjectName table) => RowsAsync(table, "order_id", "customer");

    [Fact]
    public async Task TheConstraintKeepsRowsApartAndIsReadBackAsAConstraintAndNotAsAnIndex()
    {
        var orders = await CreateOrdersAsync([1L, "acme", "north"], [2L, "globex", "north"]);
        var name = Unique("uq");

        var preview = await Controller.QueryAsync(new PreviewBatchQuery([new CreateUniqueConstraintCommand(orders, name, Customer)]));
        Assert.Empty(await UniqueConstraintsAsync(orders));
        await Controller.ExecuteAsync(new CreateUniqueConstraintCommand(orders, name, Customer));

        // It is shown as what it does, by its columns, and the preview adds nothing.
        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        Assert.Equal([$"Keep customer unique in table {orders.Schema}.{orders.Name}"], preview.Steps.Select(step => step.Description));

        var constraint = Assert.Single(await UniqueConstraintsAsync(orders));
        Assert.Equal((name, "customer"), (constraint.Name, Assert.Single(constraint.Columns)));
        Assert.Empty((await Controller.QueryAsync(new GetTableQuery(orders)))!.Indexes);

        // A row that would hold a value another row holds is refused, and one that does not is taken.
        await Assert.ThrowsAnyAsync<Exception>(
            () => Controller.ExecuteAsync(new InsertRowsCommand(orders, OrderColumns, [[3L, "acme", "south"]])));
        await Controller.ExecuteAsync(new InsertRowsCommand(orders, OrderColumns, [[3L, "initech", "south"]]));
        Assert.Equal(3, (await CustomersAsync(orders)).Length);
    }

    [Fact]
    public async Task OneStatementCanPassAValueFromARowToAnotherBecauseTheConstraintIsJudgedWhenItEnds()
    {
        var orders = await CreateOrdersAsync([1L, "acme", "north"], [2L, "globex", "north"]);
        await Controller.ExecuteAsync(new CreateUniqueConstraintCommand(orders, Unique("uq"), Customer));
        var table = Controller.Dialect.Quote(orders);
        var customer = Controller.Dialect.Quote(new SqlColumnName("customer"));

        // The two rows exchange what they hold, in one statement. Row by row, the first would
        // hold what the second still holds.
        var exchange = new SqlObjectName("transform", Unique("up_exchange"));
        await Controller.ExecuteAsync(new CreateOrReplaceProcedureCommand(new SqlProcedure
        {
            Name = exchange,
            Definition = $"UPDATE {table} SET {customer} = CASE {customer} WHEN 'acme' THEN 'globex' ELSE 'acme' END;",
        }));
        await Controller.ExecuteAsync(new ExecuteProcedureCommand(exchange));

        Assert.Equal(new object?[][] { [1L, "globex"], [2L, "acme"] }, (await CustomersAsync(orders)).OrderBy(row => row[0]));

        // What two rows would hold in the end is refused all the same, and nothing of the statement is kept.
        var same = new SqlObjectName("transform", Unique("up_same"));
        await Controller.ExecuteAsync(new CreateOrReplaceProcedureCommand(
            new SqlProcedure { Name = same, Definition = $"UPDATE {table} SET {customer} = 'acme';" }));
        await Assert.ThrowsAnyAsync<Exception>(() => Controller.ExecuteAsync(new ExecuteProcedureCommand(same)));
        Assert.Equal(new object?[][] { [1L, "globex"], [2L, "acme"] }, (await CustomersAsync(orders)).OrderBy(row => row[0]));
    }

    [Fact]
    public async Task NullCountsAsAValueAndSeveralColumnsAreUniqueTogether()
    {
        var orders = await CreateOrdersAsync([1L, "acme", "north"], [2L, "acme", "south"], [3L, null, "north"]);
        SqlColumnName[] both = [new("customer"), new("region")];

        await Controller.ExecuteAsync(new CreateUniqueConstraintCommand(orders, Unique("uq"), both));

        Assert.Equal(["customer", "region"], Assert.Single(await UniqueConstraintsAsync(orders)).Columns);

        // The same customer in another region is another pair, and a second row without a customer in the north is not.
        await Controller.ExecuteAsync(new InsertRowsCommand(orders, OrderColumns, [[4L, "globex", "north"]]));
        await Controller.ExecuteAsync(new InsertRowsCommand(orders, OrderColumns, [[5L, null, "south"]]));
        await Assert.ThrowsAnyAsync<Exception>(
            () => Controller.ExecuteAsync(new InsertRowsCommand(orders, OrderColumns, [[6L, null, "north"]])));
        Assert.Equal(5, (await CustomersAsync(orders)).Length);
    }

    [Fact]
    public async Task AConstraintThatCannotBeIsRefusedAndTheTableIsLeftAsItIs()
    {
        var orders = await CreateOrdersAsync([1L, "acme", "north"], [2L, "acme", "south"], [3L, null, "north"], [4L, null, "south"]);
        var label = $"{orders.Schema}.{orders.Name}";
        var missing = new SqlObjectName("warehouse", Unique("nothing"));

        // Another table has a constraint already, whose name is then not free in the schema.
        var other = await CreateOrdersAsync();
        var used = Unique("uq");
        await Controller.ExecuteAsync(new CreateUniqueConstraintCommand(other, used, Customer));

        var repeated = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new CreateUniqueConstraintCommand(orders, Unique("uq"), Customer)));
        var noTable = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new CreateUniqueConstraintCommand(missing, Unique("uq"), Customer)));
        var taken = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new CreateUniqueConstraintCommand(orders, used, [new("region"), new("customer")])));
        await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new CreateUniqueConstraintCommand(orders, Unique("uq"), [new("nothing")])));
        await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new CreateUniqueConstraintCommand(orders, Unique("uq"), [])));

        Assert.Equal(
            $"Cannot keep customer unique in table {label} because some of its rows have the same customer as another row.",
            repeated.Message);
        Assert.Equal($"Cannot keep customer unique in table {missing.Schema}.{missing.Name} because it does not exist.", noTable.Message);
        Assert.StartsWith($"Cannot keep region, customer unique in table {label} because schema 'warehouse' already has", taken.Message);
        Assert.Empty(await UniqueConstraintsAsync(orders));
    }

    [Fact]
    public async Task ADroppedConstraintLetsRowsHoldTheSameAgainAndDroppingOneThatIsNotThereDoesNothing()
    {
        var orders = await CreateOrdersAsync([1L, "acme", "north"]);
        var name = Unique("uq");
        await Controller.ExecuteAsync(new CreateUniqueConstraintCommand(orders, name, Customer));

        var steps = (await Controller.QueryAsync(new PreviewBatchQuery([new DropUniqueConstraintCommand(orders, name)]))).Steps;
        await Controller.ExecuteAsync(new DropUniqueConstraintCommand(orders, name));
        await Controller.ExecuteAsync(new DropUniqueConstraintCommand(orders, name));

        Assert.Equal([$"Drop a unique constraint from table {orders.Schema}.{orders.Name} if it exists"], steps.Select(step => step.Description));
        Assert.Empty(await UniqueConstraintsAsync(orders));
        await Controller.ExecuteAsync(new InsertRowsCommand(orders, OrderColumns, [[2L, "acme", "south"]]));
        Assert.Equal(2, (await CustomersAsync(orders)).Length);
    }
}
