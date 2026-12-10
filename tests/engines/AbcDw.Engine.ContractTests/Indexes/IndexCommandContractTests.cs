using System.Data.Common;
using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>Adding indexes to an existing table, dropping them, and reading one back.</summary>
public abstract class IndexCommandContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private static SqlIndex Index(string name, params string[] keyColumns) => new()
    {
        Name = name,
        KeyColumns = keyColumns.Select(column => new SqlSort(new SqlColumnName(column))).ToArray(),
    };

    private async Task<SqlObjectName> CreateOrdersAsync()
    {
        var name = new SqlObjectName("warehouse", Unique("orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(name)));
        return name;
    }

    [Fact]
    public async Task CreatedIndexReadsBackOnItsOwnAndWithItsTable()
    {
        var orders = await CreateOrdersAsync();
        var index = new SqlIndex
        {
            Name = Unique("ix"),
            KeyColumns = [new SqlSort(new("ordered_on"), Descending: true), new SqlSort(new("amount"))],
            IncludedColumns = [new("customer")],
        };

        await Controller.ExecuteAsync(new CreateIndexCommand(orders, index));

        var actual = await Controller.QueryAsync(new GetIndexQuery(orders, index.Name));
        Assert.NotNull(actual);
        Assert.Equal(index.Name, actual.Name);
        Assert.Equal(index.KeyColumns, actual.KeyColumns);
        Assert.Equal(index.IncludedColumns, actual.IncludedColumns);
        Assert.False(actual.IsUnique);

        var table = await Controller.QueryAsync(new GetTableQuery(orders));
        Assert.NotNull(table);
        Assert.Equal(index.Name, Assert.Single(table.Indexes).Name);
    }

    [Fact]
    public async Task TextColumnThatAlreadyHoldsRowsCanBeIndexed()
    {
        var orders = await CreateOrdersAsync();
        await Engine.InsertRowsAsync(orders, ["order_id", "customer"], [1L, "Ada"], [2L, null]);

        await Controller.ExecuteAsync(new CreateIndexCommand(orders, Index(Unique("ix"), "customer")));

        // The column is still a nullable text column and keeps its values.
        var table = await Controller.QueryAsync(new GetTableQuery(orders));
        Assert.NotNull(table);
        Assert.Equal(SqlDataKind.String, table.Columns[1].DataKind);
        Assert.True(table.Columns[1].IsNullable);
        Assert.Equal(
            new object?[][] { new object?[] { 1L, "Ada" }, new object?[] { 2L, null } },
            await RowsAsync(orders, "order_id", "customer"));
        await Engine.InsertRowsAsync(orders, ["order_id", "customer"], [3L, "Grace"]);
    }

    [Fact]
    public async Task UniqueIndexIsRefusedWhenRowsAlreadyRepeatTheKey()
    {
        var orders = await CreateOrdersAsync();
        await Engine.InsertRowsAsync(orders, ["order_id", "customer"], [1L, "Ada"], [2L, "Ada"]);
        var index = new SqlIndex { Name = Unique("ux"), KeyColumns = [new SqlSort(new("customer"))], IsUnique = true };

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new CreateIndexCommand(orders, index)));

        // Every engine says it in the same words, and by the columns, not by the index's name.
        Assert.Equal(
            $"Cannot create a unique index on {orders.Schema}.{orders.Name} ordered by customer because some of its " +
            "rows have the same customer as another row.",
            refusal.Message);
        Assert.IsAssignableFrom<DbException>(refusal.InnerException);
        Assert.Null(await Controller.QueryAsync(new GetIndexQuery(orders, index.Name)));
        // Nothing else about the table changed either: a third Ada is still accepted.
        await Engine.InsertRowsAsync(orders, ["order_id", "customer"], [3L, "Ada"]);
    }

    [Fact]
    public async Task UniqueIndexAddedLaterIsEnforced()
    {
        var orders = await CreateOrdersAsync();
        await Engine.InsertRowsAsync(orders, ["order_id", "customer"], [1L, "Ada"]);
        await Controller.ExecuteAsync(new CreateIndexCommand(
            orders, new SqlIndex { Name = Unique("ux"), KeyColumns = [new SqlSort(new("customer"))], IsUnique = true }));

        await AssertBreaksAsync(
            SqlConstraintKind.DuplicateInUniqueIndex, () => Engine.InsertRowsAsync(orders, ["order_id", "customer"], [2L, "Ada"]));
    }

    [Fact]
    public async Task IndexNameAlreadyOnTheTableIsRejected()
    {
        var orders = await CreateOrdersAsync();
        var name = Unique("ix");
        await Controller.ExecuteAsync(new CreateIndexCommand(orders, Index(name, "customer")));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new CreateIndexCommand(orders, Index(name, "amount"))));

        var actual = await Controller.QueryAsync(new GetIndexQuery(orders, name));
        Assert.NotNull(actual);
        Assert.Equal(new[] { new SqlSort(new("customer")) }, actual.KeyColumns);
    }

    [Fact]
    public async Task IndexNameOfAnotherTableInTheSchemaIsRejected()
    {
        var first = await CreateOrdersAsync();
        var second = await CreateOrdersAsync();
        var name = Unique("ix");
        await Controller.ExecuteAsync(new CreateIndexCommand(first, Index(name, "customer")));

        // Added to an existing table, and created together with a new one.
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new CreateIndexCommand(second, Index(name, "customer"))));
        var third = new SqlObjectName("warehouse", Unique("orders"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Controller.ExecuteAsync(
            new CreateTableCommand(new SqlTable
            {
                Name = third,
                Columns = OrdersTable(third).Columns,
                Indexes = [Index(name, "customer")],
            })));

        Assert.Null(await Controller.QueryAsync(new GetIndexQuery(second, name)));
        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(third, SqlObjectKind.Table)));
    }

    [Fact]
    public async Task IndexNamedLikeATableInTheSchemaIsRejected()
    {
        var orders = await CreateOrdersAsync();
        var other = await CreateOrdersAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new CreateIndexCommand(orders, Index(other.Name, "customer"))));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new CreateIndexCommand(orders, Index(orders.Name, "customer"))));

        var table = await Controller.QueryAsync(new GetTableQuery(orders));
        Assert.Empty(table!.Indexes);
    }

    [Fact]
    public async Task IndexNameCanBeUsedAgainInAnotherSchemaOrOnceItIsDropped()
    {
        var first = await CreateOrdersAsync();
        var second = await CreateOrdersAsync();
        var elsewhere = new SqlObjectName("transform", Unique("orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(elsewhere)));
        var name = Unique("ix");
        await Controller.ExecuteAsync(new CreateIndexCommand(first, Index(name, "customer")));

        await Controller.ExecuteAsync(new CreateIndexCommand(elsewhere, Index(name, "customer")));
        await Controller.ExecuteAsync(new BatchCommand(
        [
            new DropIndexCommand(first, name),
            new CreateIndexCommand(second, Index(name, "customer")),
        ]));

        Assert.NotNull(await Controller.QueryAsync(new GetIndexQuery(elsewhere, name)));
        Assert.NotNull(await Controller.QueryAsync(new GetIndexQuery(second, name)));
        Assert.Null(await Controller.QueryAsync(new GetIndexQuery(first, name)));
    }

    [Fact]
    public async Task IndexOnAMissingTableIsRejected()
    {
        var missing = new SqlObjectName("warehouse", Unique("missing"));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new CreateIndexCommand(missing, Index(Unique("ix"), "customer"))));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("order_id,order_id")]
    [InlineData("")]
    public async Task InvalidIndexIsRejected(string keyColumns)
    {
        var orders = await CreateOrdersAsync();
        var index = Index(Unique("ix"), keyColumns.Split(',', StringSplitOptions.RemoveEmptyEntries));

        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(new CreateIndexCommand(orders, index)));

        Assert.Null(await Controller.QueryAsync(new GetIndexQuery(orders, index.Name)));
    }

    [Fact]
    public async Task DroppedIndexIsGoneAndDroppingAgainDoesNothing()
    {
        var orders = await CreateOrdersAsync();
        var name = Unique("ix");
        await Controller.ExecuteAsync(new CreateIndexCommand(orders, Index(name, "customer")));

        await Controller.ExecuteAsync(new DropIndexCommand(orders, name));
        await Controller.ExecuteAsync(new DropIndexCommand(orders, name));

        Assert.Null(await Controller.QueryAsync(new GetIndexQuery(orders, name)));
        var table = await Controller.QueryAsync(new GetTableQuery(orders));
        Assert.NotNull(table);
        Assert.Empty(table.Indexes);
        Assert.Equal(4, table.Columns.Count);
    }

    [Fact]
    public async Task DroppingAnIndexFromAMissingTableDoesNothing()
    {
        var missing = new SqlObjectName("warehouse", Unique("missing"));

        await Controller.ExecuteAsync(new DropIndexCommand(missing, Unique("ix")));
    }

    [Fact]
    public async Task DroppingAnIndexWithAnUnsafeNameIsRejected()
    {
        var orders = await CreateOrdersAsync();

        await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new DropIndexCommand(orders, "ix; DROP TABLE x")));
    }

    [Fact]
    public async Task IndexedColumnCanBeDroppedOnceItsIndexIsDroppedInTheSameBatch()
    {
        var orders = await CreateOrdersAsync();
        var name = Unique("ix");
        await Controller.ExecuteAsync(new CreateIndexCommand(orders, Index(name, "customer")));

        await Controller.ExecuteAsync(new BatchCommand(
        [
            new DropIndexCommand(orders, name),
            new AlterTableCommand(orders) { DropColumns = [new("customer")] },
        ]));

        var table = await Controller.QueryAsync(new GetTableQuery(orders));
        Assert.NotNull(table);
        Assert.Equal(new[] { "order_id", "amount", "ordered_on" }, ColumnNames(table.Columns));
    }

    [Fact]
    public async Task MissingIndexOrTableReadsBackAsNull()
    {
        var orders = await CreateOrdersAsync();
        var missing = new SqlObjectName("warehouse", Unique("missing"));

        Assert.Null(await Controller.QueryAsync(new GetIndexQuery(orders, "ix_missing")));
        Assert.Null(await Controller.QueryAsync(new GetIndexQuery(missing, "ix_missing")));
    }

    [Fact]
    public async Task PreviewDescribesCreatingAndDroppingAnIndexAndChangesNothing()
    {
        var orders = await CreateOrdersAsync();
        var kept = Unique("ix_kept");
        await Controller.ExecuteAsync(new CreateIndexCommand(orders, Index(kept, "amount")));
        var added = new SqlIndex { Name = Unique("ux"), KeyColumns = [new SqlSort(new("customer"))], IsUnique = true };

        var preview = await Controller.QueryAsync(new PreviewBatchQuery(
        [
            new CreateIndexCommand(orders, added),
            new DropIndexCommand(orders, kept),
        ]));

        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        // An index is described by what it is ordered by. Its name is in the statements only.
        Assert.Equal(
            $"Create a unique index on table {orders.Schema}.{orders.Name}, ordered by customer",
            preview.Steps[0].Description);
        Assert.Equal($"Drop an index from table {orders.Schema}.{orders.Name} if it exists", preview.Steps[1].Description);
        // An engine can need a statement more to make a column ready, so the name is looked for in any of them.
        Assert.Contains(preview.Steps[0].Statements, statement => statement.Contains(added.Name));
        Assert.Contains(preview.Steps[1].Statements, statement => statement.Contains(kept));
        Assert.All(preview.Steps, step => Assert.NotEmpty(step.Statements));
        Assert.Null(await Controller.QueryAsync(new GetIndexQuery(orders, added.Name)));
        Assert.NotNull(await Controller.QueryAsync(new GetIndexQuery(orders, kept)));
    }
}
