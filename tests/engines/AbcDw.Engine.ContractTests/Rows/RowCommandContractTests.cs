using System.Data.Common;
using System.Text.Json;
using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>Adding, changing, and removing rows.</summary>
public abstract class RowCommandContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private static SqlColumnName[] Names(params string[] columns) =>
        columns.Select(column => new SqlColumnName(column)).ToArray();

    private static SqlFilter Is(string column, object value) => new(new(column), SqlFilterOperator.Equal, value);

    private static SqlColumnValue Set(string column, object? value) => new(new(column), value);

    /// <summary>Creates an orders table holding orders 1 (Ada), 2 (Grace), and 3 (Ada).</summary>
    private async Task<SqlObjectName> CreateOrdersAsync()
    {
        var name = new SqlObjectName("warehouse", Unique("orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(name)));
        await Controller.ExecuteAsync(new InsertRowsCommand(
            name,
            Names("order_id", "customer", "amount"),
            [[1L, "Ada", 10m], [2L, "Grace", 20m], [3L, "Ada", 30m]]));
        return name;
    }

    private Task<object?[][]> OrdersAsync(SqlObjectName orders) => RowsAsync(orders, "order_id", "customer", "amount");

    /// <summary>One value of every data kind, in the order of <see cref="SqlDataKind"/>.</summary>
    private static object[] OneOfEachKind(int seed) =>
    [
        seed % 2 == 0,
        (short)(seed + 1),
        seed + 2,
        seed + 3L,
        seed + 0.5f,
        seed + 0.25,
        seed + 12.34m,
        $"text {seed}",
        new Guid(seed, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11),
        new byte[] { 1, 2, (byte)seed },
        new DateOnly(2026, 1, 1).AddDays(seed),
        new TimeOnly(12, 30, seed),
        new DateTime(2026, 1, 5, 10, 0, seed),
        new DateTimeOffset(2026, 1, 5, 10, 0, seed, TimeSpan.Zero),
        $$"""{"seed": {{seed}}}""",
    ];

    private static readonly SqlDataKind[] Kinds = Enum.GetValues<SqlDataKind>();

    private async Task<SqlObjectName> CreateAllKindsAsync()
    {
        var name = new SqlObjectName("warehouse", Unique("all_kinds"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = name,
            Columns = Kinds
                .Select(kind => new SqlColumn { Name = new($"c_{kind}"), DataKind = kind })
                .Prepend(new SqlColumn { Name = new("id"), DataKind = SqlDataKind.Int64, IsNullable = false })
                .ToArray(),
            KeyColumns = [new("id")],
        }));
        return name;
    }

    private static readonly string[] KindColumns = Kinds.Select(kind => $"c_{kind}").ToArray();

    /// <summary>Checks one stored row of the all-kinds table against the values it was given.</summary>
    private static void AssertSameValues(object[] expected, object?[] actual)
    {
        var json = Array.IndexOf(Kinds, SqlDataKind.JSON);
        for (var i = 0; i < expected.Length; i++)
        {
            if (i == json)
            {
                // Each engine formats stored JSON its own way, so the documents are compared.
                Assert.Equal(
                    JsonDocument.Parse((string)expected[i]).RootElement.GetProperty("seed").GetInt32(),
                    JsonDocument.Parse((string)actual[i]!).RootElement.GetProperty("seed").GetInt32());
            }
            else
            {
                Assert.Equal(expected[i], actual[i]);
            }
        }
    }

    // Insert

    [Fact]
    public async Task InsertedRowsReadBackWithValuesOfEveryKind()
    {
        var table = await CreateAllKindsAsync();
        var first = OneOfEachKind(1);
        var second = OneOfEachKind(2);

        await Controller.ExecuteAsync(new InsertRowsCommand(
            table,
            Names(["id", .. KindColumns]),
            [[1L, .. first], [2L, .. second], [3L, .. Kinds.Select(_ => (object?)null)]]));

        var rows = await RowsAsync(table, KindColumns);
        Assert.Equal(3, rows.Length);
        AssertSameValues(first, rows[0]);
        AssertSameValues(second, rows[1]);
        Assert.All(rows[2], Assert.Null);
    }

    [Fact]
    public async Task ColumnLeftOutOfAnInsertHoldsNull()
    {
        var orders = await CreateOrdersAsync();

        await Controller.ExecuteAsync(new InsertRowsCommand(orders, Names("order_id"), [[9L]]));

        Assert.Equal(new object?[] { 9L, null, null }, (await OrdersAsync(orders))[3]);
    }

    [Fact]
    public async Task InsertThatTheDatabaseRefusesAddsNoRowsAtAll()
    {
        var orders = await CreateOrdersAsync();

        // The last row repeats an existing key.
        await AssertBreaksAsync(SqlConstraintKind.DuplicateKey, () => Controller.ExecuteAsync(new InsertRowsCommand(
            orders, Names("order_id", "customer"), [[7L, "Alan"], [8L, "Edsger"], [1L, "Again"]])));

        Assert.Equal(3, (await OrdersAsync(orders)).Length);
    }

    [Fact]
    public async Task ThousandRowsAreInsertedByOneCommand()
    {
        var orders = await CreateOrdersAsync();
        var rows = Enumerable.Range(100, InsertRowsCommand.MaxRows)
            .Select(i => new object?[] { (long)i, $"customer {i}", i * 1.5m, new DateOnly(2026, 1, 1).AddDays(i) })
            .ToArray();

        await Controller.ExecuteAsync(
            new InsertRowsCommand(orders, Names("order_id", "customer", "amount", "ordered_on"), rows));

        var result = await Controller.QueryAsync(new GetRowsQuery(orders, limit: 1));
        Assert.Equal(InsertRowsCommand.MaxRows + 3, result.TotalRowCount);
    }

    public static TheoryData<string, string[], object?[][]> InvalidInserts => new()
    {
        { "unknown column", ["order_id", "missing"], [[7L, "x"]] },
        { "column named twice", ["order_id", "order_id"], [[7L, 7L]] },
        { "no columns", [], [[]] },
        { "column that does not allow null left out", ["customer"], [["Alan"]] },
        { "null for a column that does not allow it", ["order_id", "customer"], [[null, "Alan"]] },
        { "value of the wrong type", ["order_id", "customer"], [[7L, 42]] },
        { "text for a number", ["order_id"], [["seven"]] },
        { "number too large for the column", ["order_id", "customer"], [[7L, "ok"], [decimal.MaxValue, "big"]] },
        { "row with too few values", ["order_id", "customer"], [[7L]] },
        { "no rows", ["order_id"], [] },
        {
            "too many rows", ["order_id"],
            Enumerable.Range(100, InsertRowsCommand.MaxRows + 1).Select(i => new object?[] { (long)i }).ToArray()
        },
    };

    [Theory]
    [MemberData(nameof(InvalidInserts))]
    public async Task InvalidInsertIsRejectedBeforeAnyRowIsAdded(string reason, string[] columns, object?[][] rows)
    {
        var orders = await CreateOrdersAsync();

        await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new InsertRowsCommand(orders, Names(columns), rows)));
        await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new UpsertRowsCommand(orders, Names(columns), rows)));

        Assert.True(3 == (await OrdersAsync(orders)).Length, reason);
    }

    [Fact]
    public async Task RowCommandsOnAMissingTableAreRejected()
    {
        var missing = new SqlObjectName("warehouse", Unique("missing"));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new InsertRowsCommand(missing, Names("id"), [[1L]])));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new UpsertRowsCommand(missing, Names("id"), [[1L]])));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new UpdateRowsCommand(missing, [Set("id", 1L)]) { AllRows = true }));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new DeleteRowsCommand(missing) { AllRows = true }));
    }

    // Update

    [Fact]
    public async Task UpdateChangesTheNamedColumnsOfTheMatchingRowsOnly()
    {
        var orders = await CreateOrdersAsync();

        await Controller.ExecuteAsync(new UpdateRowsCommand(orders, [Set("customer", "Lovelace"), Set("amount", null)])
        {
            Filters = [Is("customer", "Ada")],
        });

        Assert.Equal(
            new object?[][]
            {
                new object?[] { 1L, "Lovelace", null },
                new object?[] { 2L, "Grace", 20m },
                new object?[] { 3L, "Lovelace", null },
            },
            await OrdersAsync(orders));
    }

    [Fact]
    public async Task UpdateNeedsEveryFilterToMatch()
    {
        var orders = await CreateOrdersAsync();

        await Controller.ExecuteAsync(new UpdateRowsCommand(orders, [Set("amount", 99)])
        {
            Filters = [Is("customer", "Ada"), new SqlFilter(new("order_id"), SqlFilterOperator.GreaterThan, 1)],
            ExpectedRowCount = 1,
        });

        Assert.Equal(new object?[] { 10m, 20m, 99m }, (await OrdersAsync(orders)).Select(row => row[2]));
    }

    [Fact]
    public async Task UpdateOfAllRowsHasToBeAskedForOutright()
    {
        var orders = await CreateOrdersAsync();

        await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new UpdateRowsCommand(orders, [Set("customer", "Everyone")])));
        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(
            new UpdateRowsCommand(orders, [Set("customer", "Everyone")]) { AllRows = true, Filters = [Is("order_id", 1)] }));
        Assert.DoesNotContain("Everyone", (await OrdersAsync(orders)).Select(row => row[1]));

        await Controller.ExecuteAsync(
            new UpdateRowsCommand(orders, [Set("customer", "Everyone")]) { AllRows = true, ExpectedRowCount = 3 });

        Assert.All(await OrdersAsync(orders), row => Assert.Equal("Everyone", row[1]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public async Task UpdateThatMatchesAnotherNumberOfRowsThanExpectedChangesNothing(int expected)
    {
        var orders = await CreateOrdersAsync();

        // Two orders are Ada's.
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Controller.ExecuteAsync(
            new UpdateRowsCommand(orders, [Set("amount", 0)])
            {
                Filters = [Is("customer", "Ada")],
                ExpectedRowCount = expected,
            }));

        Assert.Contains("matched 2", error.Message);
        Assert.Equal(new object?[] { 10m, 20m, 30m }, (await OrdersAsync(orders)).Select(row => row[2]));
    }

    [Fact]
    public async Task ExpectedRowCountIgnoresRowsThatATriggerChanges()
    {
        var orders = await CreateOrdersAsync();
        var log = new SqlObjectName("warehouse", Unique("log"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = log,
            Columns = [new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.Int64 }],
        }));
        // For every statement, the trigger logs each of the three orders, whatever was changed.
        await Controller.ExecuteAsync(new CreateOrReplaceTriggerCommand(new SqlTrigger
        {
            Name = new SqlObjectName("warehouse", Unique("tr")),
            Table = orders,
            Events = SqlTriggerEvents.Update,
            Definition =
                $"INSERT INTO {log.Schema}.{log.Name} (order_id) SELECT order_id FROM {orders.Schema}.{orders.Name};",
        }));

        await Controller.ExecuteAsync(new UpdateRowsCommand(orders, [Set("amount", 5)])
        {
            Filters = [Is("order_id", 2)],
            ExpectedRowCount = 1,
        });

        Assert.Equal(3, (await RowsAsync(log, "order_id")).Length);
        Assert.Equal(5m, (await OrdersAsync(orders))[1][2]);
    }

    public static TheoryData<string, string, object?, string> InvalidUpdates => new()
    {
        { "unknown column", "missing", 1, "order_id" },
        { "value of the wrong type", "amount", "a lot", "order_id" },
        { "null for a column that does not allow it", "order_id", null, "order_id" },
        { "unknown filter column", "amount", 1, "missing" },
    };

    [Theory]
    [MemberData(nameof(InvalidUpdates))]
    public async Task InvalidUpdateIsRejected(string reason, string column, object? value, string filterColumn)
    {
        var orders = await CreateOrdersAsync();

        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(
            new UpdateRowsCommand(orders, [Set(column, value)]) { Filters = [Is(filterColumn, 1)] }));

        Assert.True(10m.Equals((await OrdersAsync(orders))[0][2]), reason);
    }

    [Fact]
    public async Task UpdateWithNoValuesOrTheSameColumnTwiceIsRejected()
    {
        var orders = await CreateOrdersAsync();

        await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new UpdateRowsCommand(orders, []) { AllRows = true }));
        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(
            new UpdateRowsCommand(orders, [Set("amount", 1), Set("amount", 2)]) { AllRows = true }));
        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(
            new UpdateRowsCommand(orders, [Set("amount", 1)]) { AllRows = true, ExpectedRowCount = -1 }));
    }

    // Delete

    [Fact]
    public async Task DeleteRemovesTheMatchingRowsOnly()
    {
        var orders = await CreateOrdersAsync();

        await Controller.ExecuteAsync(
            new DeleteRowsCommand(orders) { Filters = [Is("customer", "Ada")], ExpectedRowCount = 2 });

        Assert.Equal(new object?[][] { new object?[] { 2L, "Grace", 20m } }, await OrdersAsync(orders));
    }

    [Fact]
    public async Task DeleteThatMatchesAnotherNumberOfRowsThanExpectedRemovesNothing()
    {
        var orders = await CreateOrdersAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => Controller.ExecuteAsync(
            new DeleteRowsCommand(orders) { Filters = [Is("customer", "Ada")], ExpectedRowCount = 1 }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Controller.ExecuteAsync(
            new DeleteRowsCommand(orders) { Filters = [Is("customer", "Nobody")], ExpectedRowCount = 1 }));

        Assert.Equal(3, (await OrdersAsync(orders)).Length);
    }

    [Fact]
    public async Task DeleteOfAllRowsHasToBeAskedForOutright()
    {
        var orders = await CreateOrdersAsync();

        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(new DeleteRowsCommand(orders)));
        Assert.Equal(3, (await OrdersAsync(orders)).Length);

        await Controller.ExecuteAsync(new DeleteRowsCommand(orders) { AllRows = true });

        Assert.Empty(await OrdersAsync(orders));
    }

    [Fact]
    public async Task DeleteThatMatchesNoRowsDoesNothing()
    {
        var orders = await CreateOrdersAsync();

        await Controller.ExecuteAsync(new DeleteRowsCommand(orders) { Filters = [Is("customer", "Nobody")] });

        Assert.Equal(3, (await OrdersAsync(orders)).Length);
    }

    [Fact]
    public async Task DeleteThatAForeignKeyRefusesRemovesNothing()
    {
        var orders = await CreateOrdersAsync();
        var lines = new SqlObjectName("warehouse", Unique("lines"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = lines,
            Columns = [new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.Int64 }],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = Unique("fk"),
                    Columns = [new("order_id")],
                    ReferencedTable = orders,
                    ReferencedColumns = [new("order_id")],
                },
            ],
        }));
        await Controller.ExecuteAsync(new InsertRowsCommand(lines, Names("order_id"), [[3L]]));

        // Order 3 is referred to, so neither Ada order goes.
        await AssertBreaksAsync(SqlConstraintKind.StillReferenced, () => Controller.ExecuteAsync(
            new DeleteRowsCommand(orders) { Filters = [Is("customer", "Ada")] }));

        Assert.Equal(3, (await OrdersAsync(orders)).Length);
    }

    // Upsert

    [Fact]
    public async Task UpsertChangesRowsWhoseKeyExistsAndAddsTheOthers()
    {
        var orders = await CreateOrdersAsync();

        await Controller.ExecuteAsync(new UpsertRowsCommand(
            orders, Names("order_id", "customer"), [[2L, "Hopper"], [4L, "Alan"]]));

        // A column that was not named keeps its value in a changed row and is null in a new one.
        Assert.Equal(
            new object?[][]
            {
                new object?[] { 1L, "Ada", 10m },
                new object?[] { 2L, "Hopper", 20m },
                new object?[] { 3L, "Ada", 30m },
                new object?[] { 4L, "Alan", null },
            },
            await OrdersAsync(orders));
    }

    [Fact]
    public async Task UpsertOfKeyColumnsAloneAddsMissingRowsAndLeavesTheOthersAsTheyAre()
    {
        var orders = await CreateOrdersAsync();

        await Controller.ExecuteAsync(new UpsertRowsCommand(orders, Names("order_id"), [[1L], [5L]]));

        var rows = await OrdersAsync(orders);
        Assert.Equal(new object?[] { 1L, "Ada", 10m }, rows[0]);
        Assert.Equal(new object?[] { 5L, null, null }, rows[3]);
    }

    [Fact]
    public async Task UpsertMatchesOnEveryColumnOfTheKey()
    {
        var lines = new SqlObjectName("warehouse", Unique("order_lines"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = lines,
            Columns =
            [
                new SqlColumn { Name = new("order_code"), DataKind = SqlDataKind.String },
                new SqlColumn { Name = new("line_number"), DataKind = SqlDataKind.Int32 },
                new SqlColumn { Name = new("note"), DataKind = SqlDataKind.String },
            ],
            KeyColumns = [new("order_code"), new("line_number")],
        }));
        var columns = Names("order_code", "line_number", "note");
        await Controller.ExecuteAsync(new InsertRowsCommand(lines, columns, [["A-1", 1, "first"], ["A-1", 2, "second"]]));

        await Controller.ExecuteAsync(new UpsertRowsCommand(
            lines, columns, [["A-1", 2, "changed"], ["A-1", 3, "third"], ["B-2", 1, "other order"]]));

        Assert.Equal(
            new object?[][]
            {
                new object?[] { "A-1", 1, "first" },
                new object?[] { "A-1", 2, "changed" },
                new object?[] { "A-1", 3, "third" },
                new object?[] { "B-2", 1, "other order" },
            },
            await RowsAsync(lines, "order_code", "line_number", "note"));
    }

    [Fact]
    public async Task UpsertStoresValuesOfEveryKind()
    {
        var table = await CreateAllKindsAsync();
        var columns = Names(["id", .. KindColumns]);
        await Controller.ExecuteAsync(new InsertRowsCommand(table, columns, [[1L, .. OneOfEachKind(1)]]));
        var changed = OneOfEachKind(3);
        var added = OneOfEachKind(4);

        await Controller.ExecuteAsync(new UpsertRowsCommand(
            table, columns, [[1L, .. changed], [2L, .. added], [3L, .. Kinds.Select(_ => (object?)null)]]));

        var rows = await RowsAsync(table, KindColumns);
        Assert.Equal(3, rows.Length);
        AssertSameValues(changed, rows[0]);
        AssertSameValues(added, rows[1]);
        Assert.All(rows[2], Assert.Null);
    }

    [Fact]
    public async Task ThousandRowsAreUpsertedByOneCommandAndAgainWithNewValues()
    {
        var orders = await CreateOrdersAsync();
        object?[][] Rows(string customer) => Enumerable.Range(1, InsertRowsCommand.MaxRows)
            .Select(i => new object?[] { (long)i, customer, i * 1m, new DateOnly(2026, 1, 1) })
            .ToArray();
        var columns = Names("order_id", "customer", "amount", "ordered_on");

        await Controller.ExecuteAsync(new UpsertRowsCommand(orders, columns, Rows("first")));
        await Controller.ExecuteAsync(new UpsertRowsCommand(orders, columns, Rows("second")));

        var result = await Controller.QueryAsync(new GetRowsQuery(orders, limit: 1)
        {
            Filters = [Is("customer", "second")],
        });
        Assert.Equal(InsertRowsCommand.MaxRows, result.TotalRowCount);
    }

    [Fact]
    public async Task UpsertIntoATableWithoutAKeyIsRejected()
    {
        var name = new SqlObjectName("warehouse", Unique("notes"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = name,
            Columns = [new SqlColumn { Name = new("note"), DataKind = SqlDataKind.String }],
        }));

        await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new UpsertRowsCommand(name, Names("note"), [["hello"]])));
    }

    [Fact]
    public async Task UpsertOfTwoRowsWithTheSameKeyIsRejected()
    {
        var orders = await CreateOrdersAsync();

        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(new UpsertRowsCommand(
            orders, Names("order_id", "customer"), [[7L, "Alan"], [8L, "Edsger"], [7L, "Again"]])));

        Assert.Equal(3, (await OrdersAsync(orders)).Length);
    }

    // Batches

    [Fact]
    public async Task RowCommandsInABatchAreAppliedTogether()
    {
        var orders = await CreateOrdersAsync();

        await Controller.ExecuteAsync(new BatchCommand(
        [
            new InsertRowsCommand(orders, Names("order_id", "customer"), [[4L, "Alan"]]),
            new UpdateRowsCommand(orders, [Set("amount", 1)]) { Filters = [Is("order_id", 4)], ExpectedRowCount = 1 },
            new DeleteRowsCommand(orders) { Filters = [Is("customer", "Ada")], ExpectedRowCount = 2 },
            new UpsertRowsCommand(orders, Names("order_id", "customer"), [[2L, "Hopper"]]),
        ]));

        Assert.Equal(
            new object?[][] { new object?[] { 2L, "Hopper", 20m }, new object?[] { 4L, "Alan", 1m } },
            await OrdersAsync(orders));
    }

    [Fact]
    public async Task BatchIsUndoneWhenARowCommandMatchesAnotherNumberOfRowsThanExpected()
    {
        var orders = await CreateOrdersAsync();

        var error = await Assert.ThrowsAsync<SqlBatchException>(() => Controller.ExecuteAsync(new BatchCommand(
        [
            new InsertRowsCommand(orders, Names("order_id", "customer"), [[4L, "Alan"]]),
            new DeleteRowsCommand(orders) { Filters = [Is("customer", "Ada")], ExpectedRowCount = 1 },
        ])));

        Assert.Equal(1, error.Failure.CommandIndex);
        Assert.Equal(3, (await OrdersAsync(orders)).Length);
    }

    [Fact]
    public async Task PreviewDescribesRowCommandsWithoutShowingValuesAndChangesNothing()
    {
        var orders = await CreateOrdersAsync();
        var label = $"{orders.Schema}.{orders.Name}";

        var preview = await Controller.QueryAsync(new PreviewBatchQuery(
        [
            new InsertRowsCommand(orders, Names("order_id", "customer"), [[4L, "secret one"], [5L, "secret two"]]),
            new UpsertRowsCommand(orders, Names("order_id", "customer"), [[1L, "secret three"]]),
            new UpdateRowsCommand(orders, [Set("customer", "secret four"), Set("amount", 1)])
            {
                Filters = [Is("order_id", 2)],
            },
            new DeleteRowsCommand(orders) { AllRows = true },
        ]));

        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        Assert.Equal(
            new[]
            {
                $"Insert 2 rows into table {label}",
                $"Insert or update 1 row in table {label}, matched on its key",
                $"Update customer, amount in the rows filtered on order_id of table {label}",
                $"Delete every row of table {label}",
            },
            preview.Steps.Select(step => step.Description));
        Assert.All(preview.Steps, step =>
        {
            Assert.NotEmpty(step.Statements);
            Assert.All(step.Statements, statement => Assert.DoesNotContain("secret", statement));
        });
        Assert.Equal(3, (await OrdersAsync(orders)).Length);
    }
}
