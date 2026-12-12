using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Giving a reference foreign keys to other references and taking them away: the names they
/// are given, what they can refer to and with which columns, what they keep out of the rows
/// on both sides, and what they keep the references and their columns from.
/// </summary>
public abstract class ReferenceForeignKeyContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private ReferenceDataController References => new(Controller);

    private static SqlColumn Text(string name, int? maxLength, bool isNullable = true) =>
        new() { Name = new(name), DataKind = SqlDataKind.String, MaxLength = maxLength, IsNullable = isNullable };

    /// <summary>A reference of regions keyed on a text <c>code</c> of at most 10 characters.</summary>
    private async Task<ReferenceData> CreateRegionsAsync()
    {
        var regions = new ReferenceData
        {
            Id = Unique("reg"),
            Columns = [Text("code", 10, isNullable: false), Text("label", 60)],
            KeyColumns = [new("code")],
        };
        await References.CreateAsync(regions);
        return regions;
    }

    /// <summary>
    /// A reference of price bands keyed on two columns: the <c>region</c> they hold in, and a
    /// <c>tier</c> that is a whole number.
    /// </summary>
    private async Task<ReferenceData> CreateBandsAsync()
    {
        var bands = new ReferenceData
        {
            Id = Unique("band"),
            Columns =
            [
                Text("region", 10, isNullable: false),
                new SqlColumn { Name = new("tier"), DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = new("discount"), DataKind = SqlDataKind.Decimal, Precision = 5, Scale = 2 },
            ],
            KeyColumns = [new("region"), new("tier")],
        };
        await References.CreateAsync(bands);
        return bands;
    }

    /// <summary>
    /// A reference of products keyed on a text <c>code</c>, with columns that can refer to a
    /// region or to a price band, and columns that cannot.
    /// </summary>
    private async Task<ReferenceData> CreateProductsAsync()
    {
        var products = new ReferenceData
        {
            Id = Unique("prod"),
            Columns =
            [
                Text("code", 20, isNullable: false),
                Text("region", 10),
                Text("made_in", 10),
                Text("ships_from", 10),
                new SqlColumn { Name = new("tier"), DataKind = SqlDataKind.Int32 },
                Text("label", 60),
                Text("notes", null),
                new SqlColumn { Name = new("rank"), DataKind = SqlDataKind.Int64 },
                new SqlColumn { Name = new("details"), DataKind = SqlDataKind.JSON },
            ],
            KeyColumns = [new("code")],
        };
        await References.CreateAsync(products);
        return products;
    }

    private static SqlColumnName[] Columns(params string[] names) => names.Select(name => new SqlColumnName(name)).ToArray();

    private async Task<IReadOnlyList<SqlForeignKey>> ForeignKeysAsync(ReferenceData reference) =>
        (await References.GetAsync(reference.Id))!.ForeignKeys;

    /// <summary>A foreign key on one line: its name, its columns, and what they refer to.</summary>
    private static string Describe(SqlForeignKey foreignKey) =>
        $"{foreignKey.Name}: {string.Join(", ", foreignKey.Columns.Select(column => column.Name))} -> " +
        $"{foreignKey.ReferencedTable.Schema}.{foreignKey.ReferencedTable.Name} " +
        $"({string.Join(", ", foreignKey.ReferencedColumns.Select(column => column.Name))})";

    private Task InsertAsync(ReferenceData reference, string[] columns, params object?[][] rows) =>
        Controller.ExecuteAsync(new InsertRowsCommand(reference.Table, Columns(columns), rows));

    /// <summary>The named columns of every row of a reference, in the order of the first of them.</summary>
    private async Task<object?[][]> RowsOfAsync(ReferenceData reference, params string[] columns) =>
        (await RowsAsync(reference.Table, columns)).OrderBy(row => (string?)row[0], StringComparer.Ordinal).ToArray();

    private async Task<SqlColumn> ColumnAsync(ReferenceData reference, string name) =>
        (await References.GetAsync(reference.Id))!.Columns.Single(column => column.Name.Name == name);

    // Adding and reading

    [Fact]
    public async Task AForeignKeyIsNamedByTheReferenceAndReadBackReferringToTheKeyOfTheOther()
    {
        var regions = await CreateRegionsAsync();
        var products = await CreateProductsAsync();
        Assert.Empty(await ForeignKeysAsync(products));

        await References.AddForeignKeyAsync(products.Id, Columns("region"), regions.Id);
        await References.AddForeignKeyAsync(products.Id, Columns("made_in"), regions.Id, Columns("code"));

        // The names are made from the ID and a number, and say nothing of the foreign key.
        Assert.Equal(
            [
                $"{products.Id}__fk_1: region -> reference.{regions.Id} (code)",
                $"{products.Id}__fk_2: made_in -> reference.{regions.Id} (code)",
            ],
            (await ForeignKeysAsync(products)).Select(Describe));
        Assert.All(await ForeignKeysAsync(products), foreignKey => Assert.Equal(SqlForeignKeyAction.NoAction, foreignKey.OnDelete));

        // Nothing else changed on either side, and neither audit table refers to anything.
        var read = (await References.GetAsync(products.Id))!;
        Assert.Equal(ColumnNames(products.Columns), ColumnNames(read.Columns));
        Assert.Equal(products.Columns.Select(column => column.MaxLength), read.Columns.Select(column => column.MaxLength));
        Assert.Equal(products.KeyColumns, read.KeyColumns);
        Assert.Empty(read.Indexes);
        Assert.Empty(await ForeignKeysAsync(regions));
        Assert.Empty((await Controller.QueryAsync(new GetTableQuery(products.AuditTable)))!.ForeignKeys);
        Assert.Empty(await Controller.QueryAsync(new GetReferencingForeignKeysQuery(regions.AuditTable)));
    }

    [Fact]
    public async Task TheNextForeignKeyTakesTheNumberAfterTheHighestInUse()
    {
        var regions = await CreateRegionsAsync();
        var products = await CreateProductsAsync();
        await References.AddForeignKeyAsync(products.Id, Columns("region"), regions.Id);
        await References.AddForeignKeyAsync(products.Id, Columns("made_in"), regions.Id);
        await References.AddForeignKeyAsync(products.Id, Columns("ships_from"), regions.Id);

        // A number that was given up in the middle is not taken again while a higher one is in use.
        await References.DropForeignKeyAsync(products.Id, $"{products.Id}__fk_2");
        await References.AddForeignKeyAsync(products.Id, Columns("made_in"), regions.Id);
        Assert.Equal(
            [$"{products.Id}__fk_1", $"{products.Id}__fk_3", $"{products.Id}__fk_4"],
            (await ForeignKeysAsync(products)).Select(foreignKey => foreignKey.Name));

        // Once the highest are gone, their numbers are free again.
        await References.DropForeignKeyAsync(products.Id, $"{products.Id}__fk_3");
        await References.DropForeignKeyAsync(products.Id, $"{products.Id}__fk_4");
        await References.AddForeignKeyAsync(products.Id, Columns("ships_from"), regions.Id);
        Assert.Equal(
            [
                $"{products.Id}__fk_1: region -> reference.{regions.Id} (code)",
                $"{products.Id}__fk_2: ships_from -> reference.{regions.Id} (code)",
            ],
            (await ForeignKeysAsync(products)).Select(Describe));
    }

    [Fact]
    public async Task AForeignKeyToAKeyOfSeveralColumnsUsesOneColumnForEachAndIsKeptInTheOrderOfThatKey()
    {
        var bands = await CreateBandsAsync();
        var products = await CreateProductsAsync();

        // Said the other way round, with which column refers to which: it is the same foreign key.
        await References.AddForeignKeyAsync(products.Id, Columns("tier", "ships_from"), bands.Id, Columns("tier", "region"));
        Assert.Equal(
            [$"{products.Id}__fk_1: ships_from, tier -> reference.{bands.Id} (region, tier)"],
            (await ForeignKeysAsync(products)).Select(Describe));

        // Without saying which refers to which, the columns go with the key in its own order.
        var again = await Assert.ThrowsAsync<InvalidOperationException>(
            () => References.AddForeignKeyAsync(products.Id, Columns("ships_from", "tier"), bands.Id));
        Assert.Equal(
            $"Reference '{products.Id}' already has a foreign key from ships_from, tier to reference '{bands.Id}'.",
            again.Message);
        await References.AddForeignKeyAsync(products.Id, Columns("made_in", "tier"), bands.Id);
        Assert.Equal(
            [
                $"{products.Id}__fk_1: ships_from, tier -> reference.{bands.Id} (region, tier)",
                $"{products.Id}__fk_2: made_in, tier -> reference.{bands.Id} (region, tier)",
            ],
            (await ForeignKeysAsync(products)).Select(Describe));

        // Both columns count together: a row matches a band by region and tier, or holds no value in one of them.
        await InsertAsync(bands, ["region", "tier"], ["north", 1], ["south", 2]);
        await InsertAsync(products, ["code", "ships_from", "tier"], ["A1", "north", 1], ["A2", "north", null], ["A3", null, 7]);
        var refused = await AssertBreaksAsync(
            SqlConstraintKind.MissingReferencedRow,
            () => InsertAsync(products, ["code", "ships_from", "tier"], ["A4", "north", 2]));
        Assert.Equal(
            $"Cannot add rows to reference.{products.Id} because a row would refer, through ships_from, tier, to a " +
            $"row of reference.{bands.Id} that does not exist.",
            refused.Message);
    }

    [Fact]
    public async Task AReferenceIsCreatedWithoutForeignKeysAndLeavesNoneBehindWhenItIsDropped()
    {
        var regions = await CreateRegionsAsync();
        var withForeignKeys = new ReferenceData
        {
            Id = Unique("ref"),
            Columns = [Text("code", 20, isNullable: false), Text("region", 10)],
            KeyColumns = [new("code")],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_region",
                    Columns = [new("region")],
                    ReferencedTable = regions.Table,
                    ReferencedColumns = [new("code")],
                },
            ],
        };

        var refusal = await Assert.ThrowsAsync<ArgumentException>(() => References.CreateAsync(withForeignKeys));

        Assert.Equal(
            $"Reference '{withForeignKeys.Id}' is created without foreign keys. They are added to it once it exists.",
            refusal.Message);
        Assert.Null(await References.GetAsync(withForeignKeys.Id));

        // A reference that is dropped takes its foreign keys with it: the other one is free
        // to go, and a reference of the same ID starts at the first number.
        var products = await CreateProductsAsync();
        await References.AddForeignKeyAsync(products.Id, Columns("region"), regions.Id);
        await References.DropAsync(products.Id);
        Assert.Empty(await Controller.QueryAsync(new GetReferencingForeignKeysQuery(regions.Table)));
        await References.CreateAsync(products);
        Assert.Empty(await ForeignKeysAsync(products));
        await References.AddForeignKeyAsync(products.Id, Columns("made_in"), regions.Id);
        Assert.Equal(
            [$"{products.Id}__fk_1: made_in -> reference.{regions.Id} (code)"],
            (await ForeignKeysAsync(products)).Select(Describe));
    }

    // What a foreign key can refer to, and with what

    [Theory]
    [InlineData("rank", "it holds Int64 values and 'code' holds String values. Both must hold the same kind of value.")]
    [InlineData("details", "it holds JSON values and 'code' holds String values. Both must hold the same kind of value.")]
    [InlineData("notes", "it holds text of any length and 'code' holds at most 10 characters. Give the column a max length of 10 first.")]
    [InlineData("label", "it holds at most 60 characters and 'code' holds at most 10. Both must hold text of the same length.")]
    public async Task AColumnRefersOnlyToAKeyColumnOfItsOwnKindAndSizeAndIsNotMadeToFit(string column, string reason)
    {
        var regions = await CreateRegionsAsync();
        var products = await CreateProductsAsync();

        var refusal = await Assert.ThrowsAsync<ArgumentException>(
            () => References.AddForeignKeyAsync(products.Id, Columns(column), regions.Id));

        Assert.Equal(
            $"Column '{column}' of reference '{products.Id}' cannot refer to 'code' of reference '{regions.Id}': {reason}",
            refusal.Message);
        Assert.Empty(await ForeignKeysAsync(products));

        // The column is as it was: no engine gave it the size of the key to make the foreign key possible.
        var before = products.Columns.Single(each => each.Name.Name == column);
        var after = await ColumnAsync(products, column);
        Assert.Equal(before.DataKind, after.DataKind);
        Assert.Equal(before.MaxLength, after.MaxLength);
    }

    [Fact]
    public async Task ADecimalColumnRefersOnlyToAKeyColumnOfTheSamePrecisionAndScale()
    {
        SqlColumn Amount(string name, int precision, int scale, bool isNullable = true) => new()
        {
            Name = new(name), DataKind = SqlDataKind.Decimal, Precision = precision, Scale = scale, IsNullable = isNullable,
        };
        var rates = new ReferenceData { Id = Unique("rate"), Columns = [Amount("rate", 6, 3, isNullable: false)], KeyColumns = [new("rate")] };
        var loans = new ReferenceData
        {
            Id = Unique("loan"),
            Columns = [Text("code", 20, isNullable: false), Amount("rate", 6, 3), Amount("wide_rate", 8, 3)],
            KeyColumns = [new("code")],
        };
        await References.CreateAsync(rates);
        await References.CreateAsync(loans);

        var refusal = await Assert.ThrowsAsync<ArgumentException>(
            () => References.AddForeignKeyAsync(loans.Id, Columns("wide_rate"), rates.Id));
        await References.AddForeignKeyAsync(loans.Id, Columns("rate"), rates.Id);

        Assert.Equal(
            $"Column 'wide_rate' of reference '{loans.Id}' cannot refer to 'rate' of reference '{rates.Id}': it holds " +
            "numbers with 8 digits, 3 of them after the decimal point, and 'rate' holds numbers with 6 digits, 3 of " +
            "them after the decimal point. Both must have the same precision and scale.",
            refusal.Message);
        Assert.Equal(
            [$"{loans.Id}__fk_1: rate -> reference.{rates.Id} (rate)"], (await ForeignKeysAsync(loans)).Select(Describe));
    }

    [Fact]
    public async Task ATextColumnRefersToAKeyOnceItHasTheMaxLengthOfThatKey()
    {
        var regions = await CreateRegionsAsync();
        var products = await CreateProductsAsync();

        await References.AlterAsync(products.Id, [], [], [new SqlColumnChange(new("notes"), Text("notes", 10))]);
        await References.AddForeignKeyAsync(products.Id, Columns("notes"), regions.Id);

        Assert.Equal(
            [$"{products.Id}__fk_1: notes -> reference.{regions.Id} (code)"],
            (await ForeignKeysAsync(products)).Select(Describe));
        Assert.Equal(10, (await ColumnAsync(products, "notes")).MaxLength);
    }

    [Fact]
    public async Task AForeignKeyRefersToTheWholeKeyOfAnotherReferenceThatExists()
    {
        var regions = await CreateRegionsAsync();
        var bands = await CreateBandsAsync();
        var products = await CreateProductsAsync();
        var missing = Unique("ref");

        var itself = await Assert.ThrowsAsync<ArgumentException>(
            () => References.AddForeignKeyAsync(products.Id, Columns("label"), products.Id));
        var nothing = await Assert.ThrowsAsync<ArgumentException>(
            () => References.AddForeignKeyAsync(products.Id, Columns("region"), ""));
        var none = await Assert.ThrowsAsync<ArgumentException>(
            () => References.AddForeignKeyAsync(products.Id, [], regions.Id));
        var tooFew = await Assert.ThrowsAsync<ArgumentException>(
            () => References.AddForeignKeyAsync(products.Id, Columns("region"), bands.Id));
        var tooMany = await Assert.ThrowsAsync<ArgumentException>(
            () => References.AddForeignKeyAsync(products.Id, Columns("region", "made_in"), regions.Id));
        var notTheKey = await Assert.ThrowsAsync<ArgumentException>(
            () => References.AddForeignKeyAsync(products.Id, Columns("label"), regions.Id, Columns("label")));
        var partOfTheKeyTwice = await Assert.ThrowsAsync<ArgumentException>(
            () => References.AddForeignKeyAsync(products.Id, Columns("region", "made_in"), bands.Id, Columns("region", "region")));
        var unknown = await Assert.ThrowsAsync<ArgumentException>(
            () => References.AddForeignKeyAsync(products.Id, Columns("colour"), regions.Id));
        var twice = await Assert.ThrowsAsync<ArgumentException>(
            () => References.AddForeignKeyAsync(products.Id, Columns("tier", "tier"), bands.Id, Columns("tier", "region")));
        var noSuchReference = await Assert.ThrowsAsync<InvalidOperationException>(
            () => References.AddForeignKeyAsync(missing, Columns("region"), regions.Id));
        var noSuchTarget = await Assert.ThrowsAsync<InvalidOperationException>(
            () => References.AddForeignKeyAsync(products.Id, Columns("region"), missing));

        Assert.Equal(
            $"Reference '{products.Id}' cannot refer to itself. A foreign key refers to the key of another reference.",
            itself.Message);
        Assert.Equal($"A foreign key of reference '{products.Id}' needs a reference to refer to.", nothing.Message);
        Assert.Equal(
            $"A foreign key to reference '{regions.Id}' needs one column for each column of its key (code), not 0 columns.",
            none.Message);
        Assert.Equal(
            $"A foreign key to reference '{bands.Id}' needs one column for each column of its key (region, tier), not 1 column.",
            tooFew.Message);
        Assert.Equal(
            $"A foreign key to reference '{regions.Id}' needs one column for each column of its key (code), not 2 columns.",
            tooMany.Message);
        Assert.Equal(
            $"A foreign key to reference '{regions.Id}' refers to its key, which is code, and not to label.",
            notTheKey.Message);
        Assert.Equal(
            $"A foreign key to reference '{bands.Id}' refers to its key, which is region, tier, and not to region, region.",
            partOfTheKeyTwice.Message);
        Assert.Equal(
            $"Reference '{products.Id}' has no column named 'colour' to refer to reference '{regions.Id}' with.",
            unknown.Message);
        Assert.Equal($"A foreign key of reference '{products.Id}' cannot use column 'tier' more than once.", twice.Message);
        Assert.Equal($"Reference '{missing}' does not exist.", noSuchReference.Message);
        Assert.Equal(
            $"Reference '{missing}', which reference '{products.Id}' is to refer to, does not exist.", noSuchTarget.Message);
        Assert.Empty(await ForeignKeysAsync(products));
    }

    [Fact]
    public async Task ASecondForeignKeyBetweenTheSameColumnsIsRefusedAndOneFromOtherColumnsIsNot()
    {
        var regions = await CreateRegionsAsync();
        var products = await CreateProductsAsync();
        await References.AddForeignKeyAsync(products.Id, Columns("region"), regions.Id);

        var same = await Assert.ThrowsAsync<InvalidOperationException>(
            () => References.AddForeignKeyAsync(products.Id, Columns("region"), regions.Id));
        await References.AddForeignKeyAsync(products.Id, Columns("made_in"), regions.Id);

        Assert.Equal(
            $"Reference '{products.Id}' already has a foreign key from region to reference '{regions.Id}'.", same.Message);
        Assert.Equal(2, (await ForeignKeysAsync(products)).Count);
    }

    // What a foreign key keeps out of the rows

    [Fact]
    public async Task AForeignKeyIsRefusedOverRowsThatReferToNothingAndTheRefusalSaysBetweenWhichColumns()
    {
        var regions = await CreateRegionsAsync();
        var products = await CreateProductsAsync();
        await InsertAsync(regions, ["code"], ["north"], ["south"]);
        await InsertAsync(products, ["code", "region"], ["A1", "north"], ["A2", "east"], ["A3", null]);

        var refusal = await Assert.ThrowsAsync<SqlBatchException>(
            () => References.AddForeignKeyAsync(products.Id, Columns("region"), regions.Id));

        // In the same words on every engine, and without a name that nobody has seen.
        Assert.Equal(
            $"Cannot create a foreign key from region of table reference.{products.Id} to code of table " +
            $"reference.{regions.Id} because rows of reference.{products.Id} refer to rows of reference.{regions.Id} " +
            "that do not exist.",
            refusal.Failure.Reason);
        Assert.Empty(await ForeignKeysAsync(products));

        // Once every row refers to a region that is there, or to none, the foreign key is made.
        await InsertAsync(regions, ["code"], ["east"]);
        await References.AddForeignKeyAsync(products.Id, Columns("region"), regions.Id);
        Assert.Single(await ForeignKeysAsync(products));
    }

    [Fact]
    public async Task ARowRefersToARowThatIsThereOrToNoneAndARowThatIsReferredToStays()
    {
        var regions = await CreateRegionsAsync();
        var products = await CreateProductsAsync();
        await References.AddForeignKeyAsync(products.Id, Columns("region"), regions.Id);
        await InsertAsync(regions, ["code"], ["north"], ["south"]);
        await InsertAsync(products, ["code", "region"], ["A1", "north"], ["A2", null]);

        var added = await AssertBreaksAsync(
            SqlConstraintKind.MissingReferencedRow, () => InsertAsync(products, ["code", "region"], ["A3", "east"]));
        var changed = await AssertBreaksAsync(
            SqlConstraintKind.MissingReferencedRow,
            () => Controller.ExecuteAsync(new UpdateRowsCommand(products.Table, [new SqlColumnValue(new("region"), "east")])
            {
                Filters = [new SqlFilter(new("code"), SqlFilterOperator.Equal, "A2")],
            }));
        var removed = await AssertBreaksAsync(
            SqlConstraintKind.StillReferenced,
            () => Controller.ExecuteAsync(new DeleteRowsByKeyCommand(regions.Table, [["north"]])));
        var rekeyed = await AssertBreaksAsync(
            SqlConstraintKind.StillReferenced,
            () => Controller.ExecuteAsync(new UpdateRowsCommand(regions.Table, [new SqlColumnValue(new("code"), "upland")])
            {
                Filters = [new SqlFilter(new("code"), SqlFilterOperator.Equal, "north")],
            }));

        // Each refusal says through which columns, and none names the foreign key.
        Assert.Equal(
            $"Cannot add rows to reference.{products.Id} because a row would refer, through region, to a row of " +
            $"reference.{regions.Id} that does not exist.",
            added.Message);
        Assert.Equal(
            $"Cannot change rows of reference.{products.Id} because a row would refer, through region, to a row of " +
            $"reference.{regions.Id} that does not exist.",
            changed.Message);
        Assert.Equal(
            $"Cannot remove rows of reference.{regions.Id} because rows of reference.{products.Id} refer to them " +
            "through region.",
            removed.Message);
        Assert.Equal(
            $"Cannot change rows of reference.{regions.Id} because rows of reference.{products.Id} refer to them " +
            "through region.",
            rekeyed.Message);
        Assert.Equal($"{products.Id}__fk_1", added.ConstraintName);
        Assert.Equal(new object?[][] { ["A1", "north"], ["A2", null] }, await RowsOfAsync(products, "code", "region"));

        // A region that nothing refers to can go, and what was refused was recorded nowhere.
        await Controller.ExecuteAsync(new DeleteRowsByKeyCommand(regions.Table, [["south"]]));
        Assert.Equal(new object?[][] { ["north"] }, await RowsOfAsync(regions, "code"));
        Assert.Equal(2, (await References.GetChangesAsync(products.Id)).TotalRowCount);
        Assert.Equal(3, (await References.GetChangesAsync(regions.Id)).TotalRowCount);
    }

    // Dropping

    [Fact]
    public async Task AForeignKeyIsDroppedByItsNameAndThenKeepsNothingOut()
    {
        var regions = await CreateRegionsAsync();
        var products = await CreateProductsAsync();
        await References.AddForeignKeyAsync(products.Id, Columns("region"), regions.Id);
        await InsertAsync(regions, ["code"], ["north"]);
        await InsertAsync(products, ["code", "region"], ["A1", "north"]);

        var unknown = await Assert.ThrowsAsync<InvalidOperationException>(
            () => References.DropForeignKeyAsync(products.Id, "fk_region"));
        var ofAnother = await Assert.ThrowsAsync<InvalidOperationException>(
            () => References.DropForeignKeyAsync(regions.Id, $"{products.Id}__fk_1"));
        await References.DropForeignKeyAsync(products.Id, $"{products.Id}__fk_1");

        Assert.Equal($"Reference '{products.Id}' has no foreign key named 'fk_region'.", unknown.Message);
        Assert.Equal($"Reference '{regions.Id}' has no foreign key named '{products.Id}__fk_1'.", ofAnother.Message);
        Assert.Empty(await ForeignKeysAsync(products));

        // The rows and the columns stayed, and a row can refer to a region that is not there.
        await InsertAsync(products, ["code", "region"], ["A2", "east"]);
        await Controller.ExecuteAsync(new DeleteRowsByKeyCommand(regions.Table, [["north"]]));
        Assert.Equal(new object?[][] { ["A1", "north"], ["A2", "east"] }, await RowsOfAsync(products, "code", "region"));
    }

    [Fact]
    public async Task AReferenceThatAnotherRefersToIsNotDroppedUntilTheForeignKeyIs()
    {
        var regions = await CreateRegionsAsync();
        var products = await CreateProductsAsync();
        var bands = await CreateBandsAsync();
        await References.AddForeignKeyAsync(products.Id, Columns("region"), regions.Id);

        var one = await Assert.ThrowsAsync<InvalidOperationException>(() => References.DropAsync(regions.Id));
        Assert.Equal(
            $"Reference '{regions.Id}' cannot be dropped because reference '{products.Id}' (through region) refers " +
            "to it. Drop that foreign key first.",
            one.Message);

        // A table that is not a reference's is named as a table.
        var cities = new SqlObjectName("warehouse", Unique("cities"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = cities,
            Columns = [Text("city", 40, isNullable: false), Text("in_region", 10)],
            KeyColumns = [new("city")],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = Unique("fk"),
                    Columns = [new("in_region")],
                    ReferencedTable = regions.Table,
                    ReferencedColumns = [new("code")],
                },
            ],
        }));
        var two = await Assert.ThrowsAsync<InvalidOperationException>(() => References.DropAsync(regions.Id));
        Assert.Equal(
            $"Reference '{regions.Id}' cannot be dropped because reference '{products.Id}' (through region) and " +
            $"table {cities.Schema}.{cities.Name} (through in_region) refer to it. Drop those foreign keys first.",
            two.Message);
        Assert.NotNull(await References.GetAsync(regions.Id));

        // What only refers to others is free to go, and so is what nothing refers to any more.
        await References.AddForeignKeyAsync(products.Id, Columns("ships_from", "tier"), bands.Id);
        await Controller.ExecuteAsync(new DropObjectCommand(cities, SqlObjectKind.Table));
        await References.DropForeignKeyAsync(products.Id, $"{products.Id}__fk_1");
        await References.DropAsync(regions.Id);
        await References.DropAsync(products.Id);
        await References.DropAsync(bands.Id);
        Assert.Null(await References.GetAsync(regions.Id));
        Assert.Null(await References.GetAsync(bands.Id));
    }

    // What a foreign key keeps the columns from

    [Fact]
    public async Task TheColumnsOfAForeignKeyAreRenamedButNotDroppedOrGivenAnotherSizeOnEitherSide()
    {
        var regions = await CreateRegionsAsync();
        var products = await CreateProductsAsync();
        await References.AddForeignKeyAsync(products.Id, Columns("region"), regions.Id);

        var dropped = await Assert.ThrowsAsync<SqlBatchException>(
            () => References.AlterAsync(products.Id, [], Columns("region"), []));
        var resized = await Assert.ThrowsAsync<SqlBatchException>(
            () => References.AlterAsync(products.Id, [], [], [new SqlColumnChange(new("region"), Text("region", 20))]));
        var keyResized = await Assert.ThrowsAsync<SqlBatchException>(
            () => References.AlterAsync(
                regions.Id, [], [], [new SqlColumnChange(new("code"), Text("code", 20, isNullable: false))]));

        Assert.Equal(
            $"Cannot drop columns of reference.{products.Id} that an index or foreign key uses: region.",
            dropped.Failure.Reason);
        Assert.Equal(
            $"Column 'region' of reference.{products.Id} cannot change its kind or size because it is part of a " +
            $"foreign key that refers to reference.{regions.Id}.",
            resized.Failure.Reason);
        Assert.Equal(
            $"Column 'code' of reference.{regions.Id} cannot change its kind or size because a foreign key of " +
            $"reference.{products.Id} refers to it.",
            keyResized.Failure.Reason);

        // A new name on either side is followed by the foreign key, and by the audit triggers.
        await References.AlterAsync(products.Id, [], [], [new SqlColumnChange(new("region"), Text("sold_in", 10))]);
        await References.AlterAsync(regions.Id, [], [], [new SqlColumnChange(new("code"), Text("region_code", 10, isNullable: false))]);
        Assert.Equal(
            [$"{products.Id}__fk_1: sold_in -> reference.{regions.Id} (region_code)"],
            (await ForeignKeysAsync(products)).Select(Describe));
        await Controller.ExecuteAsync(new InsertRowsCommand(regions.Table, Columns("region_code"), [["north"]]));
        await Controller.ExecuteAsync(new InsertRowsCommand(products.Table, Columns("code", "sold_in"), [["A1", "north"]]));
        await AssertBreaksAsync(
            SqlConstraintKind.MissingReferencedRow,
            () => Controller.ExecuteAsync(new InsertRowsCommand(products.Table, Columns("code", "sold_in"), [["A2", "east"]])));

        // Once the foreign key is gone the column can go too.
        await References.DropForeignKeyAsync(products.Id, $"{products.Id}__fk_1");
        await References.AlterAsync(products.Id, [], Columns("sold_in"), []);
        Assert.DoesNotContain("sold_in", ColumnNames((await References.GetAsync(products.Id))!.Columns));
    }

    // Previews, and foreign keys made by other means

    [Fact]
    public async Task AddingAndDroppingArePlannedAsOneStepAndItsRecordThatTellTheForeignKeyByItsColumns()
    {
        var regions = await CreateRegionsAsync();
        var products = await CreateProductsAsync();
        await References.AddForeignKeyAsync(products.Id, Columns("region"), regions.Id);

        var adding = await Controller.QueryAsync(new PreviewBatchQuery(
            (await References.PlanAddForeignKeyAsync(products.Id, Columns("made_in"), regions.Id)).Commands));
        var dropping = await Controller.QueryAsync(new PreviewBatchQuery(
            (await References.PlanDropForeignKeyAsync(products.Id, $"{products.Id}__fk_1")).Commands));

        Assert.True(adding.WouldSucceed, adding.Failure?.Reason);
        // Each is recorded in the history of the reference's definition, with the columns it then has.
        Assert.Equal(
            [
                $"Create a foreign key from made_in of table reference.{products.Id} to code of table reference.{regions.Id}",
                "Insert 1 row into table reference_registry.reference_change",
                $"Insert {products.Columns.Count} rows into table reference_registry.reference_change_column",
            ],
            adding.Steps.Select(step => step.Description));
        Assert.Contains(adding.Steps[0].Statements, statement => statement.Contains($"{products.Id}__fk_2"));
        Assert.Single(adding.Steps.SelectMany(step => step.Statements), statement => statement.Contains($"{products.Id}__fk_2"));
        Assert.True(dropping.WouldSucceed, dropping.Failure?.Reason);
        Assert.Equal(
            [
                $"Drop a foreign key from table reference.{products.Id} if it exists",
                "Insert 1 row into table reference_registry.reference_change",
                $"Insert {products.Columns.Count} rows into table reference_registry.reference_change_column",
            ],
            dropping.Steps.Select(step => step.Description));

        // Nothing was changed by looking.
        Assert.Equal(
            [$"{products.Id}__fk_1: region -> reference.{regions.Id} (code)"],
            (await ForeignKeysAsync(products)).Select(Describe));
    }

    [Fact]
    public async Task AForeignKeyMadeByOtherMeansIsReadAfterTheNumberedOnesAndCanBeDropped()
    {
        var regions = await CreateRegionsAsync();
        var products = await CreateProductsAsync();
        var custom = Unique("a_fk");
        await Controller.ExecuteAsync(new CreateForeignKeyCommand(products.Table, new SqlForeignKey
        {
            Name = custom,
            Columns = [new("made_in")],
            ReferencedTable = regions.Table,
            ReferencedColumns = [new("code")],
        }));
        await References.AddForeignKeyAsync(products.Id, Columns("region"), regions.Id);

        Assert.Equal(
            [$"{products.Id}__fk_1", custom], (await ForeignKeysAsync(products)).Select(foreignKey => foreignKey.Name));

        // It counts when the same one is asked for again, and it is dropped like any other.
        var same = await Assert.ThrowsAsync<InvalidOperationException>(
            () => References.AddForeignKeyAsync(products.Id, Columns("made_in"), regions.Id));
        Assert.Equal(
            $"Reference '{products.Id}' already has a foreign key from made_in to reference '{regions.Id}'.", same.Message);
        await References.DropForeignKeyAsync(products.Id, custom);
        Assert.Equal(
            [$"{products.Id}__fk_1"], (await ForeignKeysAsync(products)).Select(foreignKey => foreignKey.Name));
    }
}
