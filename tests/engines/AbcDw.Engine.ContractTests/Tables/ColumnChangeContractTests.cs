using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Changing the columns of a table with <see cref="AlterTableCommand.ChangeColumns"/>: what a
/// column can become, and what the values it holds have to say about it.
/// </summary>
public abstract class ColumnChangeContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private static SqlColumn Column(
        string name,
        SqlDataKind kind,
        int? maxLength = null,
        (int Precision, int Scale)? digits = null,
        bool allowsNull = true) => new()
    {
        Name = new(name),
        DataKind = kind,
        IsNullable = allowsNull,
        MaxLength = maxLength,
        Precision = digits?.Precision,
        Scale = digits?.Scale,
    };

    private static SqlColumnChange Change(string column, SqlColumn to) => new(new(column), to);

    /// <summary>Creates an items table keyed on <c>item_id</c>, holding two rows.</summary>
    private async Task<SqlObjectName> CreateItemsAsync()
    {
        var name = new SqlObjectName("warehouse", Unique("items"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = name,
            Columns =
            [
                Column("item_id", SqlDataKind.Int64, allowsNull: false),
                Column("code", SqlDataKind.String, maxLength: 8),
                Column("label", SqlDataKind.String),
                Column("price", SqlDataKind.Decimal, digits: (8, 2)),
                Column("stock", SqlDataKind.Int32),
                Column("listed_on", SqlDataKind.Date),
                Column("weight", SqlDataKind.Float32),
            ],
            KeyColumns = [new("item_id")],
        }));
        await Engine.InsertRowsAsync(
            name,
            ["item_id", "code", "label", "price", "stock", "listed_on", "weight"],
            [1L, "BOLT", "Bolt, M8", 1.50m, 120, new DateOnly(2026, 1, 5), 0.1f],
            [2L, "NUT", "Nut, M8", 0.25m, -7, new DateOnly(2026, 2, 6), 2.5f]);
        return name;
    }

    private Task ChangeAsync(SqlObjectName table, params SqlColumnChange[] changes) =>
        Controller.ExecuteAsync(new AlterTableCommand(table) { ChangeColumns = changes });

    private async Task<SqlTable> TableAsync(SqlObjectName name) =>
        await Controller.QueryAsync(new GetTableQuery(name)) ?? throw new InvalidOperationException("No table.");

    private async Task<SqlColumn> ColumnAsync(SqlObjectName table, string name) =>
        (await TableAsync(table)).Columns.Single(column => column.Name.Name == name);

    private async Task<object?[]> ValuesAsync(SqlObjectName table, string column) =>
        (await RowsAsync(table, column)).Select(row => row[0]).ToArray();

    /// <summary>Checks that a change is refused in the given words and that the table is as it was.</summary>
    private async Task AssertRefusedAsync(SqlObjectName table, string message, params SqlColumnChange[] changes)
    {
        var before = await TableAsync(table);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ChangeAsync(table, changes));

        Assert.Equal(message, error.Message);
        var after = await TableAsync(table);
        Assert.Equal(ColumnNames(before.Columns), ColumnNames(after.Columns));
        Assert.Equal(
            before.Columns.Select(column => (SqlColumnRules.KindAndSize(column), column.IsNullable)),
            after.Columns.Select(column => (SqlColumnRules.KindAndSize(column), column.IsNullable)));
    }

    // Names

    [Fact]
    public async Task RenamedColumnKeepsItsPlaceItsValuesAndWhatItIs()
    {
        var items = await CreateItemsAsync();

        await ChangeAsync(items, Change("code", Column("sku", SqlDataKind.String, maxLength: 8)));

        var table = await TableAsync(items);
        Assert.Equal(
            new[] { "item_id", "sku", "label", "price", "stock", "listed_on", "weight" }, ColumnNames(table.Columns));
        Assert.Equal(8, table.Columns[1].MaxLength);
        Assert.True(table.Columns[1].IsNullable);
        Assert.Equal(new object?[] { "BOLT", "NUT" }, await ValuesAsync(items, "sku"));

        // The row commands know the column by its new name only.
        await Engine.InsertRowsAsync(items, ["item_id", "sku"], [3L, "WASHER"]);
        await Assert.ThrowsAsync<ArgumentException>(() => Engine.InsertRowsAsync(items, ["item_id", "code"], [4L, "PIN"]));
    }

    [Fact]
    public async Task ColumnCanBeRenamedAndChangedInOneGo()
    {
        var items = await CreateItemsAsync();

        await ChangeAsync(
            items,
            Change("code", Column("sku", SqlDataKind.String, maxLength: 12, allowsNull: false)),
            Change("stock", Column("in_stock", SqlDataKind.Int64)));

        var sku = await ColumnAsync(items, "sku");
        var inStock = await ColumnAsync(items, "in_stock");
        Assert.Equal((12, false), (sku.MaxLength, sku.IsNullable));
        Assert.Equal(SqlDataKind.Int64, inStock.DataKind);
        Assert.Equal(new object?[] { 120L, -7L }, await ValuesAsync(items, "in_stock"));
    }

    [Fact]
    public async Task ColumnsAreDroppedThenChangedThenAdded()
    {
        var items = await CreateItemsAsync();

        // The renamed column takes the name of one that is dropped.
        await Controller.ExecuteAsync(new AlterTableCommand(items)
        {
            DropColumns = [new("label")],
            ChangeColumns = [Change("code", Column("label", SqlDataKind.String, maxLength: 8))],
            AddColumns = [Column("colour", SqlDataKind.String, maxLength: 10)],
        });

        Assert.Equal(
            new[] { "item_id", "label", "price", "stock", "listed_on", "weight", "colour" },
            ColumnNames((await TableAsync(items)).Columns));
        Assert.Equal(new object?[] { "BOLT", "NUT" }, await ValuesAsync(items, "label"));
    }

    [Fact]
    public async Task NameThatAColumnOfTheTableHasCannotBeTaken()
    {
        var items = await CreateItemsAsync();
        var asLabel = Change("code", Column("label", SqlDataKind.String, maxLength: 8));

        await AssertRefusedAsync(
            items,
            $"Cannot rename column 'code' of {items.Schema}.{items.Name} to 'label' because the table would have " +
            "two columns of that name.",
            asLabel);

        // Nor can two columns swap names, or one be added under the name another is renamed to.
        await Assert.ThrowsAsync<InvalidOperationException>(() => ChangeAsync(
            items, asLabel, Change("label", Column("code", SqlDataKind.String))));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Controller.ExecuteAsync(new AlterTableCommand(items)
        {
            ChangeColumns = [Change("code", Column("colour", SqlDataKind.String, maxLength: 8))],
            AddColumns = [Column("colour", SqlDataKind.String)],
        }));
        Assert.Equal(
            new[] { "item_id", "code", "label", "price", "stock", "listed_on", "weight" },
            ColumnNames((await TableAsync(items)).Columns));
    }

    [Fact]
    public async Task ColumnThatIsMissingListedTwiceOrAlsoDroppedCannotBeChanged()
    {
        var items = await CreateItemsAsync();
        var longer = Change("code", Column("code", SqlDataKind.String, maxLength: 12));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => ChangeAsync(items, Change("colour", Column("colour", SqlDataKind.String))));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ChangeAsync(items, longer, longer));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Controller.ExecuteAsync(
            new AlterTableCommand(items) { ChangeColumns = [longer], DropColumns = [new("code")] }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Controller.ExecuteAsync(new AlterTableCommand(
            new SqlObjectName("warehouse", Unique("missing"))) { ChangeColumns = [longer] }));
        await Assert.ThrowsAsync<ArgumentException>(
            () => ChangeAsync(items, Change("code", Column("not a name", SqlDataKind.String, maxLength: 8))));

        Assert.Equal(8, (await ColumnAsync(items, "code")).MaxLength);
    }

    [Fact]
    public async Task ChangeThatAsksForWhatTheColumnAlreadyIsRunsNothing()
    {
        var items = await CreateItemsAsync();
        var asItIs = new AlterTableCommand(items)
        {
            ChangeColumns =
            [
                Change("code", Column("code", SqlDataKind.String, maxLength: 8)),
                Change("price", Column("price", SqlDataKind.Decimal, digits: (8, 2))),
                // A key column never allows null, so saying that it does asks for nothing.
                Change("item_id", Column("item_id", SqlDataKind.Int64)),
            ],
        };

        var preview = await Controller.QueryAsync(new PreviewBatchQuery([asItIs]));

        Assert.True(preview.WouldSucceed);
        Assert.Empty(Assert.Single(preview.Steps).Statements);
    }

    // Text

    [Fact]
    public async Task TextColumnCanBeGivenALargerMaxLengthOrNone()
    {
        var items = await CreateItemsAsync();

        await ChangeAsync(items, Change("code", Column("code", SqlDataKind.String, maxLength: 20)));
        Assert.Equal(20, (await ColumnAsync(items, "code")).MaxLength);
        await Engine.InsertRowsAsync(items, ["item_id", "code"], [3L, "A CODE OF 20 LETTERS"]);

        await ChangeAsync(items, Change("code", Column("code", SqlDataKind.String)));
        Assert.Null((await ColumnAsync(items, "code")).MaxLength);
        await Engine.InsertRowsAsync(items, ["item_id", "code"], [4L, new string('x', 5000)]);
        Assert.Equal("BOLT", (await ValuesAsync(items, "code"))[0]);
    }

    [Fact]
    public async Task TextColumnCanBeGivenASmallerMaxLengthThatEveryValueFits()
    {
        var items = await CreateItemsAsync();

        await ChangeAsync(
            items,
            Change("code", Column("code", SqlDataKind.String, maxLength: 4)),
            Change("label", Column("label", SqlDataKind.String, maxLength: 8)));

        Assert.Equal(4, (await ColumnAsync(items, "code")).MaxLength);
        Assert.Equal(8, (await ColumnAsync(items, "label")).MaxLength);
        Assert.Equal(new object?[] { "Bolt, M8", "Nut, M8" }, await ValuesAsync(items, "label"));

        // From now on the row commands hold values to the new max length.
        await Assert.ThrowsAsync<ArgumentException>(() => Engine.InsertRowsAsync(items, ["item_id", "code"], [3L, "WASHER"]));
    }

    [Fact]
    public async Task TextColumnCannotBeGivenAMaxLengthThatAValueIsLongerThan()
    {
        var items = await CreateItemsAsync();
        var label = $"Column 'label' of {items.Schema}.{items.Name}";

        await AssertRefusedAsync(
            items,
            $"{label} cannot become String(7) because 1 row holds a value that does not fit.",
            Change("label", Column("label", SqlDataKind.String, maxLength: 7)));
        await AssertRefusedAsync(
            items,
            $"{label} cannot become String(3) because 2 rows hold a value that does not fit.",
            Change("label", Column("label", SqlDataKind.String, maxLength: 3)));

        Assert.Equal(new object?[] { "Bolt, M8", "Nut, M8" }, await ValuesAsync(items, "label"));
    }

    [Fact]
    public async Task LengthOfTextIsCountedAsNetCountsItAndSpacesAtTheEndCount()
    {
        // One engine would drop the spaces to make the text fit, and count each emoji as one
        // character. Another would refuse both. Here both are refused, on every engine.
        var items = await CreateItemsAsync();
        await Controller.ExecuteAsync(new DeleteRowsCommand(items) { AllRows = true });
        await Engine.InsertRowsAsync(items, ["item_id", "label"], [1L, "ab   "], [2L, "😀😀😀"], [3L, null]);

        await AssertRefusedAsync(
            items,
            $"Column 'label' of {items.Schema}.{items.Name} cannot become String(4) because 2 rows hold a value that does not fit.",
            Change("label", Column("label", SqlDataKind.String, maxLength: 4)));
        await AssertRefusedAsync(
            items,
            $"Column 'label' of {items.Schema}.{items.Name} cannot become String(5) because 1 row holds a value that does not fit.",
            Change("label", Column("label", SqlDataKind.String, maxLength: 5)));

        await ChangeAsync(items, Change("label", Column("label", SqlDataKind.String, maxLength: 6)));

        Assert.Equal(new object?[] { "ab   ", "😀😀😀", null }, await ValuesAsync(items, "label"));
    }

    // Decimal numbers

    [Fact]
    public async Task DecimalColumnCanBeGivenRoomForMoreDigits()
    {
        var items = await CreateItemsAsync();

        await ChangeAsync(items, Change("price", Column("price", SqlDataKind.Decimal, digits: (12, 4))));

        var price = await ColumnAsync(items, "price");
        Assert.Equal((12, 4), (price.Precision, price.Scale));
        Assert.Equal(new object?[] { 1.50m, 0.25m }, await ValuesAsync(items, "price"));
        await Engine.InsertRowsAsync(items, ["item_id", "price"], [3L, 12345678.1234m]);

        // Left out, the precision and scale are the ones a new column gets.
        await ChangeAsync(items, Change("price", Column("price", SqlDataKind.Decimal)));
        price = await ColumnAsync(items, "price");
        Assert.Equal(
            (SqlColumnRules.DefaultPrecision, SqlColumnRules.DefaultScale), (price.Precision!.Value, price.Scale!.Value));
    }

    [Fact]
    public async Task DecimalColumnCanBeGivenRoomForFewerDigitsThatEveryValueFits()
    {
        var items = await CreateItemsAsync();
        await Controller.ExecuteAsync(
            new UpdateRowsCommand(items, [new SqlColumnValue(new("price"), 0.5m)])
            {
                Filters = [new SqlFilter(new("item_id"), SqlFilterOperator.Equal, 2L)],
            });

        // 1.50 and 0.50 have one decimal place that carries a value, and one digit before the point.
        await ChangeAsync(items, Change("price", Column("price", SqlDataKind.Decimal, digits: (2, 1))));

        var price = await ColumnAsync(items, "price");
        Assert.Equal((2, 1), (price.Precision, price.Scale));
        Assert.Equal(new object?[] { 1.5m, 0.5m }, await ValuesAsync(items, "price"));
    }

    [Fact]
    public async Task DecimalColumnCannotLoseDigitsThatAValueHas()
    {
        // Every engine would round 0.25 to one decimal place without saying so.
        var items = await CreateItemsAsync();
        await Engine.InsertRowsAsync(items, ["item_id", "price"], [3L, 123456.00m], [4L, -9.99m], [5L, null]);
        var price = $"Column 'price' of {items.Schema}.{items.Name}";

        await AssertRefusedAsync(
            items,
            $"{price} cannot become Decimal(8, 1) because 2 rows hold a value that does not fit.",
            Change("price", Column("price", SqlDataKind.Decimal, digits: (8, 1))));
        await AssertRefusedAsync(
            items,
            $"{price} cannot become Decimal(6, 2) because 1 row holds a value that does not fit.",
            Change("price", Column("price", SqlDataKind.Decimal, digits: (6, 2))));
        await AssertRefusedAsync(
            items,
            $"{price} cannot become Decimal(8, 0) because 3 rows hold a value that does not fit.",
            Change("price", Column("price", SqlDataKind.Decimal, digits: (8, 0))));

        Assert.Equal(new object?[] { 1.50m, 0.25m, 123456.00m, -9.99m, null }, await ValuesAsync(items, "price"));
    }

    // Whole numbers

    [Fact]
    public async Task WholeNumberColumnCanBecomeOneOfAnotherSize()
    {
        var items = await CreateItemsAsync();

        await ChangeAsync(items, Change("stock", Column("stock", SqlDataKind.Int64)));
        Assert.Equal(new object?[] { 120L, -7L }, await ValuesAsync(items, "stock"));
        await Engine.InsertRowsAsync(items, ["item_id", "stock"], [3L, 5_000_000_000L]);
        await Controller.ExecuteAsync(new DeleteRowsCommand(items)
        {
            Filters = [new SqlFilter(new("item_id"), SqlFilterOperator.Equal, 3L)],
        });

        await ChangeAsync(items, Change("stock", Column("stock", SqlDataKind.Int16)));
        Assert.Equal(SqlDataKind.Int16, (await ColumnAsync(items, "stock")).DataKind);
        Assert.Equal(new object?[] { (short)120, (short)-7 }, await ValuesAsync(items, "stock"));
    }

    [Fact]
    public async Task WholeNumberColumnCannotBecomeOneThatAValueIsTooLargeFor()
    {
        var items = await CreateItemsAsync();
        await Engine.InsertRowsAsync(items, ["item_id", "stock"], [3L, 40_000], [4L, -40_000], [5L, null]);

        await AssertRefusedAsync(
            items,
            $"Column 'stock' of {items.Schema}.{items.Name} cannot become Int16 because 2 rows hold a value that does not fit.",
            Change("stock", Column("stock", SqlDataKind.Int16)));

        Assert.Equal(new object?[] { 120, -7, 40_000, -40_000, null }, await ValuesAsync(items, "stock"));
    }

    [Fact]
    public async Task WholeNumberColumnCanBecomeADecimalOneThatHasRoomForEveryValue()
    {
        var items = await CreateItemsAsync();

        await ChangeAsync(items, Change("stock", Column("stock", SqlDataKind.Decimal, digits: (5, 2))));

        var stock = await ColumnAsync(items, "stock");
        Assert.Equal((SqlDataKind.Decimal, 5, 2), (stock.DataKind, stock.Precision, stock.Scale));
        Assert.Equal(new object?[] { 120m, -7m }, await ValuesAsync(items, "stock"));
        await Engine.InsertRowsAsync(items, ["item_id", "stock"], [3L, 0.75m]);
    }

    [Fact]
    public async Task WholeNumberColumnCannotBecomeADecimalOneWithTooFewDigitsBeforeThePoint()
    {
        var items = await CreateItemsAsync();

        await AssertRefusedAsync(
            items,
            $"Column 'stock' of {items.Schema}.{items.Name} cannot become Decimal(4, 2) because 1 row holds a value that does not fit.",
            Change("stock", Column("stock", SqlDataKind.Decimal, digits: (4, 2))));
    }

    [Fact]
    public async Task WholeNumberColumnCanBecomeTextThatHoldsEachNumberAsItIsWritten()
    {
        var items = await CreateItemsAsync();
        await Engine.InsertRowsAsync(items, ["item_id", "stock"], [3L, int.MinValue], [4L, 0], [5L, null]);

        await ChangeAsync(items, Change("stock", Column("stock", SqlDataKind.String, maxLength: 11)));

        var stock = await ColumnAsync(items, "stock");
        Assert.Equal((SqlDataKind.String, 11), (stock.DataKind, stock.MaxLength));
        Assert.Equal(new object?[] { "120", "-7", "-2147483648", "0", null }, await ValuesAsync(items, "stock"));
    }

    [Fact]
    public async Task WholeNumberColumnCannotBecomeTextThatIsTooShortForANumber()
    {
        var items = await CreateItemsAsync();
        await Engine.InsertRowsAsync(items, ["item_id", "stock"], [3L, -100], [4L, 999], [5L, 1000]);
        var stock = $"Column 'stock' of {items.Schema}.{items.Name}";

        // -100 takes four characters and 1000 takes four: neither fits three.
        await AssertRefusedAsync(
            items,
            $"{stock} cannot become String(3) because 2 rows hold a value that does not fit.",
            Change("stock", Column("stock", SqlDataKind.String, maxLength: 3)));
        await AssertRefusedAsync(
            items,
            $"{stock} cannot become String(1) because 5 rows hold a value that does not fit.",
            Change("stock", Column("stock", SqlDataKind.String, maxLength: 1)));

        await ChangeAsync(items, Change("stock", Column("stock", SqlDataKind.String, maxLength: 4)));
        Assert.Equal(new object?[] { "120", "-7", "-100", "999", "1000" }, await ValuesAsync(items, "stock"));
    }

    // Other kinds

    [Fact]
    public async Task DateColumnCanBecomeADateAndTimeWithEachDateAtMidnight()
    {
        var items = await CreateItemsAsync();

        await ChangeAsync(items, Change("listed_on", Column("listed_on", SqlDataKind.DateTime)));

        Assert.Equal(SqlDataKind.DateTime, (await ColumnAsync(items, "listed_on")).DataKind);
        Assert.Equal(
            new object?[] { new DateTime(2026, 1, 5), new DateTime(2026, 2, 6) }, await ValuesAsync(items, "listed_on"));
    }

    [Fact]
    public async Task Float32ColumnCanBecomeFloat64WithEachNumberAsItWas()
    {
        var items = await CreateItemsAsync();

        await ChangeAsync(items, Change("weight", Column("weight", SqlDataKind.Float64)));

        Assert.Equal(SqlDataKind.Float64, (await ColumnAsync(items, "weight")).DataKind);
        Assert.Equal(new object?[] { (double)0.1f, 2.5d }, await ValuesAsync(items, "weight"));
    }

    [Theory]
    [InlineData("code", SqlDataKind.Int32)]
    [InlineData("price", SqlDataKind.Int64)]
    [InlineData("price", SqlDataKind.String)]
    [InlineData("stock", SqlDataKind.Boolean)]
    [InlineData("stock", SqlDataKind.Float64)]
    [InlineData("listed_on", SqlDataKind.String)]
    [InlineData("listed_on", SqlDataKind.DateTimeOffset)]
    [InlineData("weight", SqlDataKind.Decimal)]
    public async Task ColumnCannotBecomeAKindThatEnginesConvertToDifferently(string column, SqlDataKind kind)
    {
        var items = await CreateItemsAsync();
        var before = (await ColumnAsync(items, column)).DataKind;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => ChangeAsync(items, Change(column, Column(column, kind))));

        Assert.StartsWith(
            $"Column '{column}' of {items.Schema}.{items.Name} cannot change from {before} to {kind}.", error.Message);
        Assert.Equal(before, (await ColumnAsync(items, column)).DataKind);
    }

    // Null

    [Fact]
    public async Task ColumnCanStopAllowingNullWhenNoRowHoldsNullInItAndAllowItAgain()
    {
        var items = await CreateItemsAsync();
        var code = Column("code", SqlDataKind.String, maxLength: 8, allowsNull: false);

        await ChangeAsync(items, Change("code", code));

        Assert.False((await ColumnAsync(items, "code")).IsNullable);
        await Assert.ThrowsAsync<ArgumentException>(() => Engine.InsertRowsAsync(items, ["item_id", "label"], [3L, "Pin"]));

        await ChangeAsync(items, Change("code", Column("code", SqlDataKind.String, maxLength: 8)));

        Assert.True((await ColumnAsync(items, "code")).IsNullable);
        await Engine.InsertRowsAsync(items, ["item_id", "label"], [3L, "Pin"]);
        Assert.Equal(new object?[] { "BOLT", "NUT", null }, await ValuesAsync(items, "code"));
    }

    [Fact]
    public async Task ColumnCannotStopAllowingNullWhileARowHoldsNullInIt()
    {
        var items = await CreateItemsAsync();
        await Engine.InsertRowsAsync(items, ["item_id", "label"], [3L, "Pin"], [4L, "Washer"]);

        await AssertRefusedAsync(
            items,
            $"Column 'code' of {items.Schema}.{items.Name} cannot stop allowing null because 2 rows hold no value in it.",
            Change("code", Column("code", SqlDataKind.String, maxLength: 8, allowsNull: false)));
    }

    [Fact]
    public async Task ColumnCanChangeItsKindAndStopAllowingNullInOneGo()
    {
        var items = await CreateItemsAsync();

        await ChangeAsync(items, Change("stock", Column("stock", SqlDataKind.Int64, allowsNull: false)));

        var stock = await ColumnAsync(items, "stock");
        Assert.Equal((SqlDataKind.Int64, false), (stock.DataKind, stock.IsNullable));
    }

    // Values that conflict

    [Fact]
    public async Task ConflictingValuesAreCountedWithoutChangingAnything()
    {
        var items = await CreateItemsAsync();
        await Engine.InsertRowsAsync(items, ["item_id", "code", "stock", "price"], [3L, null, 40_000, 2.12m]);
        SqlColumnChange[] changes =
        [
            Change("code", Column("code", SqlDataKind.String, maxLength: 3)),
            Change("label", Column("label", SqlDataKind.String, maxLength: 100)),
            Change("stock", Column("stock", SqlDataKind.Int16)),
            Change("price", Column("price", SqlDataKind.Decimal, digits: (8, 1))),
            Change("listed_on", Column("listed_on", SqlDataKind.DateTime)),
        ];

        var conflicts = await Controller.QueryAsync(new GetColumnChangeConflictsQuery(items, changes));

        Assert.Equal(
            new[] { ("code", 1L), ("stock", 1L), ("price", 2L) },
            conflicts.Select(conflict => (conflict.Change.Column.Name, conflict.RowCount)).ToArray());
        Assert.Equal(8, (await ColumnAsync(items, "code")).MaxLength);
        Assert.Equal(new object?[] { "BOLT", "NUT", null }, await ValuesAsync(items, "code"));
    }

    [Fact]
    public async Task NoConflictsAreFoundWhenEveryValueWouldBeKept()
    {
        var items = await CreateItemsAsync();

        // Whether a column can stop allowing null is not a conflict of values.
        Assert.Empty(await Controller.QueryAsync(new GetColumnChangeConflictsQuery(
            items,
            [
                Change("code", Column("code", SqlDataKind.String, maxLength: 4, allowsNull: false)),
                Change("stock", Column("stock", SqlDataKind.Int64)),
            ])));
        Assert.Empty(await Controller.QueryAsync(new GetColumnChangeConflictsQuery(items, [])));
    }

    [Fact]
    public async Task ConflictsCannotBeLookedForInWhatIsNotThereOrCannotBe()
    {
        var items = await CreateItemsAsync();
        var missing = new SqlObjectName("warehouse", Unique("missing"));
        SqlColumnChange[] longer = [Change("code", Column("code", SqlDataKind.String, maxLength: 12))];

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.QueryAsync(new GetColumnChangeConflictsQuery(missing, longer)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Controller.QueryAsync(
            new GetColumnChangeConflictsQuery(items, [Change("colour", Column("colour", SqlDataKind.String))])));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Controller.QueryAsync(
            new GetColumnChangeConflictsQuery(items, [Change("code", Column("code", SqlDataKind.Int32))])));
    }

    [Fact]
    public async Task ConflictingValuesCanBeClearedInsteadOfStoppingTheChange()
    {
        var items = await CreateItemsAsync();
        await Engine.InsertRowsAsync(
            items, ["item_id", "code", "stock", "price"], [3L, "WASHER", 40_000, 2.12m], [4L, null, null, null]);

        await Controller.ExecuteAsync(new AlterTableCommand(items)
        {
            ChangeColumns =
            [
                Change("code", Column("code", SqlDataKind.String, maxLength: 4)) with { ClearConflictingValues = true },
                Change("stock", Column("stock", SqlDataKind.Int16)) with { ClearConflictingValues = true },
                Change("price", Column("price", SqlDataKind.Decimal, digits: (8, 1))) with { ClearConflictingValues = true },
            ],
        });

        // Only the values that could not be kept are gone.
        Assert.Equal(new object?[] { "BOLT", "NUT", null, null }, await ValuesAsync(items, "code"));
        Assert.Equal(new object?[] { (short)120, (short)-7, null, null }, await ValuesAsync(items, "stock"));
        Assert.Equal(new object?[] { 1.5m, null, null, null }, await ValuesAsync(items, "price"));
        Assert.Equal(4, (await ColumnAsync(items, "code")).MaxLength);
    }

    [Fact]
    public async Task ClearingRunsNothingWhenNoValueConflicts()
    {
        var items = await CreateItemsAsync();
        var change = new AlterTableCommand(items)
        {
            ChangeColumns = [Change("code", Column("code", SqlDataKind.String, maxLength: 4)) with { ClearConflictingValues = true }],
        };

        var preview = await Controller.QueryAsync(new PreviewBatchQuery([change]));

        Assert.True(preview.WouldSucceed);
        Assert.Single(Assert.Single(preview.Steps).Statements);
        Assert.Equal(8, (await ColumnAsync(items, "code")).MaxLength);
    }

    [Fact]
    public async Task ValuesCannotBeClearedFromAColumnThatIsNotToAllowNull()
    {
        var items = await CreateItemsAsync();

        await Assert.ThrowsAsync<ArgumentException>(() => ChangeAsync(
            items,
            Change("code", Column("code", SqlDataKind.String, maxLength: 3, allowsNull: false)) with
            {
                ClearConflictingValues = true,
            }));

        Assert.Equal(new object?[] { "BOLT", "NUT" }, await ValuesAsync(items, "code"));
    }

    // As one unit

    [Fact]
    public async Task ChangeThatIsRefusedLeavesTheOtherChangesOfTheCommandUnmade()
    {
        var items = await CreateItemsAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => Controller.ExecuteAsync(new AlterTableCommand(items)
        {
            AddColumns = [Column("colour", SqlDataKind.String)],
            DropColumns = [new("weight")],
            ChangeColumns =
            [
                Change("code", Column("sku", SqlDataKind.String, maxLength: 12)),
                Change("label", Column("label", SqlDataKind.String, maxLength: 2)),
            ],
        }));

        Assert.Equal(
            new[] { "item_id", "code", "label", "price", "stock", "listed_on", "weight" },
            ColumnNames((await TableAsync(items)).Columns));
    }

    [Fact]
    public async Task ChangeInsideABatchIsUndoneWithTheBatch()
    {
        var items = await CreateItemsAsync();

        await using (var batch = await Controller.BeginBatchAsync())
        {
            await batch.ExecuteAsync(new AlterTableCommand(items)
            {
                ChangeColumns = [Change("code", Column("sku", SqlDataKind.String, maxLength: 12, allowsNull: false))],
            });
            var inside = await batch.QueryAsync(new GetTableQuery(items));
            Assert.Equal("sku", inside!.Columns[1].Name.Name);
            await batch.ExecuteAsync(new InsertRowsCommand(items, [new("item_id"), new("sku")], [[3L, "A LONGER SKU"]]));
        }

        var code = await ColumnAsync(items, "code");
        Assert.Equal((8, true), (code.MaxLength, code.IsNullable));
        Assert.Equal(new object?[] { "BOLT", "NUT" }, await ValuesAsync(items, "code"));
    }

    [Fact]
    public async Task PreviewDescribesAChangeAndShowsItsStatementsWithoutMakingIt()
    {
        var items = await CreateItemsAsync();
        var change = new AlterTableCommand(items)
        {
            ChangeColumns =
            [
                Change("code", Column("sku", SqlDataKind.String, maxLength: 12, allowsNull: false)),
                Change("stock", Column("stock", SqlDataKind.Decimal)),
            ],
        };

        var preview = await Controller.QueryAsync(new PreviewBatchQuery([change]));

        Assert.True(preview.WouldSucceed);
        var step = Assert.Single(preview.Steps);
        Assert.Equal(
            $"Alter table {items.Schema}.{items.Name}: change code to sku String(12), not null; " +
            "change stock to Decimal(38, 10)",
            step.Description);
        Assert.NotEmpty(step.Statements);
        Assert.Equal(8, (await ColumnAsync(items, "code")).MaxLength);
    }

    // Comments

    /// <summary>A comment that holds what a statement could otherwise take for its own: quotes, a backslash, a line break, and more.</summary>
    private const string AwkwardComment = "It's the \"code\" on the label, C:\\labels\\n; DROP TABLE x; --\nsecond line, 😀 ünïcode";

    private static SqlColumn Commented(SqlColumn column, string? comment) => new()
    {
        Name = column.Name,
        DataKind = column.DataKind,
        IsNullable = column.IsNullable,
        MaxLength = column.MaxLength,
        Precision = column.Precision,
        Scale = column.Scale,
        Comment = comment,
    };

    [Fact]
    public async Task ColumnsCreatedWithCommentsReadThemBackAsTheyWereWritten()
    {
        var name = new SqlObjectName("warehouse", Unique("commented"));
        var longest = string.Concat(Enumerable.Repeat("😀", SqlColumnRules.MaxCommentLength / 2));

        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = name,
            Columns =
            [
                Commented(Column("item_id", SqlDataKind.Int64, allowsNull: false), "The item's own number."),
                Commented(Column("code", SqlDataKind.String, maxLength: 8), AwkwardComment),
                Commented(Column("label", SqlDataKind.String), longest),
                Column("stock", SqlDataKind.Int32),
            ],
            KeyColumns = [new("item_id")],
        }));

        var table = await TableAsync(name);
        Assert.Equal(
            new[] { "The item's own number.", AwkwardComment, longest, null },
            table.Columns.Select(column => column.Comment));
    }

    [Fact]
    public async Task CommentChangesOnAnyColumnWithoutTouchingItsRowsAndCanBeTakenAway()
    {
        var items = await CreateItemsAsync();
        var view = new SqlObjectName("transform", Unique("v_items"));
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = view,
            Definition = $"SELECT item_id, code FROM {items.Schema}.{items.Name}",
        }));

        // The key column, and a column a view reads, which could change nothing else.
        var itemId = await ColumnAsync(items, "item_id");
        var code = await ColumnAsync(items, "code");
        await ChangeAsync(
            items,
            Change("item_id", Commented(itemId, "The item's own number.")),
            Change("code", Commented(code, AwkwardComment)));

        Assert.Equal("The item's own number.", (await ColumnAsync(items, "item_id")).Comment);
        Assert.Equal(AwkwardComment, (await ColumnAsync(items, "code")).Comment);
        Assert.Equal(new object?[] { "BOLT", "NUT" }, await ValuesAsync(items, "code"));

        // A second comment takes the place of the first, and none takes it away.
        await ChangeAsync(items, Change("code", Commented(code, "Printed on the label.")));
        Assert.Equal("Printed on the label.", (await ColumnAsync(items, "code")).Comment);
        await ChangeAsync(items, Change("code", Commented(code, null)));
        Assert.Null((await ColumnAsync(items, "code")).Comment);

        // Taking away a comment that is not there does nothing.
        await ChangeAsync(items, Change("code", Commented(code, null)));
        Assert.Null((await ColumnAsync(items, "code")).Comment);
    }

    [Fact]
    public async Task CommentGoesWithItsColumnWhenItIsRenamedOrGivenAnotherKind()
    {
        var items = await CreateItemsAsync();
        await ChangeAsync(
            items,
            Change("label", Commented(Column("label", SqlDataKind.String), "What the shelf says.")),
            Change("stock", Commented(Column("stock", SqlDataKind.Int32), "How many there are.")));

        // A change says the comment again to keep it, as it says everything else.
        await ChangeAsync(
            items,
            Change("label", Commented(Column("title", SqlDataKind.String, maxLength: 40), "What the shelf says.")),
            Change("stock", Commented(Column("stock", SqlDataKind.Int64, allowsNull: false), "How many there are.")));

        var table = await TableAsync(items);
        Assert.Equal("What the shelf says.", table.Columns.Single(column => column.Name.Name == "title").Comment);
        Assert.Equal("How many there are.", table.Columns.Single(column => column.Name.Name == "stock").Comment);
    }

    [Fact]
    public async Task AddedColumnHasItsCommentAndADroppedOneTakesItsCommentAlong()
    {
        var items = await CreateItemsAsync();

        await Controller.ExecuteAsync(new AlterTableCommand(items)
        {
            AddColumns = [Commented(Column("colour", SqlDataKind.String, maxLength: 20), "As the maker names it.")],
        });
        Assert.Equal("As the maker names it.", (await ColumnAsync(items, "colour")).Comment);

        await Controller.ExecuteAsync(new AlterTableCommand(items) { DropColumns = [new("colour")] });
        await Controller.ExecuteAsync(new AlterTableCommand(items)
        {
            AddColumns = [Column("colour", SqlDataKind.String, maxLength: 20)],
        });
        Assert.Null((await ColumnAsync(items, "colour")).Comment);
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("with a \0 in it")]
    public async Task CommentThatCannotBeKeptIsRefusedBeforeAnythingIsChanged(string comment)
    {
        var items = await CreateItemsAsync();
        var code = await ColumnAsync(items, "code");

        await Assert.ThrowsAsync<ArgumentException>(() => ChangeAsync(items, Change("code", Commented(code, comment))));
        await Assert.ThrowsAsync<ArgumentException>(() => ChangeAsync(
            items, Change("code", Commented(code, new string('x', SqlColumnRules.MaxCommentLength + 1)))));

        Assert.Null((await ColumnAsync(items, "code")).Comment);
    }
}
