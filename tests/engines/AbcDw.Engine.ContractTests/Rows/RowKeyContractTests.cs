using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>Reading and removing the rows of a table whose key is one of many keys given.</summary>
public abstract class RowKeyContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private static SqlColumnName[] Names(params string[] columns) =>
        columns.Select(column => new SqlColumnName(column)).ToArray();

    private static object?[][] Rows(SqlRowSet rows) => rows.Rows.Select(row => row.ToArray()).ToArray();

    /// <summary>Creates an orders table holding orders 1 to 5.</summary>
    private async Task<SqlObjectName> CreateOrdersAsync()
    {
        var name = new SqlObjectName("warehouse", Unique("orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(name)));
        await Controller.ExecuteAsync(new InsertRowsCommand(
            name,
            Names("order_id", "customer", "amount"),
            [[1L, "Ada", 10m], [2L, "Grace", 20m], [3L, "Ada", 30m], [4L, "Edsger", 40m], [5L, "Barbara", 50m]]));
        return name;
    }

    private async Task<long[]> IdsAsync(SqlObjectName orders) =>
        (await RowsAsync(orders, "order_id")).Select(row => (long)row[0]!).ToArray();

    /// <summary>Creates a table of prices whose key is a region and a code, holding four of them.</summary>
    private async Task<SqlObjectName> CreatePricesAsync()
    {
        var name = new SqlObjectName("warehouse", Unique("prices"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = name,
            Columns =
            [
                new SqlColumn { Name = new("region"), DataKind = SqlDataKind.String, IsNullable = false },
                new SqlColumn { Name = new("code"), DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = new("price"), DataKind = SqlDataKind.Decimal },
            ],
            KeyColumns = [new("region"), new("code")],
        }));
        await Controller.ExecuteAsync(new InsertRowsCommand(
            name, Names("region", "code", "price"), [["north", 1, 1m], ["north", 2, 2m], ["south", 1, 3m], ["south", 3, 4m]]));
        return name;
    }

    // Reading

    [Fact]
    public async Task RowsAreFoundByTheirKeysAndAKeyNoRowHasIsPassedOver()
    {
        var orders = await CreateOrdersAsync();

        var found = await Controller.QueryAsync(new GetRowsByKeyQuery(orders, [[4L], [99L], [2L], [4L]]));

        Assert.Equal(new[] { "order_id", "customer", "amount", "ordered_on" }, ColumnNames(found.Columns));
        Assert.Equal(2, found.TotalRowCount);
        Assert.Equal(
            new object?[][] { [2L, "Grace", 20m, null], [4L, "Edsger", 40m, null] },
            Rows(found).OrderBy(row => (long)row[0]!).ToArray());
    }

    [Fact]
    public async Task OnlyTheColumnsAskedForAreReturnedInTheOrderAsked()
    {
        var orders = await CreateOrdersAsync();

        var found = await Controller.QueryAsync(
            new GetRowsByKeyQuery(orders, [[5]]) { Columns = Names("customer", "order_id") });

        Assert.Equal(new[] { "customer", "order_id" }, ColumnNames(found.Columns));
        Assert.Equal(new object?[][] { ["Barbara", 5L] }, Rows(found));
    }

    [Fact]
    public async Task NoRowsAreFoundWhenNoKeyIsThere()
    {
        var orders = await CreateOrdersAsync();

        var found = await Controller.QueryAsync(new GetRowsByKeyQuery(orders, [[98L], [99L]]));

        Assert.Empty(found.Rows);
        Assert.Equal(0, found.TotalRowCount);
    }

    [Fact]
    public async Task AKeyOfSeveralColumnsIsMatchedAsAWhole()
    {
        var prices = await CreatePricesAsync();

        // North 3 and south 2 each have a region and a code that are there, but not together.
        var found = await Controller.QueryAsync(
            new GetRowsByKeyQuery(prices, [["north", 2], ["north", 3], ["south", 2], ["south", 3]]));

        Assert.Equal(
            new object?[][] { ["north", 2, 2m], ["south", 3, 4m] },
            Rows(found).OrderBy(row => (string)row[0]!, StringComparer.Ordinal).ToArray());
    }

    public static TheoryData<SqlDataKind, object, object> KeysOfEachKind => new()
    {
        { SqlDataKind.Boolean, false, true },
        { SqlDataKind.Int16, (short)1, (short)2 },
        { SqlDataKind.Int32, 10, 20 },
        { SqlDataKind.Int64, 100L, 200L },
        { SqlDataKind.Decimal, 1.5m, 2.25m },
        { SqlDataKind.String, "NO", "SE" },
        { SqlDataKind.Uuid, new Guid(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11), new Guid(2, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11) },
        { SqlDataKind.Date, new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 2) },
        { SqlDataKind.Time, new TimeOnly(8, 0), new TimeOnly(9, 30) },
        { SqlDataKind.DateTime, new DateTime(2026, 1, 5, 10, 0, 0), new DateTime(2026, 1, 5, 10, 0, 1) },
        {
            SqlDataKind.DateTimeOffset,
            new DateTimeOffset(2026, 1, 5, 10, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 1, 5, 12, 0, 0, TimeSpan.FromHours(1))
        },
    };

    [Theory]
    [MemberData(nameof(KeysOfEachKind))]
    public async Task AKeyOfAnyKindFindsItsRowAndRemovesIt(SqlDataKind kind, object first, object second)
    {
        var table = new SqlObjectName("warehouse", Unique("keyed"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = table,
            Columns =
            [
                new SqlColumn { Name = new("k"), DataKind = kind, IsNullable = false },
                new SqlColumn { Name = new("label"), DataKind = SqlDataKind.String },
            ],
            KeyColumns = [new("k")],
        }));
        await Controller.ExecuteAsync(new InsertRowsCommand(table, Names("k", "label"), [[first, "first"], [second, "second"]]));

        var found = await Controller.QueryAsync(new GetRowsByKeyQuery(table, [[second]]) { Columns = Names("label") });
        await Controller.ExecuteAsync(new DeleteRowsByKeyCommand(table, [[first]]));

        Assert.Equal(new object?[][] { ["second"] }, Rows(found));
        Assert.Equal(new object?[][] { ["second"] }, await RowsAsync(table, "label"));
    }

    [Fact]
    public async Task AsManyKeysAsOneQueryTakesAreFoundAndRemovedHoweverWideTheKey()
    {
        // A key of three columns and a thousand keys is more values than some engines take in one statement.
        var table = new SqlObjectName("warehouse", Unique("wide"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = table,
            Columns =
            [
                new SqlColumn { Name = new("a"), DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = new("b"), DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = new("c"), DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = new("label"), DataKind = SqlDataKind.String },
            ],
            KeyColumns = [new("a"), new("b"), new("c")],
        }));
        var keys = Enumerable.Range(0, GetRowsByKeyQuery.MaxKeys)
            .Select(number => new object?[] { number / 100, number % 100, number })
            .ToArray();
        await Controller.ExecuteAsync(new InsertRowsCommand(
            table, Names("a", "b", "c", "label"), keys.Select(key => (object?[])[.. key, $"row {key[2]}"]).ToArray()));

        var found = await Controller.QueryAsync(new GetRowsByKeyQuery(table, keys) { Columns = Names("c") });
        await Controller.ExecuteAsync(new DeleteRowsByKeyCommand(table, keys[1..]));

        Assert.Equal(GetRowsByKeyQuery.MaxKeys, found.TotalRowCount);
        Assert.Equal(Enumerable.Range(0, GetRowsByKeyQuery.MaxKeys), found.Rows.Select(row => (int)row[0]!).Order());
        Assert.Equal(new object?[][] { ["row 0"] }, await RowsAsync(table, "label"));
    }

    [Fact]
    public async Task AColumnNamedLikeTheListOfKeysDoesNotGetInItsWay()
    {
        var table = new SqlObjectName("warehouse", Unique("named"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = table,
            Columns =
            [
                new SqlColumn { Name = new("abcdw_key_0"), DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = new("abcdw_key_1"), DataKind = SqlDataKind.String },
            ],
            KeyColumns = [new("abcdw_key_0")],
        }));
        await Controller.ExecuteAsync(new InsertRowsCommand(
            table, Names("abcdw_key_0", "abcdw_key_1"), [[1, "one"], [2, "two"], [3, "three"]]));

        var found = await Controller.QueryAsync(new GetRowsByKeyQuery(table, [[2]]));
        await Controller.ExecuteAsync(new DeleteRowsByKeyCommand(table, [[1]]));

        Assert.Equal(new object?[][] { [2, "two"] }, Rows(found));
        Assert.Equal(new object?[][] { [2], [3] }, await RowsAsync(table, "abcdw_key_0"));
    }

    [Fact]
    public async Task KeysThatBreakTheRulesAreRefusedBeforeAnythingIsRead()
    {
        var orders = await CreateOrdersAsync();
        var missing = new SqlObjectName("warehouse", Unique("missing"));
        var keyless = new SqlObjectName("warehouse", Unique("keyless"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = keyless,
            Columns = [new SqlColumn { Name = new("label"), DataKind = SqlDataKind.String }],
        }));
        var tooMany = Enumerable.Range(0, GetRowsByKeyQuery.MaxKeys + 1).Select(id => new object?[] { (long)id }).ToArray();

        await Assert.ThrowsAsync<ArgumentException>(() => Controller.QueryAsync(new GetRowsByKeyQuery(orders, [])));
        await Assert.ThrowsAsync<ArgumentException>(() => Controller.QueryAsync(new GetRowsByKeyQuery(orders, tooMany)));
        await Assert.ThrowsAsync<ArgumentException>(() => Controller.QueryAsync(new GetRowsByKeyQuery(orders, [[1L, 2L]])));
        await Assert.ThrowsAsync<ArgumentException>(() => Controller.QueryAsync(new GetRowsByKeyQuery(orders, [[null]])));
        await Assert.ThrowsAsync<ArgumentException>(() => Controller.QueryAsync(new GetRowsByKeyQuery(orders, [["one"]])));
        await Assert.ThrowsAsync<ArgumentException>(() => Controller.QueryAsync(
            new GetRowsByKeyQuery(orders, [[1L]]) { Columns = Names("nope") }));
        await Assert.ThrowsAsync<ArgumentException>(() => Controller.QueryAsync(new GetRowsByKeyQuery(keyless, [["a"]])));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Controller.QueryAsync(new GetRowsByKeyQuery(missing, [[1L]])));

        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(new DeleteRowsByKeyCommand(orders, [])));
        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(new DeleteRowsByKeyCommand(orders, tooMany)));
        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(new DeleteRowsByKeyCommand(orders, [["one"]])));
        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(new DeleteRowsByKeyCommand(keyless, [["a"]])));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new DeleteRowsByKeyCommand(missing, [[1L]])));
        Assert.Equal(new[] { 1L, 2L, 3L, 4L, 5L }, await IdsAsync(orders));
    }

    // Removing

    [Fact]
    public async Task RowsAreRemovedByTheirKeysAndAKeyNoRowHasIsPassedOver()
    {
        var orders = await CreateOrdersAsync();

        await Controller.ExecuteAsync(new DeleteRowsByKeyCommand(orders, [[2L], [99L], [4L]]));

        Assert.Equal(new[] { 1L, 3L, 5L }, await IdsAsync(orders));
    }

    [Fact]
    public async Task RowsWithAKeyOfSeveralColumnsAreRemovedByTheWholeOfIt()
    {
        var prices = await CreatePricesAsync();

        await Controller.ExecuteAsync(new DeleteRowsByKeyCommand(prices, [["north", 1], ["south", 2], ["south", 3]]));

        Assert.Equal(
            new object?[][] { ["north", 2], ["south", 1] },
            await RowsAsync(prices, "region", "code"));
    }

    [Fact]
    public async Task NothingIsRemovedWhenAForeignKeyRefersToOneOfTheRows()
    {
        var customers = new SqlObjectName("warehouse", Unique("customers"));
        var invoices = new SqlObjectName("warehouse", Unique("invoices"));
        var foreignKey = Unique("fk_customer");
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = customers,
            Columns = [new SqlColumn { Name = new("code"), DataKind = SqlDataKind.String, IsNullable = false }],
            KeyColumns = [new("code")],
        }));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = invoices,
            Columns =
            [
                new SqlColumn { Name = new("invoice_id"), DataKind = SqlDataKind.Int64, IsNullable = false },
                new SqlColumn { Name = new("customer"), DataKind = SqlDataKind.String },
            ],
            KeyColumns = [new("invoice_id")],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = foreignKey,
                    Columns = [new("customer")],
                    ReferencedTable = customers,
                    ReferencedColumns = [new("code")],
                },
            ],
        }));
        await Controller.ExecuteAsync(new InsertRowsCommand(customers, Names("code"), [["ACME"], ["BOLT"], ["CRUX"]]));
        await Controller.ExecuteAsync(new InsertRowsCommand(invoices, Names("invoice_id", "customer"), [[1L, "BOLT"]]));

        var refusal = await AssertBreaksAsync(SqlConstraintKind.StillReferenced, () => Controller.ExecuteAsync(
            new DeleteRowsByKeyCommand(customers, [["ACME"], ["BOLT"], ["CRUX"]])));

        Assert.Equal(foreignKey, refusal.ConstraintName);
        Assert.Equal(invoices, refusal.OtherTable);
        Assert.Equal(new object?[][] { ["ACME"], ["BOLT"], ["CRUX"] }, await RowsAsync(customers, "code"));
    }

    // In a batch

    [Fact]
    public async Task InsideABatchRowsAreFoundAndRemovedAsTheBatchHasLeftThem()
    {
        var orders = await CreateOrdersAsync();

        await using (var batch = await Controller.BeginBatchAsync())
        {
            await batch.ExecuteAsync(new InsertRowsCommand(orders, Names("order_id", "customer"), [[6L, "Tony"]]));
            var added = await batch.QueryAsync(new GetRowsByKeyQuery(orders, [[6L], [1L]]) { Columns = Names("order_id") });
            await batch.ExecuteAsync(new DeleteRowsByKeyCommand(orders, [[1L], [6L]]));
            var removed = await batch.QueryAsync(new GetRowsByKeyQuery(orders, [[6L], [1L], [2L]]) { Columns = Names("order_id") });

            Assert.Equal(new[] { 1L, 6L }, added.Rows.Select(row => (long)row[0]!).Order());
            Assert.Equal(new object?[][] { [2L] }, Rows(removed));
        }

        // The batch was not committed, so the table is as it was.
        Assert.Equal(new[] { 1L, 2L, 3L, 4L, 5L }, await IdsAsync(orders));
    }

    [Fact]
    public async Task RemovingByKeyIsDescribedInAPreviewAndRemovesNothingThere()
    {
        var orders = await CreateOrdersAsync();

        var preview = await Controller.QueryAsync(
            new PreviewBatchQuery([new DeleteRowsByKeyCommand(orders, [[1L], [2L]])]));

        Assert.True(preview.WouldSucceed);
        var step = Assert.Single(preview.Steps);
        Assert.Equal(
            $"Delete the rows of table {orders.Schema}.{orders.Name} whose key is one of the 2 keys given", step.Description);
        Assert.StartsWith("DELETE FROM", Assert.Single(step.Statements));
        Assert.Equal(new[] { 1L, 2L, 3L, 4L, 5L }, await IdsAsync(orders));
    }
}
