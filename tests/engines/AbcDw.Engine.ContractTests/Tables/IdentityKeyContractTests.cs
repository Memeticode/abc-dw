using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Giving an existing table an identity column as its key: the rows it holds are numbered, the
/// column becomes the key, and the columns that were the key stay unique.
/// </summary>
public abstract class IdentityKeyContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private static readonly SqlColumn OrderKey = new()
    {
        Name = new("order_key"),
        DataKind = SqlDataKind.Int64,
        IsNullable = false,
        IsIdentity = true,
    };

    private static readonly SqlColumnName[] OrderId = [new("order_id")];

    /// <summary>An orders table whose key is <c>order_id</c>, in a schema of its own, with the orders that are given.</summary>
    private async Task<SqlObjectName> CreateOrdersAsync(params object?[][] orders)
    {
        var schema = Unique("keyed");
        var table = new SqlObjectName(schema, "orders");
        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(table)));
        if (orders.Length > 0)
        {
            await Engine.InsertRowsAsync(table, ["order_id", "customer"], orders);
        }

        return table;
    }

    private async Task<Dictionary<long, long>> KeysByOrderAsync(SqlObjectName table) =>
        (await RowsAsync(table, "order_id", "order_key")).ToDictionary(row => (long)row[0]!, row => (long)row[1]!);

    [Fact]
    public async Task TheRowsAreNumberedTheColumnBecomesTheKeyAndTheFormerKeyStaysUnique()
    {
        var orders = await CreateOrdersAsync([10L, "acme"], [20L, "globex"], [30L, "acme"]);

        await Controller.ExecuteAsync(new AddIdentityKeyCommand(orders, OrderKey, OrderId));

        // The column comes after the ones the table had, and is its key.
        var table = (await Controller.QueryAsync(new GetTableQuery(orders)))!;
        Assert.Equal(["order_id", "customer", "amount", "ordered_on", "order_key"], ColumnNames(table.Columns));
        Assert.True(table.Columns[^1].IsIdentity);
        Assert.Equal((SqlDataKind.Int64, false), (table.Columns[^1].DataKind, table.Columns[^1].IsNullable));
        Assert.Equal([OrderKey.Name], table.KeyColumns);

        // Every row that was there has a number, from 1, and the rows are otherwise as they were.
        var keys = await KeysByOrderAsync(orders);
        Assert.Equal([10L, 20L, 30L], keys.Keys.Order());
        Assert.Equal([1L, 2L, 3L], keys.Values.Order());

        // What was the key is unique by a constraint of its own, and still never empty.
        var constraints = (await Controller.QueryAsync(new GetRelationConstraintsQuery(orders)))!;
        Assert.Contains(constraints, each => each.Kind is SqlRelationConstraintKind.PrimaryKey && each.Columns.SequenceEqual(["order_key"]));
        Assert.Contains(constraints, each => each.Kind is SqlRelationConstraintKind.Unique && each.Columns.SequenceEqual(["order_id"]));
        Assert.False(table.Columns[0].IsNullable);
        await Assert.ThrowsAnyAsync<Exception>(() => Controller.ExecuteAsync(
            new InsertRowsCommand(orders, [new("order_id"), new("customer")], [[10L, "again"]])));
        Assert.Equal(3, (await RowsAsync(orders, "order_id")).Length);

        // A row that is added gets the next number.
        await Controller.ExecuteAsync(new InsertRowsCommand(orders, [new("order_id"), new("customer")], [[40L, "initech"]]));
        Assert.True((await KeysByOrderAsync(orders))[40] > 3);
    }

    [Fact]
    public async Task AKeyOfSeveralColumnsStaysUniqueInItsOrderAndAnEmptyTableIsGivenAKeyToo()
    {
        var schema = Unique("keyed");
        var lines = new SqlObjectName(schema, "lines");
        SqlColumnName[] key = [new("order_id"), new("line_no")];
        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = lines,
            Columns =
            [
                new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.Int64, IsNullable = false },
                new SqlColumn { Name = new("line_no"), DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = new("product"), DataKind = SqlDataKind.String, MaxLength = 40 },
            ],
            KeyColumns = key,
        }));
        var command = new AddIdentityKeyCommand(
            lines, new SqlColumn { Name = new("line_key"), DataKind = SqlDataKind.Int64, IsIdentity = true }, key);

        var preview = await Controller.QueryAsync(new PreviewBatchQuery([command]));
        var untouched = (await Controller.QueryAsync(new GetTableQuery(lines)))!;
        await Controller.ExecuteAsync(command);

        // It is shown as the change it would make, which then changes nothing.
        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        Assert.Equal(
            [$"Add identity column line_key to table {schema}.lines and make it the key in place of order_id, line_no, which stay unique"],
            preview.Steps.Select(step => step.Description));
        Assert.Equal(key, untouched.KeyColumns);
        Assert.DoesNotContain(untouched.Columns, column => column.IsIdentity);

        var constraints = (await Controller.QueryAsync(new GetRelationConstraintsQuery(lines)))!;
        Assert.Contains(constraints, each => each.Kind is SqlRelationConstraintKind.Unique && each.Columns.SequenceEqual(["order_id", "line_no"]));
        Assert.Equal([new SqlColumnName("line_key")], (await Controller.QueryAsync(new GetTableQuery(lines)))!.KeyColumns);

        // The first row of a table that held none gets the first number.
        await Controller.ExecuteAsync(new InsertRowsCommand(lines, [.. key, new("product")], [[1L, 1, "bolt"]]));
        Assert.Equal([[1L]], await RowsAsync(lines, "line_key"));
    }

    [Fact]
    public async Task ATableThatCannotBeGivenTheKeyIsRefusedAndLeftAsItIs()
    {
        var orders = await CreateOrdersAsync([10L, "acme"]);
        var missing = new SqlObjectName(orders.Schema, "nothing");
        var unkeyed = new SqlObjectName(orders.Schema, "unkeyed");
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = unkeyed,
            Columns = [new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.Int64, IsNullable = false }],
        }));
        SqlColumn Named(string name, bool isIdentity = true) =>
            new() { Name = new(name), DataKind = SqlDataKind.Int64, IsNullable = false, IsIdentity = isIdentity };
        var cannot = $"Cannot give table {orders.Schema}.orders the identity column";

        var noTable = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new AddIdentityKeyCommand(missing, OrderKey, OrderId)));
        var taken = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new AddIdentityKeyCommand(orders, Named("Customer"), OrderId)));
        var otherKey = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new AddIdentityKeyCommand(orders, OrderKey, [new("customer")])));
        var noKey = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new AddIdentityKeyCommand(unkeyed, OrderKey, OrderId)));
        var noIdentity = await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new AddIdentityKeyCommand(orders, Named("order_key", isIdentity: false), OrderId)));

        Assert.Equal(
            $"Cannot give table {orders.Schema}.nothing the identity column 'order_key' as its key because the table does not exist.",
            noTable.Message);
        Assert.Equal($"{cannot} 'Customer' as its key because it has a column of that name already.", taken.Message);
        Assert.Equal($"{cannot} 'order_key' as its key because its key is order_id, and not customer.", otherKey.Message);
        Assert.Equal(
            $"Cannot give table {orders.Schema}.unkeyed the identity column 'order_key' as its key because it has no key " +
            "whose columns are to stay unique.",
            noKey.Message);
        Assert.Equal($"{cannot} 'order_key' as its key because the column is not an identity column.", noIdentity.Message);

        // Given once, a table has its identity column and takes no other.
        await Controller.ExecuteAsync(new AddIdentityKeyCommand(orders, OrderKey, OrderId));
        var twice = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new AddIdentityKeyCommand(orders, Named("other_key"), [OrderKey.Name])));
        Assert.Equal($"{cannot} 'other_key' as its key because it has an identity column already, 'order_key'.", twice.Message);
        Assert.Equal(
            ["order_id", "customer", "amount", "ordered_on", "order_key"],
            ColumnNames((await Controller.QueryAsync(new GetTableQuery(orders)))!.Columns));
    }
}
