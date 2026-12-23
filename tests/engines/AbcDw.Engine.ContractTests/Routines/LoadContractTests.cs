using System.Data.Common;
using System.Text.Json;
using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// A procedure whose body an engine writes with <see cref="ISqlDialect.LoadSql"/>: what it does
/// to a table, what it refuses, and that it does both the same on every engine. And one whose
/// body is written with <see cref="ISqlDialect.UpsertSql"/>, which does the same and deletes no row.
/// </summary>
public abstract class LoadContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private static SqlFilter Is(string column, object value) => new(new(column), SqlFilterOperator.Equal, value);

    private static SqlColumnValue Set(string column, object? value) => new(new(column), value);

    private static SqlColumn Column(
        string name, SqlDataKind kind, bool isNullable = true, int? maxLength = null, int? precision = null, int? scale = null) =>
        new() { Name = new(name), DataKind = kind, IsNullable = isNullable, MaxLength = maxLength, Precision = precision, Scale = scale };

    /// <summary>A relation to read, the table it is loaded into, and the procedure that loads it.</summary>
    private sealed record Load(SqlObjectName From, SqlTable Into, SqlObjectName Procedure)
    {
        public string Source => $"{From.Schema}.{From.Name}";

        public string Target => $"{Into.Name.Schema}.{Into.Name.Name}";
    }

    /// <summary>
    /// Creates a table to load, an input table with the same columns, and the procedure that
    /// loads the one from the other. The input has no key and allows null everywhere, so that
    /// it can hold the rows a load refuses. A column of the input can be given a type of its own.
    /// The procedure deletes the rows the input does not return unless it is to add and change only.
    /// </summary>
    private async Task<Load> CreateLoadAsync(
        IReadOnlyList<SqlColumn> columns, string[] key, IReadOnlyList<SqlColumn>? inputColumns = null, bool upsert = false)
    {
        var id = Unique("load");
        var from = new SqlObjectName("warehouse", $"in_{id}");
        var into = new SqlTable
        {
            Name = new SqlObjectName("warehouse", $"out_{id}"),
            Columns = columns,
            KeyColumns = key.Select(column => new SqlColumnName(column)).ToArray(),
        };
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = from,
            Columns = (inputColumns ?? columns)
                .Select(column => Column(
                    column.Name.Name, column.DataKind, maxLength: column.MaxLength, precision: column.Precision, scale: column.Scale))
                .ToArray(),
        }));
        await Controller.ExecuteAsync(new CreateTableCommand(into));

        var procedure = new SqlObjectName("transform", $"up_{id}");
        await Controller.ExecuteAsync(new CreateOrReplaceProcedureCommand(new SqlProcedure
        {
            Name = procedure,
            Definition = upsert ? Controller.Dialect.UpsertSql(from, into) : Controller.Dialect.LoadSql(from, into),
        }));
        return new Load(from, into, procedure);
    }

    /// <summary>The columns of the orders: <c>order_id</c> is the key, <c>customer</c> must have a value, and <c>amount</c> need not.</summary>
    private static readonly SqlColumn[] OrderColumns =
    [
        Column("order_id", SqlDataKind.Int64, isNullable: false),
        Column("customer", SqlDataKind.String, isNullable: false, maxLength: 20),
        Column("amount", SqlDataKind.Decimal, precision: 12, scale: 2),
    ];

    /// <summary>An orders load that adds and changes rows and deletes none.</summary>
    private Task<Load> CreateOrdersUpsertAsync() => CreateLoadAsync(OrderColumns, ["order_id"], upsert: true);

    /// <summary>An orders load: <c>order_id</c> is the key, <c>customer</c> must have a value, and <c>amount</c> need not.</summary>
    private Task<Load> CreateOrdersLoadAsync() => CreateLoadAsync(OrderColumns, ["order_id"]);

    private Task InputAsync(Load load, params object?[][] rows) => Engine.InsertRowsAsync(
        load.From, load.Into.Columns.Select(column => column.Name.Name).ToArray(), rows);

    private Task RunAsync(Load load) => Controller.ExecuteAsync(new ExecuteProcedureCommand(load.Procedure));

    /// <summary>The rows of the loaded table, in the order of its first column.</summary>
    private async Task<object?[][]> LoadedAsync(Load load)
    {
        var result = await Controller.QueryAsync(new GetRowsQuery(load.Into.Name, GetRowsQuery.MaxLimit)
        {
            Sorts = [new SqlSort(load.Into.Columns[0].Name)],
        });
        return result.Rows.Select(row => row.ToArray()).ToArray();
    }

    private async Task<SqlLoadException> AssertRefusesAsync(Load load)
    {
        var refusal = await Assert.ThrowsAsync<SqlLoadException>(() => RunAsync(load));
        Assert.Equal(load.Procedure, refusal.Procedure);
        Assert.IsAssignableFrom<DbException>(refusal.InnerException);
        return refusal;
    }

    // What a load does

    [Fact]
    public async Task TheFirstLoadAddsEveryRowTheRelationReturns()
    {
        var load = await CreateOrdersLoadAsync();
        await InputAsync(load, [1L, "Ada", 10.5m], [2L, "Grace", null], [3L, "Ada", 30m]);

        await RunAsync(load);

        Assert.Equal(
            new object?[][] { [1L, "Ada", 10.5m], [2L, "Grace", null], [3L, "Ada", 30m] },
            await LoadedAsync(load));
    }

    [Fact]
    public async Task ALaterLoadChangesTheRowsThatAreThereAddsTheNewOnesAndDeletesTheOnesThatAreGone()
    {
        var load = await CreateOrdersLoadAsync();
        await InputAsync(load, [1L, "Ada", 10m], [2L, "Grace", 20m], [3L, "Ada", 30m]);
        await RunAsync(load);

        // Order 1 changes, order 2 leaves the input, order 3 stays as it is, and order 4 is new.
        await Controller.ExecuteAsync(
            new UpdateRowsCommand(load.From, [Set("customer", "Lovelace"), Set("amount", 11m)]) { Filters = [Is("order_id", 1L)] });
        await Controller.ExecuteAsync(new DeleteRowsCommand(load.From) { Filters = [Is("order_id", 2L)] });
        await InputAsync(load, [4L, "Edsger", 40m]);
        await RunAsync(load);

        Assert.Equal(
            new object?[][] { [1L, "Lovelace", 11m], [3L, "Ada", 30m], [4L, "Edsger", 40m] },
            await LoadedAsync(load));
    }

    [Fact]
    public async Task ARelationThatReturnsNoRowsLeavesTheTableEmpty()
    {
        var load = await CreateOrdersLoadAsync();
        await InputAsync(load, [1L, "Ada", 10m], [2L, "Grace", 20m]);
        await RunAsync(load);

        await Controller.ExecuteAsync(new DeleteRowsCommand(load.From) { AllRows = true });
        var counts = await RunAndCountAsync(load);

        Assert.Equal(new SqlLoadCounts(Read: 0, Added: 0, Changed: 0, Deleted: 2), counts);
        Assert.Empty(await LoadedAsync(load));
    }

    [Fact]
    public async Task LoadingTheSameRowsAgainLeavesTheTableAsItIs()
    {
        var load = await CreateOrdersLoadAsync();
        await InputAsync(load, [1L, "Ada", 10m], [2L, "Grace", null]);

        await RunAsync(load);
        await RunAsync(load);
        await RunAsync(load);

        Assert.Equal(new object?[][] { [1L, "Ada", 10m], [2L, "Grace", null] }, await LoadedAsync(load));
    }

    [Fact]
    public async Task AValueThatBecomesNullAndANullThatBecomesAValueAreBothLoaded()
    {
        var load = await CreateOrdersLoadAsync();
        await InputAsync(load, [1L, "Ada", 10m], [2L, "Grace", null]);
        await RunAsync(load);

        await Controller.ExecuteAsync(new UpdateRowsCommand(load.From, [Set("amount", null)]) { Filters = [Is("order_id", 1L)] });
        await Controller.ExecuteAsync(new UpdateRowsCommand(load.From, [Set("amount", 20m)]) { Filters = [Is("order_id", 2L)] });
        await RunAsync(load);

        Assert.Equal(new object?[][] { [1L, "Ada", null], [2L, "Grace", 20m] }, await LoadedAsync(load));
    }

    // Not every engine tells such texts apart when it compares them, and a load must.
    [Theory]
    [InlineData("ADA")]
    [InlineData("Ada ")]
    [InlineData("Ad\u00e0")]
    public async Task AChangeThatIsOnlyInCapitalsAccentsOrSpacesAtTheEndIsLoaded(string changed)
    {
        var load = await CreateOrdersLoadAsync();
        await InputAsync(load, [1L, "Ada", 10m], [2L, "Grace", 20m]);
        await RunAsync(load);

        await Controller.ExecuteAsync(
            new UpdateRowsCommand(load.From, [Set("customer", changed)]) { Filters = [Is("order_id", 1L)] });
        await RunAsync(load);

        Assert.Equal(new object?[][] { [1L, changed, 10m], [2L, "Grace", 20m] }, await LoadedAsync(load));
    }

    [Fact]
    public async Task RowsAreMatchedOnEveryColumnOfTheKey()
    {
        var load = await CreateLoadAsync(
            [
                Column("order_id", SqlDataKind.Int64, isNullable: false),
                Column("line_no", SqlDataKind.Int32, isNullable: false),
                Column("product", SqlDataKind.String),
            ],
            ["order_id", "line_no"]);
        await InputAsync(load, [1L, 1, "bolt"], [1L, 2, "nut"], [2L, 1, "gear"]);
        await RunAsync(load);

        await Controller.ExecuteAsync(new UpdateRowsCommand(load.From, [Set("product", "washer")])
        {
            Filters = [Is("order_id", 1L), Is("line_no", 2)],
        });
        await InputAsync(load, [2L, 2, "spring"]);
        await RunAsync(load);

        var result = await Controller.QueryAsync(new GetRowsQuery(load.Into.Name, GetRowsQuery.MaxLimit)
        {
            Sorts = [new SqlSort(new("order_id")), new SqlSort(new("line_no"))],
        });
        Assert.Equal(
            new object?[][] { [1L, 1, "bolt"], [1L, 2, "washer"], [2L, 1, "gear"], [2L, 2, "spring"] },
            result.Rows.Select(row => row.ToArray()).ToArray());
    }

    [Fact]
    public async Task ATableThatIsNothingButItsKeyIsLoaded()
    {
        var load = await CreateLoadAsync([Column("code", SqlDataKind.String, isNullable: false, maxLength: 3)], ["code"]);
        await InputAsync(load, ["EUR"], ["USD"]);
        await RunAsync(load);

        await InputAsync(load, ["GBP"]);
        await RunAsync(load);

        Assert.Equal(new object?[][] { ["EUR"], ["GBP"], ["USD"] }, await LoadedAsync(load));
    }

    [Fact]
    public async Task AColumnOfEveryKindIsLoadedAndChangedWhenItsValueChanges()
    {
        var kinds = Kinds;
        var load = await CreateLoadAsync(
            [
                Column("id", SqlDataKind.Int64, isNullable: false),
                .. kinds.Select(kind => Column($"c_{kind}", kind)),
            ],
            ["id"]);
        await InputAsync(load, [1L, .. OneOfEachKind(1)], [2L, .. OneOfEachKind(2)]);
        await RunAsync(load);
        await RunAsync(load);

        // Each column of the second row gets another value, one column at a time.
        var changed = OneOfEachKind(7);
        for (var i = 0; i < kinds.Length; i++)
        {
            await Controller.ExecuteAsync(
                new UpdateRowsCommand(load.From, [Set($"c_{kinds[i]}", changed[i])]) { Filters = [Is("id", 2L)] });
            await RunAsync(load);
        }

        var loaded = await LoadedAsync(load);
        Assert.Equal(2, loaded.Length);
        AssertSameValues(kinds, OneOfEachKind(1), loaded[0][1..]);
        AssertSameValues(kinds, changed, loaded[1][1..]);
    }

    private static void AssertSameValues(SqlDataKind[] kinds, object[] expected, object?[] actual)
    {
        for (var i = 0; i < expected.Length; i++)
        {
            if (kinds[i] is SqlDataKind.JSON)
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

    [Fact]
    public async Task TheRelationCanBeAView()
    {
        var load = await CreateOrdersLoadAsync();
        await InputAsync(load, [1L, "Ada", 10m], [2L, "Grace", 20m]);
        var dialect = Controller.Dialect;
        var view = new SqlObjectName("transform", Unique("v_big"));
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = view,
            Definition = $"SELECT order_id, customer, amount * 2 AS amount FROM {dialect.Quote(load.From)} WHERE amount > 15",
        }));
        var procedure = new SqlObjectName("transform", Unique("up_big"));
        await Controller.ExecuteAsync(new CreateOrReplaceProcedureCommand(new SqlProcedure
        {
            Name = procedure,
            Definition = dialect.LoadSql(view, load.Into),
        }));

        await Controller.ExecuteAsync(new ExecuteProcedureCommand(procedure));

        Assert.Equal(new object?[][] { [2L, "Grace", 40m] }, await LoadedAsync(load));
    }

    // What the values become

    [Fact]
    public async Task ANumberWithMoreDecimalsThanTheColumnKeepsIsRounded()
    {
        var load = await CreateLoadAsync(
            [Column("id", SqlDataKind.Int64, isNullable: false), Column("amount", SqlDataKind.Decimal, precision: 12, scale: 2)],
            ["id"],
            [Column("id", SqlDataKind.Int64), Column("amount", SqlDataKind.Decimal, precision: 18, scale: 6)]);
        await InputAsync(load, [1L, 1.239m], [2L, 2.5m], [3L, -0.004m]);

        await RunAsync(load);

        Assert.Equal(new object?[][] { [1L, 1.24m], [2L, 2.5m], [3L, 0m] }, await LoadedAsync(load));
    }

    [Fact]
    public async Task TextThatIsLongerThanTheColumnHoldsIsRefusedByTheDatabaseAndTheTableIsLeftAsItWas()
    {
        var load = await CreateLoadAsync(
            [Column("id", SqlDataKind.Int64, isNullable: false), Column("code", SqlDataKind.String, maxLength: 3)],
            ["id"],
            [Column("id", SqlDataKind.Int64), Column("code", SqlDataKind.String, maxLength: 10)]);
        await InputAsync(load, [1L, "EUR"]);
        await RunAsync(load);

        await InputAsync(load, [2L, "USD"], [3L, "POUND"]);
        var refusal = await Assert.ThrowsAnyAsync<DbException>(() => RunAsync(load));

        Assert.IsNotType<SqlLoadException>(refusal);
        Assert.Equal(new object?[][] { [1L, "EUR"] }, await LoadedAsync(load));
    }

    [Fact]
    public async Task ANumberWithMoreDigitsThanTheColumnHoldsIsRefusedByTheDatabase()
    {
        var load = await CreateLoadAsync(
            [Column("id", SqlDataKind.Int64, isNullable: false), Column("amount", SqlDataKind.Decimal, precision: 5, scale: 2)],
            ["id"],
            [Column("id", SqlDataKind.Int64), Column("amount", SqlDataKind.Decimal, precision: 18, scale: 2)]);
        await InputAsync(load, [1L, 999.99m], [2L, 1000m]);

        await Assert.ThrowsAnyAsync<DbException>(() => RunAsync(load));

        Assert.Empty(await LoadedAsync(load));
    }

    // What a load refuses

    [Fact]
    public async Task ARowWithNoValueInAColumnThatNeedsOneIsRefusedAndTheTableIsLeftAsItWas()
    {
        var load = await CreateOrdersLoadAsync();
        await InputAsync(load, [1L, "Ada", 10m]);
        await RunAsync(load);

        await InputAsync(load, [2L, null, 20m], [3L, "Grace", 30m]);
        var one = await AssertRefusesAsync(load);
        await InputAsync(load, [4L, null, 40m]);
        var two = await AssertRefusesAsync(load);

        Assert.Equal(
            $"1 row of {load.Source} has no value in 'customer', which {load.Target} requires.", one.Message);
        Assert.Equal(
            $"2 rows of {load.Source} have no value in 'customer', which {load.Target} requires.", two.Message);
        Assert.Equal(new object?[][] { [1L, "Ada", 10m] }, await LoadedAsync(load));
    }

    [Fact]
    public async Task ARowWithNoValueInAColumnOfTheKeyIsRefused()
    {
        var load = await CreateOrdersLoadAsync();
        await InputAsync(load, [1L, "Ada", 10m], [null, "Grace", 20m]);

        var refusal = await AssertRefusesAsync(load);

        Assert.Equal(
            $"1 row of {load.Source} has no value in 'order_id', which {load.Target} requires.", refusal.Message);
        Assert.Empty(await LoadedAsync(load));
    }

    [Fact]
    public async Task TwoRowsWithTheSameKeyAreRefusedWithTheFirstOfThemAsExamples()
    {
        var load = await CreateOrdersLoadAsync();
        await InputAsync(load, [9L, "Ada", 10m]);
        await RunAsync(load);

        await InputAsync(
            load,
            [5L, "a", 1m], [5L, "b", 2m],
            [2L, "a", 1m], [2L, "b", 2m], [2L, "c", 3m],
            [7L, "a", 1m], [7L, "b", 2m],
            [8L, "a", 1m], [8L, "b", 2m],
            [1L, "only", 1m]);
        var refusal = await AssertRefusesAsync(load);

        Assert.Equal(
            $"{load.Source} returns more than one row for the same order_id, for example " +
            "order_id = 2 (3 rows); order_id = 5 (2 rows); order_id = 7 (2 rows).",
            refusal.Message);
        Assert.Equal(new object?[][] { [9L, "Ada", 10m] }, await LoadedAsync(load));
    }

    [Fact]
    public async Task ARepeatedKeyOfSeveralColumnsIsShownWithEachOfThem()
    {
        var load = await CreateLoadAsync(
            [
                Column("region", SqlDataKind.String, isNullable: false, maxLength: 10),
                Column("order_id", SqlDataKind.Int64, isNullable: false),
                Column("amount", SqlDataKind.Decimal),
            ],
            ["region", "order_id"]);
        await InputAsync(load, ["north", 1L, 1m], ["north", 1L, 2m], ["south", 1L, 3m], ["north", 2L, 4m]);

        var refusal = await AssertRefusesAsync(load);

        Assert.Equal(
            $"{load.Source} returns more than one row for the same region, order_id, for example " +
            "region = north, order_id = 1 (2 rows).",
            refusal.Message);
        Assert.Empty(await LoadedAsync(load));
    }

    // A load and the transaction it runs in

    [Fact]
    public async Task ARefusalInsideABatchUndoesTheBatch()
    {
        var load = await CreateOrdersLoadAsync();
        await InputAsync(load, [1L, "Ada", 10m], [1L, "Ada", 11m]);
        var other = new SqlObjectName("warehouse", Unique("other"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(other)));

        var failure = await Assert.ThrowsAsync<SqlBatchException>(() => Controller.ExecuteAsync(new BatchCommand(
        [
            new InsertRowsCommand(other, [new("order_id")], [[1L]]),
            new ExecuteProcedureCommand(load.Procedure),
        ])));

        var refusal = Assert.IsType<SqlLoadException>(failure.InnerException);
        Assert.Equal(1, failure.Failure.CommandIndex);
        Assert.Equal(refusal.Message, failure.Failure.Reason);
        Assert.StartsWith($"{load.Source} returns more than one row for the same order_id", refusal.Message);
        Assert.Empty(await RowsAsync(other, "order_id"));
        Assert.Empty(await LoadedAsync(load));
    }

    [Fact]
    public async Task ALoadInsideABatchIsSeenByTheBatchAndUndoneWithIt()
    {
        var load = await CreateOrdersLoadAsync();
        await InputAsync(load, [1L, "Ada", 10m], [2L, "Grace", 20m]);

        await using (var batch = await Controller.BeginBatchAsync())
        {
            await batch.ExecuteAsync(new ExecuteProcedureCommand(load.Procedure));
            var seen = await batch.QueryAsync(new GetRowsQuery(load.Into.Name, 10));
            Assert.Equal(2, seen.TotalRowCount);
        }

        Assert.Empty(await LoadedAsync(load));
    }

    [Fact]
    public async Task SeveralLoadsCanRunInOneBatch()
    {
        var first = await CreateOrdersLoadAsync();
        var second = await CreateOrdersLoadAsync();
        await InputAsync(first, [1L, "Ada", 10m]);
        await InputAsync(second, [2L, "Grace", 20m], [3L, "Edsger", 30m]);

        await Controller.ExecuteAsync(new BatchCommand(
        [
            new ExecuteProcedureCommand(first.Procedure),
            new ExecuteProcedureCommand(second.Procedure),
            new ExecuteProcedureCommand(first.Procedure),
        ]));

        Assert.Single(await LoadedAsync(first));
        Assert.Equal(2, (await LoadedAsync(second)).Length);
    }

    [Fact]
    public async Task ALoadIsPreviewedLikeAnyOtherProcedureAndThePreviewLoadsNothing()
    {
        var load = await CreateOrdersLoadAsync();
        await InputAsync(load, [1L, "Ada", 10m]);

        var preview = await Controller.QueryAsync(new PreviewBatchQuery([new ExecuteProcedureCommand(load.Procedure)]));

        Assert.True(preview.WouldSucceed);
        Assert.Equal([$"Run procedure {load.Procedure.Schema}.{load.Procedure.Name}"], preview.Steps.Select(step => step.Description));
        Assert.Empty(await LoadedAsync(load));
    }

    // What a load says it did

    /// <summary>Runs the load in a batch of its own, keeps what it did, and returns what it said it did.</summary>
    private async Task<SqlLoadCounts?> RunAndCountAsync(Load load)
    {
        await using var batch = await Controller.BeginBatchAsync();
        await batch.ExecuteAsync(new ExecuteProcedureCommand(load.Procedure));
        var counts = await batch.QueryAsync(new GetLoadCountsQuery());
        await batch.CommitAsync();
        return counts;
    }

    [Fact]
    public async Task ALoadSaysHowManyRowsItReadAddedChangedAndDeleted()
    {
        var load = await CreateOrdersLoadAsync();
        await InputAsync(load, [1L, "Ada", 10m], [2L, "Grace", 20m], [3L, "Ada", 30m]);

        var first = await RunAndCountAsync(load);
        var again = await RunAndCountAsync(load);

        // Order 1 changes, order 2 leaves the input, order 3 stays as it is, and orders 4 and 5 are new.
        await Controller.ExecuteAsync(
            new UpdateRowsCommand(load.From, [Set("amount", 11m)]) { Filters = [Is("order_id", 1L)] });
        await Controller.ExecuteAsync(new DeleteRowsCommand(load.From) { Filters = [Is("order_id", 2L)] });
        await InputAsync(load, [4L, "Edsger", 40m], [5L, "Barbara", 50m]);
        var later = await RunAndCountAsync(load);

        Assert.Equal(new SqlLoadCounts(Read: 3, Added: 3, Changed: 0, Deleted: 0), first);
        Assert.Equal(new SqlLoadCounts(Read: 3, Added: 0, Changed: 0, Deleted: 0), again);
        Assert.Equal(new SqlLoadCounts(Read: 4, Added: 2, Changed: 1, Deleted: 1), later);
        Assert.Equal(4, (await LoadedAsync(load)).Length);
    }

    [Fact]
    public async Task ALoadOfATableThatIsNothingButItsKeySaysWhatItAdded()
    {
        var load = await CreateLoadAsync([Column("code", SqlDataKind.String, isNullable: false, maxLength: 3)], ["code"]);
        await InputAsync(load, ["EUR"], ["USD"]);
        var first = await RunAndCountAsync(load);
        await InputAsync(load, ["GBP"]);

        var later = await RunAndCountAsync(load);

        Assert.Equal(new SqlLoadCounts(Read: 2, Added: 2, Changed: 0, Deleted: 0), first);
        Assert.Equal(new SqlLoadCounts(Read: 3, Added: 1, Changed: 0, Deleted: 0), later);
    }

    [Fact]
    public async Task WhatALoadSaidIsHeardOnceAndOnlyInTheBatchItRanIn()
    {
        var first = await CreateOrdersLoadAsync();
        var second = await CreateOrdersLoadAsync();
        await InputAsync(first, [1L, "Ada", 10m]);
        await InputAsync(second, [2L, "Grace", 20m], [3L, "Edsger", 30m]);

        await using (var batch = await Controller.BeginBatchAsync())
        {
            Assert.Null(await batch.QueryAsync(new GetLoadCountsQuery()));

            await batch.ExecuteAsync(new ExecuteProcedureCommand(first.Procedure));
            Assert.Equal(new SqlLoadCounts(1, 1, 0, 0), await batch.QueryAsync(new GetLoadCountsQuery()));
            Assert.Null(await batch.QueryAsync(new GetLoadCountsQuery()));

            // The load that ran last is the one that is heard.
            await batch.ExecuteAsync(new ExecuteProcedureCommand(first.Procedure));
            await batch.ExecuteAsync(new ExecuteProcedureCommand(second.Procedure));
            Assert.Equal(new SqlLoadCounts(2, 2, 0, 0), await batch.QueryAsync(new GetLoadCountsQuery()));
            await batch.CommitAsync();
        }

        // Outside the batch there is nothing to hear, also straight after a load.
        Assert.Null(await Controller.QueryAsync(new GetLoadCountsQuery()));
        await RunAsync(first);
        Assert.Null(await Controller.QueryAsync(new GetLoadCountsQuery()));
    }

    // A column can have a name that the statements of a load use for something of their own.
    [Fact]
    public async Task ColumnsNamedLikeTheWordsALoadUsesForItselfAreLoadedAndRefusedLikeAnyOther()
    {
        string[] names =
            ["example", "refused", "read", "there", "written", "added", "changed", "t", "s", "repeated", "excluded", "said"];
        var load = await CreateLoadAsync(
            [
                Column("example", SqlDataKind.Int64, isNullable: false),
                .. names.Skip(1).Select(name => Column(name, SqlDataKind.Int32, isNullable: name == "refused")),
            ],
            ["example", "t"]);
        object?[] Row(long key, int value) => [key, .. names.Skip(1).Select(_ => (object?)value)];

        await InputAsync(load, Row(1, 1), Row(2, 2));
        var first = await RunAndCountAsync(load);
        await Controller.ExecuteAsync(new UpdateRowsCommand(load.From, [Set("refused", 7)]) { Filters = [Is("example", 2L)] });
        await InputAsync(load, Row(3, 3));
        var later = await RunAndCountAsync(load);

        Assert.Equal(new SqlLoadCounts(2, 2, 0, 0), first);
        Assert.Equal(new SqlLoadCounts(3, 1, 1, 0), later);
        Assert.Equal(new long[] { 1, 2, 3 }, (await LoadedAsync(load)).Select(row => (long)row[0]!));

        // A value that is missing and a key that is repeated are told with the columns' own names.
        await Controller.ExecuteAsync(new UpdateRowsCommand(load.From, [Set("read", null)]) { Filters = [Is("example", 1L)] });
        var missing = await AssertRefusesAsync(load);
        await Controller.ExecuteAsync(new UpdateRowsCommand(load.From, [Set("read", 1)]) { Filters = [Is("example", 1L)] });
        await InputAsync(load, Row(3, 3));
        var repeated = await AssertRefusesAsync(load);

        Assert.Equal($"1 row of {load.Source} has no value in 'read', which {load.Target} requires.", missing.Message);
        Assert.Equal(
            $"{load.Source} returns more than one row for the same example, t, for example example = 3, t = 3 (2 rows).",
            repeated.Message);
    }

    // A load that adds and changes, and deletes nothing

    [Fact]
    public async Task AnUpsertAddsTheNewRowsChangesTheOnesThatDifferAndDeletesNone()
    {
        var load = await CreateOrdersUpsertAsync();
        await InputAsync(load, [1L, "Ada", 10m], [2L, "Grace", 20m], [3L, "Ada", 30m]);
        var first = await RunAndCountAsync(load);

        // Order 1 changes, order 2 leaves the input, order 3 stays as it is, and order 4 is new.
        await Controller.ExecuteAsync(
            new UpdateRowsCommand(load.From, [Set("customer", "Lovelace"), Set("amount", 11m)]) { Filters = [Is("order_id", 1L)] });
        await Controller.ExecuteAsync(new DeleteRowsCommand(load.From) { Filters = [Is("order_id", 2L)] });
        await InputAsync(load, [4L, "Edsger", 40m]);
        var later = await RunAndCountAsync(load);
        var again = await RunAndCountAsync(load);

        Assert.Equal(new SqlLoadCounts(Read: 3, Added: 3, Changed: 0, Deleted: 0), first);
        Assert.Equal(new SqlLoadCounts(Read: 3, Added: 1, Changed: 1, Deleted: 0), later);
        Assert.Equal(new SqlLoadCounts(Read: 3, Added: 0, Changed: 0, Deleted: 0), again);
        Assert.Equal(
            new object?[][] { [1L, "Lovelace", 11m], [2L, "Grace", 20m], [3L, "Ada", 30m], [4L, "Edsger", 40m] },
            await LoadedAsync(load));
    }

    [Fact]
    public async Task AnUpsertOfARelationThatReturnsNoRowsLeavesTheTableAsItWas()
    {
        var load = await CreateOrdersUpsertAsync();
        await InputAsync(load, [1L, "Ada", 10m], [2L, "Grace", null]);
        await RunAsync(load);

        await Controller.ExecuteAsync(new DeleteRowsCommand(load.From) { AllRows = true });
        var counts = await RunAndCountAsync(load);

        Assert.Equal(new SqlLoadCounts(Read: 0, Added: 0, Changed: 0, Deleted: 0), counts);
        Assert.Equal(new object?[][] { [1L, "Ada", 10m], [2L, "Grace", null] }, await LoadedAsync(load));
    }

    [Fact]
    public async Task AnUpsertOfATableThatIsNothingButItsKeyAddsTheKeysThatAreNew()
    {
        var load = await CreateLoadAsync(
            [Column("code", SqlDataKind.String, isNullable: false, maxLength: 3)], ["code"], upsert: true);
        await InputAsync(load, ["EUR"], ["USD"]);
        var first = await RunAndCountAsync(load);

        await Controller.ExecuteAsync(new DeleteRowsCommand(load.From) { AllRows = true });
        await InputAsync(load, ["GBP"], ["USD"]);
        var later = await RunAndCountAsync(load);

        Assert.Equal(new SqlLoadCounts(Read: 2, Added: 2, Changed: 0, Deleted: 0), first);
        Assert.Equal(new SqlLoadCounts(Read: 2, Added: 1, Changed: 0, Deleted: 0), later);
        Assert.Equal(new object?[][] { ["EUR"], ["GBP"], ["USD"] }, await LoadedAsync(load));
    }

    [Fact]
    public async Task AnUpsertRefusesTheRowsALoadRefusesAndLeavesTheTableAsItWas()
    {
        var load = await CreateOrdersUpsertAsync();
        await InputAsync(load, [1L, "Ada", 10m]);
        await RunAsync(load);

        await InputAsync(load, [2L, null, 20m]);
        var missing = await AssertRefusesAsync(load);
        await Controller.ExecuteAsync(new DeleteRowsCommand(load.From) { Filters = [Is("order_id", 2L)] });
        await InputAsync(load, [3L, "Grace", 30m], [3L, "Edsger", 31m]);
        var repeated = await AssertRefusesAsync(load);

        Assert.Equal($"1 row of {load.Source} has no value in 'customer', which {load.Target} requires.", missing.Message);
        Assert.Equal(
            $"{load.Source} returns more than one row for the same order_id, for example order_id = 3 (2 rows).",
            repeated.Message);
        Assert.Equal(new object?[][] { [1L, "Ada", 10m] }, await LoadedAsync(load));
    }

    // What makes an upsert worth having: the relation can leave out what the table holds already.
    [Fact]
    public async Task TheRelationOfAnUpsertCanReadTheTableItIsLoadedInto()
    {
        var load = await CreateOrdersLoadAsync();
        await InputAsync(load, [1L, "Ada", 10m], [2L, "Grace", 20m]);
        var dialect = Controller.Dialect;
        var view = new SqlObjectName("transform", Unique("v_new"));
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = view,
            Definition =
                $"SELECT order_id, customer, amount FROM {dialect.Quote(load.From)} " +
                $"WHERE order_id > (SELECT COALESCE(MAX(held.order_id), 0) FROM {dialect.Quote(load.Into.Name)} held)",
        }));
        var upsert = load with { From = view, Procedure = new SqlObjectName("transform", Unique("up_new")) };
        await Controller.ExecuteAsync(new CreateOrReplaceProcedureCommand(new SqlProcedure
        {
            Name = upsert.Procedure,
            Definition = dialect.UpsertSql(view, load.Into),
        }));

        var first = await RunAndCountAsync(upsert);
        await InputAsync(load, [3L, "Edsger", 30m]);
        var later = await RunAndCountAsync(upsert);

        Assert.Equal(new SqlLoadCounts(Read: 2, Added: 2, Changed: 0, Deleted: 0), first);
        Assert.Equal(new SqlLoadCounts(Read: 1, Added: 1, Changed: 0, Deleted: 0), later);
        Assert.Equal(3, (await LoadedAsync(load)).Length);
    }

    // The body

    [Fact]
    public async Task TheBodyReadsBackAsItWasWritten()
    {
        var load = await CreateOrdersLoadAsync();
        var upsert = await CreateOrdersUpsertAsync();

        var stored = await Controller.QueryAsync(new GetProcedureQuery(load.Procedure));
        var storedUpsert = await Controller.QueryAsync(new GetProcedureQuery(upsert.Procedure));

        Assert.Equal(Controller.Dialect.LoadSql(load.From, load.Into), stored!.Definition);
        Assert.Empty(stored.Parameters);
        Assert.Equal(Controller.Dialect.UpsertSql(upsert.From, upsert.Into), storedUpsert!.Definition);
        Assert.NotEqual(Controller.Dialect.LoadSql(upsert.From, upsert.Into), storedUpsert.Definition);
    }

    [Fact]
    public void ANameThatIsNotSafeIsRefusedBeforeAnythingIsWritten()
    {
        var into = new SqlTable
        {
            Name = new SqlObjectName("warehouse", "orders"),
            Columns = [Column("order_id", SqlDataKind.Int64, isNullable: false), Column("a]; DROP TABLE x; --", SqlDataKind.String)],
            KeyColumns = [new("order_id")],
        };

        Assert.Throws<ArgumentException>(() => Controller.Dialect.LoadSql(new("warehouse", "in_orders"), into));
        Assert.Throws<ArgumentException>(
            () => Controller.Dialect.LoadSql(new("warehouse", "in'; DROP TABLE x; --"), OrdersTable(into.Name)));
    }
}
