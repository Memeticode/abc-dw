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

    // Rows of groups

    private static SqlReadAggregate Count(SqlReadExpression? when = null) => new(SqlReadAggregateFunction.Count, null, when);

    private static SqlReadAggregate Sum(SqlReadExpression of, SqlReadExpression? when = null) => new(SqlReadAggregateFunction.Sum, of, when);

    private static SqlReadArithmetic Add(SqlReadExpression one, SqlReadExpression other) => new(SqlReadArithmeticOperator.Add, one, other);

    private static SqlReadArithmetic Subtract(SqlReadExpression from, SqlReadExpression what) => new(SqlReadArithmeticOperator.Subtract, from, what);

    private static SqlReadArithmetic Multiply(SqlReadExpression one, SqlReadExpression other) => new(SqlReadArithmeticOperator.Multiply, one, other);

    private static SqlReadArithmetic Divide(SqlReadExpression what, SqlReadExpression by) => new(SqlReadArithmeticOperator.Divide, what, by);

    private static string? Written(object? number) => number switch
    {
        null => null,
        decimal exact => exact.ToString(System.Globalization.CultureInfo.InvariantCulture),
        _ => Convert.ToString(number, System.Globalization.CultureInfo.InvariantCulture),
    };

    [Fact]
    public async Task RowsAreGroupedWithTheirCountsSumsAndSharesAndAGroupNoRowCountsForKeepsItsRow()
    {
        var sales = await MakeAsync(
            "sales",
            "id int NOT NULL PRIMARY KEY, region varchar(10), channel varchar(10), units int, amount decimal(12, 2), weight float, sold_on date");
        await InsertAsync(
            sales,
            ["id", "region", "channel", "units", "amount", "weight", "sold_on"],
            [1, "MA", "web", 1, 1.00m, 0.5, new DateOnly(2026, 3, 3)],
            [2, "MA", "shop", 0, 0.00m, 0.25, new DateOnly(2026, 3, 1)],
            [3, "MA", "shop", 0, 0.00m, 0.25, new DateOnly(2026, 3, 2)],
            [4, "NH", "web", 2, 10.50m, 1.5, new DateOnly(2026, 4, 1)],
            [5, "NH", "web", 1, 0.25m, 1.5, new DateOnly(2026, 4, 2)],
            [6, "ON", "shop", 5, 99.99m, 2.0, new DateOnly(2026, 5, 1)],
            [7, null, "web", 7, 1.00m, 1.0, new DateOnly(2026, 6, 1)]);
        var region = Column("t0", "region", SqlDataKind.String);
        var units = Column("t0", "units", SqlDataKind.Int32);
        var amount = Column("t0", "amount", SqlDataKind.Decimal);
        var weight = Column("t0", "weight", SqlDataKind.Float64);
        var onTheWeb = Compare(SqlReadComparisonOperator.Equal, Column("t0", "channel", SqlDataKind.String), Named("channel", SqlDataKind.String));
        var read = new SqlRead
        {
            From = new(sales, "t0"),
            GroupBy = [region],
            Outputs =
            [
                region,
                Count(),
                Count(onTheWeb),
                Divide(Count(onTheWeb), Count()),
                Sum(units),
                Sum(amount),
                Sum(weight),
                new SqlReadAggregate(SqlReadAggregateFunction.Minimum, Column("t0", "sold_on", SqlDataKind.Date)),
                new SqlReadAggregate(SqlReadAggregateFunction.Maximum, amount),
                Divide(Sum(amount), Sum(units)),
                Divide(Sum(weight), Count()),
                Sum(amount, onTheWeb),
            ],
            OrderBy = [new(0)],
        };
        SqlReadValue[] values = [new("channel", SqlDataKind.String, "web")];

        var all = await ReadAsync(read, values: values);

        // A row for each region, the one with none last. ON sold nothing on the web and keeps its row: none of one, a share of zero, and no sum.
        Assert.Equal<object?[]>(
            [
                ["MA", 3L, 1L, 0.3333333333m, 1m, 1.00m, 1.0, new DateOnly(2026, 3, 1), 1.00m, 1m, 1.0 / 3, 1.00m],
                ["NH", 2L, 2L, 1m, 3m, 10.75m, 3.0, new DateOnly(2026, 4, 1), 10.50m, 3.5833333333m, 1.5, 10.75m],
                ["ON", 1L, 0L, 0m, 5m, 99.99m, 2.0, new DateOnly(2026, 5, 1), 99.99m, 19.998m, 2.0, null],
                [null, 1L, 1L, 1m, 7m, 1.00m, 1.0, new DateOnly(2026, 6, 1), 1.00m, 0.1428571429m, 1.0, 1.00m],
            ],
            all.Rows.Select(row => row.ToArray()));

        // What is exact is written the same on every engine: a share to ten places, a sum as its column is.
        Assert.Equal(["0.3333333333", "1.0000000000", "0.0000000000", "1.0000000000"], all.Rows.Select(row => Written(row[3])));
        Assert.Equal(["1", "3", "5", "7"], all.Rows.Select(row => Written(row[4])));
        Assert.Equal(["1.00", "10.75", "99.99", "1.00"], all.Rows.Select(row => Written(row[5])));
        Assert.Equal(["1.0000000000", "3.5833333333", "19.9980000000", "0.1428571429"], all.Rows.Select(row => Written(row[9])));

        // What is not exact going in is not said to be exact coming out.
        Assert.All(all.Rows, row => Assert.IsType<double>(row[6]));
        Assert.All(all.Rows, row => Assert.IsType<double>(row[10]));

        // Ordered by a share, the largest first, and by the region where shares are the same, a page at a time.
        var byShare = read with { OrderBy = [new(3, Descending: true), new(0)] };
        var first = await ReadAsync(byShare, limit: 3, values: values);
        var second = await ReadAsync(byShare, limit: 3, offset: 3, values: values);
        Assert.Equal(["NH", null, "MA"], first.Rows.Select(row => (string?)row[0]));
        Assert.True(first.HasMore);
        Assert.Equal(["ON"], second.Rows.Select(row => (string?)row[0]));
        Assert.False(second.HasMore);

        // A condition narrows what is grouped: a group with no row left is no row of the answer.
        var onTheWebOnly = await ReadAsync(read with { Where = onTheWeb }, values: values);
        Assert.Equal(["MA", "NH", null], onTheWebOnly.Rows.Select(row => (string?)row[0]));

        // Grouped by nothing, the answer is one row, also where no row is read: none of them, and no sum.
        var one = read with { GroupBy = [], Outputs = [Count(), Sum(amount), Divide(Count(onTheWeb), Count())], OrderBy = [] };
        Assert.Equal<object?[]>([[7L, 112.74m, 0.5714285714m]], (await ReadAsync(one, values: values)).Rows.Select(row => row.ToArray()));
        var none = await ReadAsync(
            one with { Where = Compare(SqlReadComparisonOperator.LessThan, Column("t0", "id", SqlDataKind.Int32), Named("least", SqlDataKind.Int32)) },
            values: [.. values, new("least", SqlDataKind.Int32, 0)]);
        Assert.Equal<object?[]>([[0L, null, null]], none.Rows.Select(row => row.ToArray()));
    }

    [Fact]
    public async Task GroupsOfTextThatDiffersOnlyInCapitalsOrSpacesAtTheEndAreApartAndEachIsOnOnePage()
    {
        var words = await WordsAsync();
        await InsertAsync(words, ["id", "word"], [6, "MA"], [7, "ma"]);
        var word = Column("t0", "word", SqlDataKind.String);
        async Task<(string? Word, long Count)[]> PagedAsync(bool descending)
        {
            var seen = new List<(string?, long)>();
            for (var offset = 0; ; offset++)
            {
                var page = await ReadAsync(
                    new SqlRead { From = new(words, "t0"), GroupBy = [word], Outputs = [word, Count()], OrderBy = [new(0, descending)] },
                    limit: 1,
                    offset: offset);
                seen.AddRange(page.Rows.Select(row => ((string?)row[0], (long)row[1]!)));
                if (!page.HasMore)
                {
                    return [.. seen];
                }
            }
        }

        // Four words and the rows with none: five groups, each as it is written, in one order whichever way it goes.
        Assert.Equal((IEnumerable<(string?, long)>)[("MA", 2), ("MA ", 1), ("MA  ", 1), ("ma", 2), (null, 1)], await PagedAsync(descending: false));
        Assert.Equal((IEnumerable<(string?, long)>)[("ma", 2), ("MA  ", 1), ("MA ", 1), ("MA", 2), (null, 1)], await PagedAsync(descending: true));

        // A column of a fixed width is grouped by what was put in, and given without its filling.
        var states = await MakeAsync("states", "id int NOT NULL PRIMARY KEY, code char(5)");
        await InsertAsync(states, ["id", "code"], [1, "MA"], [2, "MA"], [3, "ma"]);
        var code = Column("t0", "code", SqlDataKind.String, isFixedWidth: true);
        var byCode = await ReadAsync(new SqlRead { From = new(states, "t0"), GroupBy = [code], Outputs = [code, Count()], OrderBy = [new(0)] });
        Assert.Equal<object?[]>([["MA", 2L], ["ma", 1L]], byCode.Rows.Select(row => row.ToArray()));
    }

    [Fact]
    public async Task AnExactDivisionHasTheSameTenPlacesOnEveryEngineAndANumberThatDoesNotFitIsRefused()
    {
        var edges = await MakeAsync("edges", "name varchar(12) NOT NULL PRIMARY KEY, upper_part decimal(30, 12), lower_part decimal(30, 12), whole bigint");
        // Written as SQL, so that each number arrives digit for digit, the one with eleven decimal places too.
        await Engine.RunSqlAsync(
            Controller,
            $"""
            INSERT INTO warehouse.{edges.Name} (name, upper_part, lower_part, whole) VALUES
                ('a third', 1, 3, 9223372036854775807), ('b two thirds', 2, 3, 9223372036854775807), ('c minus', -2, 3, 1),
                ('d just under', 499, 10000000000000, 1), ('e half up', 5, 100000000000, 1), ('f half down', -5, 100000000000, 1),
                ('g by nothing', 1, 0, 1), ('h of nothing', NULL, 1, 1), ('i long', 0.12345678905, 1, 1), ('j large', 1234567890123456, 7, 1)
            """);
        var name = Column("t0", "name", SqlDataKind.String);
        var quotient = Divide(Sum(Column("t0", "upper_part", SqlDataKind.Decimal)), Sum(Column("t0", "lower_part", SqlDataKind.Decimal)));
        var read = new SqlRead { From = new(edges, "t0"), GroupBy = [name], Outputs = [name, quotient], OrderBy = [new(0)] };

        // A half goes away from zero, what is just under a half does not, and nothing comes of dividing by nothing or by zero.
        Assert.Equal(
            [
                "0.3333333333", "0.6666666667", "-0.6666666667", "0.0000000000", "0.0000000001", "-0.0000000001", null, null,
                "0.1234567891", "176366841446208.0000000000",
            ],
            (await ReadAsync(read)).Rows.Select(row => Written(row[1])));

        // A value sent with a read arrives digit for digit too: the one with eleven decimal places finds its row.
        var found = await ReadAsync(
            new SqlRead
            {
                From = new(edges, "t0"),
                Where = Compare(SqlReadComparisonOperator.Equal, Column("t0", "upper_part", SqlDataKind.Decimal), Named("value", SqlDataKind.Decimal)),
                Outputs = [name],
            },
            values: new SqlReadValue("value", SqlDataKind.Decimal, 0.12345678905m));
        Assert.Equal("i long", Assert.Single(found.Rows)[0]);

        // A sum of integers does not run out of 64 bits.
        var whole = await ReadAsync(read with { GroupBy = [], Outputs = [Sum(Column("t0", "whole", SqlDataKind.Int64))], OrderBy = [] });
        Assert.Equal(18446744073709551622m, whole.Rows[0][0]);

        // A numerator with more digits than an exact division takes is refused, and is not divided less exactly.
        await Engine.RunSqlAsync(
            Controller, $"INSERT INTO warehouse.{edges.Name} (name, upper_part, lower_part, whole) VALUES ('k too large', 10000000000000000, 1, 1)");
        await Assert.ThrowsAsync<SqlNumberOutOfRangeException>(() => ReadAsync(read));
    }

    [Fact]
    public async Task AnAverageIsItsSumOverItsCountAndWhatIsWorkedOutOnceForAllRowsIsReadFromRowsOfItsOwn()
    {
        var scores = await MakeAsync("scores", "id int NOT NULL PRIMARY KEY, team varchar(10), points int, rating decimal(6, 2), weight float");
        await Engine.RunSqlAsync(
            Controller,
            $"""
            INSERT INTO warehouse.{scores.Name} (id, team, points, rating, weight) VALUES
                (1, 'a', 1, 1.00, 0.5), (2, 'a', 1, 2.00, 0.25), (3, 'a', 0, NULL, 0.25),
                (4, 'b', 5, 4.50, 1), (5, 'b', 6, 4.50, 2),
                (6, 'c', 3, NULL, NULL)
            """);
        var team = Column("t0", "team", SqlDataKind.String);
        var points = Column("t0", "points", SqlDataKind.Int32);
        var rating = Column("t0", "rating", SqlDataKind.Decimal);
        var weight = Column("t0", "weight", SqlDataKind.Float64);
        SqlReadAggregate Average(SqlReadExpression of, SqlReadExpression? when = null) => new(SqlReadAggregateFunction.Average, of, when);
        var scored = Compare(SqlReadComparisonOperator.GreaterThan, points, Named("none", SqlDataKind.Int32));
        SqlReadValue[] values = [new("none", SqlDataKind.Int32, 0), new("team", SqlDataKind.String, "c")];

        // Every row, and every row but team c's: two sets of rows that a value is worked out from once.
        var all = new SqlReadRows(new(scores, "t0"), [], null);
        var others = new SqlReadRows(new(scores, "t0"), [], Compare(SqlReadComparisonOperator.NotEqual, team, Named("team", SqlDataKind.String)));
        var read = new SqlRead
        {
            From = new(scores, "t0"),
            GroupBy = [team],
            Outputs =
            [
                team,
                Average(points),
                Average(rating),
                Average(weight),
                Average(points, scored),
                new SqlReadAggregate(SqlReadAggregateFunction.Count, rating),
                Divide(Count(), new SqlReadOnce(all, Count())),
                new SqlReadOnce(all, Count()),
                new SqlReadOnce(all, Average(points)),
                Divide(Sum(points), new SqlReadOnce(others, Sum(points))),
            ],
            OrderBy = [new(0)],
        };

        var rows = (await ReadAsync(read, values: values)).Rows;

        // An average is of the rows that have a value, exact to ten places, the same digits on either engine, and
        // nothing where no row has one. What is worked out once is the same on every row.
        Assert.Equal(
            [
                "a|0.6666666667|1.5000000000|0.3333333333333333|1.0000000000|2|0.5000000000|6|2.6666666667|0.1538461538",
                "b|5.5000000000|4.5000000000|1.5|5.5000000000|2|0.3333333333|6|2.6666666667|0.8461538462",
                "c|3.0000000000|||3.0000000000|0|0.1666666667|6|2.6666666667|0.2307692308",
            ],
            rows.Select(row => string.Join("|", row.Select((value, at) => at == 3 && value is double approximate ? approximate.ToString("R", System.Globalization.CultureInfo.InvariantCulture) : Written(value)))));

        // The rows the answer is grouped from are narrowed to one team. What is worked out once is not: its rows are its own.
        var onlyA = await ReadAsync(read with { Where = Compare(SqlReadComparisonOperator.NotEqual, team, Named("team", SqlDataKind.String)), OrderBy = [new(0, Descending: true)] }, limit: 1, values: values);
        Assert.Equal<object?>(["b", 2L, 0.3333333333m, 6L], new[] { onlyA.Rows[0][0], onlyA.Rows[0][5], onlyA.Rows[0][6], onlyA.Rows[0][7] });
        Assert.True(onlyA.HasMore);

        // Values worked out from the very same rows are read together, once: two sets of rows, two reads beside the groups.
        var statement = (await Controller.QueryAsync(new GetReadStatementQuery(new ReadQuery { Read = read, Values = values, Limit = 10, RunAs = AbcDwRoles.ConsumerReads }))).Sql;
        Assert.Contains(") AS p0", statement);
        Assert.Contains(") AS p1", statement);
        Assert.DoesNotContain(") AS p2", statement);

        // An answer of one row can be made of what is worked out once alone, also where no row is read for it.
        var alone = await ReadAsync(
            new SqlRead
            {
                From = new(scores, "t0"),
                Where = Compare(SqlReadComparisonOperator.Equal, team, Named("team", SqlDataKind.String)),
                GroupBy = [],
                Outputs = [new SqlReadOnce(all, Count()), Divide(new SqlReadOnce(others, Count()), new SqlReadOnce(all, Count()))],
            },
            values: values);
        Assert.Equal<object?[]>([[6L, 0.8333333333m]], alone.Rows.Select(row => row.ToArray()));
    }

    [Fact]
    public async Task AGroupedReadThatCannotBeWrittenIsRefusedBeforeAnythingIsAsked()
    {
        var words = await WordsAsync();
        var word = Column("t0", "word", SqlDataKind.String);
        var id = Column("t0", "id", SqlDataKind.Int32);
        SqlRead Grouped(params SqlReadExpression[] outputs) => new() { From = new(words, "t0"), GroupBy = [word], Outputs = outputs };

        // What is neither grouped by nor worked out from the rows of a group is of no one group.
        await Assert.ThrowsAsync<ArgumentException>(() => ReadAsync(Grouped(word, id)));
        await Assert.ThrowsAsync<ArgumentException>(() => ReadAsync(Grouped(Divide(Count(), id))));
        await Assert.ThrowsAsync<ArgumentException>(() => ReadAsync(Grouped(Add(Count(), Multiply(id, Count())))));
        await Assert.ThrowsAsync<ArgumentException>(() => ReadAsync(Grouped(Compare(SqlReadComparisonOperator.GreaterThan, id, Count()))));
        await Assert.ThrowsAsync<ArgumentException>(() => ReadAsync(Grouped(new SqlReadIsNothing(id))));
        await Assert.ThrowsAsync<NotSupportedException>(() => ReadAsync(Grouped(Sum(word))));
        await Assert.ThrowsAsync<NotSupportedException>(() => ReadAsync(Grouped(new SqlReadAggregate(SqlReadAggregateFunction.Average, word))));
        await Assert.ThrowsAsync<NotSupportedException>(() => ReadAsync(Grouped(new SqlReadAggregate(SqlReadAggregateFunction.Maximum, word))));

        // A calculation is of numbers, in a group as in a row.
        await Assert.ThrowsAsync<ArgumentException>(() => ReadAsync(Grouped(Add(Count(), word))));
        await Assert.ThrowsAsync<ArgumentException>(
            () => ReadAsync(new SqlRead { From = new(words, "t0"), Outputs = [Multiply(id, word)] }));

        // An aggregate is of a group: a read that is not grouped has none.
        await Assert.ThrowsAsync<NotSupportedException>(() => ReadAsync(new SqlRead { From = new(words, "t0"), Outputs = [Count()] }));
    }

    // Calculations, and conditions as values

    /// <summary>
    /// Numbers to calculate with: whole ones of 32 and of 64 bits, decimals of ten, five, twelve, and two places,
    /// and floating-point numbers of 64 and of 32 bits. One row has nothing in most of them, and one has zeros.
    /// </summary>
    private async Task<SqlObjectName> NumbersAsync()
    {
        var numbers = await MakeAsync(
            "numbers",
            "name varchar(12) NOT NULL PRIMARY KEY, units int, more_units int, big bigint, price decimal(38, 10), rate decimal(6, 5), " +
            "fine decimal(30, 12), amount decimal(18, 2), weight float, ratio real");

        // Written as SQL, so that each number arrives digit for digit.
        await Engine.RunSqlAsync(
            Controller,
            $"""
            INSERT INTO warehouse.{numbers.Name} (name, units, more_units, big, price, rate, fine, amount, weight, ratio) VALUES
                ('a plain', 3, 4, 5, 1.2345678901, 0.5, 0.123456789012, 10.25, 0.5, 0.25),
                ('b half', 1, 1, 1, 0.00001, 0.00001, 0.00000000005, 0.01, 1.5, 0.5),
                ('c minus', -2, 5, -3, -0.00001, 0.00001, -0.00000000005, -10.25, -2.25, 0.5),
                ('d nothing', NULL, NULL, 1, NULL, 0.5, NULL, NULL, NULL, NULL),
                ('e large', 2000000000, 2000000000, 4000000000, 1234.5678901234, 0.5, 1, 1234567890123.45, 10000000000, 2),
                ('f fine', 1, 3, 1, 1000, 0.33333, 0.00000000005, 100.00, 3, 0.125),
                ('g zero', 5, 0, 0, 2, 0, 0, 0.00, 0, 0)
            """);
        return numbers;
    }

    /// <summary>The columns of the numbers, with or without how many decimal places each decimal holds.</summary>
    private static (SqlReadColumn Name, SqlReadColumn Units, SqlReadColumn MoreUnits, SqlReadColumn Big, SqlReadColumn Price, SqlReadColumn Rate,
        SqlReadColumn Fine, SqlReadColumn Amount, SqlReadColumn Weight, SqlReadColumn Ratio) Numbers(bool placesAreTold)
    {
        SqlReadColumn Decimal(string name, int places) => Column("t0", name, SqlDataKind.Decimal) with { Scale = placesAreTold ? places : null };
        return (
            Column("t0", "name", SqlDataKind.String), Column("t0", "units", SqlDataKind.Int32), Column("t0", "more_units", SqlDataKind.Int32),
            Column("t0", "big", SqlDataKind.Int64), Decimal("price", 10), Decimal("rate", 5), Decimal("fine", 12), Decimal("amount", 2),
            Column("t0", "weight", SqlDataKind.Float64), Column("t0", "ratio", SqlDataKind.Float32));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACalculationOfExactNumbersHasTheSameDigitsOnEveryEngineWhateverIsKnownOfItsNumbers(bool placesAreTold)
    {
        var numbers = await NumbersAsync();
        var (name, units, moreUnits, big, price, rate, fine, amount, _, _) = Numbers(placesAreTold);
        var read = new SqlRead
        {
            From = new(numbers, "t0"),
            Outputs =
            [
                name,
                Multiply(units, moreUnits),                                 // whole numbers, past 32 bits
                Subtract(Multiply(units, moreUnits), big),                  // one calculation of whole numbers in another
                Multiply(units, price),                                     // a whole number and a decimal
                Multiply(price, rate),                                      // two decimals, whose product has more than ten places
                Multiply(price, fine),                                      // a number of twelve places is taken to ten first
                Add(price, fine),                                           // in a sum as well
                Subtract(amount, Multiply(amount, rate)),                   // an amount less a part of it
                Multiply(Multiply(units, price), rate),                     // three numbers, two at a time
                Divide(units, moreUnits),                                   // whole numbers divided are a decimal
                Divide(price, rate),
                Add(Add(amount, amount), amount),                           // a sum of numbers of two places has ten
                Subtract(amount, Add(amount, price)),                       // what is taken away is worked out first
                Multiply(price, Named("factor", SqlDataKind.Decimal) with { Scale = placesAreTold ? 1 : null }),
                Multiply(amount, Named("long", SqlDataKind.Decimal) with { Scale = placesAreTold ? 11 : null }),
                Add(Multiply(units, moreUnits), price),                     // whole numbers worked out first, among decimals
            ],
            OrderBy = [new(0)],
        };
        SqlReadValue[] values = [new("factor", SqlDataKind.Decimal, 1.1m), new("long", SqlDataKind.Decimal, 0.12345678905m)];

        var rows = (await ReadAsync(read, values: values)).Rows;

        // A half goes away from zero in the tenth place, a number with more places is taken to ten before anything is
        // worked out from it, nothing comes of nothing or of dividing by zero, and every decimal is written with ten places.
        Assert.Equal<string?[]>(
            [
                ["a plain", "12", "7", "3.7037036703", "0.6172839451", "0.1524157875", "1.3580246791", "5.1250000000", "1.8518518352", "0.7500000000", "2.4691357802", "30.7500000000", "-1.2345678901", "1.3580246791", "1.2654320883", "13.2345678901"],
                ["b half", "1", "0", "0.0000100000", "0.0000000001", "0.0000000000", "0.0000100001", "0.0099999000", "0.0000000001", "1.0000000000", "1.0000000000", "0.0300000000", "-0.0000100000", "0.0000110000", "0.0012345679", "1.0000100000"],
                ["c minus", "-10", "-7", "0.0000200000", "-0.0000000001", "0.0000000000", "-0.0000100001", "-10.2498975000", "0.0000000002", "-0.4000000000", "-1.0000000000", "-30.7500000000", "0.0000100000", "-0.0000110000", "-1.2654320883", "-10.0000100000"],
                ["d nothing", null, null, null, null, null, null, null, null, null, null, null, null, null, null, null],
                ["e large", "4000000000000000000", "3999999996000000000", "2469135780246.8000000000", "617.2839450617", "1234.5678901234", "1235.5678901234", "617283945061.7250000000", "1234567890123.4000000000", "1.0000000000", "2469.1357802468", "3703703670370.3500000000", "-1234.5678901234", "1358.0246791357", "152415787640.6027396144", "4000000000000001234.5678901234"],
                ["f fine", "3", "2", "1000.0000000000", "333.3300000000", "0.0000001000", "1000.0000000001", "66.6670000000", "333.3300000000", "0.3333333333", "3000.0300003000", "300.0000000000", "-1000.0000000000", "1100.0000000000", "12.3456789100", "1003.0000000000"],
                ["g zero", "0", "0", "10.0000000000", "0.0000000000", "0.0000000000", "2.0000000000", "0.0000000000", "0.0000000000", null, null, "0.0000000000", "-2.0000000000", "2.2000000000", "0.0000000000", "2.0000000000"],
            ],
            rows.Select(row => row.Select(Written).ToArray()));

        // Whole numbers come out whole, and anything with a decimal in it or divided comes out a decimal.
        Assert.All(rows.Where(row => row[1] is not null), row =>
        {
            Assert.IsType<long>(row[1]);
            Assert.IsType<long>(row[2]);
            Assert.All(row.Skip(3), value => Assert.True(value is null or decimal));
        });

        // A calculation is asked about in a condition, and ordered by, as any value is.
        var dear = await ReadAsync(
            read with
            {
                Where = Compare(SqlReadComparisonOperator.GreaterThan, Multiply(units, price), Named("least", SqlDataKind.Int64)),
                Outputs = [name, Multiply(units, price)],
                OrderBy = [new(1, Descending: true)],
            },
            values: new SqlReadValue("least", SqlDataKind.Int64, 5L));
        Assert.Equal(["e large", "f fine", "g zero"], dear.Rows.Select(row => (string)row[0]!));
    }

    [Fact]
    public async Task ACalculationWithAFloatingPointNumberInItIsOneAndANumberThatDoesNotFitIsRefused()
    {
        var numbers = await NumbersAsync();
        var (name, units, moreUnits, big, price, rate, _, amount, weight, ratio) = Numbers(placesAreTold: true);
        var read = new SqlRead
        {
            From = new(numbers, "t0"),
            Outputs =
            [
                name,
                Multiply(weight, units),
                Divide(weight, moreUnits),
                Multiply(ratio, ratio),
                Add(ratio, price),
                Subtract(Multiply(weight, units), amount),
                Multiply(Add(units, moreUnits), weight),
            ],
            OrderBy = [new(0)],
        };

        var rows = (await ReadAsync(read)).Rows;

        // Every one is a floating-point number of 64 bits, also where both numbers were of 32, and nothing where a
        // number is missing or the divisor is zero.
        Assert.All(rows.SelectMany(row => row.Skip(1)), value => Assert.True(value is null or double));
        double?[][] expected =
        [
            [1.5, 0.125, 0.0625, 1.4845678901, -8.75, 3.5],
            [1.5, 1.5, 0.25, 0.50001, 1.49, 3],
            [4.5, -0.45, 0.25, 0.49999, 14.75, -6.75],
            [null, null, null, null, null, null],
            [2e19, 5, 4, 1236.5678901234, 2e19 - 1234567890123.45, 4e19],
            [3, 1, 0.015625, 1000.125, -97, 12],
            [0, null, 0, 2, 0, 0],
        ];
        Assert.Equal(expected.Length, rows.Count);
        for (var at = 0; at < expected.Length; at++)
        {
            for (var of = 0; of < expected[at].Length; of++)
            {
                var (wanted, given) = (expected[at][of], (double?)rows[at][of + 1]);
                Assert.True(
                    wanted is null ? given is null : given is not null && Math.Abs(given.Value - wanted.Value) <= Math.Abs(wanted.Value) * 1e-12,
                    $"Row {at}, output {of + 1}: {given} where {wanted} was expected.");
            }
        }

        // A whole number beyond 64 bits is refused, and is not worked out as a number that could hold it.
        await Assert.ThrowsAsync<SqlNumberOutOfRangeException>(
            () => ReadAsync(new SqlRead { From = new(numbers, "t0"), Outputs = [Multiply(big, big)] }));

        // So is a division whose first number has more digits than an exact division takes.
        await Engine.RunSqlAsync(
            Controller,
            $"INSERT INTO warehouse.{numbers.Name} (name, units, more_units, big, price, rate, amount) VALUES ('h huge', 1, 1, 1, 12345678901234567.5, 0.5, 1)");
        await Assert.ThrowsAsync<SqlNumberOutOfRangeException>(
            () => ReadAsync(new SqlRead { From = new(numbers, "t0"), Outputs = [Divide(price, rate)] }));

        // A product takes thirteen digits before the decimal point of its first number on every engine. One with
        // more is refused or worked out right, as the engine can, and is never given less exactly.
        await Engine.RunSqlAsync(Controller, $"UPDATE warehouse.{numbers.Name} SET price = 12345678901234.5 WHERE name = 'h huge'");
        var huge = new SqlRead
        {
            From = new(numbers, "t0"),
            Where = Compare(SqlReadComparisonOperator.Equal, name, Named("name", SqlDataKind.String)),
            Outputs = [Multiply(price, rate)],
        };
        try
        {
            Assert.Equal("6172839450617.2500000000", Written(Assert.Single((await ReadAsync(huge, values: new SqlReadValue("name", SqlDataKind.String, "h huge"))).Rows)[0]));
        }
        catch (SqlNumberOutOfRangeException)
        {
        }
    }

    [Fact]
    public async Task AConditionIsAValueThatIsTrueOrFalseOrNothingWhereItCannotBeTold()
    {
        var sales = Warehouse("flagged");
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = sales,
            Columns =
            [
                new SqlColumn { Name = new("id"), DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = new("amount"), DataKind = SqlDataKind.Decimal, Precision = 12, Scale = 2 },
                new SqlColumn { Name = new("label"), DataKind = SqlDataKind.String, MaxLength = 10 },
                new SqlColumn { Name = new("is_open"), DataKind = SqlDataKind.Boolean },
            ],
            KeyColumns = [new("id")],
        }));
        await InsertAsync(
            sales,
            ["id", "amount", "label", "is_open"],
            [1, 10.00m, "a", true],
            [2, 60.00m, "b", false],
            [3, null, "a", true],
            [4, 75.00m, null, null],
            [5, 5.00m, "A", false]);
        var id = Column("t0", "id", SqlDataKind.Int32);
        var isOpen = Column("t0", "is_open", SqlDataKind.Boolean);
        var label = Column("t0", "label", SqlDataKind.String);
        var isLarge = Compare(SqlReadComparisonOperator.GreaterThan, Column("t0", "amount", SqlDataKind.Decimal), Named("fifty", SqlDataKind.Int64));
        SqlReadValue[] values =
        [
            new("fifty", SqlDataKind.Int64, 50L), new("a", SqlDataKind.String, "a"), new("unknown", SqlDataKind.Boolean, null),
            new("yes", SqlDataKind.Boolean, true),
        ];
        var read = new SqlRead
        {
            From = new(sales, "t0"),
            Outputs =
            [
                id,
                isLarge,
                new SqlReadLogic(SqlReadLogicOperator.And, [isOpen, isLarge]),
                new SqlReadLogic(SqlReadLogicOperator.Or, [isOpen, isLarge]),
                new SqlReadLogic(SqlReadLogicOperator.Not, [isOpen]),
                new SqlReadIsNothing(Column("t0", "amount", SqlDataKind.Decimal)),
                Compare(SqlReadComparisonOperator.Equal, label, Named("a", SqlDataKind.String)),
                new SqlReadTextSearch(label, "a", AtStart: true),
                Compare(SqlReadComparisonOperator.Equal, isOpen, isLarge),
                Compare(SqlReadComparisonOperator.Same, isLarge, Named("unknown", SqlDataKind.Boolean)),
            ],
            OrderBy = [new(0)],
        };

        var rows = (await ReadAsync(read, values: values)).Rows;

        // Where what is compared is nothing, the comparison is neither true nor false, and neither is what is made of
        // it, unless the other side settles it: nothing and false is false, and nothing or true is true. Whether there
        // is nothing, and whether two things are the same, can always be told.
        Assert.Equal<object?[]>(
            [
                [1, false, false, true, false, false, true, true, false, false],
                [2, true, false, true, true, false, false, false, false, false],
                [3, null, null, true, false, true, true, true, null, true],
                [4, true, null, true, null, false, null, null, null, false],
                [5, false, false, false, true, false, false, true, true, false],
            ],
            rows.Select(row => row.ToArray()));

        // Rows are grouped by a condition as by any value, those it cannot be told for in a row of their own, which comes last.
        var grouped = await ReadAsync(new SqlRead { From = new(sales, "t0"), GroupBy = [isLarge], Outputs = [isLarge, Count()], OrderBy = [new(0)] }, values: values);
        Assert.Equal<object?[]>([[false, 2L], [true, 2L], [null, 1L]], grouped.Rows.Select(row => row.ToArray()));
        var largestFirst = await ReadAsync(
            new SqlRead { From = new(sales, "t0"), GroupBy = [isLarge], Outputs = [isLarge, Count()], OrderBy = [new(0, Descending: true)] }, values: values);
        Assert.Equal<object?[]>([[true, 2L], [false, 2L], [null, 1L]], largestFirst.Rows.Select(row => row.ToArray()));

        // A search of a text is a condition like any other, and is one value of the statement wherever it is written:
        // where it is returned and where the rows are grouped by it.
        var startsWithA = new SqlReadTextSearch(label, "a", AtStart: true);
        var bySearch = await ReadAsync(
            new SqlRead { From = new(sales, "t0"), GroupBy = [startsWithA], Outputs = [startsWithA, Count()], OrderBy = [new(0)] }, values: values);
        Assert.Equal<object?[]>([[false, 1L], [true, 3L], [null, 1L]], bySearch.Rows.Select(row => row.ToArray()));

        // As a condition a row is taken only where it holds: not where it does not, and not where it cannot be told.
        async Task<int[]> TakenAsync(SqlReadExpression where) =>
            (await ReadAsync(new SqlRead { From = new(sales, "t0"), Where = where, Outputs = [id], OrderBy = [new(0)] }, values: values))
            .Rows.Select(row => (int)row[0]!).ToArray();
        Assert.Equal(new[] { 2, 4 }, await TakenAsync(isLarge));
        Assert.Equal(new[] { 1, 5 }, await TakenAsync(new SqlReadLogic(SqlReadLogicOperator.Not, [isLarge])));
        Assert.Equal(new[] { 5 }, await TakenAsync(Compare(SqlReadComparisonOperator.Equal, isOpen, isLarge)));
        Assert.Equal(new[] { 2, 4 }, await TakenAsync(Compare(SqlReadComparisonOperator.Equal, isLarge, Named("yes", SqlDataKind.Boolean))));
        Assert.Equal(new[] { 3 }, await TakenAsync(new SqlReadIsNothing(isLarge)));
    }

    [Fact]
    public async Task WhatIsCalculatedIsAddedUpAndWhatAGroupComesToIsCalculatedWith()
    {
        var numbers = await NumbersAsync();
        var (_, units, moreUnits, _, price, rate, _, amount, weight, _) = Numbers(placesAreTold: true);
        var discount = Sum(Multiply(amount, rate));
        var net = Subtract(Sum(amount), discount);
        var all = new SqlReadRows(new(numbers, "t0"), [], null);
        var read = new SqlRead
        {
            From = new(numbers, "t0"),
            GroupBy = [],
            Outputs =
            [
                Sum(Multiply(units, price)),                                // what is calculated for each row, added up
                Sum(Multiply(units, moreUnits)),
                net,                                                        // what two sums come to, one less the other
                Divide(net, Count()),                                       // and a calculation of that
                Add(Count(), Count()),                                      // whole numbers stay whole
                Multiply(Sum(amount), Named("factor", SqlDataKind.Decimal) with { Scale = 1 }),
                Divide(Sum(amount), Sum(units)),
                new SqlReadAggregate(SqlReadAggregateFunction.Average, Multiply(price, rate)),
                new SqlReadAggregate(SqlReadAggregateFunction.Maximum, Subtract(amount, Multiply(amount, rate))),
                Subtract(new SqlReadOnce(all, Sum(amount)), Sum(amount)),   // with what is worked out once for all rows
                Multiply(Sum(weight), Count()),                             // a floating-point number where one goes in
            ],
        };
        SqlReadValue[] values = [new("factor", SqlDataKind.Decimal, 1.1m)];

        var row = Assert.Single((await ReadAsync(read, values: values)).Rows);

        Assert.Equal(
            [
                "2469135781260.5037336703", "4000000000000000006", "617283945123.2771024000", "88183420731.8967289143", "14",
                "1358024679245.8060000000", "617.2839426426", "158.5385381678", "617283945061.7250000000", "0.0000000000",
            ],
            row.Take(10).Select(Written));
        Assert.IsType<long>(row[4]);
        Assert.Equal(10000000002.75 * 7, Assert.IsType<double>(row[10]), 6);

        // Grouped by what is calculated, each group is told by it, and is ordered and opened by it.
        var byNet = await ReadAsync(
            new SqlRead
            {
                From = new(numbers, "t0"),
                GroupBy = [Multiply(units, moreUnits), Compare(SqlReadComparisonOperator.GreaterThan, Multiply(units, price), Named("least", SqlDataKind.Int64))],
                Outputs =
                [
                    Multiply(units, moreUnits),
                    Compare(SqlReadComparisonOperator.GreaterThan, Multiply(units, price), Named("least", SqlDataKind.Int64)),
                    Count(),
                ],
                OrderBy = [new(0), new(1)],
            },
            values: new SqlReadValue("least", SqlDataKind.Int64, 5L));
        Assert.Equal<object?[]>(
            [[-10L, false, 1L], [0L, true, 1L], [1L, false, 1L], [3L, true, 1L], [12L, false, 1L], [4000000000000000000L, true, 1L], [null, null, 1L]],
            byNet.Rows.Select(row => row.ToArray()));

        // A condition of what a group comes to is a value of the group as a calculation of it is: true, false, or
        // nothing where it cannot be told, unless the other side of an 'and' or an 'or' settles it. It is asked of a
        // sum, of a sum no row of the group counts for, which is nothing, of a count, and of what is worked out once
        // for all rows, and the groups are ordered by it.
        var least = Named("least", SqlDataKind.Int64);
        var one = Named("one", SqlDataKind.Int64);
        var ofMany = Sum(amount, Compare(SqlReadComparisonOperator.GreaterThan, units, least));
        var isLarge = Compare(SqlReadComparisonOperator.GreaterThan, Sum(amount), least);
        var isSmall = Compare(SqlReadComparisonOperator.LessThan, ofMany, least);
        var byRate = await ReadAsync(
            new SqlRead
            {
                From = new(numbers, "t0"),
                GroupBy = [rate],
                Outputs =
                [
                    rate,
                    isLarge,
                    new SqlReadLogic(SqlReadLogicOperator.And, [Compare(SqlReadComparisonOperator.GreaterThan, Count(), one), isLarge]),
                    isSmall,
                    new SqlReadIsNothing(ofMany),
                    new SqlReadLogic(SqlReadLogicOperator.Or, [isSmall, Compare(SqlReadComparisonOperator.Equal, Count(), one)]),
                    Compare(SqlReadComparisonOperator.GreaterThan, Sum(amount), Divide(new SqlReadOnce(all, Sum(amount)), new SqlReadOnce(all, Count()))),
                    new SqlReadLogic(SqlReadLogicOperator.Not, [isLarge]),
                ],
                OrderBy = [new(1, Descending: true), new(0)],
            },
            values: [new SqlReadValue("least", SqlDataKind.Int64, 5L), new SqlReadValue("one", SqlDataKind.Int64, 1L)]);
        Assert.Equal<object?[]>(
            [
                [0.33333m, true, false, null, true, true, false, false],
                [0.5m, true, true, false, false, false, true, false],
                [0m, false, false, null, true, true, false, true],
                [0.00001m, false, false, null, true, null, false, true],
            ],
            byRate.Rows.Select(row => row.ToArray()));
    }

    // A part of a date, and rows that are ranked

    [Fact]
    public async Task RowsAreRankedBeforeAnythingElseIsAskedOfThemAndAPartOfADateIsAWholeNumber()
    {
        // Marks under codes that differ in capitals, with a column that is named as a rank would be.
        var marks = await MakeAsync("marks", "code varchar(10) NOT NULL PRIMARY KEY, w0 int, day date");
        await InsertAsync(
            marks,
            ["code", "w0", "day"],
            ["a", 1, new DateOnly(2025, 12, 31)],
            ["B", 1, new DateOnly(2026, 1, 15)],
            ["c", 1, new DateOnly(2026, 1, 20)],
            ["D", 1, null],
            ["e", null, new DateOnly(2026, 2, 1)]);
        var code = Column("t0", "code", SqlDataKind.String) with { IsNullable = false };
        var points = Column("t0", "w0", SqlDataKind.Int32);
        var day = Column("t0", "day", SqlDataKind.Date);
        var half = new SqlReadTile(points, 2);
        var rank = new SqlReadRank("t0", half);
        SqlReadSource Ranked(SqlReadExpression? among = null) => new(marks, "t0")
        {
            Ranked = new(new(new(marks, "t0"), [], among), [new("code"), new("day"), new("w0")], [half], [code]),
        };
        var read = new SqlRead
        {
            From = Ranked(),
            Outputs = [code, rank, points, new SqlReadDatePart(SqlReadDatePartOf.Year, day), new SqlReadDatePart(SqlReadDatePartOf.Month, day)],
            OrderBy = [new(1), new(0)],
        };

        var page = await ReadAsync(read);

        // Two halves of the four marks that have points. All have the same, so they are put in the order of what
        // tells them apart, character for character on either engine: capitals first. The mark with no points has
        // no rank and takes no place among the others. A year and a month are whole numbers, and nothing where
        // there is no date.
        Assert.Equal<object?[]>(
            [["B", 1L, 1, 2026, 1], ["D", 1L, 1, null, null], ["a", 2L, 1, 2025, 12], ["c", 2L, 1, 2026, 1], ["e", null, null, 2026, 2]],
            page.Rows.Select(row => row.ToArray()));

        // The rank is asked about as any value is, once the rows have it: in a condition, and as what rows are grouped by.
        var second = await ReadAsync(
            read with { Where = Compare(SqlReadComparisonOperator.Equal, rank, Named("rank", SqlDataKind.Int64)) },
            values: new SqlReadValue("rank", SqlDataKind.Int64, 2L));
        Assert.Equal(new object?[] { "a", "c" }, second.Rows.Select(row => row[0]));
        var counted = await ReadAsync(new SqlRead { From = Ranked(), GroupBy = [rank], Outputs = [rank, Count()], OrderBy = [new(0)] });
        Assert.Equal<object?[]>([[1L, 2L], [2L, 2L], [null, 1L]], counted.Rows.Select(row => row.ToArray()));
        var byMonth = new SqlReadDatePart(SqlReadDatePartOf.Month, day);
        var months = await ReadAsync(new SqlRead { From = new(marks, "t0"), GroupBy = [byMonth], Outputs = [byMonth, Count()], OrderBy = [new(0)] });
        Assert.Equal<object?[]>([[1, 2L], [2, 1L], [12, 1L], [null, 1L]], months.Rows.Select(row => row.ToArray()));

        // The rows that are ranked are narrowed first: among the marks that have a day, B and a are the first half.
        var dated = await ReadAsync(read with { From = Ranked(new SqlReadLogic(SqlReadLogicOperator.Not, [new SqlReadIsNothing(day)])) });
        Assert.Equal<object?[]>([["B", 1L], ["a", 1L], ["c", 2L], ["e", null]], dated.Rows.Select(row => new[] { row[0], row[1] }));

        // The rank is read under a name no column of the rows has, and is written plainly where nothing can be missing.
        var statement = await Controller.QueryAsync(new GetReadStatementQuery(new ReadQuery { Read = read, Limit = 10, RunAs = AbcDwRoles.ConsumerReads }));
        Assert.Contains(" AS ww0", statement.Sql);
        Assert.Contains("NTILE(2) OVER (PARTITION BY CASE WHEN", statement.Sql);
        var byCode = new SqlReadTile(Column("t0", "w0", SqlDataKind.Int32) with { IsNullable = false }, 2);
        var plain = await Controller.QueryAsync(new GetReadStatementQuery(new ReadQuery
        {
            Read = new SqlRead
            {
                From = new(marks, "t0") { Ranked = new(new(new(marks, "t0"), [], null), [], [byCode], [code]) },
                Outputs = [new SqlReadRank("t0", byCode)],
            },
            Limit = 10,
            RunAs = AbcDwRoles.ConsumerReads,
        }));
        Assert.Contains(" NTILE(2) OVER (ORDER BY ", plain.Sql);
        Assert.DoesNotContain("PARTITION", plain.Sql);
        Assert.Contains(" AS w0", plain.Sql);

        // What cannot be written is refused before anything is asked: a rank of rows that are not ranked or are not
        // given it, rows ranked under another name, a rank by text or in one group, and a part of what is no date.
        await Assert.ThrowsAsync<ArgumentException>(() => ReadAsync(read with { From = new(marks, "t0") }));
        await Assert.ThrowsAsync<ArgumentException>(
            () => ReadAsync(read with { Outputs = [new SqlReadRank("t0", new SqlReadTile(points, 3))] }));
        await Assert.ThrowsAsync<ArgumentException>(() => ReadAsync(read with
        {
            From = new(marks, "t0") { Ranked = new(new(new(marks, "t1"), [], null), [], [half], [code]) },
        }));
        await Assert.ThrowsAsync<NotSupportedException>(() => ReadAsync(new SqlRead
        {
            From = new(marks, "t0") { Ranked = new(new(new(marks, "t0"), [], null), [], [new SqlReadTile(code, 2)], [code]) },
            Outputs = [new SqlReadRank("t0", new SqlReadTile(code, 2))],
        }));
        await Assert.ThrowsAsync<ArgumentException>(() => ReadAsync(new SqlRead
        {
            From = new(marks, "t0") { Ranked = new(new(new(marks, "t0"), [], null), [], [new SqlReadTile(points, 1)], [code]) },
            Outputs = [new SqlReadRank("t0", new SqlReadTile(points, 1))],
        }));
        await Assert.ThrowsAsync<ArgumentException>(
            () => ReadAsync(new SqlRead { From = new(marks, "t0"), Outputs = [new SqlReadDatePart(SqlReadDatePartOf.Year, points)] }));
    }

    // Rows of another relation that belong to a row

    [Fact]
    public async Task RowsOfAnotherRelationAreTakenTogetherByWhatNamesTheirRowAndReadBesideIt()
    {
        // Owners, and the things that name their owner by its number and by its code. A thing can name none.
        var owners = await MakeAsync("owners", "id int NOT NULL PRIMARY KEY, code varchar(10)");
        var things = await MakeAsync("things", "id int NOT NULL PRIMARY KEY, owner_id int, owner_code varchar(10), worth decimal(9, 2), day date");
        await InsertAsync(owners, ["id", "code"], [1, "ma"], [2, "MA"], [3, "MA "], [4, null]);
        await InsertAsync(
            things,
            ["id", "owner_id", "owner_code", "worth", "day"],
            [1, 1, "ma", 10.00m, new DateOnly(2026, 1, 5)],
            [2, 1, "ma", 20.00m, new DateOnly(2026, 2, 1)],
            [3, 1, "MA", null, null],
            [4, 2, "MA", 5.00m, new DateOnly(2026, 3, 1)],
            [5, null, "MA ", 7.00m, new DateOnly(2026, 3, 2)],
            [6, 3, null, null, null]);
        var id = Column("t0", "id", SqlDataKind.Int32) with { IsNullable = false };
        var ownerId = Column("r1", "owner_id", SqlDataKind.Int32);
        var worth = Column("r1", "worth", SqlDataKind.Decimal);
        var day = Column("r1", "day", SqlDataKind.Date);
        var count = Count();
        var total = Sum(worth);
        var average = new SqlReadAggregate(SqlReadAggregateFunction.Average, worth);
        var first = new SqlReadAggregate(SqlReadAggregateFunction.Minimum, day);
        var last = new SqlReadAggregate(SqlReadAggregateFunction.Maximum, day);
        static SqlReadGroupedValue Of(SqlReadAggregate aggregate) => new("r1", aggregate);
        SqlReadJoin Things(SqlReadExpression? where, params SqlReadAggregate[] aggregates) => new(
            new SqlReadSource(things, "r1") { Grouped = new(new(new(things, "r1"), [], where), [ownerId], aggregates) },
            Compare(SqlReadComparisonOperator.Equal, ownerId, id));
        var read = new SqlRead
        {
            From = new(owners, "t0"),
            Joins = [Things(null, count, total, average, first, last)],
            Outputs = [id, Of(count), Of(total), Of(average), Of(first), Of(last)],
            OrderBy = [new(0)],
        };

        var page = await ReadAsync(read);

        // Every owner is one row, whatever number of things it has. An owner with none has a count of zero and nothing
        // else. A thing with no worth is counted and adds nothing, and one that names no owner is among the things of none.
        Assert.Equal<object?[]>(
            [
                [1, 3L, 30.00m, 15m, new DateOnly(2026, 1, 5), new DateOnly(2026, 2, 1)],
                [2, 1L, 5.00m, 5m, new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 1)],
                [3, 1L, null, null, null, null],
                [4, 0L, null, null, null, null],
            ],
            page.Rows.Select(row => row.ToArray()));
        Assert.Equal("15.0000000000", Written(page.Rows[0][3]));

        // What the things come to is a value of the owner: a condition asks about it, rows are ordered by it with
        // nothing last, and they are grouped by it.
        var least = Named("least", SqlDataKind.Decimal);
        var rich = await ReadAsync(
            read with { Where = Compare(SqlReadComparisonOperator.GreaterThan, Of(total), least), OrderBy = [new(2, Descending: true)] },
            values: new SqlReadValue("least", SqlDataKind.Decimal, 1m));
        Assert.Equal(new object?[] { 1, 2 }, rich.Rows.Select(row => row[0]));
        var byTotal = await ReadAsync(read with { OrderBy = [new(2, Descending: true), new(0)] });
        Assert.Equal(new object?[] { 1, 2, 3, 4 }, byTotal.Rows.Select(row => row[0]));
        var none = await ReadAsync(
            read with { Where = Compare(SqlReadComparisonOperator.Equal, Of(count), Named("none", SqlDataKind.Int64)) },
            values: new SqlReadValue("none", SqlDataKind.Int64, 0L));
        Assert.Equal(new object?[] { 4 }, none.Rows.Select(row => row[0]));
        var byCount = await ReadAsync(new SqlRead
        {
            From = new(owners, "t0"), Joins = [Things(null, count)], GroupBy = [Of(count)], Outputs = [Of(count), Count()], OrderBy = [new(0)],
        });
        Assert.Equal<object?[]>([[0L, 1L], [1L, 2L], [3L, 1L]], byCount.Rows.Select(row => row.ToArray()));

        // The things that count are narrowed before they are taken together, which narrows no owner away.
        var dated = await ReadAsync(read with
        {
            Joins = [Things(new SqlReadLogic(SqlReadLogicOperator.Not, [new SqlReadIsNothing(day)]), count, total)],
            Outputs = [id, Of(count), Of(total)],
        });
        Assert.Equal<object?[]>([[1, 2L, 30.00m], [2, 1L, 5.00m], [3, 0L, null], [4, 0L, null]], dated.Rows.Select(row => row.ToArray()));

        // By a text, an owner has the things that name it character for character. An owner with no code has none,
        // and so has a thing that names none.
        var code = Column("t0", "code", SqlDataKind.String);
        var ownerCode = Column("r1", "owner_code", SqlDataKind.String);
        var byCode = await ReadAsync(new SqlRead
        {
            From = new(owners, "t0"),
            Joins =
            [
                new(
                    new SqlReadSource(things, "r1") { Grouped = new(new(new(things, "r1"), [], null), [ownerCode], [count]) },
                    Compare(SqlReadComparisonOperator.Equal, ownerCode, code)),
            ],
            Outputs = [id, Of(count)],
            OrderBy = [new(0)],
        });
        Assert.Equal<object?[]>([[1, 2L], [2, 2L], [3, 1L], [4, 0L]], byCode.Rows.Select(row => row.ToArray()));

        // Rows that are ranked by it read it where they are ranked and hand it on, so the things are read once.
        var half = new SqlReadTile(Of(total), 2);
        var ranked = new SqlRead
        {
            From = new(owners, "t0")
            {
                Ranked = new(new(new(owners, "t0"), [Things(null, total, count)], null), [new("id")], [half], [id]) { Handed = [Of(total), Of(count)] },
            },
            Outputs = [id, new SqlReadRank("t0", half), Of(total), Of(count)],
            OrderBy = [new(0)],
        };
        Assert.Equal<object?[]>(
            [[1, 2L, 30.00m, 3L], [2, 1L, 5.00m, 1L], [3, null, null, 1L], [4, null, null, 0L]],
            (await ReadAsync(ranked)).Rows.Select(row => row.ToArray()));
        var statement = await Controller.QueryAsync(new GetReadStatementQuery(new ReadQuery { Read = ranked, Limit = 10, RunAs = AbcDwRoles.ConsumerReads }));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(statement.Sql, things.Name));
        Assert.Contains(" AS h0", statement.Sql);
        Assert.Contains("COALESCE(r1.m1, 0) AS h1", statement.Sql);

        // What cannot be written is refused before anything is asked: rows grouped by nothing, by a column of another
        // relation, or for nothing, rows both ranked and grouped, and what groups come to where no rows are grouped to give it.
        SqlRead With(SqlReadGrouped grouped) => read with { Joins = [new(new SqlReadSource(things, "r1") { Grouped = grouped }, Compare(SqlReadComparisonOperator.Equal, ownerId, id))] };
        var rows = new SqlReadRows(new(things, "r1"), [], null);
        await Assert.ThrowsAsync<ArgumentException>(() => ReadAsync(With(new(rows, [], [count, total, average, first, last]))));
        await Assert.ThrowsAsync<ArgumentException>(() => ReadAsync(With(new(rows, [id], [count, total, average, first, last]))));
        await Assert.ThrowsAsync<ArgumentException>(() => ReadAsync(With(new(rows, [ownerId], []))));
        await Assert.ThrowsAsync<ArgumentException>(() => ReadAsync(With(new(new(new(things, "r2"), [], null), [ownerId], [count]))));
        await Assert.ThrowsAsync<ArgumentException>(() => ReadAsync(read with { Outputs = [id, Of(new SqlReadAggregate(SqlReadAggregateFunction.Maximum, worth))] }));
        await Assert.ThrowsAsync<ArgumentException>(() => ReadAsync(read with { Joins = [] }));
        await Assert.ThrowsAsync<ArgumentException>(() => ReadAsync(read with
        {
            From = new(owners, "t0")
            {
                Ranked = new(new(new(owners, "t0"), [], null), [new("id")], [new SqlReadTile(id, 2)], [id]),
                Grouped = new(new(new(owners, "t0"), [], null), [id], [count]),
            },
            Joins = [],
            Outputs = [id],
        }));
    }

    [Fact]
    public async Task ARowThatIsRequiredToFindSomethingOfWhatIsJoinedIsLeftOutWhereItFindsNothing()
    {
        // Owners and the things that name them: two of the first, one of the second, none of the third, and one of nobody.
        var owners = await MakeAsync("owners", "id int NOT NULL PRIMARY KEY");
        var things = await MakeAsync("things", "id int NOT NULL PRIMARY KEY, owner_id int, worth decimal(9, 2)");
        await InsertAsync(owners, ["id"], [1], [2], [3]);
        await InsertAsync(things, ["id", "owner_id", "worth"], [1, 1, 10.00m], [2, 1, 20.00m], [3, 2, 5.00m], [4, null, 7.00m]);
        var id = Column("t0", "id", SqlDataKind.Int32) with { IsNullable = false };
        var ownerId = Column("r1", "owner_id", SqlDataKind.Int32);
        var worth = Column("r1", "worth", SqlDataKind.Decimal);
        var count = Count();
        var counted = new SqlReadGroupedValue("r1", count);
        SqlReadJoin Things(bool isRequired, SqlReadExpression? where, params SqlReadAggregate[] aggregates) => new(
            new SqlReadSource(things, "r1") { Grouped = new(new(new(things, "r1"), [], where), [ownerId], aggregates) },
            Compare(SqlReadComparisonOperator.Equal, ownerId, id))
        {
            IsRequired = isRequired,
        };
        SqlRead Of(SqlReadJoin join, params SqlReadExpression[] outputs) =>
            new() { From = new(owners, "t0"), Joins = [join], Outputs = [id, .. outputs], OrderBy = [new(0)] };
        Task<SqlReadStatementText> StatementAsync(SqlRead read) =>
            Controller.QueryAsync(new GetReadStatementQuery(new ReadQuery { Read = read, Limit = 10, RunAs = AbcDwRoles.ConsumerReads }));

        // A join keeps every row: an owner that finds nothing has a count of none.
        var kept = await ReadAsync(Of(Things(false, null, count), counted));
        Assert.Equal<object?[]>([[1, 2L], [2, 1L], [3, 0L]], kept.Rows.Select(row => row.ToArray()));

        // Required to find something, an owner that finds nothing is left out, and the others have what they had.
        var required = Of(Things(true, null, count), counted);
        Assert.Equal<object?[]>([[1, 2L], [2, 1L]], (await ReadAsync(required)).Rows.Select(row => row.ToArray()));

        // What the things are narrowed by says which owners find one: only the first has a thing worth more than 15.
        var rich = await ReadAsync(
            Of(Things(true, Compare(SqlReadComparisonOperator.GreaterThan, worth, Named("least", SqlDataKind.Decimal)), count), counted),
            values: new SqlReadValue("least", SqlDataKind.Decimal, 15m));
        Assert.Equal<object?[]>([[1, 1L]], rich.Rows.Select(row => row.ToArray()));

        // Groups a row is required to find one of need give nothing: that there is one is all that is asked.
        var having = Of(Things(true, null));
        Assert.Equal(new object?[] { 1, 2 }, (await ReadAsync(having)).Rows.Select(row => row[0]));

        // The statement says as much: a join that leaves rows out, nothing worked out for it, and a count read as the
        // group gives it, since a row that is there has a group.
        var asked = (await StatementAsync(having)).Sql;
        Assert.DoesNotContain("LEFT JOIN", asked);
        Assert.Contains("JOIN (", asked);
        Assert.DoesNotContain(" AS m0", asked);
        var withCount = (await StatementAsync(required)).Sql;
        Assert.Contains("r1.m0 AS c1", withCount);
        Assert.DoesNotContain("COALESCE", withCount);
        Assert.Contains("COALESCE(r1.m0, 0) AS c1", (await StatementAsync(Of(Things(false, null, count), counted))).Sql);

        // Groups a row may find none of are read for what they give, and are refused where they give nothing.
        await Assert.ThrowsAsync<ArgumentException>(() => ReadAsync(Of(Things(false, null))));
    }

    [Fact]
    public async Task WhatTheRowsOfSomethingARowIsJoinedToComeToIsNothingWhereTheRowFindsNothingOfIt()
    {
        // Owners, the things that name their owner, and notes that name an owner too: one names none, and one an owner
        // that is not among the owners.
        var owners = await MakeAsync("holders", "id int NOT NULL PRIMARY KEY");
        var things = await MakeAsync("holdings", "id int NOT NULL PRIMARY KEY, owner_id int, worth decimal(9, 2)");
        var notes = await MakeAsync("notes", "id int NOT NULL PRIMARY KEY, owner_ref int");
        await InsertAsync(owners, ["id"], [1], [2], [4]);
        await InsertAsync(things, ["id", "owner_id", "worth"], [1, 1, 10.00m], [2, 1, 20.00m], [3, 2, 5.00m], [4, null, 7.00m]);
        await InsertAsync(notes, ["id", "owner_ref"], [1, 1], [2, 2], [3, 4], [4, null], [5, 99]);
        var id = Column("t0", "id", SqlDataKind.Int32) with { IsNullable = false };
        var owner = Column("j1", "id", SqlDataKind.Int32);
        var ownerId = Column("r1", "owner_id", SqlDataKind.Int32);
        var worth = Column("r1", "worth", SqlDataKind.Decimal);

        // What the things of the owner of a note come to: the things are taken together for each owner, and set
        // against the owner the note is joined to, and never against what the note itself holds.
        SqlReadGroupedValue OfTheOwner(SqlReadAggregate aggregate) => new("r1", aggregate) { Owner = owner };
        var read = new SqlRead
        {
            From = new(notes, "t0"),
            Joins =
            [
                new(new(owners, "j1"), Compare(SqlReadComparisonOperator.Equal, owner, Column("t0", "owner_ref", SqlDataKind.Int32))),
                new(
                    new SqlReadSource(things, "r1") { Grouped = new(new(new(things, "r1"), [], null), [ownerId], [Count(), Sum(worth)]) },
                    Compare(SqlReadComparisonOperator.Equal, ownerId, owner)),
            ],
            Outputs = [id, OfTheOwner(Count()), OfTheOwner(Sum(worth))],
            OrderBy = [new(0)],
        };

        var page = await ReadAsync(read);

        // An owner with no thing has none of them, which is zero. A note with no owner, or with an owner that is not
        // there, has nothing: there is nobody to have had none.
        Assert.Equal<object?[]>(
            [[1, 2L, 30.00m], [2, 1L, 5.00m], [3, 0L, null], [4, null, null], [5, null, null]], page.Rows.Select(row => row.ToArray()));

        // So a condition that asks for none finds the note of the owner that has none, and not the notes of nobody,
        // and an order by the count puts the notes of nobody last, whichever way it goes.
        var none = await ReadAsync(
            read with { Where = Compare(SqlReadComparisonOperator.Equal, OfTheOwner(Count()), Named("none", SqlDataKind.Int64)) },
            values: new SqlReadValue("none", SqlDataKind.Int64, 0L));
        Assert.Equal(new object?[] { 3 }, none.Rows.Select(row => row[0]));
        Assert.Equal(new object?[] { 3, 2, 1, 4, 5 }, (await ReadAsync(read with { OrderBy = [new(1), new(0)] })).Rows.Select(row => row[0]));
        Assert.Equal(new object?[] { 1, 2, 3, 4, 5 }, (await ReadAsync(read with { OrderBy = [new(1, Descending: true), new(0)] })).Rows.Select(row => row[0]));
    }

    [Fact]
    public async Task WhatRowsComeToIsMadeOneOfAgainAtTheGrainOfEachLevel()
    {
        // Owners, the things of an owner, and the parts of a thing. A thing can have no parts, and a thing or a part
        // can belong to nothing.
        var owners = await MakeAsync("owners", "id int NOT NULL PRIMARY KEY");
        var things = await MakeAsync("things", "id int NOT NULL PRIMARY KEY, owner_id int");
        var parts = await MakeAsync("parts", "id int NOT NULL PRIMARY KEY, thing_id int, worth decimal(9, 2)");
        await InsertAsync(owners, ["id"], [1], [2], [3]);
        await InsertAsync(things, ["id", "owner_id"], [1, 1], [2, 1], [3, 2], [4, null]);
        await InsertAsync(parts, ["id", "thing_id", "worth"], [1, 1, 4.00m], [2, 1, 6.00m], [3, 3, 5.00m], [4, 4, 100.00m], [5, null, 1000.00m]);
        var id = Column("t0", "id", SqlDataKind.Int32) with { IsNullable = false };
        var thingId = Column("r1", "id", SqlDataKind.Int32) with { IsNullable = false };
        var ownerId = Column("r1", "owner_id", SqlDataKind.Int32);
        var partOf = Column("r1r1", "thing_id", SqlDataKind.Int32);
        var worth = Column("r1r1", "worth", SqlDataKind.Decimal);

        // What the parts of a thing come to, which is one value for each thing.
        var partCount = new SqlReadGroupedValue("r1r1", Count());
        var partWorth = new SqlReadGroupedValue("r1r1", Sum(worth));
        var ofThing = new SqlReadJoin(
            new SqlReadSource(parts, "r1r1") { Grouped = new(new(new(parts, "r1r1"), [], null), [partOf], [partCount.Aggregate, partWorth.Aggregate]) },
            Compare(SqlReadComparisonOperator.Equal, partOf, thingId));

        // What the things of an owner come to, where what a thing gives is a column, or what its own parts came to.
        var thingCount = Count();
        var totalWorth = Sum(partWorth);
        var totalParts = Sum(partCount);
        var partsForEach = new SqlReadAggregate(SqlReadAggregateFunction.Average, partCount);
        var largest = new SqlReadAggregate(SqlReadAggregateFunction.Maximum, partWorth);
        var ofOwner = new SqlReadJoin(
            new SqlReadSource(things, "r1")
            {
                Grouped = new(new(new(things, "r1"), [ofThing], null), [ownerId], [thingCount, totalWorth, totalParts, partsForEach, largest]),
            },
            Compare(SqlReadComparisonOperator.Equal, ownerId, id));
        static SqlReadGroupedValue Of(SqlReadAggregate aggregate) => new("r1", aggregate);

        var page = await ReadAsync(new SqlRead
        {
            From = new(owners, "t0"),
            Joins = [ofOwner],
            Outputs = [id, Of(thingCount), Of(totalWorth), Of(totalParts), Of(partsForEach), Of(largest)],
            OrderBy = [new(0)],
        });

        // Each level is taken together at its own grain before the next. The first owner has two things, however many
        // parts they have: the parts of each thing are one row of that thing first. A thing with no parts is a thing
        // with none: it is counted, has zero parts in the average over things, and adds nothing to what parts are
        // worth. The thing of no owner and the part of no thing are part of nothing.
        Assert.Equal<object?[]>(
            [[1, 2L, 10.00m, 2m, 1m, 10.00m], [2, 1L, 5.00m, 1m, 1m, 5.00m], [3, 0L, null, null, null, null]],
            page.Rows.Select(row => row.ToArray()));

        // What comes of two levels is a value of the row like any other.
        var worthy = await ReadAsync(
            new SqlRead
            {
                From = new(owners, "t0"),
                Joins = [ofOwner],
                Where = Compare(SqlReadComparisonOperator.GreaterThan, Of(totalWorth), Named("least", SqlDataKind.Decimal)),
                Outputs = [id, Of(totalWorth)],
                OrderBy = [new(1, Descending: true)],
            },
            values: new SqlReadValue("least", SqlDataKind.Decimal, 1m));
        Assert.Equal<object?[]>([[1, 10.00m], [2, 5.00m]], worthy.Rows.Select(row => row.ToArray()));
    }

    // The page cut first

    [Fact]
    public async Task ThePageIsCutBeforeWhatIsJoinedIsWorkedOutWhereNothingJoinedDecidesTheRowsOrTheirOrder()
    {
        // Owners, the things of an owner, and the parts of a thing. An owner has a name, and two columns that are
        // called what the number of a row and the count of all rows are called where a page is cut.
        var owners = await MakeAsync("owners", "id int NOT NULL PRIMARY KEY, name varchar(20), n int, t int");
        var things = await MakeAsync("things", "id int NOT NULL PRIMARY KEY, owner_id int");
        var parts = await MakeAsync("parts", "id int NOT NULL PRIMARY KEY, thing_id int, worth decimal(9, 2)");
        await InsertAsync(
            owners, ["id", "name", "n", "t"], [1, "Ada", 10, 100], [2, "Grace", 20, 200], [3, "Edsger", 30, 300], [4, "Barbara", 40, 400], [5, "Alan", 50, 500]);
        await InsertAsync(things, ["id", "owner_id"], [1, 1], [2, 1], [3, 2], [4, null], [5, 4]);
        await InsertAsync(parts, ["id", "thing_id", "worth"], [1, 1, 4.00m], [2, 1, 6.00m], [3, 3, 5.00m], [4, 4, 100.00m], [5, null, 1000.00m]);
        var id = Column("t0", "id", SqlDataKind.Int32) with { IsNullable = false };
        var name = Column("t0", "name", SqlDataKind.String);
        var n = Column("t0", "n", SqlDataKind.Int32);
        var t = Column("t0", "t", SqlDataKind.Int32);
        var thingId = Column("r1", "id", SqlDataKind.Int32) with { IsNullable = false };
        var ownerId = Column("r1", "owner_id", SqlDataKind.Int32);
        var partOf = Column("r1r1", "thing_id", SqlDataKind.Int32);
        var partWorth = new SqlReadGroupedValue("r1r1", Sum(Column("r1r1", "worth", SqlDataKind.Decimal)));
        var ofThing = new SqlReadJoin(
            new SqlReadSource(parts, "r1r1") { Grouped = new(new(new(parts, "r1r1"), [], null), [partOf], [partWorth.Aggregate]) },
            Compare(SqlReadComparisonOperator.Equal, partOf, thingId));
        var thingCount = new SqlReadGroupedValue("r1", Count());
        var totalWorth = new SqlReadGroupedValue("r1", Sum(partWorth));
        var ofOwner = new SqlReadJoin(
            new SqlReadSource(things, "r1")
            {
                Grouped = new(new(new(things, "r1"), [ofThing], null), [ownerId], [thingCount.Aggregate, totalWorth.Aggregate]),
            },
            Compare(SqlReadComparisonOperator.Equal, ownerId, id));

        // The owners by name, each with how many things it has and what the parts of those are worth.
        var read = new SqlRead
        {
            From = new(owners, "t0"),
            Joins = [ofOwner],
            Outputs = [name, id, n, t, thingCount, totalWorth],
            OrderBy = [new(0)],
        };
        object?[][] byName =
        [
            ["Ada", 1, 10, 100, 2L, 10.00m],
            ["Alan", 5, 50, 500, 0L, null],
            ["Barbara", 4, 40, 400, 1L, null],      // its one thing has no parts
            ["Edsger", 3, 30, 300, 0L, null],
            ["Grace", 2, 20, 200, 1L, 5.00m],
        ];
        async Task<SqlReadResult> PageOfTwoAsync(SqlRead of, long offset, params SqlReadValue[] values) => await Controller.QueryAsync(
            new ReadQuery { Read = of, Values = values, Limit = 2, Offset = offset, RunAs = AbcDwRoles.ConsumerReads, CountsRows = true });
        async Task<string> StatementAsync(SqlRead of, params SqlReadValue[] values) => (await Controller.QueryAsync(new GetReadStatementQuery(
            new ReadQuery { Read = of, Values = values, Limit = 2, RunAs = AbcDwRoles.ConsumerReads, CountsRows = true }))).Sql;

        // Every page holds the rows it held, says whether rows follow, and how many there are in all.
        for (var offset = 0; offset <= 4; offset += 2)
        {
            var page = await PageOfTwoAsync(read, offset);
            Assert.Equal<object?[]>(byName.Skip(offset).Take(2).ToArray(), page.Rows.Select(row => row.ToArray()));
            Assert.Equal(offset < 3, page.HasMore);
            Assert.Equal(5, page.TotalRows);
        }

        var past = await PageOfTwoAsync(read, 6);
        Assert.Empty(past.Rows);
        Assert.Null(past.TotalRows);

        // The page is cut from the owners alone, before their things are taken together: no range of row numbers
        // is left to cut it by. The number and the count are named apart from the columns called the same.
        var cutFirst = await StatementAsync(read);
        Assert.DoesNotContain("r.n > @", cutFirst);
        Assert.Contains(" AS nn", cutFirst);
        Assert.Contains(" AS tt", cutFirst);

        // Narrowed and ordered by columns of the owners themselves, the page is still cut first.
        var some = read with
        {
            Where = Compare(SqlReadComparisonOperator.GreaterThan, n, Named("least", SqlDataKind.Int32)),
            OrderBy = [new(2, Descending: true)],
        };
        var least = new SqlReadValue("least", SqlDataKind.Int32, 15);
        Assert.DoesNotContain("r.n > @", await StatementAsync(some, least));
        var first = await PageOfTwoAsync(some, 0, least);
        Assert.Equal<object?[]>([byName[1], byName[2]], first.Rows.Select(row => row.ToArray()));
        Assert.True(first.HasMore);
        Assert.Equal(4, first.TotalRows);
        Assert.Equal<object?[]>([byName[3], byName[4]], (await PageOfTwoAsync(some, 2, least)).Rows.Select(row => row.ToArray()));

        // Ordered by what the things come to, every owner's things are taken together before a page can be cut: the
        // rows are numbered with everything joined to them, as before, and give what they gave.
        var byThings = read with { OrderBy = [new(4, Descending: true), new(1)] };
        Assert.Contains("r.n > @", await StatementAsync(byThings));
        Assert.Equal<object?[]>([byName[0], byName[4]], (await PageOfTwoAsync(byThings, 0)).Rows.Select(row => row.ToArray()));
        Assert.Equal<object?[]>([byName[2], byName[3]], (await PageOfTwoAsync(byThings, 2)).Rows.Select(row => row.ToArray()));
        Assert.Equal<object?[]>([byName[1]], (await PageOfTwoAsync(byThings, 4)).Rows.Select(row => row.ToArray()));

        // So it is where what the things come to narrows the owners.
        var withThings = read with { Where = Compare(SqlReadComparisonOperator.GreaterThan, thingCount, Named("none", SqlDataKind.Int64)) };
        var none = new SqlReadValue("none", SqlDataKind.Int64, 0L);
        Assert.Contains("r.n > @", await StatementAsync(withThings, none));
        var having = await PageOfTwoAsync(withThings, 0, none);
        Assert.Equal<object?[]>([byName[0], byName[2]], having.Rows.Select(row => row.ToArray()));
        Assert.Equal(3, having.TotalRows);

        // And where an owner is required to have a thing: the things decide which owners there are.
        var required = read with { Joins = [ofOwner with { IsRequired = true }] };
        Assert.Contains("r.n > @", await StatementAsync(required));
        Assert.Equal<object?[]>([byName[0], byName[2]], (await PageOfTwoAsync(required, 0)).Rows.Select(row => row.ToArray()));
        Assert.Equal<object?[]>([byName[4]], (await PageOfTwoAsync(required, 2)).Rows.Select(row => row.ToArray()));
    }

    [Fact]
    public async Task WhatIsJoinedByATextIsWorkedOutForTheRowsOfThePageWhateverRuleEitherColumnIsComparedBy()
    {
        // Owners told apart by a code, and things that name their owner by it: in one table in a column the database
        // compares by the rule it compares the codes by, in another in a column it compares by another rule.
        var (one, other) = Controller.EngineName == "PostgreSQL" ? ("\"C\"", "\"und-x-icu\"") : ("Latin1_General_CS_AS", "Latin1_General_100_CS_AS");
        var owners = await MakeAsync("owners", $"code varchar(5) COLLATE {one} NOT NULL PRIMARY KEY");
        var ofOneRule = await MakeAsync("things", $"id int NOT NULL PRIMARY KEY, owner_code varchar(5) COLLATE {one}");
        var ofTwoRules = await MakeAsync("others", $"id int NOT NULL PRIMARY KEY, owner_code varchar(5) COLLATE {other}");
        await InsertAsync(owners, ["code"], ["MA"], ["ma"], ["NY"], ["TX"]);
        foreach (var table in new[] { ofOneRule, ofTwoRules })
        {
            await InsertAsync(table, ["id", "owner_code"], [1, "MA"], [2, "MA"], [3, "ma"], [4, "MA "], [5, null], [6, "TX"]);
        }

        async Task<SqlReadColumn> DescribedAsync(SqlObjectName table, string alias, string name)
        {
            var column = (await Controller.QueryAsync(new GetRelationColumnsQuery(table) { WithComments = false }))!.Single(each => each.Name == name);
            return new(alias, new(name), column.Column!.DataKind, column.IsFixedWidth) { ComparesExactly = column.ComparesExactly, Collation = column.Collation };
        }

        var code = await DescribedAsync(owners, "t0", "code");
        foreach (var things in new[] { ofOneRule, ofTwoRules })
        {
            var owner = await DescribedAsync(things, "r1", "owner_code");
            var count = new SqlReadGroupedValue("r1", Count());
            var read = new SqlRead
            {
                From = new(owners, "t0"),
                Joins =
                [
                    new(
                        new SqlReadSource(things, "r1") { Grouped = new(new(new(things, "r1"), [], null), [owner], [count.Aggregate]) },
                        Compare(SqlReadComparisonOperator.Equal, owner, code)),
                ],
                Outputs = [code, count],
                OrderBy = [new(0)],
            };

            // A code is another code in small letters and with a space at its end, under either rule: two things
            // are of MA, one of ma, none of NY, and one of TX. Each page of two says so.
            var first = await ReadAsync(read, limit: 2);
            var second = await ReadAsync(read, limit: 2, offset: 2);
            Assert.Equal<object?[]>([["MA", 2L], ["NY", 0L]], first.Rows.Select(row => row.ToArray()));
            Assert.True(first.HasMore);
            Assert.Equal<object?[]>([["TX", 1L], ["ma", 1L]], second.Rows.Select(row => row.ToArray()));
            Assert.False(second.HasMore);
        }
    }

    // What has to be there, and what a row leads to

    [Fact]
    public async Task NoRowIsReadUnlessTheRowsItRequiresAreThereAndAValueIsFoundAmongTheValuesOfOtherRows()
    {
        var owners = await MakeAsync("owners", "id int NOT NULL PRIMARY KEY, name varchar(20), region varchar(5)");
        var things = await MakeAsync("things", "id int NOT NULL PRIMARY KEY, owner_id int, code varchar(5)");
        await InsertAsync(owners, ["id", "name", "region"], [1, "Ada", "MA"], [2, "Grace", "ma"], [3, "Edsger", null]);
        await InsertAsync(things, ["id", "owner_id", "code"], [10, 1, "MA"], [11, 1, "ma"], [12, 2, "MA"], [13, null, "MA "]);
        var read = new SqlRead
        {
            From = new(things, "t0"),
            Where = Compare(SqlReadComparisonOperator.Equal, Column("t0", "owner_id", SqlDataKind.Int32), Named("owner", SqlDataKind.Int32)),
            Outputs = [Column("t0", "id", SqlDataKind.Int32)],
            OrderBy = [new(0)],
        };
        SqlReadRows Owner(string by) => new(
            new(owners, "t0"),
            [],
            Compare(SqlReadComparisonOperator.Equal, Column("t0", "id", SqlDataKind.Int32), Named(by, SqlDataKind.Int32)));
        Task<SqlReadResult> UnderAsync(int owner, params SqlReadRows[] required) => Controller.QueryAsync(new ReadQuery
        {
            Read = read,
            RowsRequired = required,
            Values = [new("owner", SqlDataKind.Int32, owner), new("other", SqlDataKind.Int32, 99)],
            Limit = 10,
            RunAs = AbcDwRoles.ConsumerReads,
        });

        // The owner is there: its things are read. An owner that is there and has none gives a page with no rows.
        var ada = await UnderAsync(1, Owner("owner"));
        Assert.Null(ada.MissingRows);
        Assert.Equal([10, 11], ada.Rows.Select(row => (int)row[0]!));
        var edsger = await UnderAsync(3, Owner("owner"));
        Assert.Null(edsger.MissingRows);
        Assert.Empty(edsger.Rows);

        // An owner that is not there: nothing is read, and the answer says which rows were missing, which is another thing.
        var nobody = await UnderAsync(7, Owner("owner"));
        Assert.Equal(0, nobody.MissingRows);
        Assert.Empty(nobody.Rows);
        Assert.Equal(1, (await UnderAsync(1, Owner("owner"), Owner("other"))).MissingRows);
        Assert.Empty((await UnderAsync(1, Owner("owner"), Owner("other"))).Rows);

        // The owners whose region is among the codes of the things, compared character for character: "MA" and "ma" are, and nothing is not.
        Task<SqlReadResult> AmongAsync(bool exactly) => ReadAsync(new SqlRead
        {
            From = new(owners, "t0"),
            Where = new SqlReadAmong(
                Column("t0", "region", SqlDataKind.String) with { ComparesExactly = exactly },
                new(new(things, "s"), [], Compare(SqlReadComparisonOperator.NotEqual, Column("s", "id", SqlDataKind.Int32), Named("thing", SqlDataKind.Int32))),
                Column("s", "code", SqlDataKind.String) with { ComparesExactly = exactly }),
            Outputs = [Column("t0", "name", SqlDataKind.String)],
            OrderBy = [new(0)],
        }, values: new SqlReadValue("thing", SqlDataKind.Int32, 11));
        Assert.Equal(["Ada"], (await AmongAsync(exactly: false)).Rows.Select(row => (string?)row[0]));

        // With nothing to check, the statement is the numbered rows and the page cut from them, and no more.
        var plain = (await Controller.QueryAsync(new GetReadStatementQuery(new ReadQuery
        {
            Read = read, Values = [new("owner", SqlDataKind.Int32, 1)], Limit = 10, RunAs = AbcDwRoles.ConsumerReads,
        }))).Sql;
        Assert.DoesNotContain("AS k", plain);
        Assert.DoesNotContain("LEFT JOIN", plain);
        Assert.Contains("WHERE r.n > @p1 AND r.n <= @p1 + @p2 + 1", plain);
    }

    [Fact]
    public async Task TwoColumnsOfTextAreAlsoSetAgainstEachOtherAsTheyStandWhereTheDatabaseComparesBothByOneRule()
    {
        // Words with what they mean, and the same words said in two tables: one whose column the database compares
        // by the rule it compares the column of the meanings by, and one whose column it compares by another. Both
        // rules are named, and neither is the one a database has for text as it comes, which PostgreSQL lets give
        // way to any other.
        var (one, other) = Controller.EngineName == "PostgreSQL" ? ("\"C\"", "\"und-x-icu\"") : ("Latin1_General_CS_AS", "Latin1_General_100_CS_AS");
        var meanings = await MakeAsync("meanings", $"word varchar(10) COLLATE {one} NOT NULL PRIMARY KEY, meaning varchar(20)");
        var said = await MakeAsync("said", $"id int NOT NULL PRIMARY KEY, word varchar(10) COLLATE {one}");
        var shouted = await MakeAsync("shouted", $"id int NOT NULL PRIMARY KEY, word varchar(10) COLLATE {other}");
        await InsertAsync(meanings, ["word", "meaning"], ["ma", "mother"], ["MA", "a degree"]);
        foreach (var table in new[] { said, shouted })
        {
            await InsertAsync(table, ["id", "word"], [1, "ma"], [2, "MA"], [3, "MA "], [4, null], [5, "Ma"]);
        }

        // Each column as the database describes it: whether it compares it exactly, and by which rule.
        async Task<SqlReadColumn> DescribedAsync(SqlObjectName table, string alias, string name)
        {
            var columns = await Controller.QueryAsync(new GetRelationColumnsQuery(table) { WithComments = false });
            var column = columns!.Single(each => each.Name == name);
            return new(alias, new(name), column.Column!.DataKind, column.IsFixedWidth)
            {
                ComparesExactly = column.ComparesExactly, Collation = column.Collation,
            };
        }

        var meaning = await DescribedAsync(meanings, "j1", "word");
        async Task<(string Statement, string?[] Meanings, SqlReadColumn Word)> JoinedAsync(SqlObjectName table)
        {
            var word = await DescribedAsync(table, "t0", "word");
            var read = new SqlRead
            {
                From = new(table, "t0"),
                Joins = [new(new(meanings, "j1"), Compare(SqlReadComparisonOperator.Equal, meaning, word))],
                Outputs = [Column("t0", "id", SqlDataKind.Int32), Column("j1", "meaning", SqlDataKind.String)],
                OrderBy = [new(0)],
            };
            var statement = await Controller.QueryAsync(new GetReadStatementQuery(new ReadQuery { Read = read, Limit = 10, RunAs = AbcDwRoles.ConsumerReads }));
            var rows = await ReadAsync(read);
            return (statement.Sql, rows.Rows.Select(row => (string?)row[1]).ToArray(), word);
        }

        var quoted = Controller.Dialect.Quote(new SqlColumnName("word"));
        var asTheyStand = $"j1.{quoted} = t0.{quoted}";
        var ofOneRule = await JoinedAsync(said);
        var ofTwoRules = await JoinedAsync(shouted);

        // A word finds its meaning character for character either way: capitals count, and so does a space at the end.
        string?[] found = ["mother", "a degree", null, null, null];
        Assert.Equal(found, ofOneRule.Meanings);
        Assert.Equal(found, ofTwoRules.Meanings);

        // The database says by which rule it compares each column, and that the two tables differ in it.
        Assert.NotNull(meaning.Collation);
        Assert.Equal(meaning.Collation, ofOneRule.Word.Collation);
        Assert.NotNull(ofTwoRules.Word.Collation);
        Assert.NotEqual(meaning.Collation, ofTwoRules.Word.Collation);

        // Columns of one rule are set against each other as they stand, which is what an index on either answers:
        // alone where the database compares them exactly, and beside the exact comparison where it does not.
        // Columns of two rules are compared exactly and in no other way, since a database may refuse to choose.
        Assert.Contains(asTheyStand, ofOneRule.Statement);
        Assert.DoesNotContain(asTheyStand, ofTwoRules.Statement);
        Assert.Equal(meaning.ComparesExactly, !ofOneRule.Statement.Contains($"{asTheyStand} AND ", StringComparison.Ordinal));

        // A column whose rule is not known is compared with one that is as it was before the rule was told: as it
        // stands where the database compares both exactly, and exactly alone where it does not.
        var unknown = new SqlRead
        {
            From = new(said, "t0"),
            Joins = [new(new(meanings, "j1"), Compare(SqlReadComparisonOperator.Equal, meaning, ofOneRule.Word with { Collation = null }))],
            Outputs = [Column("t0", "id", SqlDataKind.Int32), Column("j1", "meaning", SqlDataKind.String)],
            OrderBy = [new(0)],
        };
        var notKnown = (await Controller.QueryAsync(new GetReadStatementQuery(new ReadQuery { Read = unknown, Limit = 10, RunAs = AbcDwRoles.ConsumerReads }))).Sql;
        Assert.Equal(meaning.ComparesExactly, notKnown.Contains(asTheyStand, StringComparison.Ordinal));
        Assert.Equal(found, (await ReadAsync(unknown)).Rows.Select(row => (string?)row[1]).ToArray());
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
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new ReadQuery { Read = Reading(word), Limit = 0, RunAs = AbcDwRoles.ConsumerReads });
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new ReadQuery { Read = Reading(word), Limit = GetRowsQuery.MaxLimit + 1, RunAs = AbcDwRoles.ConsumerReads });
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new ReadQuery { Read = Reading(word), Limit = 1, Offset = -1, RunAs = AbcDwRoles.ConsumerReads });
    }
}
