using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Adding checks to an existing table, reading them back, the rows they keep out and let in,
/// dropping them, and what they keep a column that they read from.
/// </summary>
public abstract class CheckContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    /// <summary>A products table keyed on <c>code</c>, with a column of each kind a check can be about.</summary>
    private async Task<SqlObjectName> CreateProductsAsync()
    {
        var name = new SqlObjectName("warehouse", Unique("products"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = name,
            Columns =
            [
                new SqlColumn { Name = new("code"), DataKind = SqlDataKind.String, MaxLength = 10, IsNullable = false },
                new SqlColumn { Name = new("label"), DataKind = SqlDataKind.String, MaxLength = 20 },
                new SqlColumn { Name = new("quantity"), DataKind = SqlDataKind.Int32 },
                new SqlColumn { Name = new("units"), DataKind = SqlDataKind.Int64 },
                new SqlColumn { Name = new("price"), DataKind = SqlDataKind.Decimal, Precision = 10, Scale = 2 },
                new SqlColumn { Name = new("ratio"), DataKind = SqlDataKind.Float64 },
                new SqlColumn { Name = new("weight"), DataKind = SqlDataKind.Float32 },
                new SqlColumn { Name = new("active"), DataKind = SqlDataKind.Boolean },
                new SqlColumn { Name = new("ref"), DataKind = SqlDataKind.Uuid },
                new SqlColumn { Name = new("valid_from"), DataKind = SqlDataKind.Date },
                new SqlColumn { Name = new("valid_to"), DataKind = SqlDataKind.Date },
                new SqlColumn { Name = new("opens"), DataKind = SqlDataKind.Time },
                new SqlColumn { Name = new("changed"), DataKind = SqlDataKind.DateTime },
                new SqlColumn { Name = new("stamped"), DataKind = SqlDataKind.DateTimeOffset },
                new SqlColumn { Name = new("notes"), DataKind = SqlDataKind.String },
                new SqlColumn { Name = new("extra"), DataKind = SqlDataKind.JSON },
            ],
            KeyColumns = [new("code")],
        }));
        return name;
    }

    private static SqlCheckCondition Compare(string column, SqlComparison comparison, string value) => new()
    {
        Kind = SqlCheckKind.Compare, Column = new(column), Comparison = comparison, Values = [value],
    };

    private static SqlCheckCondition Of(SqlCheckKind kind, string column, params string[] values) => new()
    {
        Kind = kind, Column = new(column), Values = values,
    };

    private static readonly Guid SomeId = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    /// <summary>A condition, a row that meets it, and a row that does not, each as the columns it gives values to.</summary>
    private sealed record Case(SqlCheckCondition Condition, Dictionary<string, object?> Meets, Dictionary<string, object?> Breaks);

    private static readonly Dictionary<string, Case> Cases = new()
    {
        ["whole number more than"] = new(
            Compare("quantity", SqlComparison.GreaterThan, "0"), new() { ["quantity"] = 1 }, new() { ["quantity"] = 0 }),
        ["decimal at most"] = new(
            Compare("price", SqlComparison.LessThanOrEqual, "100.5"),
            new() { ["price"] = 100.5m },
            new() { ["price"] = 100.51m }),
        ["text equal, capitals count"] = new(
            Compare("label", SqlComparison.Equal, "AB"), new() { ["label"] = "AB" }, new() { ["label"] = "ab" }),
        ["text equal, spaces at the end count"] = new(
            Compare("label", SqlComparison.Equal, "AB"), new() { ["label"] = "AB" }, new() { ["label"] = "AB " }),
        ["text not equal"] = new(
            Compare("label", SqlComparison.NotEqual, "X"), new() { ["label"] = "x" }, new() { ["label"] = "X" }),
        ["text ordered by the number of each character"] = new(
            Compare("label", SqlComparison.GreaterThanOrEqual, "a"), new() { ["label"] = "b" }, new() { ["label"] = "B" }),
        ["longer text is larger"] = new(
            Compare("label", SqlComparison.GreaterThan, "a"), new() { ["label"] = "a " }, new() { ["label"] = "a" }),
        ["float of 64 bits between"] = new(
            Of(SqlCheckKind.Between, "ratio", "0", "1"), new() { ["ratio"] = 0.5 }, new() { ["ratio"] = 1.5 }),
        ["float of 32 bits at least"] = new(
            Compare("weight", SqlComparison.GreaterThanOrEqual, "0.1"),
            new() { ["weight"] = 0.1f },
            new() { ["weight"] = 0.09f }),
        ["true or false"] = new(
            Compare("active", SqlComparison.Equal, "true"), new() { ["active"] = true }, new() { ["active"] = false }),
        ["uuid not equal"] = new(
            Compare("ref", SqlComparison.NotEqual, SomeId.ToString()),
            new() { ["ref"] = Guid.NewGuid() },
            new() { ["ref"] = SomeId }),
        ["date between"] = new(
            Of(SqlCheckKind.Between, "valid_from", "2026-01-01", "2026-12-31"),
            new() { ["valid_from"] = new DateOnly(2026, 12, 31) },
            new() { ["valid_from"] = new DateOnly(2027, 1, 1) }),
        ["time more than"] = new(
            Compare("opens", SqlComparison.GreaterThan, "08:00"),
            new() { ["opens"] = new TimeOnly(8, 0, 1) },
            new() { ["opens"] = new TimeOnly(8, 0) }),
        ["date and time at least"] = new(
            Compare("changed", SqlComparison.GreaterThanOrEqual, "2026-03-31T13:45:00.5"),
            new() { ["changed"] = new DateTime(2026, 3, 31, 13, 45, 0, 500) },
            new() { ["changed"] = new DateTime(2026, 3, 31, 13, 45, 0, 400) }),
        ["instant less than"] = new(
            Compare("stamped", SqlComparison.LessThan, "2030-01-01T02:00:00+02:00"),
            new() { ["stamped"] = new DateTimeOffset(2029, 12, 31, 23, 59, 0, TimeSpan.Zero) },
            new() { ["stamped"] = new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero) }),
        ["one of some texts"] = new(
            Of(SqlCheckKind.OneOf, "label", "active", "retired"),
            new() { ["label"] = "retired" },
            new() { ["label"] = "Active" }),
        ["one of some texts, spaces at the end count"] = new(
            Of(SqlCheckKind.OneOf, "label", "active", "retired"),
            new() { ["label"] = "active" },
            new() { ["label"] = "active " }),
        ["one of some numbers"] = new(
            Of(SqlCheckKind.OneOf, "units", "1", "2", "3"), new() { ["units"] = 3L }, new() { ["units"] = 4L }),
        ["not blank"] = new(
            Of(SqlCheckKind.NotBlank, "notes"), new() { ["notes"] = " x " }, new() { ["notes"] = "   " }),
        ["not empty"] = new(Of(SqlCheckKind.NotBlank, "notes"), new() { ["notes"] = "x" }, new() { ["notes"] = "" }),
        ["at least some characters, spaces included"] = new(
            new SqlCheckCondition { Kind = SqlCheckKind.MinLength, Column = new("label"), Length = 3 },
            new() { ["label"] = "ab " },
            new() { ["label"] = "ab" }),
        ["pattern, capitals count"] = new(
            Of(SqlCheckKind.Like, "label", "A%"), new() { ["label"] = "Apple" }, new() { ["label"] = "apple" }),
        ["pattern of one character"] = new(
            Of(SqlCheckKind.Like, "label", "A_C"), new() { ["label"] = "ABC" }, new() { ["label"] = "ABBC" }),
        ["pattern with brackets, a backslash, and a quote"] = new(
            Of(SqlCheckKind.Like, "label", "[x]\\'%"),
            new() { ["label"] = "[x]\\'s" },
            new() { ["label"] = "x\\'s" }),
        ["two columns"] = new(
            new SqlCheckCondition
            {
                Kind = SqlCheckKind.CompareColumns,
                Column = new("valid_to"),
                Comparison = SqlComparison.GreaterThanOrEqual,
                OtherColumn = new("valid_from"),
            },
            new() { ["valid_from"] = new DateOnly(2026, 1, 1), ["valid_to"] = new DateOnly(2026, 1, 1) },
            new() { ["valid_from"] = new DateOnly(2026, 1, 2), ["valid_to"] = new DateOnly(2026, 1, 1) }),
        ["two columns of numbers of other kinds"] = new(
            new SqlCheckCondition
            {
                Kind = SqlCheckKind.CompareColumns,
                Column = new("price"),
                Comparison = SqlComparison.LessThan,
                OtherColumn = new("quantity"),
            },
            new() { ["price"] = 1.5m, ["quantity"] = 2 },
            new() { ["price"] = 2.5m, ["quantity"] = 2 }),
    };

    public static TheoryData<string> CaseNames => new(Cases.Keys);

    [Theory]
    [MemberData(nameof(CaseNames))]
    public async Task CheckKeepsOutWhatDoesNotMeetItAndLetsInWhatDoesOnEveryEngine(string name)
    {
        var (condition, meets, breaks) = Cases[name];
        var products = await CreateProductsAsync();
        var check = Unique("ck");

        await Controller.ExecuteAsync(new CreateCheckCommand(products, check, condition));

        await InsertAsync(products, "meets", meets);
        var refused = await AssertBreaksAsync(SqlConstraintKind.BrokenCheck, () => InsertAsync(products, "breaks", breaks));
        Assert.Equal(check, refused.ConstraintName);
        Assert.Equal([["meets"]], await RowsAsync(products, "code"));
    }

    private Task InsertAsync(SqlObjectName table, string code, Dictionary<string, object?> values) =>
        Engine.InsertRowsAsync(table, ["code", .. values.Keys], [code, .. values.Values]);

    [Fact]
    public async Task CheckReadsBackWithItsColumnsAndLetsInARowThatHoldsNullWhereItLooks()
    {
        var products = await CreateProductsAsync();
        var check = Unique("ck");
        await Controller.ExecuteAsync(new CreateCheckCommand(
            products,
            check,
            new SqlCheckCondition
            {
                Kind = SqlCheckKind.CompareColumns,
                Column = new("valid_to"),
                Comparison = SqlComparison.GreaterThanOrEqual,
                OtherColumn = new("valid_from"),
            }));

        var table = await Controller.QueryAsync(new GetTableQuery(products));
        var read = Assert.Single(table!.Checks);
        Assert.Equal(check, read.Name);
        Assert.Equal([new SqlColumnName("valid_from"), new SqlColumnName("valid_to")], read.Columns);
        Assert.Contains("valid_to", read.Definition, StringComparison.Ordinal);

        // Whether the condition holds cannot be told, so the row meets it.
        await Engine.InsertRowsAsync(products, ["code", "valid_from"], ["open", new DateOnly(2026, 1, 1)]);
        Assert.Single(await RowsAsync(products, "code"));
    }

    [Fact]
    public async Task RowThatDoesNotMeetACheckIsRefusedInTheSameWordsOnEveryEngine()
    {
        var products = await CreateProductsAsync();
        var check = Unique("ck");
        await Controller.ExecuteAsync(new CreateCheckCommand(products, check, Compare("price", SqlComparison.GreaterThanOrEqual, "0")));
        var definition = (await Controller.QueryAsync(new GetTableQuery(products)))!.Checks[0].Definition;

        var refused = await AssertBreaksAsync(
            SqlConstraintKind.BrokenCheck,
            () => Engine.InsertRowsAsync(products, ["code", "price"], ["a", -1m]));
        Assert.Equal(
            $"Cannot add rows to {products.Schema}.{products.Name} because a row would not meet the check {definition}.",
            refused.Message);

        await Engine.InsertRowsAsync(products, ["code", "price"], ["b", 0m]);
        await AssertBreaksAsync(
            SqlConstraintKind.BrokenCheck,
            () => Controller.ExecuteAsync(new UpdateRowsCommand(products, [new SqlColumnValue(new("price"), -5m)]) { AllRows = true }));
        Assert.Equal([["b", 0m]], await RowsAsync(products, "code", "price"));
    }

    [Fact]
    public async Task CheckThatRowsDoNotMeetIsRefusedWithHowManyAndTheKeysOfTheFirstFew()
    {
        var products = await CreateProductsAsync();
        await Engine.InsertRowsAsync(
            products,
            ["code", "price"],
            ["g", -7m], ["a", -1m], ["f", -6m], ["ok", 1m], ["none", null], ["c", -3m], ["b", -2m], ["e", -5m], ["d", -4m]);
        var check = Unique("ck");

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Controller.ExecuteAsync(
            new CreateCheckCommand(products, check, Compare("price", SqlComparison.GreaterThanOrEqual, "0"))));
        Assert.Equal(
            $"Cannot add the check that price is at least 0 to {products.Schema}.{products.Name} because 7 rows do " +
            "not meet it: the rows with the key \"a\", \"b\", \"c\", \"d\", \"e\", and others.",
            refused.Message);
        Assert.Empty((await Controller.QueryAsync(new GetTableQuery(products)))!.Checks);

        await Engine.DeleteRowsAsync(products);
        await Engine.InsertRowsAsync(products, ["code", "label"], ["only", "x"]);
        refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Controller.ExecuteAsync(
            new CreateCheckCommand(products, check, Of(SqlCheckKind.OneOf, "label", "a", "b"))));
        Assert.Equal(
            $"Cannot add the check that label is one of \"a\", \"b\" to {products.Schema}.{products.Name} because 1 row " +
            "does not meet it: the row with the key \"only\".",
            refused.Message);
    }

    [Fact]
    public async Task KeysOfSeveralColumnsAreGivenWithTheNameOfEach()
    {
        var table = new SqlObjectName("warehouse", Unique("stock"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = table,
            Columns =
            [
                new SqlColumn { Name = new("region"), DataKind = SqlDataKind.String, MaxLength = 5, IsNullable = false },
                new SqlColumn { Name = new("bin"), DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = new("count"), DataKind = SqlDataKind.Int32 },
            ],
            KeyColumns = [new("region"), new("bin")],
        }));
        await Engine.InsertRowsAsync(table, ["region", "bin", "count"], ["north", 2, -1], ["east", 9, 4]);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Controller.ExecuteAsync(
            new CreateCheckCommand(table, Unique("ck"), Compare("count", SqlComparison.GreaterThanOrEqual, "0"))));
        Assert.EndsWith("1 row does not meet it: the row with the key (region \"north\", bin 2).", refused.Message);
    }

    [Fact]
    public async Task NameThatIsTakenInTheSchemaIsRefused()
    {
        var products = await CreateProductsAsync();
        var other = await CreateProductsAsync();
        var check = Unique("ck");
        await Controller.ExecuteAsync(new CreateCheckCommand(other, check, Of(SqlCheckKind.NotBlank, "label")));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Controller.ExecuteAsync(
            new CreateCheckCommand(products, check, Of(SqlCheckKind.NotBlank, "label"))));
        Assert.Contains("already has a constraint, table, view, procedure, or function of that name", refused.Message);
        Assert.Empty((await Controller.QueryAsync(new GetTableQuery(products)))!.Checks);
    }

    [Fact]
    public async Task DroppedCheckLetsRowsInAndDroppingOneThatIsNotThereDoesNothing()
    {
        var products = await CreateProductsAsync();
        var check = Unique("ck");
        await Controller.ExecuteAsync(new CreateCheckCommand(products, check, Of(SqlCheckKind.NotBlank, "label")));

        await Controller.ExecuteAsync(new DropCheckCommand(products, check));
        await Controller.ExecuteAsync(new DropCheckCommand(products, check));

        Assert.Empty((await Controller.QueryAsync(new GetTableQuery(products)))!.Checks);
        await Engine.InsertRowsAsync(products, ["code", "label"], ["a", " "]);
    }

    public static TheoryData<string, SqlCheckCondition> RefusedConditions => new()
    {
        { "no such column", Of(SqlCheckKind.NotBlank, "missing") },
        { "JSON", Compare("extra", SqlComparison.Equal, "{}") },
        { "order of true and false", Compare("active", SqlComparison.LessThan, "true") },
        { "uuids between", Of(SqlCheckKind.Between, "ref", Guid.Empty.ToString(), Guid.Empty.ToString()) },
        { "no comparison", Of(SqlCheckKind.Compare, "quantity", "1") },
        { "two values to compare to", Compare("quantity", SqlComparison.Equal, "1") with { Values = ["1", "2"] } },
        { "the larger value first", Of(SqlCheckKind.Between, "quantity", "5", "1") },
        { "a value given twice", Of(SqlCheckKind.OneOf, "units", "1", "01") },
        { "no values to be one of", Of(SqlCheckKind.OneOf, "units") },
        { "a value that is not a number", Compare("quantity", SqlComparison.Equal, "many") },
        { "a number that is not one", Compare("ratio", SqlComparison.LessThan, "NaN") },
        { "text longer than the column", Compare("label", SqlComparison.Equal, new string('x', 21)) },
        { "a value with a null character", Compare("label", SqlComparison.Equal, "a\0b") },
        { "blank numbers", Of(SqlCheckKind.NotBlank, "quantity") },
        { "no length", Of(SqlCheckKind.MinLength, "label") },
        { "a length the column cannot hold", new SqlCheckCondition { Kind = SqlCheckKind.MinLength, Column = new("label"), Length = 21 } },
        { "a length of nothing", new SqlCheckCondition { Kind = SqlCheckKind.MinLength, Column = new("label"), Length = 0 } },
        { "a pattern for numbers", Of(SqlCheckKind.Like, "quantity", "1%") },
        { "an empty pattern", Of(SqlCheckKind.Like, "label", "") },
        { "a column compared to itself", new SqlCheckCondition { Kind = SqlCheckKind.CompareColumns, Column = new("quantity"), Comparison = SqlComparison.Equal, OtherColumn = new("quantity") } },
        { "columns of other kinds", new SqlCheckCondition { Kind = SqlCheckKind.CompareColumns, Column = new("label"), Comparison = SqlComparison.Equal, OtherColumn = new("quantity") } },
        { "no other column", new SqlCheckCondition { Kind = SqlCheckKind.CompareColumns, Column = new("label"), Comparison = SqlComparison.Equal } },
    };

    [Theory]
    [MemberData(nameof(RefusedConditions))]
    public async Task ConditionThatBreaksARuleIsRefusedBeforeAnythingIsChanged(string reason, SqlCheckCondition condition)
    {
        var products = await CreateProductsAsync();

        await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new CreateCheckCommand(products, Unique("ck"), condition)));

        Assert.True((await Controller.QueryAsync(new GetTableQuery(products)))!.Checks.Count == 0, reason);
    }

    [Fact]
    public async Task ColumnThatACheckReadsCanStopAllowingNullButCannotBeDroppedRenamedOrResized()
    {
        var products = await CreateProductsAsync();
        var check = Unique("ck");
        await Controller.ExecuteAsync(new CreateCheckCommand(products, check, Compare("price", SqlComparison.GreaterThanOrEqual, "0")));
        await Engine.InsertRowsAsync(products, ["code", "price"], ["a", 1m]);

        var dropped = await Assert.ThrowsAsync<InvalidOperationException>(() => Controller.ExecuteAsync(
            new AlterTableCommand(products) { DropColumns = [new("price")] }));
        Assert.Contains("that a check uses: price", dropped.Message);

        var renamed = await Assert.ThrowsAsync<InvalidOperationException>(() => Controller.ExecuteAsync(
            new AlterTableCommand(products)
            {
                ChangeColumns = [new SqlColumnChange(new("price"), new SqlColumn { Name = new("amount"), DataKind = SqlDataKind.Decimal, Precision = 10, Scale = 2 })],
            }));
        Assert.Contains("cannot be renamed because the check", renamed.Message);

        var resized = await Assert.ThrowsAsync<InvalidOperationException>(() => Controller.ExecuteAsync(
            new AlterTableCommand(products)
            {
                ChangeColumns = [new SqlColumnChange(new("price"), new SqlColumn { Name = new("price"), DataKind = SqlDataKind.Decimal, Precision = 12, Scale = 2 })],
            }));
        Assert.Contains("cannot change its kind or size because the check", resized.Message);

        await Controller.ExecuteAsync(new AlterTableCommand(products)
        {
            ChangeColumns = [new SqlColumnChange(new("price"), new SqlColumn { Name = new("price"), DataKind = SqlDataKind.Decimal, Precision = 10, Scale = 2, IsNullable = false })],
        });

        var table = await Controller.QueryAsync(new GetTableQuery(products));
        Assert.False(table!.Columns.First(column => column.Name.Name == "price").IsNullable);
        Assert.Equal(check, Assert.Single(table.Checks).Name);
        await AssertBreaksAsync(SqlConstraintKind.BrokenCheck, () => Engine.InsertRowsAsync(products, ["code", "price"], ["b", -1m]));
    }

    [Fact]
    public async Task TableIsCreatedWithoutChecks()
    {
        var name = new SqlObjectName("warehouse", Unique("products"));

        var refused = await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = name,
            Columns = [new SqlColumn { Name = new("code"), DataKind = SqlDataKind.Int32, IsNullable = false }],
            KeyColumns = [new("code")],
            Checks = [new SqlCheck("ck", [new("code")], "code > 0")],
        })));

        Assert.Contains("is created without checks", refused.Message);
        Assert.Null(await Controller.QueryAsync(new GetTableQuery(name)));
    }
}
