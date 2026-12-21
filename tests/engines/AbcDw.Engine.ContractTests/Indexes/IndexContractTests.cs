using System.Data.Common;
using Xunit;

namespace AbcDw.Engine.ContractTests;

public abstract class IndexContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    /// <summary>An orders table with the given indexes.</summary>
    private static SqlTable OrdersTable(SqlObjectName name, SqlIndex first, params SqlIndex[] rest) => new()
    {
        Name = name,
        Columns = SqlContractTests.OrdersTable(name).Columns,
        KeyColumns = SqlContractTests.OrdersTable(name).KeyColumns,
        Indexes = [first, .. rest],
    };

    private static SqlIndex Index(string name, params string[] keyColumns) => new()
    {
        Name = name,
        KeyColumns = keyColumns.Select(column => new SqlSort(new SqlColumnName(column))).ToArray(),
    };

    [Fact]
    public async Task CreatedTableReadsBackWithItsIndexesInNameOrder()
    {
        var name = new SqlObjectName("warehouse", Unique("orders"));
        var byCustomer = new SqlIndex
        {
            Name = Unique("ix_b"),
            KeyColumns = [new SqlSort(new("customer")), new SqlSort(new("ordered_on"), Descending: true)],
            IncludedColumns = [new("amount")],
        };
        var byDate = new SqlIndex
        {
            Name = Unique("ix_a"),
            KeyColumns = [new SqlSort(new("ordered_on"), Descending: true), new SqlSort(new("order_id"))],
            IsUnique = true,
        };

        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(name, byCustomer, byDate)));

        var table = await Controller.QueryAsync(new GetTableQuery(name));
        Assert.NotNull(table);
        Assert.Equal(2, table.Indexes.Count);
        AssertSameIndex(byDate, table.Indexes[0]);
        AssertSameIndex(byCustomer, table.Indexes[1]);

        // Indexing a text column does not change what the column is.
        Assert.Equal(new[] { "order_id", "customer", "amount", "ordered_on" }, ColumnNames(table.Columns));
        Assert.Equal(SqlDataKind.String, table.Columns[1].DataKind);
        Assert.True(table.Columns[1].IsNullable);
        Assert.Equal(new[] { new SqlColumnName("order_id") }, table.KeyColumns);
    }

    [Fact]
    public async Task TableWithoutIndexesReadsBackWithNoneEvenWhenItHasAKey()
    {
        var name = new SqlObjectName("warehouse", Unique("orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(name)));

        var table = await Controller.QueryAsync(new GetTableQuery(name));

        Assert.NotNull(table);
        Assert.Empty(table.Indexes);
    }

    [Fact]
    public async Task IndexedTableStillTakesAndReturnsRows()
    {
        var name = new SqlObjectName("warehouse", Unique("orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(
            OrdersTable(name, Index(Unique("ix"), "customer", "ordered_on"))));

        await Engine.InsertRowsAsync(
            name,
            ["order_id", "customer", "ordered_on"],
            [2L, "Grace", new DateOnly(2026, 1, 5)],
            [1L, null, null]);

        Assert.Equal(
            new object?[][] { new object?[] { 1L, null }, new object?[] { 2L, "Grace" } },
            await RowsAsync(name, "order_id", "customer"));
    }

    [Fact]
    public async Task UniqueIndexRejectsARepeatedValue()
    {
        var name = new SqlObjectName("warehouse", Unique("orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(
            name, new SqlIndex { Name = Unique("ux"), KeyColumns = [new SqlSort(new("customer"))], IsUnique = true })));
        await Engine.InsertRowsAsync(name, ["order_id", "customer"], [1L, "Ada"], [2L, "Grace"]);

        await AssertBreaksAsync(
            SqlConstraintKind.DuplicateInUniqueIndex, () => Engine.InsertRowsAsync(name, ["order_id", "customer"], [3L, "Ada"]));
    }

    [Fact]
    public async Task UniqueIndexCountsNullAsAValue()
    {
        var name = new SqlObjectName("warehouse", Unique("orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(
            name, new SqlIndex { Name = Unique("ux"), KeyColumns = [new SqlSort(new("customer"))], IsUnique = true })));
        await Engine.InsertRowsAsync(name, ["order_id", "customer"], [1L, null]);

        await AssertBreaksAsync(
            SqlConstraintKind.DuplicateInUniqueIndex, () => Engine.InsertRowsAsync(name, ["order_id", "customer"], [2L, null]));
    }

    [Fact]
    public async Task EveryDataKindButJsonAndShapesCanBeAKeyColumnAndEveryKindCanBeIncluded()
    {
        var kinds = Kinds;
        var name = new SqlObjectName("warehouse", Unique("all_kinds"));
        var indexes = kinds
            .Where(kind => kind is not SqlDataKind.JSON && !SqlShapeText.IsShape(kind))
            .Select(kind => Index(Unique($"ix_{kind}"), $"c_{kind}"))
            .Append(new SqlIndex
            {
                Name = Unique("ix_include"),
                KeyColumns = [new SqlSort(new("id"))],
                IncludedColumns = kinds.Select(kind => new SqlColumnName($"c_{kind}")).ToArray(),
            })
            .ToArray();

        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = name,
            Columns = kinds
                .Select(kind => new SqlColumn { Name = new($"c_{kind}"), DataKind = kind })
                .Prepend(new SqlColumn { Name = new("id"), DataKind = SqlDataKind.Int64 })
                .ToArray(),
            Indexes = indexes,
        }));

        var table = await Controller.QueryAsync(new GetTableQuery(name));
        Assert.NotNull(table);
        Assert.Equal(indexes.Length, table.Indexes.Count);
        Assert.Equal(kinds, DataKinds(table.Columns.Skip(1)));
    }

    public static TheoryData<string, SqlIndex> InvalidIndexes => new()
    {
        { "no key columns", new SqlIndex { Name = "ix_bad", KeyColumns = [] } },
        { "unknown key column", Index("ix_bad", "missing") },
        { "column listed twice", Index("ix_bad", "customer", "customer") },
        {
            "column both key and included",
            new SqlIndex { Name = "ix_bad", KeyColumns = [new SqlSort(new("customer"))], IncludedColumns = [new("customer")] }
        },
        {
            "unknown included column",
            new SqlIndex { Name = "ix_bad", KeyColumns = [new SqlSort(new("customer"))], IncludedColumns = [new("missing")] }
        },
        { "unsafe name", Index("ix bad", "customer") },
    };

    [Theory]
    [MemberData(nameof(InvalidIndexes))]
    public async Task InvalidIndexIsRejectedAndNoTableIsCreated(string reason, SqlIndex index)
    {
        var name = new SqlObjectName("warehouse", Unique("orders"));

        await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(name, index))));

        Assert.False(
            await Controller.QueryAsync(new ObjectExistsQuery(name, SqlObjectKind.Table)), reason);
    }

    [Fact]
    public async Task TwoIndexesWithOneNameAreRejected()
    {
        var name = new SqlObjectName("warehouse", Unique("orders"));
        var index = Unique("ix");

        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(
            new CreateTableCommand(OrdersTable(name, Index(index, "customer"), Index(index, "amount")))));
    }

    [Fact]
    public async Task IndexNamedLikeItsTableIsRejected()
    {
        var name = new SqlObjectName("warehouse", Unique("orders"));

        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(
            new CreateTableCommand(OrdersTable(name, Index(name.Name, "customer")))));
    }

    [Fact]
    public async Task JsonKeyColumnIsRejected()
    {
        var name = new SqlObjectName("warehouse", Unique("documents"));
        var table = new SqlTable
        {
            Name = name,
            Columns =
            [
                new SqlColumn { Name = new("id"), DataKind = SqlDataKind.Int64 },
                new SqlColumn { Name = new("body"), DataKind = SqlDataKind.JSON },
            ],
            Indexes = [Index(Unique("ix"), "body")],
        };

        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(new CreateTableCommand(table)));
    }

    [Fact]
    public async Task PreviewShowsOneStatementForTheTableAndOnePerIndex()
    {
        var name = new SqlObjectName("warehouse", Unique("orders"));
        var command = new CreateTableCommand(
            OrdersTable(name, Index(Unique("ix_a"), "customer"), Index(Unique("ix_b"), "amount")));

        var preview = await Controller.QueryAsync(new PreviewBatchQuery([command]));

        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        var step = Assert.Single(preview.Steps);
        Assert.Equal(3, step.Statements.Count);
        Assert.Contains("and indexes", step.Description);
        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(name, SqlObjectKind.Table)));
    }

    private static void AssertSameIndex(SqlIndex expected, SqlIndex actual)
    {
        Assert.Equal(expected.Name, actual.Name);
        Assert.Equal(expected.KeyColumns, actual.KeyColumns);
        Assert.Equal(expected.IncludedColumns, actual.IncludedColumns);
        Assert.Equal(expected.IsUnique, actual.IsUnique);
    }
}
