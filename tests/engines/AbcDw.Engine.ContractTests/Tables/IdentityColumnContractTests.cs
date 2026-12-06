using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>An identity column, which the database fills in with increasing numbers.</summary>
public abstract class IdentityColumnContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    /// <summary>An events table whose <c>event_id</c> the database fills in.</summary>
    private static SqlTable EventsTable(SqlObjectName name, SqlDataKind idKind = SqlDataKind.Int64, bool keyed = true) => new()
    {
        Name = name,
        Columns =
        [
            new SqlColumn { Name = new("event_id"), DataKind = idKind, IsIdentity = true },
            new SqlColumn { Name = new("label"), DataKind = SqlDataKind.String },
        ],
        KeyColumns = keyed ? [new("event_id")] : [],
    };

    private async Task<SqlObjectName> CreateEventsAsync(bool keyed = true)
    {
        var name = new SqlObjectName("warehouse", Unique("events"));
        await Controller.ExecuteAsync(new CreateTableCommand(EventsTable(name, keyed: keyed)));
        return name;
    }

    private Task InsertLabelsAsync(SqlObjectName table, params string[] labels) =>
        Controller.ExecuteAsync(new InsertRowsCommand(
            table, [new("label")], labels.Select(label => new object?[] { label }).ToArray()));

    [Theory]
    [InlineData(SqlDataKind.Int16)]
    [InlineData(SqlDataKind.Int32)]
    [InlineData(SqlDataKind.Int64)]
    public async Task IdentityColumnReadsBackAsIdentityAndNeverNull(SqlDataKind kind)
    {
        var name = new SqlObjectName("warehouse", Unique("events"));
        await Controller.ExecuteAsync(new CreateTableCommand(EventsTable(name, kind)));

        var table = await Controller.QueryAsync(new GetTableQuery(name));

        Assert.NotNull(table);
        Assert.True(table.Columns[0].IsIdentity);
        Assert.False(table.Columns[0].IsNullable);
        Assert.Equal(kind, table.Columns[0].DataKind);
        Assert.False(table.Columns[1].IsIdentity);
        Assert.Equal(new[] { new SqlColumnName("event_id") }, table.KeyColumns);
    }

    /// <summary>An events table whose <c>event_id</c> starts at a seed and goes on by an increment.</summary>
    private async Task<SqlObjectName> CreateCountingAsync(SqlDataKind kind, long? seed, long? increment)
    {
        var name = new SqlObjectName("warehouse", Unique("events"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = name,
            Columns =
            [
                new SqlColumn
                {
                    Name = new("event_id"),
                    DataKind = kind,
                    IsIdentity = true,
                    IdentitySeed = seed,
                    IdentityIncrement = increment,
                },
                new SqlColumn { Name = new("label"), DataKind = SqlDataKind.String },
            ],
            KeyColumns = [new("event_id")],
        }));
        return name;
    }

    /// <summary>The numbers the rows of an events table were given, in the order the rows were added.</summary>
    private async Task<long[]> NumbersAsync(SqlObjectName events, params string[] labels)
    {
        var rows = await RowsAsync(events, "event_id", "label");
        var byLabel = rows.ToDictionary(row => (string)row[1]!, row => Convert.ToInt64(row[0]));
        return labels.Select(label => byLabel[label]).ToArray();
    }

    [Theory]
    [InlineData(SqlDataKind.Int32, 1000L, 5L)]
    [InlineData(SqlDataKind.Int32, 0L, 1L)]
    [InlineData(SqlDataKind.Int16, -5L, 2L)]
    [InlineData(SqlDataKind.Int64, 10L, -3L)]
    [InlineData(SqlDataKind.Int64, -9_000_000_000_000_000_000L, 4_000_000_000_000_000_000L)]
    public async Task IdentityColumnStartsAtItsSeedAndGoesOnByItsIncrement(SqlDataKind kind, long seed, long increment)
    {
        var events = await CreateCountingAsync(kind, seed, increment);

        // One row at a time, so the order in which the rows get their numbers is known.
        await InsertLabelsAsync(events, "first");
        await InsertLabelsAsync(events, "second");
        await InsertLabelsAsync(events, "third");

        Assert.Equal(
            new[] { seed, seed + increment, seed + (2 * increment) },
            await NumbersAsync(events, "first", "second", "third"));
        var column = (await Controller.QueryAsync(new GetTableQuery(events)))!.Columns[0];
        Assert.Equal((true, seed, increment), (column.IsIdentity, column.IdentitySeed, column.IdentityIncrement));
    }

    [Fact]
    public async Task IdentityColumnWithNoSeedOrIncrementStartsAtOneAndGoesUpByOne()
    {
        var events = await CreateCountingAsync(SqlDataKind.Int64, null, null);
        var fromTen = await CreateCountingAsync(SqlDataKind.Int32, 10, null);
        var byTen = await CreateCountingAsync(SqlDataKind.Int32, null, 10);

        foreach (var table in new[] { events, fromTen, byTen })
        {
            await InsertLabelsAsync(table, "first");
            await InsertLabelsAsync(table, "second");
        }

        Assert.Equal(new[] { 1L, 2L }, await NumbersAsync(events, "first", "second"));
        Assert.Equal(new[] { 10L, 11L }, await NumbersAsync(fromTen, "first", "second"));
        Assert.Equal(new[] { 1L, 11L }, await NumbersAsync(byTen, "first", "second"));
        var column = (await Controller.QueryAsync(new GetTableQuery(events)))!.Columns[0];
        Assert.Equal((1L, 1L), (column.IdentitySeed, column.IdentityIncrement));
    }

    [Fact]
    public async Task OnlyAnIdentityColumnReadsBackWithASeedAndAnIncrement()
    {
        var events = await CreateCountingAsync(SqlDataKind.Int32, 7, 3);
        var view = new SqlObjectName("transform", Unique("v_events"));
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = view,
            Definition = $"SELECT event_id, label FROM {events.Schema}.{events.Name}",
        }));

        var table = await Controller.QueryAsync(new GetTableQuery(events));
        var read = await Controller.QueryAsync(new GetRowsQuery(view, 10));

        Assert.Equal((null, null), (table!.Columns[1].IdentitySeed, table.Columns[1].IdentityIncrement));
        Assert.All(read.Columns, column => Assert.Null(column.IdentitySeed));
        Assert.All(read.Columns, column => Assert.Null(column.IdentityIncrement));
    }

    [Theory]
    [InlineData(32000L, 500L)]
    [InlineData(-32000L, -500L)]
    public async Task IdentityColumnStopsWhenTheNextNumberIsOneItsKindCannotHold(long seed, long increment)
    {
        var events = await CreateCountingAsync(SqlDataKind.Int16, seed, increment);
        await InsertLabelsAsync(events, "first");
        await InsertLabelsAsync(events, "second");

        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => InsertLabelsAsync(events, "third"));

        Assert.Equal(new[] { seed, seed + increment }, await NumbersAsync(events, "first", "second"));
        Assert.Equal(2, (await RowsAsync(events, "label")).Length);
    }

    [Theory]
    [InlineData(SqlDataKind.Int16, 40000L, 1L)]
    [InlineData(SqlDataKind.Int16, 1L, 40000L)]
    [InlineData(SqlDataKind.Int32, 1L, 0L)]
    [InlineData(SqlDataKind.Int32, -3_000_000_000L, 1L)]
    public async Task SeedOrIncrementTheKindCannotHoldIsRejectedBeforeAnythingIsCreated(
        SqlDataKind kind, long seed, long increment)
    {
        var name = new SqlObjectName("warehouse", Unique("events"));
        var table = new SqlTable
        {
            Name = name,
            Columns =
            [
                new SqlColumn
                {
                    Name = new("event_id"),
                    DataKind = kind,
                    IsIdentity = true,
                    IdentitySeed = seed,
                    IdentityIncrement = increment,
                },
            ],
        };

        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(new CreateTableCommand(table)));

        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(name, SqlObjectKind.Table)));
    }

    [Fact]
    public async Task EachAddedRowGetsALargerNumber()
    {
        var events = await CreateEventsAsync();

        await InsertLabelsAsync(events, "first", "second");
        await InsertLabelsAsync(events, "third");

        var rows = await RowsAsync(events, "event_id", "label");
        Assert.Equal(new object?[] { "first", "second", "third" }, rows.Select(row => row[1]).ToArray());
        var ids = rows.Select(row => (long)row[0]!).ToArray();
        Assert.Equal(ids.Distinct().Order(), ids);
    }

    [Fact]
    public async Task IdentityColumnNeedNotBeTheKey()
    {
        var events = await CreateEventsAsync(keyed: false);

        await InsertLabelsAsync(events, "first", "second");

        var table = await Controller.QueryAsync(new GetTableQuery(events));
        Assert.True(table!.Columns[0].IsIdentity);
        Assert.Empty(table.KeyColumns);
        var ids = (await RowsAsync(events, "event_id")).Select(row => (long)row[0]!).ToArray();
        Assert.Equal(2, ids.Distinct().Count());
    }

    [Fact]
    public async Task IdentityColumnCannotBeGivenAValueOrChanged()
    {
        var events = await CreateEventsAsync();
        await InsertLabelsAsync(events, "first");
        SqlColumnName[] both = [new("event_id"), new("label")];

        await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new InsertRowsCommand(events, both, [[100L, "given"]])));
        await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new UpsertRowsCommand(events, both, [[100L, "given"]])));
        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(
            new UpdateRowsCommand(events, [new SqlColumnValue(new("event_id"), 100L)]) { AllRows = true }));

        var rows = await RowsAsync(events, "event_id", "label");
        Assert.Equal("first", Assert.Single(rows)[1]);
        Assert.NotEqual(100L, rows[0][0]);
    }

    [Fact]
    public async Task RowsCanBeFoundChangedAndRemovedByTheirIdentityNumber()
    {
        var events = await CreateEventsAsync();
        await InsertLabelsAsync(events, "first", "second", "third");
        var ids = (await RowsAsync(events, "event_id")).Select(row => (long)row[0]!).ToArray();
        SqlFilter[] second = [new SqlFilter(new("event_id"), SqlFilterOperator.Equal, ids[1])];

        await Controller.ExecuteAsync(new UpdateRowsCommand(events, [new SqlColumnValue(new("label"), "changed")])
        {
            Filters = second,
            ExpectedRowCount = 1,
        });
        await Controller.ExecuteAsync(new DeleteRowsCommand(events)
        {
            Filters = [new SqlFilter(new("event_id"), SqlFilterOperator.Equal, ids[2])],
            ExpectedRowCount = 1,
        });

        Assert.Equal(
            new object?[][] { new object?[] { ids[0], "first" }, new object?[] { ids[1], "changed" } },
            await RowsAsync(events, "event_id", "label"));
    }

    [Fact]
    public async Task InvalidIdentityColumnsAreRejectedBeforeAnythingIsCreated()
    {
        var text = new SqlObjectName("warehouse", Unique("events"));
        var two = new SqlObjectName("warehouse", Unique("events"));

        await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new CreateTableCommand(EventsTable(text, SqlDataKind.String))));
        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = two,
            Columns =
            [
                new SqlColumn { Name = new("event_id"), DataKind = SqlDataKind.Int64, IsIdentity = true },
                new SqlColumn { Name = new("sequence"), DataKind = SqlDataKind.Int64, IsIdentity = true },
            ],
        })));

        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(text, SqlObjectKind.Table)));
        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(two, SqlObjectKind.Table)));
    }

    [Fact]
    public async Task IdentityColumnCannotBeAddedToAnExistingTableButCanBeDropped()
    {
        var events = await CreateEventsAsync(keyed: false);
        await InsertLabelsAsync(events, "first");

        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(new AlterTableCommand(events)
        {
            AddColumns = [new SqlColumn { Name = new("sequence"), DataKind = SqlDataKind.Int64, IsIdentity = true }],
        }));
        await Controller.ExecuteAsync(new AlterTableCommand(events) { DropColumns = [new("event_id")] });

        var table = await Controller.QueryAsync(new GetTableQuery(events));
        Assert.Equal(new[] { "label" }, ColumnNames(table!.Columns));
        await InsertLabelsAsync(events, "second");
    }

    [Fact]
    public async Task ViewOverAnIdentityColumnDoesNotReportItAsIdentity()
    {
        var events = await CreateEventsAsync();
        await InsertLabelsAsync(events, "first");
        var view = new SqlObjectName("transform", Unique("v_events"));
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = view,
            Definition = $"SELECT event_id, label FROM {events.Schema}.{events.Name}",
        }));

        var read = await Controller.QueryAsync(new GetRowsQuery(view, 10));

        Assert.All(read.Columns, column => Assert.False(column.IsIdentity));
        Assert.Single(read.Rows);
    }

    [Fact]
    public async Task RowUndoneInABatchUsesItsNumberUpWithoutLeavingARow()
    {
        var events = await CreateEventsAsync();
        await InsertLabelsAsync(events, "first");

        await using (var batch = await Controller.BeginBatchAsync())
        {
            await batch.ExecuteAsync(new InsertRowsCommand(events, [new("label")], [["undone"]]));
        }

        await InsertLabelsAsync(events, "second");

        var rows = await RowsAsync(events, "event_id", "label");
        Assert.Equal(new object?[] { "first", "second" }, rows.Select(row => row[1]).ToArray());
        Assert.True((long)rows[1][0]! > (long)rows[0][0]!);
    }
}
