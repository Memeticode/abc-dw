using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// A page of rows read from a relation and what is joined to it, as the consumer: what is
/// joined and kept, how text is compared and ordered, a column of a fixed width, the keys
/// that are made sure of with the rows, and that nothing is read with more than the role's rights.
/// </summary>
/// <remarks>
/// The tests have a database of their own that is set up, since the read goes through the
/// routine of the consumer's role, which setting a database up makes.
/// </remarks>
public abstract class ReadContractTests(SqlEngineFixture engine) : SqlContractTests(engine), IAsyncLifetime
{
    private ISqlDbController? _database;

    protected override ISqlDbController Controller =>
        _database ?? throw new InvalidOperationException("The test has not been initialized.");

    public async ValueTask InitializeAsync() => _database = await Engine.GetOwnDatabaseAsync(nameof(ReadContractTests));

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static SqlObjectName Warehouse(string name) => new("warehouse", Unique(name));

    private static SqlReadColumn Column(string alias, string name, SqlDataKind kind, bool isFixedWidth = false) =>
        new(alias, new(name), kind, isFixedWidth);

    private static SqlReadParameter Named(string name, SqlDataKind kind) => new(name, kind);

    private static SqlReadComparison Compare(SqlReadComparisonOperator how, SqlReadExpression left, SqlReadExpression right) =>
        new(how, left, right);

    private Task<SqlReadResult> ReadAsync(
        SqlRead read, int limit = 100, long offset = 0, SqlKeyCheck[]? checks = null, params SqlReadValue[] values) =>
        Controller.QueryAsync(new ReadQuery
        {
            Read = read, KeyChecks = checks ?? [], Values = values, Limit = limit, Offset = offset, RunAs = AbcDwRoles.ConsumerReads,
        });

    /// <summary>Makes a table as it is written, which both engines take, and lets the consumer read it.</summary>
    private async Task<SqlObjectName> MakeAsync(string name, string columns)
    {
        var table = Warehouse(name);
        await Engine.RunSqlAsync(Controller, $"CREATE TABLE warehouse.{table.Name} ({columns})");
        await Engine.RunSqlAsync(Controller, $"GRANT SELECT ON warehouse.{table.Name} TO abcdw_consumer");
        return table;
    }

    private Task InsertAsync(SqlObjectName table, string[] columns, params object?[][] rows) =>
        Controller.ExecuteAsync(new InsertRowsCommand(table, columns.Select(column => new SqlColumnName(column)).ToArray(), rows));

    /// <summary>A table of words, some of which differ only in capitals or in spaces at the end, and one row with none.</summary>
    private async Task<SqlObjectName> WordsAsync()
    {
        var words = await MakeAsync("words", "id int NOT NULL PRIMARY KEY, word varchar(10)");
        await InsertAsync(words, ["id", "word"], [1, "ma"], [2, "MA  "], [3, null], [4, "MA"], [5, "MA "]);
        return words;
    }

