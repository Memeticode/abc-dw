using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Changing the columns of a reference with <see cref="ReferenceDataController.AlterAsync"/>:
/// the audit table follows, the rows of the reference decide whether a change can be made, and
/// a change that only the history stands in the way of is made when history may be lost.
/// </summary>
public abstract class ReferenceColumnChangeContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private static readonly string[] AuditColumns =
        ["__audit_event_id", "__audit_event", "__audit_event_at", "__audit_event_by", "__audit_event_comment"];

    private static readonly SqlColumnName[] AllColumns = [new("code"), new("label"), new("price"), new("stock"), new("notes")];

    private ReferenceDataController References => new(Controller);

    private static SqlColumn Text(string name, int? maxLength = null, bool allowsNull = true) =>
        new() { Name = new(name), DataKind = SqlDataKind.String, MaxLength = maxLength, IsNullable = allowsNull };

    private static SqlColumn Whole(string name, SqlDataKind kind = SqlDataKind.Int32) => new() { Name = new(name), DataKind = kind };

    private static SqlColumn Decimal(string name, int precision, int scale) =>
        new() { Name = new(name), DataKind = SqlDataKind.Decimal, Precision = precision, Scale = scale };

    private static SqlColumnChange Change(string column, SqlColumn to) => new(new(column), to);

    /// <summary>Creates a reference of items keyed on <c>code</c>, a text column of eight characters.</summary>
    private async Task<ReferenceData> CreateItemsAsync()
    {
        var items = new ReferenceData
        {
            Id = Unique("ref"),
            Columns =
            [
                Text("code", 8, allowsNull: false),
                Text("label", 40),
                Decimal("price", 8, 2),
                Whole("stock"),
                Text("notes"),
            ],
            KeyColumns = [new("code")],
        };
        await References.CreateAsync(items);
        return items;
    }

    private Task AddAsync(ReferenceData items, string code, string? label, decimal? price = null, int? stock = null) =>
        Controller.ExecuteAsync(new InsertRowsCommand(items.Table, AllColumns, [[code, label, price, stock, null]]));

    private Task SetAsync(ReferenceData items, string code, string column, object? value) =>
        Controller.ExecuteAsync(new UpdateRowsCommand(items.Table, [new SqlColumnValue(new(column), value)])
        {
            Filters = [new SqlFilter(new("code"), SqlFilterOperator.Equal, code)],
            ExpectedRowCount = 1,
        });

    /// <summary>The changes recorded for one row, oldest first, as the kind of change and what one column held.</summary>
    private async Task<(string Event, object? Value)[]> HistoryAsync(
        ReferenceData items, string code, string column, string key = "code")
    {
        var history = await References.GetRowHistoryAsync(items.Id, [new SqlColumnValue(new(key), code)]);
        var names = ColumnNames(history.Columns).ToList();
        return history.Rows
            .Select(row => ((string)row[names.IndexOf("__audit_event")]!, row[names.IndexOf(column)]))
            .ToArray();
    }

    private async Task<SqlColumn> ColumnAsync(SqlObjectName table, string name) =>
        (await Controller.QueryAsync(new GetTableQuery(table)))!.Columns.Single(column => column.Name.Name == name);

    private async Task<string[]> NamesAsync(SqlObjectName table) =>
        ColumnNames((await Controller.QueryAsync(new GetTableQuery(table)))!.Columns);

    private async Task<SqlBatchPreview> PreviewAsync(ReferenceData items, SqlColumnChange[] changes, bool loseHistory = false) =>
        await Controller.QueryAsync(new PreviewBatchQuery(
            (await References.PlanAlterAsync(items.Id, [], [], changes, loseHistory)).Commands));

    // The audit table follows

    [Fact]
    public async Task RenamedColumnIsRenamedInTheAuditTableAndKeepsItsHistory()
    {
        var items = await CreateItemsAsync();
        await AddAsync(items, "BOLT", "Bolt");
        await SetAsync(items, "BOLT", "label", "Bolt M8");

        await References.AlterAsync(items.Id, [], [], [Change("label", Text("name", 40))]);

        Assert.Equal(new[] { "code", "name", "price", "stock", "notes" }, await NamesAsync(items.Table));
        Assert.Equal(
            (string[])[.. AuditColumns, "code", "name", "price", "stock", "notes"], await NamesAsync(items.AuditTable));

        // The triggers were written again for the new name, so changes go on being recorded.
        await SetAsync(items, "BOLT", "name", "Bolt M10");
        Assert.Equal(
            new (string, object?)[] { ("created", "Bolt"), ("updated", "Bolt M8"), ("updated", "Bolt M10") },
            await HistoryAsync(items, "BOLT", "name"));
    }

    [Fact]
    public async Task RenamedKeyColumnKeepsTheHistoryOfEachRowAndStillTellsARowThatComesBack()
    {
        var items = await CreateItemsAsync();
        await AddAsync(items, "BOLT", "Bolt");
        await Controller.ExecuteAsync(new DeleteRowsCommand(items.Table) { AllRows = true });

        await References.AlterAsync(items.Id, [], [], [Change("code", Text("sku", 8, allowsNull: false))]);

        var read = await References.GetAsync(items.Id);
        Assert.Equal(new[] { new SqlColumnName("sku") }, read!.KeyColumns);
        await Controller.ExecuteAsync(
            new InsertRowsCommand(items.Table, [new("sku"), new("label")], [["BOLT", "Bolt again"]]));
        Assert.Equal(
            new (string, object?)[] { ("created", "Bolt"), ("deleted", "Bolt"), ("undeleted", "Bolt again") },
            await HistoryAsync(items, "BOLT", "label", key: "sku"));
    }

    [Fact]
    public async Task KeyColumnCanBeGivenALargerMaxLengthInBothTables()
    {
        var items = await CreateItemsAsync();
        await AddAsync(items, "BOLT", "Bolt");

        await References.AlterAsync(items.Id, [], [], [Change("code", Text("code", 12, allowsNull: false))]);

        Assert.Equal(12, (await ColumnAsync(items.Table, "code")).MaxLength);
        Assert.Equal(12, (await ColumnAsync(items.AuditTable, "code")).MaxLength);
        await AddAsync(items, "BOLT-M8-LONG", "Long bolt");
        Assert.Equal(
            new (string, object?)[] { ("created", "Long bolt") }, await HistoryAsync(items, "BOLT-M8-LONG", "label"));
        Assert.Equal(new (string, object?)[] { ("created", "Bolt") }, await HistoryAsync(items, "BOLT", "label"));
    }

    [Fact]
    public async Task ColumnsGivenMoreRoomAreChangedInBothTablesAndGoOnBeingRecorded()
    {
        var items = await CreateItemsAsync();
        await AddAsync(items, "BOLT", "Bolt", 1.50m, 120);
        SqlColumnChange[] changes =
        [
            Change("label", Text("label", 80)),
            Change("price", Decimal("price", 12, 4)),
            Change("stock", Whole("stock", SqlDataKind.Int64)),
        ];

        // No column gets another name, so the triggers, which name the columns, are left as they are.
        // Both tables are altered, and the change is recorded with the columns it leaves.
        var preview = await PreviewAsync(items, changes);
        Assert.True(preview.WouldSucceed);
        Assert.Equal(4, preview.Steps.Count);

        await References.AlterAsync(items.Id, [], [], changes);

        foreach (var table in new[] { items.Table, items.AuditTable })
        {
            var price = await ColumnAsync(table, "price");
            Assert.Equal(80, (await ColumnAsync(table, "label")).MaxLength);
            Assert.Equal((12, 4), (price.Precision, price.Scale));
            Assert.Equal(SqlDataKind.Int64, (await ColumnAsync(table, "stock")).DataKind);
        }

        await SetAsync(items, "BOLT", "price", 1234567.1234m);
        await SetAsync(items, "BOLT", "stock", 5_000_000_000L);
        Assert.Equal(
            new (string, object?)[] { ("created", 1.50m), ("updated", 1234567.1234m), ("updated", 1234567.1234m) },
            await HistoryAsync(items, "BOLT", "price"));
        Assert.Equal(
            new (string, object?)[] { ("created", 120L), ("updated", 120L), ("updated", 5_000_000_000L) },
            await HistoryAsync(items, "BOLT", "stock"));
    }

    [Fact]
    public async Task ColumnsCanBeAddedDroppedAndChangedInOneGo()
    {
        var items = await CreateItemsAsync();
        await AddAsync(items, "BOLT", "Bolt");

        await References.AlterAsync(
            items.Id,
            [Text("colour", 10)],
            [new("notes")],
            [Change("label", Text("name", 60)), Change("stock", Whole("stock", SqlDataKind.Int64))]);

        Assert.Equal(new[] { "code", "name", "price", "stock", "colour" }, await NamesAsync(items.Table));
        Assert.Equal(
            (string[])[.. AuditColumns, "code", "name", "price", "stock", "colour"], await NamesAsync(items.AuditTable));
        await SetAsync(items, "BOLT", "colour", "grey");
        Assert.Equal(
            new (string, object?)[] { ("created", null), ("updated", "grey") }, await HistoryAsync(items, "BOLT", "colour"));
    }

    // Null

    [Fact]
    public async Task ColumnThatStopsAllowingNullStillAllowsItInTheAuditTableSoNoHistoryIsLost()
    {
        var items = await CreateItemsAsync();
        await AddAsync(items, "BOLT", null);
        await SetAsync(items, "BOLT", "label", "Bolt");
        SqlColumnChange[] tighter = [Change("label", Text("label", 40, allowsNull: false))];

        Assert.Empty(await References.GetHistoryLossAsync(items.Id, tighter));
        // Only the reference's own table has anything to change.
        Assert.Single((await References.PlanAlterAsync(items.Id, [], [], tighter)).Commands.OfType<AlterTableCommand>());
        await References.AlterAsync(items.Id, [], [], tighter);

        Assert.False((await ColumnAsync(items.Table, "label")).IsNullable);
        Assert.True((await ColumnAsync(items.AuditTable, "label")).IsNullable);
        Assert.Equal(
            new (string, object?)[] { ("created", null), ("updated", "Bolt") }, await HistoryAsync(items, "BOLT", "label"));
    }

    [Fact]
    public async Task ColumnCannotStopAllowingNullWhileARowOfTheReferenceHoldsNullInIt()
    {
        var items = await CreateItemsAsync();
        await AddAsync(items, "BOLT", null);

        var error = await Assert.ThrowsAsync<SqlBatchException>(() => References.AlterAsync(
            items.Id, [], [], [Change("label", Text("label", 40, allowsNull: false))], loseHistory: true));

        Assert.Equal(
            $"Column 'label' of {items.Table.Schema}.{items.Table.Name} cannot stop allowing null because " +
            "1 row holds no value in it.",
            error.Failure.Reason);
        Assert.True((await ColumnAsync(items.Table, "label")).IsNullable);
    }

    // The rows of the reference decide

    [Fact]
    public async Task ChangeThatTheRowsOfTheReferenceDoNotAllowIsRefusedEvenWhenHistoryMayBeLost()
    {
        var items = await CreateItemsAsync();
        await AddAsync(items, "BOLT", "A label of some length", stock: 40_000);
        var table = $"{items.Table.Schema}.{items.Table.Name}";

        var text = await Assert.ThrowsAsync<SqlBatchException>(() => References.AlterAsync(
            items.Id, [], [], [Change("label", Text("label", 10))], loseHistory: true));
        var number = await Assert.ThrowsAsync<SqlBatchException>(() => References.AlterAsync(
            items.Id, [], [], [Change("stock", Whole("stock", SqlDataKind.Int16))], loseHistory: true));

        Assert.Equal(
            $"Column 'label' of {table} cannot become String(10) because 1 row holds a value that does not fit.",
            text.Failure.Reason);
        Assert.Equal(
            $"Column 'stock' of {table} cannot become Int16 because 1 row holds a value that does not fit.",
            number.Failure.Reason);
        foreach (var name in new[] { items.Table, items.AuditTable })
        {
            Assert.Equal(40, (await ColumnAsync(name, "label")).MaxLength);
            Assert.Equal(SqlDataKind.Int32, (await ColumnAsync(name, "stock")).DataKind);
        }

        Assert.Equal(
            new (string, object?)[] { ("created", "A label of some length") }, await HistoryAsync(items, "BOLT", "label"));
    }

    [Fact]
    public async Task ColumnOfAReferenceThatAViewReadsCannotBeRenamedAndNeitherTableChanges()
    {
        var items = await CreateItemsAsync();
        var view = new SqlObjectName("transform", Unique("v_items"));
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = view,
            Definition = $"SELECT code, label FROM {items.Table.Schema}.{items.Table.Name}",
        }));

        var error = await Assert.ThrowsAsync<SqlBatchException>(
            () => References.AlterAsync(items.Id, [], [], [Change("label", Text("name", 40))]));

        Assert.Equal(
            $"Column 'label' of {items.Table.Schema}.{items.Table.Name} cannot be renamed because view " +
            $"{view.Schema}.{view.Name} reads it.",
            error.Failure.Reason);
        Assert.Contains("label", await NamesAsync(items.Table));
        Assert.Contains("label", await NamesAsync(items.AuditTable));
    }

    // History that does not fit

    /// <summary>Creates items whose one row fits ten characters now, but did not when it was added.</summary>
    private async Task<ReferenceData> CreateItemsWithALongLabelInTheirHistoryAsync()
    {
        var items = await CreateItemsAsync();
        await AddAsync(items, "BOLT", "A label of some length");
        await SetAsync(items, "BOLT", "label", "Bolt");
        return items;
    }

    private static readonly SqlColumnChange[] ShorterLabel = [Change("label", Text("label", 10))];

    [Fact]
    public async Task HistoryThatAChangeWouldLoseIsCountedWithoutChangingAnything()
    {
        var items = await CreateItemsWithALongLabelInTheirHistoryAsync();

        var loss = await References.GetHistoryLossAsync(items.Id, ShorterLabel);

        var lost = Assert.Single(loss);
        Assert.Equal(("label", 1L), (lost.Change.Column.Name, lost.RowCount));
        Assert.Equal("1 recorded value of 'label' does not fit String(10)", ReferenceDataController.DescribeHistoryLoss(lost));
        Assert.Equal(
            new (string, object?)[] { ("created", "A label of some length"), ("updated", "Bolt") },
            await HistoryAsync(items, "BOLT", "label"));
    }

    [Fact]
    public async Task ChangeThatOnlyTheHistoryDoesNotAllowIsRefusedUnlessHistoryMayBeLost()
    {
        var items = await CreateItemsWithALongLabelInTheirHistoryAsync();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => References.AlterAsync(items.Id, [], [], ShorterLabel));

        Assert.Equal(
            $"Changing reference '{items.Id}' would lose history: 1 recorded value of 'label' does not fit String(10). " +
            "Each such value would be cleared. Allow history to be lost to make the change anyway.",
            error.Message);
        Assert.Equal(40, (await ColumnAsync(items.Table, "label")).MaxLength);
        Assert.Equal(40, (await ColumnAsync(items.AuditTable, "label")).MaxLength);
        Assert.Equal(
            new (string, object?)[] { ("created", "A label of some length"), ("updated", "Bolt") },
            await HistoryAsync(items, "BOLT", "label"));
    }

    [Fact]
    public async Task ChangeThatLosesHistoryClearsTheValuesThatDoNotFitAndKeepsTheRecordedChanges()
    {
        var items = await CreateItemsWithALongLabelInTheirHistoryAsync();

        await References.AlterAsync(items.Id, [], [], ShorterLabel, loseHistory: true);

        Assert.Equal(10, (await ColumnAsync(items.Table, "label")).MaxLength);
        Assert.Equal(10, (await ColumnAsync(items.AuditTable, "label")).MaxLength);
        // The change that was recorded is still there, without the value that could not be kept.
        Assert.Equal(
            new (string, object?)[] { ("created", null), ("updated", "Bolt") }, await HistoryAsync(items, "BOLT", "label"));
        Assert.Equal(2, (await References.GetChangesAsync(items.Id)).TotalRowCount);
        Assert.Empty(await References.GetHistoryLossAsync(items.Id, ShorterLabel));

        // What is recorded from now on is held to the new size like the reference itself.
        await SetAsync(items, "BOLT", "label", "Bolt M8");
        Assert.Equal("Bolt M8", (await HistoryAsync(items, "BOLT", "label"))[^1].Value);
    }

    [Fact]
    public async Task HistoryLossIsCountedForEachChangeThatWouldCostAny()
    {
        var items = await CreateItemsAsync();
        await AddAsync(items, "BOLT", "Bolt", 0.25m, 40_000);
        await SetAsync(items, "BOLT", "price", 0.5m);
        await SetAsync(items, "BOLT", "stock", 5);
        SqlColumnChange[] changes =
        [
            Change("label", Text("label", 80)),
            Change("price", Decimal("price", 8, 1)),
            Change("stock", Whole("stock", SqlDataKind.Int16)),
        ];

        var loss = await References.GetHistoryLossAsync(items.Id, changes);

        Assert.Equal(
            new[] { ("price", 1L), ("stock", 2L) },
            loss.Select(lost => (lost.Change.Column.Name, lost.RowCount)).ToArray());
        Assert.Equal("2 recorded values of 'stock' do not fit Int16", ReferenceDataController.DescribeHistoryLoss(loss[1]));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => References.AlterAsync(items.Id, [], [], changes));
        Assert.Contains(
            "1 recorded value of 'price' does not fit Decimal(8, 1); 2 recorded values of 'stock' do not fit Int16",
            error.Message);

        await References.AlterAsync(items.Id, [], [], changes, loseHistory: true);

        Assert.Equal(
            new (string, object?)[] { ("created", null), ("updated", 0.5m), ("updated", 0.5m) },
            await HistoryAsync(items, "BOLT", "price"));
        Assert.Equal(
            new (string, object?)[] { ("created", null), ("updated", null), ("updated", (short)5) },
            await HistoryAsync(items, "BOLT", "stock"));
        Assert.Equal(
            new object?[][] { new object?[] { "Bolt", 0.5m, (short)5 } }, await RowsAsync(items.Table, "label", "price", "stock"));
    }

    [Fact]
    public async Task PlanThatLosesHistoryShowsThatValuesAreCleared()
    {
        var items = await CreateItemsWithALongLabelInTheirHistoryAsync();

        var preview = await PreviewAsync(items, ShorterLabel, loseHistory: true);

        Assert.True(preview.WouldSucceed);
        Assert.Equal(4, preview.Steps.Count);
        Assert.Equal(
            $"Alter table {items.AuditTable.Schema}.{items.AuditTable.Name}: change label to String(10), " +
            "clearing the values that do not fit",
            preview.Steps[1].Description);
        Assert.Contains(preview.Steps[1].Statements, statement => statement.StartsWith("UPDATE ", StringComparison.Ordinal));
        Assert.DoesNotContain(preview.Steps[0].Statements, statement => statement.StartsWith("UPDATE ", StringComparison.Ordinal));

        // Looking changed nothing.
        Assert.Equal(40, (await ColumnAsync(items.Table, "label")).MaxLength);
        Assert.Equal(
            new (string, object?)[] { ("created", "A label of some length"), ("updated", "Bolt") },
            await HistoryAsync(items, "BOLT", "label"));
    }

    [Fact]
    public async Task NothingIsClearedWhenTheHistoryFitsTheChange()
    {
        var items = await CreateItemsAsync();
        await AddAsync(items, "BOLT", "Bolt");

        Assert.Empty(await References.GetHistoryLossAsync(items.Id, ShorterLabel));
        var preview = await PreviewAsync(items, ShorterLabel, loseHistory: true);

        // The plan neither clears anything nor says that it does.
        Assert.True(preview.WouldSucceed);
        Assert.All(
            preview.Steps.SelectMany(step => step.Statements),
            statement => Assert.False(statement.StartsWith("UPDATE ", StringComparison.Ordinal)));
        Assert.Equal(
            $"Alter table {items.AuditTable.Schema}.{items.AuditTable.Name}: change label to String(10)",
            preview.Steps[1].Description);
    }

    // What cannot be asked for

    [Fact]
    public async Task ChangeThatCannotBeAskedForChangesNeitherTable()
    {
        var items = await CreateItemsAsync();

        // A name kept for the audit table, a column that is not there, and a reference that is not there.
        await Assert.ThrowsAsync<ArgumentException>(
            () => References.AlterAsync(items.Id, [], [], [Change("label", Text("__audit_label", 40))]));
        await Assert.ThrowsAsync<ArgumentException>(
            () => References.AlterAsync(items.Id, [], [], [Change("label", Text("code", 40))]));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => References.AlterAsync(items.Id, [], [], [Change("colour", Text("colour"))]));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => References.AlterAsync(Unique("ref"), [], [], [Change("label", Text("label", 80))]));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => References.AlterAsync(items.Id, [], [], [Change("label", Whole("label"))]));

        Assert.Equal(new[] { "code", "label", "price", "stock", "notes" }, await NamesAsync(items.Table));
        Assert.Equal(
            (string[])[.. AuditColumns, "code", "label", "price", "stock", "notes"], await NamesAsync(items.AuditTable));
    }

    [Fact]
    public async Task HistoryLossCannotBeToldForWhatIsNotThereOrCannotBe()
    {
        var items = await CreateItemsAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => References.GetHistoryLossAsync(Unique("ref"), ShorterLabel));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => References.GetHistoryLossAsync(items.Id, [Change("colour", Text("colour"))]));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => References.GetHistoryLossAsync(items.Id, [Change("label", Whole("label"))]));
    }

    // Identity keys

    [Fact]
    public async Task ReferenceKeyedOnAnIdentityColumnStartsAndStepsAsAskedAndCanHaveItsKeyRenamed()
    {
        var products = new ReferenceData
        {
            Id = Unique("ref"),
            Columns =
            [
                new SqlColumn
                {
                    Name = new("id"),
                    DataKind = SqlDataKind.Int32,
                    IsIdentity = true,
                    IdentitySeed = 1000,
                    IdentityIncrement = 10,
                },
                Text("sku", 8),
            ],
            KeyColumns = [new("id")],
        };
        await References.CreateAsync(products);
        Task AddSkuAsync(string sku) =>
            Controller.ExecuteAsync(new InsertRowsCommand(products.Table, [new("sku")], [[sku]]));
        await AddSkuAsync("BOLT");
        await AddSkuAsync("NUT");

        var read = await References.GetAsync(products.Id);
        var id = read!.Columns[0];
        Assert.Equal((true, 1000L, 10L), (id.IsIdentity, id.IdentitySeed, id.IdentityIncrement));
        // The audit table records the number a row was given. It does not count for itself.
        var recorded = await ColumnAsync(products.AuditTable, "id");
        Assert.Equal((false, null, null), (recorded.IsIdentity, recorded.IdentitySeed, recorded.IdentityIncrement));

        await References.AlterAsync(products.Id, [], [], [Change("id", new SqlColumn
        {
            Name = new("number"),
            DataKind = SqlDataKind.Int32,
            IsIdentity = true,
        })]);
        await AddSkuAsync("WASHER");

        Assert.Equal(
            new object?[][] { new object?[] { 1000, "BOLT" }, new object?[] { 1010, "NUT" }, new object?[] { 1020, "WASHER" } },
            await RowsAsync(products.Table, "number", "sku"));
        var history = await References.GetRowHistoryAsync(products.Id, [new SqlColumnValue(new("number"), 1020)]);
        Assert.Equal("created", Assert.Single(history.Rows)[1]);
        Assert.Contains("number", await NamesAsync(products.AuditTable));
    }
}
