using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Giving a reference's table indexes and taking them away: the names they are given, what
/// they can be ordered by, what a unique one keeps out, and what they keep its columns from.
/// </summary>
public abstract class ReferenceIndexContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private ReferenceDataController References => new(Controller);

    /// <summary>
    /// A reference of products keyed on a text <c>code</c>, with columns an index can be
    /// ordered by and columns it cannot.
    /// </summary>
    private async Task<ReferenceData> CreateProductsAsync()
    {
        var products = new ReferenceData
        {
            Id = Unique("ref"),
            Columns =
            [
                new SqlColumn { Name = new("code"), DataKind = SqlDataKind.String, MaxLength = 20, IsNullable = false },
                new SqlColumn { Name = new("label"), DataKind = SqlDataKind.String, MaxLength = 100 },
                new SqlColumn { Name = new("region"), DataKind = SqlDataKind.String, MaxLength = 10 },
                new SqlColumn { Name = new("rank"), DataKind = SqlDataKind.Int32 },
                new SqlColumn { Name = new("added_on"), DataKind = SqlDataKind.Date },
                new SqlColumn { Name = new("notes"), DataKind = SqlDataKind.String },
                new SqlColumn { Name = new("essay"), DataKind = SqlDataKind.String, MaxLength = 500 },
                new SqlColumn { Name = new("details"), DataKind = SqlDataKind.JSON },
                new SqlColumn { Name = new("picture"), DataKind = SqlDataKind.Binary },
            ],
            KeyColumns = [new("code")],
        };
        await References.CreateAsync(products);
        return products;
    }

    private static SqlSort By(string column, bool descending = false) => new(new SqlColumnName(column), descending);

    private async Task<IReadOnlyList<SqlIndex>> IndexesAsync(ReferenceData reference) =>
        (await References.GetAsync(reference.Id))!.Indexes;

    /// <summary>An index on one line: its name, what it is ordered by, and whether it is unique.</summary>
    private static string Text(SqlIndex index) =>
        $"{index.Name}: {string.Join(", ", index.KeyColumns.Select(key => key.Column.Name + (key.Descending ? " desc" : "")))}" +
        (index.IsUnique ? " (unique)" : "");

    private Task InsertAsync(ReferenceData reference, params object?[][] rows) =>
        Controller.ExecuteAsync(new InsertRowsCommand(reference.Table, [new("code"), new("label")], rows));

    // Adding and reading

    [Fact]
    public async Task AnIndexIsNamedByTheReferenceAndReadBackWithItInTheOrderItWasGiven()
    {
        var products = await CreateProductsAsync();
        Assert.Empty(await IndexesAsync(products));

        await References.AddIndexAsync(products.Id, [By("region"), By("rank", descending: true)]);
        await References.AddIndexAsync(products.Id, [By("label")], isUnique: true);

        // The names are made from the ID and a number, and say nothing of the index.
        Assert.Equal(
            [$"{products.Id}__ix_1: region, rank desc", $"{products.Id}__ix_2: label (unique)"],
            (await IndexesAsync(products)).Select(Text));
        Assert.All(await IndexesAsync(products), index => Assert.Empty(index.IncludedColumns));

        // Nothing else about the reference changed, and its audit table has the one index it came with.
        var read = (await References.GetAsync(products.Id))!;
        Assert.Equal(ColumnNames(products.Columns), ColumnNames(read.Columns));
        Assert.Equal(products.KeyColumns, read.KeyColumns);
        var audit = await Controller.QueryAsync(new GetTableQuery(products.AuditTable));
        Assert.Equal([$"ix_{products.Id}__audit"], audit!.Indexes.Select(index => index.Name));
    }

    [Fact]
    public async Task TheNextIndexTakesTheNumberAfterTheHighestInUse()
    {
        var products = await CreateProductsAsync();
        await References.AddIndexAsync(products.Id, [By("region")]);
        await References.AddIndexAsync(products.Id, [By("rank")]);
        await References.AddIndexAsync(products.Id, [By("added_on")]);

        // A number that was given up in the middle is not taken again while a higher one is in use.
        await References.DropIndexAsync(products.Id, $"{products.Id}__ix_2");
        await References.AddIndexAsync(products.Id, [By("label")]);
        Assert.Equal(
            [$"{products.Id}__ix_1: region", $"{products.Id}__ix_3: added_on", $"{products.Id}__ix_4: label"],
            (await IndexesAsync(products)).Select(Text));

        // Once the highest are gone, their numbers are free again.
        await References.DropIndexAsync(products.Id, $"{products.Id}__ix_3");
        await References.DropIndexAsync(products.Id, $"{products.Id}__ix_4");
        await References.AddIndexAsync(products.Id, [By("rank", descending: true)]);
        Assert.Equal(
            [$"{products.Id}__ix_1: region", $"{products.Id}__ix_2: rank desc"],
            (await IndexesAsync(products)).Select(Text));
    }

    [Fact]
    public async Task IndexesComeInTheOrderOfTheirNumbersAndNotOfTheirNames()
    {
        var products = await CreateProductsAsync();
        var columns = new[] { "label", "region", "rank", "added_on" };

        // Eleven indexes, each in an order of its own, so that the last two numbers have two digits.
        var orders = columns
            .SelectMany(first => columns.Where(second => second != first).Select(second => new[] { By(first), By(second) }))
            .Take(11)
            .ToArray();
        foreach (var order in orders)
        {
            await References.AddIndexAsync(products.Id, order);
        }

        Assert.Equal(
            Enumerable.Range(1, 11).Select(number => $"{products.Id}__ix_{number}"),
            (await IndexesAsync(products)).Select(index => index.Name));
    }

    [Fact]
    public async Task AReferenceIsCreatedWithoutIndexesAndTakesItsOwnWithItWhenItIsDropped()
    {
        var withIndexes = new ReferenceData
        {
            Id = Unique("ref"),
            Columns = [new SqlColumn { Name = new("code"), DataKind = SqlDataKind.String, IsNullable = false }],
            KeyColumns = [new("code")],
            Indexes = [new SqlIndex { Name = "ix_code", KeyColumns = [By("code")] }],
        };

        var refusal = await Assert.ThrowsAsync<ArgumentException>(() => References.CreateAsync(withIndexes));

        Assert.Equal(
            $"Reference '{withIndexes.Id}' is created without indexes. They are added to it once it exists.",
            refusal.Message);
        Assert.Null(await References.GetAsync(withIndexes.Id));

        // A reference that is dropped leaves no index behind: one of the same ID starts at the first number.
        var products = await CreateProductsAsync();
        await References.AddIndexAsync(products.Id, [By("region")]);
        await References.DropAsync(products.Id);
        await References.CreateAsync(products);
        Assert.Empty(await IndexesAsync(products));
        await References.AddIndexAsync(products.Id, [By("rank")]);
        Assert.Equal([$"{products.Id}__ix_1: rank"], (await IndexesAsync(products)).Select(Text));
    }

    // What an index can be ordered by

    [Theory]
    [InlineData("details", "it holds JSON values, which have no order.")]
    [InlineData("picture", "it holds binary values, which can be of any length.")]
    [InlineData("notes", "it holds text of any length. Give the column a max length of at most 450 first.")]
    [InlineData("essay", "it holds up to 500 characters, and a column an index is ordered by can hold at most 450.")]
    public async Task AnIndexIsNotOrderedByAColumnThatHasNoOrderOrNoSizeAnEngineCanIndex(string column, string reason)
    {
        var products = await CreateProductsAsync();

        var alone = await Assert.ThrowsAsync<ArgumentException>(
            () => References.AddIndexAsync(products.Id, [By(column)]));
        var after = await Assert.ThrowsAsync<ArgumentException>(
            () => References.AddIndexAsync(products.Id, [By("region"), By(column, descending: true)], isUnique: true));

        Assert.Equal($"An index of reference '{products.Id}' cannot be ordered by column '{column}': {reason}", alone.Message);
        Assert.Equal(alone.Message, after.Message);
        Assert.Empty(await IndexesAsync(products));

        // The column is as it was: no engine cut it down to make room for an index.
        var read = (await References.GetAsync(products.Id))!.Columns.Single(each => each.Name.Name == column);
        Assert.Equal(products.Columns.Single(each => each.Name.Name == column).MaxLength, read.MaxLength);
    }

    [Fact]
    public async Task ATextColumnIsIndexedOnceItHasAMaxLengthAndThenKeepsOne()
    {
        var products = await CreateProductsAsync();
        SqlColumn Notes(int? maxLength) => new() { Name = new("notes"), DataKind = SqlDataKind.String, MaxLength = maxLength };

        await References.AlterAsync(products.Id, [], [], [new SqlColumnChange(new("notes"), Notes(200))]);
        await References.AddIndexAsync(products.Id, [By("notes")]);

        Assert.Equal([$"{products.Id}__ix_1: notes"], (await IndexesAsync(products)).Select(Text));
        Assert.Equal(200, (await References.GetAsync(products.Id))!.Columns.Single(column => column.Name.Name == "notes").MaxLength);

        // While it is indexed it can hold more, up to what an index takes, and not text of any length again.
        await References.AlterAsync(products.Id, [], [], [new SqlColumnChange(new("notes"), Notes(450))]);
        var unbounded = await Assert.ThrowsAsync<SqlBatchException>(
            () => References.AlterAsync(products.Id, [], [], [new SqlColumnChange(new("notes"), Notes(null))]));
        var tooLong = await Assert.ThrowsAsync<SqlBatchException>(
            () => References.AlterAsync(products.Id, [], [], [new SqlColumnChange(new("notes"), Notes(451))]));

        Assert.Equal(
            $"Column 'notes' of reference.{products.Id} is part of the index ordered by notes, so it can only be " +
            "renamed or given a larger max length.",
            unbounded.Failure.Reason);
        Assert.Contains("where a text column can hold at most 450", tooLong.Failure.Reason);
        Assert.Equal(450, (await References.GetAsync(products.Id))!.Columns.Single(column => column.Name.Name == "notes").MaxLength);
    }

    [Fact]
    public async Task AnIndexNeedsColumnsOfTheReferenceEachGivenOnce()
    {
        var products = await CreateProductsAsync();

        var none = await Assert.ThrowsAsync<ArgumentException>(() => References.AddIndexAsync(products.Id, []));
        var unknown = await Assert.ThrowsAsync<ArgumentException>(
            () => References.AddIndexAsync(products.Id, [By("region"), By("colour")]));
        var twice = await Assert.ThrowsAsync<ArgumentException>(
            () => References.AddIndexAsync(products.Id, [By("region"), By("rank"), By("region", descending: true)]));
        var tooMany = await Assert.ThrowsAsync<ArgumentException>(
            () => References.AddIndexAsync(products.Id, Enumerable.Repeat(By("region"), 33).ToArray()));
        var missing = await Assert.ThrowsAsync<InvalidOperationException>(
            () => References.AddIndexAsync(Unique("ref"), [By("region")]));

        Assert.Equal($"An index of reference '{products.Id}' needs at least one column to be ordered by.", none.Message);
        Assert.Equal($"Reference '{products.Id}' has no column named 'colour' to order an index by.", unknown.Message);
        Assert.Equal(
            $"An index of reference '{products.Id}' cannot be ordered by column 'region' more than once.", twice.Message);
        Assert.Equal(
            $"An index of reference '{products.Id}' can be ordered by at most 32 columns, not 33.", tooMany.Message);
        Assert.EndsWith("does not exist.", missing.Message);
        Assert.Empty(await IndexesAsync(products));
    }

    [Fact]
    public async Task ASecondIndexInTheSameOrderIsRefusedAndOneInAnotherOrderIsNot()
    {
        var products = await CreateProductsAsync();
        await References.AddIndexAsync(products.Id, [By("region"), By("rank", descending: true)]);

        // Whether it is to be unique makes it no other index: the first is dropped to have it.
        var same = await Assert.ThrowsAsync<InvalidOperationException>(
            () => References.AddIndexAsync(products.Id, [By("region"), By("rank", descending: true)], isUnique: true));

        Assert.Equal(
            $"Reference '{products.Id}' already has an index ordered by region, rank descending. Drop that one " +
            "first to have another in its place.",
            same.Message);

        await References.AddIndexAsync(products.Id, [By("region"), By("rank")]);
        await References.AddIndexAsync(products.Id, [By("rank", descending: true), By("region")]);
        await References.AddIndexAsync(products.Id, [By("region")]);
        Assert.Equal(4, (await IndexesAsync(products)).Count);
    }

    // Unique indexes

    [Fact]
    public async Task AUniqueIndexKeepsRowsFromRepeatingItsColumnsAndCountsNullAsAValue()
    {
        var products = await CreateProductsAsync();
        await References.AddIndexAsync(products.Id, [By("label")], isUnique: true);
        await InsertAsync(products, ["A1", "Anvil"], ["B1", null]);

        var repeated = await AssertBreaksAsync(
            SqlConstraintKind.DuplicateInUniqueIndex, () => InsertAsync(products, ["A2", "Anvil"]));
        await AssertBreaksAsync(SqlConstraintKind.DuplicateInUniqueIndex, () => InsertAsync(products, ["B2", null]));

        // The refusal says in which columns, and does not send anyone looking for a name.
        Assert.Equal(
            $"Cannot add rows to reference.{products.Id} because a row would have the same label as another row, " +
            "which a unique index of the table does not allow.",
            repeated.Message);
        Assert.DoesNotContain("__ix_", repeated.Message);
        Assert.Equal(2, (await RowsAsync(products.Table, "code")).Length);

        // Without the index the rows are taken.
        await References.DropIndexAsync(products.Id, $"{products.Id}__ix_1");
        await InsertAsync(products, ["A2", "Anvil"], ["B2", null]);
        Assert.Equal(4, (await RowsAsync(products.Table, "code")).Length);
    }

    [Fact]
    public async Task AUniqueIndexIsRefusedInPlainWordsWhenRowsAlreadyRepeatItsColumns()
    {
        var products = await CreateProductsAsync();
        await InsertAsync(products, ["A1", "Anvil"], ["A2", "Anvil"], ["B1", "Bolt"]);
        var reason =
            $"Cannot create a unique index on reference.{products.Id} ordered by label because some of its rows " +
            "have the same label as another row.";

        var preview = await Controller.QueryAsync(new PreviewBatchQuery(
            (await References.PlanAddIndexAsync(products.Id, [By("label")], isUnique: true)).Commands));
        var refusal = await Assert.ThrowsAsync<SqlBatchException>(
            () => References.AddIndexAsync(products.Id, [By("label")], isUnique: true));

        Assert.False(preview.WouldSucceed);
        Assert.Equal(reason, preview.Failure!.Reason);
        Assert.Equal(reason, refusal.Failure.Reason);
        Assert.Empty(await IndexesAsync(products));

        // An index that is not unique takes the rows as they are, and so does a unique one in which they differ.
        await References.AddIndexAsync(products.Id, [By("label")]);
        await References.AddIndexAsync(products.Id, [By("label"), By("code")], isUnique: true);
        Assert.Equal(2, (await IndexesAsync(products)).Count);
    }

    // Dropping

    [Fact]
    public async Task AnIndexIsDroppedByTheNameTheReferenceReportsAndTheRowsStay()
    {
        var products = await CreateProductsAsync();
        await InsertAsync(products, ["A1", "Anvil"], ["B1", "Bolt"]);
        await References.AddIndexAsync(products.Id, [By("region")]);
        await References.AddIndexAsync(products.Id, [By("label")], isUnique: true);
        var first = (await IndexesAsync(products))[0].Name;

        await References.DropIndexAsync(products.Id, first);

        Assert.Equal([$"{products.Id}__ix_2: label (unique)"], (await IndexesAsync(products)).Select(Text));
        Assert.Equal(2, (await RowsAsync(products.Table, "code")).Length);
        Assert.Equal(new[] { new SqlColumnName("code") }, (await References.GetAsync(products.Id))!.KeyColumns);

        var gone = await Assert.ThrowsAsync<InvalidOperationException>(() => References.DropIndexAsync(products.Id, first));
        var audit = await Assert.ThrowsAsync<InvalidOperationException>(
            () => References.DropIndexAsync(products.Id, $"ix_{products.Id}__audit"));
        var missing = await Assert.ThrowsAsync<InvalidOperationException>(
            () => References.DropIndexAsync(Unique("ref"), first));

        // Only an index of the reference's own table is one of its indexes.
        Assert.Equal($"Reference '{products.Id}' has no index named '{first}'.", gone.Message);
        Assert.Equal($"Reference '{products.Id}' has no index named 'ix_{products.Id}__audit'.", audit.Message);
        Assert.EndsWith("does not exist.", missing.Message);
        var auditTable = await Controller.QueryAsync(new GetTableQuery(products.AuditTable));
        Assert.Single(auditTable!.Indexes);
    }

    // What an index keeps its columns from

    [Fact]
    public async Task AnIndexedColumnIsRenamedWithItsIndexAndIsNotDroppedOrReshapedUntilTheIndexIsGone()
    {
        var products = await CreateProductsAsync();
        await References.AddIndexAsync(products.Id, [By("region"), By("rank", descending: true)]);
        SqlColumn Area() => new() { Name = new("area"), DataKind = SqlDataKind.String, MaxLength = 10 };
        SqlColumn Rank(SqlDataKind kind) => new() { Name = new("rank"), DataKind = kind };

        // A new name follows into the index, and into the audit table.
        await References.AlterAsync(products.Id, [], [], [new SqlColumnChange(new("region"), Area())]);
        Assert.Equal([$"{products.Id}__ix_1: area, rank desc"], (await IndexesAsync(products)).Select(Text));

        var dropped = await Assert.ThrowsAsync<SqlBatchException>(
            () => References.AlterAsync(products.Id, [], [new("area")], []));
        var reshaped = await Assert.ThrowsAsync<SqlBatchException>(
            () => References.AlterAsync(products.Id, [], [], [new SqlColumnChange(new("rank"), Rank(SqlDataKind.Int64))]));

        // Both refusals tell the index by what it is ordered by, or not at all.
        Assert.Equal(
            $"Cannot drop columns of reference.{products.Id} that an index or foreign key uses: area.",
            dropped.Failure.Reason);
        Assert.Equal(
            $"Column 'rank' of reference.{products.Id} is part of the index ordered by area, rank descending, so it " +
            "can only be renamed.",
            reshaped.Failure.Reason);

        await References.DropIndexAsync(products.Id, $"{products.Id}__ix_1");
        await References.AlterAsync(
            products.Id, [], [new("area")], [new SqlColumnChange(new("rank"), Rank(SqlDataKind.Int64))]);
        var read = (await References.GetAsync(products.Id))!;
        Assert.DoesNotContain("area", ColumnNames(read.Columns));
        Assert.Equal(SqlDataKind.Int64, read.Columns.Single(column => column.Name.Name == "rank").DataKind);
    }

    // Previews

    [Fact]
    public async Task AddingAndDroppingAreEachOneStepAndItsRecordToldByItsColumnsAndCanBeTriedWithoutChangingAnything()
    {
        var products = await CreateProductsAsync();
        await References.AddIndexAsync(products.Id, [By("region")]);

        var adding = await References.PlanAddIndexAsync(products.Id, [By("label"), By("rank", descending: true)], isUnique: true);
        var dropping = await References.PlanDropIndexAsync(products.Id, $"{products.Id}__ix_1");
        var added = await Controller.QueryAsync(new PreviewBatchQuery(adding.Commands));
        var dropped = await Controller.QueryAsync(new PreviewBatchQuery(dropping.Commands));

        Assert.True(added.WouldSucceed, added.Failure?.Reason);
        Assert.True(dropped.WouldSucceed, dropped.Failure?.Reason);
        // Each is recorded in the history of the reference's definition, with the columns it then has.
        Assert.Equal(
            [
                $"Create a unique index on table reference.{products.Id}, ordered by label, rank descending",
                "Insert 1 row into table reference_registry.reference_change",
                $"Insert {products.Columns.Count} rows into table reference_registry.reference_change_column",
            ],
            added.Steps.Select(step => step.Description));
        Assert.Equal(
            [
                $"Drop an index from table reference.{products.Id} if it exists",
                "Insert 1 row into table reference_registry.reference_change",
                $"Insert {products.Columns.Count} rows into table reference_registry.reference_change_column",
            ],
            dropped.Steps.Select(step => step.Description));

        // The name is in the statement that makes the index, where the database needs it, and nowhere else.
        Assert.Contains($"{products.Id}__ix_2", Assert.Single(added.Steps[0].Statements));
        Assert.Single(added.Steps.SelectMany(step => step.Statements), statement => statement.Contains($"{products.Id}__ix_2"));
        Assert.Equal([$"{products.Id}__ix_1: region"], (await IndexesAsync(products)).Select(Text));
    }
}