    [Fact]
    public async Task RowsAreReadWithWhatIsJoinedToThemUnderAConditionInOrderAndAPageAtATime()
    {
        var calls = Warehouse("calls");
        var people = Warehouse("people");
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = people,
            Columns =
            [
                new SqlColumn { Name = new("person_id"), DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = new("name"), DataKind = SqlDataKind.String, MaxLength = 40 },
            ],
            KeyColumns = [new("person_id")],
        }));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = calls,
            Columns =
            [
                new SqlColumn { Name = new("id"), DataKind = SqlDataKind.Int64, IsNullable = false },
                new SqlColumn { Name = new("status"), DataKind = SqlDataKind.String, MaxLength = 20 },
                new SqlColumn { Name = new("person_id"), DataKind = SqlDataKind.Int32 },
                new SqlColumn { Name = new("seconds"), DataKind = SqlDataKind.Decimal, Precision = 9, Scale = 2 },
                new SqlColumn { Name = new("made_on"), DataKind = SqlDataKind.Date },
                new SqlColumn { Name = new("is_long"), DataKind = SqlDataKind.Boolean },
            ],
            KeyColumns = [new("id")],
        }));
        await InsertAsync(people, ["person_id", "name"], [1, "Ada"], [2, "Grace"], [3, "Edsger"]);
        await InsertAsync(
            calls,
            ["id", "status", "person_id", "seconds", "made_on", "is_long"],
            [1L, "hot", 2, 30.50m, new DateOnly(2026, 3, 1), false],
            [2L, "cold", 1, 700.00m, new DateOnly(2026, 3, 2), true],
            [3L, "hot", null, 12.25m, new DateOnly(2026, 3, 3), false],     // a call to nobody
            [4L, "hot", 99, 8.00m, new DateOnly(2026, 3, 4), null],         // a call to someone who is not among the people
            [5L, "cold", 3, 5.00m, new DateOnly(2026, 3, 5), false],        // neither hot nor long
            [6L, "hot", 1, 45.00m, new DateOnly(2026, 2, 1), false]);       // before the day asked from

        var id = Column("t0", "id", SqlDataKind.Int64);
        var name = Column("j1", "name", SqlDataKind.String);
        var read = new SqlRead
        {
            From = new(calls, "t0"),
            Joins = [new(new(people, "j1"), Compare(SqlReadComparisonOperator.Equal, Column("j1", "person_id", SqlDataKind.Int32), Column("t0", "person_id", SqlDataKind.Int32)))],
            Where = new SqlReadLogic(SqlReadLogicOperator.And,
            [
                Compare(SqlReadComparisonOperator.GreaterThanOrEqual, Column("t0", "made_on", SqlDataKind.Date), Named("from", SqlDataKind.Date)),
                new SqlReadLogic(SqlReadLogicOperator.Or,
                [
                    Compare(SqlReadComparisonOperator.Equal, Column("t0", "status", SqlDataKind.String), Named("status", SqlDataKind.String)),
                    Column("t0", "is_long", SqlDataKind.Boolean),
                ]),
            ]),
            Outputs = [name, id, Column("t0", "seconds", SqlDataKind.Decimal), Column("t0", "made_on", SqlDataKind.Date), Column("t0", "is_long", SqlDataKind.Boolean)],
            OrderBy = [new(0), new(1)],
        };
        SqlReadValue[] values = [new("from", SqlDataKind.Date, new DateOnly(2026, 3, 1)), new("status", SqlDataKind.String, "hot")];

        var all = await ReadAsync(read, values: values);

        // A call keeps its row whether or not it finds a person, and those that find none come last.
        Assert.Null(all.BrokenKeyCheck);
        Assert.False(all.HasMore);
        Assert.Equal(
            [("Ada", 2L), ("Grace", 1L), (null, 3L), (null, 4L)],
            all.Rows.Select(row => ((string?)row[0], (long)row[1]!)));

        // Each value arrives as its kind.
        Assert.Equal<object?>(["Grace", 1L, 30.50m, new DateOnly(2026, 3, 1), false], all.Rows[1]);
        Assert.Null(all.Rows[3][4]);

        // A page says whether rows follow it, and the next begins where it ended.
        var first = await ReadAsync(read, limit: 3, values: values);
        var second = await ReadAsync(read, limit: 3, offset: 3, values: values);
        Assert.True(first.HasMore);
        Assert.Equal([2L, 1L, 3L], first.Rows.Select(row => (long)row[1]!));
        Assert.False(second.HasMore);
        Assert.Equal([4L], second.Rows.Select(row => (long)row[1]!));
        Assert.Empty((await ReadAsync(read, offset: 10, values: values)).Rows);

        // The largest first leaves those with nothing last all the same.
        var descending = await ReadAsync(read with { OrderBy = [new(0, Descending: true), new(1, Descending: true)] }, values: values);
        Assert.Equal([1L, 2L, 4L, 3L], descending.Rows.Select(row => (long)row[1]!));

        // What cannot be told to hold does not: a call whose length is not known is not long, and not "not long" either.
        var notLong = await ReadAsync(
            read with { Where = new SqlReadLogic(SqlReadLogicOperator.Not, [Column("t0", "is_long", SqlDataKind.Boolean)]), OrderBy = [new(1)] });
        Assert.Equal([1L, 3L, 5L, 6L], notLong.Rows.Select(row => (long)row[1]!));
    }

    [Fact]
    public async Task TextIsComparedCharacterForCharacterAndNothingIsEqualOnlyToNothing()
    {
        var words = await WordsAsync();
        var word = Column("t0", "word", SqlDataKind.String);
        async Task<int[]> FoundAsync(SqlReadComparisonOperator how, string? value) =>
            (await ReadAsync(
                new SqlRead
                {
                    From = new(words, "t0"),
                    Where = Compare(how, word, Named("word", SqlDataKind.String)),
                    Outputs = [Column("t0", "id", SqlDataKind.Int32)],
                    OrderBy = [new(0)],
                },
                values: new SqlReadValue("word", SqlDataKind.String, value)))
            .Rows.Select(row => (int)row[0]!).ToArray();

        // Capitals count, and so does every space at the end.
        Assert.Equal((int[])[4], await FoundAsync(SqlReadComparisonOperator.Equal, "MA"));
        Assert.Equal((int[])[5], await FoundAsync(SqlReadComparisonOperator.Equal, "MA "));
        Assert.Equal((int[])[2], await FoundAsync(SqlReadComparisonOperator.Equal, "MA  "));
        Assert.Equal((int[])[1], await FoundAsync(SqlReadComparisonOperator.Equal, "ma"));
        Assert.Empty(await FoundAsync(SqlReadComparisonOperator.Equal, " MA"));
        Assert.Empty(await FoundAsync(SqlReadComparisonOperator.Equal, "Ma"));
        Assert.Empty(await FoundAsync(SqlReadComparisonOperator.Equal, ""));
        Assert.Equal((int[])[1, 2, 5], await FoundAsync(SqlReadComparisonOperator.NotEqual, "MA"));

        // Text that goes on is larger than where it stops, and a capital comes before its small letter.
        Assert.Equal((int[])[4], await FoundAsync(SqlReadComparisonOperator.LessThan, "MA "));
        Assert.Equal((int[])[4, 5], await FoundAsync(SqlReadComparisonOperator.LessThanOrEqual, "MA "));
        Assert.Equal((int[])[1, 2], await FoundAsync(SqlReadComparisonOperator.GreaterThan, "MA "));

        // Nothing is equal to nothing only where that is what is asked.
        Assert.Empty(await FoundAsync(SqlReadComparisonOperator.Equal, null));
        Assert.Empty(await FoundAsync(SqlReadComparisonOperator.NotEqual, null));
        Assert.Equal((int[])[3], await FoundAsync(SqlReadComparisonOperator.Same, null));
        Assert.Equal((int[])[4], await FoundAsync(SqlReadComparisonOperator.Same, "MA"));
    }

    [Fact]
    public async Task TextThatDiffersOnlyInCapitalsOrSpacesAtTheEndHasOneOrderSoEachRowIsOnOnePage()
    {
        var words = await WordsAsync();
        async Task<string?[]> PagedAsync(bool descending)
        {
            var seen = new List<string?>();
            for (var offset = 0; ; offset++)
            {
                // Ordered by the word alone: nothing else tells one row from another.
                var page = await ReadAsync(
                    new SqlRead
                    {
                        From = new(words, "t0"),
                        Outputs = [Column("t0", "word", SqlDataKind.String)],
                        OrderBy = [new(0, descending)],
                    },
                    limit: 1,
                    offset: offset);
                seen.AddRange(page.Rows.Select(row => (string?)row[0]));
                if (!page.HasMore)
                {
                    return [.. seen];
                }
            }
        }

        Assert.Equal((string?[])["MA", "MA ", "MA  ", "ma", null], await PagedAsync(descending: false));
        Assert.Equal((string?[])["ma", "MA  ", "MA ", "MA", null], await PagedAsync(descending: true));
    }

    [Fact]
    public async Task AColumnOfAFixedWidthIsReadComparedJoinedAndOrderedWithoutTheSpacesItIsFilledWith()
    {
        var states = await MakeAsync("states", "code char(5) NOT NULL, label varchar(20)");
        var places = await MakeAsync("places", "id int NOT NULL PRIMARY KEY, state varchar(5)");
        await InsertAsync(states, ["code", "label"], ["MA", "Massachusetts"], ["ma", "small"], ["NH", "New Hampshire"]);
        await InsertAsync(places, ["id", "state"], [1, "MA"], [2, "MA "], [3, "NH"], [4, "ma"], [5, null]);
        var code = Column("j1", "code", SqlDataKind.String, isFixedWidth: true);
        var state = Column("t0", "state", SqlDataKind.String);

        // The spaces a fixed width is filled with are no part of the value: it is what was put in.
        var read = new SqlRead
        {
            From = new(places, "t0"),
            Joins = [new(new(states, "j1"), Compare(SqlReadComparisonOperator.Equal, code, state))],
            Outputs = [Column("t0", "id", SqlDataKind.Int32), code, Column("j1", "label", SqlDataKind.String)],
            OrderBy = [new(0)],
        };
        var joined = await ReadAsync(read, checks: [new(new(states, "k"), [Column("k", "code", SqlDataKind.String, isFixedWidth: true)])]);

        // "MA " in a column that keeps its spaces is another value than "MA", and finds no state.
        Assert.Null(joined.BrokenKeyCheck);
        Assert.Equal<object?[]>(
            [[1, "MA", "Massachusetts"], [2, null, null], [3, "NH", "New Hampshire"], [4, "ma", "small"], [5, null, null]],
            joined.Rows.Select(row => row.ToArray()));

        async Task<string?[]> CodesAsync(SqlReadComparisonOperator how, string value) =>
            (await ReadAsync(
                new SqlRead
                {
                    From = new(states, "j1"),
                    Where = Compare(how, code, Named("code", SqlDataKind.String)),
                    Outputs = [code],
                    OrderBy = [new(0)],
                },
                values: new SqlReadValue("code", SqlDataKind.String, value)))
            .Rows.Select(row => (string?)row[0]).ToArray();
        Assert.Equal((string?[])["MA"], await CodesAsync(SqlReadComparisonOperator.Equal, "MA"));
        Assert.Empty(await CodesAsync(SqlReadComparisonOperator.Equal, "MA   "));
        Assert.Equal((string?[])["MA", "NH", "ma"], await CodesAsync(SqlReadComparisonOperator.NotEqual, "none"));
    }

    [Fact]
    public async Task NoRowIsReadWhileAKeyDoesNotHoldAndTheAnswerSaysWhichKey()
    {
        var things = await MakeAsync("things", "id int, code varchar(5), label varchar(20)");
        await InsertAsync(things, ["id", "code", "label"], [1, "a", "one"], [2, "A", "two"], [3, "a ", "three"]);
        var read = new SqlRead { From = new(things, "t0"), Outputs = [Column("t0", "label", SqlDataKind.String)], OrderBy = [new(0)] };
        SqlKeyCheck ById() => new(new(things, "k"), [Column("k", "id", SqlDataKind.Int32)]);
        SqlKeyCheck ByCode() => new(new(things, "k"), [Column("k", "code", SqlDataKind.String)]);
        SqlKeyCheck ByBoth() => new(new(things, "k"), [Column("k", "id", SqlDataKind.Int32), Column("k", "code", SqlDataKind.String)]);

        // Every key holds: codes that differ in a capital or a space at the end are different codes.
        var sound = await ReadAsync(read, checks: [ById(), ByCode(), ByBoth()]);
        Assert.Null(sound.BrokenKeyCheck);
        Assert.Equal(["one", "three", "two"], sound.Rows.Select(row => (string?)row[0]));

        // A second row with the same id: the first check does not hold, and nothing is read.
        await InsertAsync(things, ["id", "code", "label"], [1, "b", "one again"]);
        var repeated = await ReadAsync(read, checks: [ByCode(), ById(), ByBoth()]);
        Assert.Equal(1, repeated.BrokenKeyCheck);
        Assert.Empty(repeated.Rows);
        Assert.False(repeated.HasMore);

        // The pair still tells every row apart, and where only that is asked the rows are read.
        Assert.Equal(4, (await ReadAsync(read, checks: [ByBoth(), ByCode()])).Rows.Count);

        // A row with nothing in a column of the key breaks it as a second row does, also where only part is missing.
        await InsertAsync(things, ["id", "code", "label"], [7, null, "no code"]);
        Assert.Equal(0, (await ReadAsync(read, checks: [ByCode()])).BrokenKeyCheck);
        Assert.Equal(0, (await ReadAsync(read, checks: [ByBoth()])).BrokenKeyCheck);

        // With no key asked for, the same rows are simply read.
        Assert.Equal(5, (await ReadAsync(read)).Rows.Count);
    }

    [Fact]
    public async Task WhatTheConsumerMayNotReadIsNotReadAndNothingElseIsUsedInItsPlace()
    {
        // A table of AbcDw's own, which the login AbcDw connects with reads and the consumer does not.
        var own = AbcDwDatabase.OwnTables[0];
        var first = own.Columns[0];
        Assert.NotNull(await Controller.QueryAsync(new GetReadRefusalQuery(own.Name, AbcDwRoles.ConsumerReads)));
        await Controller.QueryAsync(new GetRowsQuery(own.Name, 1));

        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => ReadAsync(
            new SqlRead { From = new(own.Name, "t0"), Outputs = [Column("t0", first.Name.Name, first.DataKind)] }));
    }

    [Fact]
    public async Task AReadThatCannotBeWrittenIsRefusedBeforeAnythingIsAsked()
    {
        var words = await WordsAsync();
        SqlRead Reading(params SqlReadExpression[] outputs) => new() { From = new(words, "t0"), Outputs = outputs };
        var word = Column("t0", "word", SqlDataKind.String);

        await Assert.ThrowsAsync<ArgumentException>(() => ReadAsync(Reading(Column("t9", "word", SqlDataKind.String))));
        await Assert.ThrowsAsync<ArgumentException>(() => ReadAsync(Reading(Named("missing", SqlDataKind.String))));
        await Assert.ThrowsAsync<ArgumentException>(() => ReadAsync(Reading()));
        await Assert.ThrowsAsync<ArgumentException>(() => ReadAsync(Reading(word) with { OrderBy = [new(3)] }));
        await Assert.ThrowsAsync<ArgumentException>(() => ReadAsync(Reading(word) with { Where = word }));
        await Assert.ThrowsAsync<NotSupportedException>(() => ReadAsync(Reading(Column("t0", "word", SqlDataKind.JSON))));
        await Assert.ThrowsAsync<NotSupportedException>(
            () => ReadAsync(Reading(Compare(SqlReadComparisonOperator.Equal, word, word))));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new ReadQuery { Read = Reading(word), Limit = 0, RunAs = AbcDwRoles.ConsumerReads });
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new ReadQuery { Read = Reading(word), Limit = GetRowsQuery.MaxLimit + 1, RunAs = AbcDwRoles.ConsumerReads });
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new ReadQuery { Read = Reading(word), Limit = 1, Offset = -1, RunAs = AbcDwRoles.ConsumerReads });
    }
}
