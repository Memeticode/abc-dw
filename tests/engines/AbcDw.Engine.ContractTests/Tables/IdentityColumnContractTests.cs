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
