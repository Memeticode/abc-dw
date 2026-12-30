using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Adding rows as they arrive, however many there are, with a <see cref="BulkInsertRowsCommand"/>:
/// the rows are held to what an <see cref="InsertRowsCommand"/> holds its rows to, and are
/// stored as that command stores them.
/// </summary>
public abstract class BulkInsertContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private static SqlColumnName[] Names(params string[] columns) =>
        columns.Select(column => new SqlColumnName(column)).ToArray();

    private static readonly SqlColumnName[] OrderColumns = Names("order_id", "customer", "amount");

    /// <summary>Rows that arrive one at a time.</summary>
    private static async IAsyncEnumerable<IReadOnlyList<object?>> Arriving(IEnumerable<object?[]> rows)
    {
        foreach (var row in rows)
        {
            await Task.Yield();
            yield return row;
        }
    }

    /// <summary>Rows that arrive one at a time, until reading them fails.</summary>
    private static async IAsyncEnumerable<IReadOnlyList<object?>> ArrivingUntilItFails(
        IEnumerable<object?[]> rows, Exception failure)
    {
        await foreach (var row in Arriving(rows))
        {
            yield return row;
        }

        throw failure;
    }

    private async Task<SqlObjectName> CreateOrdersAsync()
    {
        var name = new SqlObjectName("warehouse", Unique("orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(name)));
        return name;
    }

    private Task<object?[][]> OrdersAsync(SqlObjectName orders) => RowsAsync(orders, "order_id", "customer", "amount");

    private Task BulkInsertAsync(SqlObjectName table, SqlColumnName[] columns, params object?[][] rows) =>
        Controller.ExecuteAsync(new BulkInsertRowsCommand(table, columns, Arriving(rows)));

    [Fact]
    public async Task RowsWithValuesOfEveryKindAreStoredAsAnInsertStoresThem()
    {
        var kindColumns = Kinds.Select(kind => $"c_{kind}").ToArray();
        var table = new SqlObjectName("warehouse", Unique("all_kinds"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = table,
            Columns = Kinds
                .Select(kind => new SqlColumn { Name = new($"c_{kind}"), DataKind = kind })
                .Prepend(new SqlColumn { Name = new("id"), DataKind = SqlDataKind.Int64, IsNullable = false })
                .ToArray(),
            KeyColumns = [new("id")],
        }));
        var columns = Names(["id", .. kindColumns]);
        object?[][] values = [OneOfEachKind(1), OneOfEachKind(2), Kinds.Select(_ => (object?)null).ToArray()];

        // The same values go in both ways, under keys 1 to 3 and 11 to 13.
        await Controller.ExecuteAsync(new InsertRowsCommand(
            table, columns, values.Select((row, index) => (object?[])[index + 1L, .. row]).ToArray()));
        await BulkInsertAsync(table, columns, values.Select((row, index) => (object?[])[index + 11L, .. row]).ToArray());

        var stored = await RowsAsync(table, kindColumns);
        Assert.Equal(6, stored.Length);
        Assert.Equal(stored[..3], stored[3..]);
        Assert.All(stored[5], Assert.Null);
    }

    public static TheoryData<string, SqlDataKind, object> AwkwardValues => new()
    {
        { "text with a tab, the ends of lines, and backslashes", SqlDataKind.String, "a\tb\r\nc\\d\\N\n\\.\n\"e\", 'f'" },
        { "text of no length", SqlDataKind.String, "" },
        { "text beyond ASCII", SqlDataKind.String, "Ærø, 東京, 🙂" },
        { "a negative number with many digits", SqlDataKind.Decimal, -1234567890.0123456789m },
        { "a number below nothing", SqlDataKind.Int64, long.MinValue },
        { "a small floating-point number", SqlDataKind.Float64, 1.2345678901234567e-300 },
        { "a single-precision number", SqlDataKind.Float32, 0.1f },
        { "a date long ago", SqlDataKind.Date, new DateOnly(1, 1, 1) },
        { "a time with a part of a second", SqlDataKind.Time, new TimeOnly(23, 59, 59, 123, 456) },
        { "a date and time with a part of a second", SqlDataKind.DateTime, new DateTime(2026, 3, 31, 13, 45, 0, 123, 456) },
        {
            "an instant written with an offset", SqlDataKind.DateTimeOffset,
            new DateTimeOffset(2026, 3, 31, 13, 45, 0, 123, TimeSpan.FromHours(5.5))
        },
        { "no bytes", SqlDataKind.Binary, Array.Empty<byte>() },
        { "bytes of every size", SqlDataKind.Binary, new byte[] { 0, 1, 127, 128, 255 } },
        { "JSON with text that needs care", SqlDataKind.JSON, """{"path": "C:\\temp\\x", "note": "a\tb"}""" },
    };

    [Theory]
    [MemberData(nameof(AwkwardValues))]
    public async Task AwkwardValueIsStoredAsAnInsertStoresIt(string scenario, SqlDataKind kind, object value)
    {
        _ = scenario;
        var table = new SqlObjectName("warehouse", Unique("awkward"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = table,
            Columns =
            [
                new SqlColumn { Name = new("id"), DataKind = SqlDataKind.Int64, IsNullable = false },
                new SqlColumn { Name = new("held"), DataKind = kind },
            ],
            KeyColumns = [new("id")],
        }));

        await Controller.ExecuteAsync(new InsertRowsCommand(table, Names("id", "held"), [[1L, value]]));
        await BulkInsertAsync(table, Names("id", "held"), [2L, value]);

        var stored = await RowsAsync(table, "held");
        Assert.NotNull(stored[0][0]);
        Assert.Equal(stored[0][0], stored[1][0]);
    }

    [Fact]
    public async Task ManyRowsArriveAndAllAreAdded()
    {
        var orders = await CreateOrdersAsync();
        const int count = 25_000;

        await Controller.ExecuteAsync(new BulkInsertRowsCommand(
            orders,
            OrderColumns,
            Arriving(Enumerable.Range(1, count).Select(i => new object?[] { (long)i, $"customer {i}", i * 1.5m }))));

        var result = await Controller.QueryAsync(new GetRowsQuery(orders, limit: 1)
        {
            Sorts = [new SqlSort(new("order_id"), Descending: true)],
        });
        Assert.Equal(count, result.TotalRowCount);
        Assert.Equal(new object?[] { (long)count, $"customer {count}", count * 1.5m, null }, result.Rows[0]);
    }

    [Fact]
    public async Task NoRowsAddNone()
    {
        var orders = await CreateOrdersAsync();

        await BulkInsertAsync(orders, OrderColumns);

        Assert.Empty(await OrdersAsync(orders));
    }

    [Fact]
    public async Task ColumnLeftOutHoldsNull()
    {
        var orders = await CreateOrdersAsync();

        await BulkInsertAsync(orders, Names("order_id"), [9L]);

        Assert.Equal(new object?[] { 9L, null, null }, Assert.Single(await OrdersAsync(orders)));
    }

    [Fact]
    public async Task RowThatIsRefusedWhenItIsReadSaysWhichRowItWasAndNoRowIsAdded()
    {
        var orders = await CreateOrdersAsync();
        await Engine.InsertRowsAsync(orders, ["order_id", "customer"], [1L, "Ada"]);

        var refusal = await Assert.ThrowsAsync<ArgumentException>(() => BulkInsertAsync(
            orders, OrderColumns, [7L, "Alan", 1m], [8L, "Edsger", 2m], [9L, 42, 3m], [10L, "Barbara", 4m]));

        Assert.Contains("Row 3 ", refusal.Message);
        Assert.Contains("customer", refusal.Message);
        Assert.Single(await OrdersAsync(orders));
    }

    [Fact]
    public async Task RowWithTooFewValuesIsRefused()
    {
        var orders = await CreateOrdersAsync();

        var refusal = await Assert.ThrowsAsync<ArgumentException>(
            () => BulkInsertAsync(orders, OrderColumns, [7L, "Alan", 1m], [8L, "Edsger"]));

        Assert.Contains("Row 2 ", refusal.Message);
        Assert.Empty(await OrdersAsync(orders));
    }

    [Fact]
    public async Task FailureOfReadingTheRowsIsPassedOnAsItIsAndNoRowIsAdded()
    {
        var orders = await CreateOrdersAsync();
        var failure = new InvalidDataException("Line 3 of the file ends in the middle of a value.");

        var passedOn = await Assert.ThrowsAsync<InvalidDataException>(() => Controller.ExecuteAsync(
            new BulkInsertRowsCommand(
                orders,
                OrderColumns,
                ArrivingUntilItFails([[7L, "Alan", 1m], [8L, "Edsger", 2m]], failure))));

        Assert.Same(failure, passedOn);
        Assert.Empty(await OrdersAsync(orders));
    }

    public static TheoryData<string, string[]> InvalidColumns => new()
    {
        { "unknown column", ["order_id", "missing"] },
        { "column named twice", ["order_id", "order_id"] },
        { "no columns", [] },
        { "column that does not allow null left out", ["customer"] },
    };

    [Theory]
    [MemberData(nameof(InvalidColumns))]
    public async Task ColumnsThatAnInsertRefusesAreRefused(string scenario, string[] columns)
    {
        _ = scenario;
        var orders = await CreateOrdersAsync();

        await Assert.ThrowsAsync<ArgumentException>(
            () => BulkInsertAsync(orders, Names(columns), columns.Select(_ => (object?)"x").ToArray()));

        Assert.Empty(await OrdersAsync(orders));
    }

    [Fact]
    public async Task TableThatDoesNotExistIsRefused()
    {
        var missing = new SqlObjectName("warehouse", Unique("missing"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => BulkInsertAsync(missing, OrderColumns, [1L, "Ada", 1m]));
    }

    [Fact]
    public async Task RowThatRepeatsAKeyIsRefusedAsBreakingTheKeyAndNoRowIsAdded()
    {
        var orders = await CreateOrdersAsync();
        await Engine.InsertRowsAsync(orders, ["order_id", "customer"], [1L, "Ada"]);

        var refusal = await AssertBreaksAsync(SqlConstraintKind.DuplicateKey, () => BulkInsertAsync(
            orders, OrderColumns, [7L, "Alan", 1m], [8L, "Edsger", 2m], [1L, "Again", 3m]));

        Assert.Contains("order_id", refusal.Message);
        Assert.Single(await OrdersAsync(orders));
    }

    [Fact]
    public async Task RowThatRefersToARowThatIsNotThereIsRefusedAsBreakingTheForeignKey()
    {
        var orders = await CreateOrdersAsync();
        await Engine.InsertRowsAsync(orders, ["order_id", "customer"], [1L, "Ada"]);
        var lines = new SqlObjectName("warehouse", Unique("lines"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = lines,
            Columns =
            [
                new SqlColumn { Name = new("line_id"), DataKind = SqlDataKind.Int64, IsNullable = false },
                new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.Int64 },
            ],
            KeyColumns = [new("line_id")],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = Unique("fk_order"),
                    Columns = [new("order_id")],
                    ReferencedTable = orders,
                    ReferencedColumns = [new("order_id")],
                },
            ],
        }));

        await AssertBreaksAsync(SqlConstraintKind.MissingReferencedRow, () => BulkInsertAsync(
            lines, Names("line_id", "order_id"), [1L, 1L], [2L, 99L]));

        Assert.Empty(await RowsAsync(lines, "line_id"));
    }

    [Fact]
    public async Task TriggerOfTheTableSeesTheRows()
    {
        var orders = await CreateOrdersAsync();
        var log = new SqlObjectName("warehouse", Unique("log"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = log,
            Columns = [new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.Int64 }],
        }));
        await Controller.ExecuteAsync(new CreateOrReplaceTriggerCommand(new SqlTrigger
        {
            Name = new SqlObjectName("warehouse", Unique("tr")),
            Table = orders,
            Events = SqlTriggerEvents.Insert,
            // This statement happens to be valid on every engine.
            Definition = $"INSERT INTO {log.Schema}.{log.Name} (order_id) SELECT order_id FROM inserted;",
        }));

        await BulkInsertAsync(orders, OrderColumns, [1L, "Ada", 1m], [2L, "Grace", 2m]);

        Assert.Equal(
            new[] { 1L, 2L }, (await RowsAsync(log, "order_id")).Select(row => (long)row[0]!).Order().ToArray());
    }

    [Fact]
    public async Task InsideABatchTheRowsAreSeenAndAreUndoneWithIt()
    {
        var orders = await CreateOrdersAsync();

        await using (var batch = await Controller.BeginBatchAsync(statementTimeout: TimeSpan.FromMinutes(5)))
        {
            await batch.ExecuteAsync(new BulkInsertRowsCommand(
                orders, OrderColumns, Arriving([[1L, "Ada", 1m], [2L, "Grace", 2m]])));
            await batch.ExecuteAsync(new InsertRowsCommand(orders, OrderColumns, [[3L, "Alan", 3m]]));

            Assert.Equal(3, (await batch.QueryAsync(new GetRowsQuery(orders, limit: 10))).TotalRowCount);
        }

        Assert.Empty(await OrdersAsync(orders));
    }

    [Fact]
    public async Task InsideABatchThatIsCommittedTheRowsAreKept()
    {
        var orders = await CreateOrdersAsync();

        await using (var batch = await Controller.BeginBatchAsync())
        {
            await batch.ExecuteAsync(new BulkInsertRowsCommand(
                orders, OrderColumns, Arriving([[1L, "Ada", 1m], [2L, "Grace", 2m]])));
            await batch.CommitAsync();
        }

        Assert.Equal(2, (await OrdersAsync(orders)).Length);
    }

    [Fact]
    public async Task RefusalInsideABatchUndoesTheBatch()
    {
        var orders = await CreateOrdersAsync();

        await using var batch = await Controller.BeginBatchAsync();
        await batch.ExecuteAsync(new InsertRowsCommand(orders, OrderColumns, [[1L, "Ada", 1m]]));
        await AssertBreaksAsync(SqlConstraintKind.DuplicateKey, () => batch.ExecuteAsync(
            new BulkInsertRowsCommand(orders, OrderColumns, Arriving([[2L, "Grace", 2m], [1L, "Again", 3m]]))));

        await Assert.ThrowsAsync<InvalidOperationException>(() => batch.CommitAsync());
        Assert.Empty(await OrdersAsync(orders));
    }

    [Fact]
    public async Task PreviewReadsTheRowsSaysWhatItWouldDoAndKeepsNone()
    {
        var orders = await CreateOrdersAsync();

        var preview = await Controller.QueryAsync(new PreviewBatchQuery(
        [
            new BulkInsertRowsCommand(orders, OrderColumns, Arriving([[1L, "Ada", 1m], [2L, "Grace", 2m]])),
        ]));

        Assert.Null(preview.Failure);
        var step = Assert.Single(preview.Steps);
        Assert.Equal($"Insert the rows that arrive into table {orders.Schema}.{orders.Name}", step.Description);
        Assert.NotEmpty(step.Statements);
        Assert.Empty(await OrdersAsync(orders));
    }
}
