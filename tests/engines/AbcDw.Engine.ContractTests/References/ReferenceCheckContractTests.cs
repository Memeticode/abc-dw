using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Giving a reference checks and taking them away: the names they are given, how they are told
/// in words, what they keep out of the rows, the history of the definition, and what they keep
/// the columns they read from, and do not.
/// </summary>
public abstract class ReferenceCheckContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private ReferenceDataController References => new(Controller);

    private static SqlColumn Text(string name, int? maxLength, bool isNullable = true) =>
        new() { Name = new(name), DataKind = SqlDataKind.String, MaxLength = maxLength, IsNullable = isNullable };

    /// <summary>A reference of products keyed on a text <c>code</c>, with a price, a status, and the dates it is sold between.</summary>
    private async Task<ReferenceData> CreateProductsAsync()
    {
        var products = new ReferenceData
        {
            Id = Unique("prod"),
            Columns =
            [
                Text("code", 10, isNullable: false),
                new SqlColumn { Name = new("price"), DataKind = SqlDataKind.Decimal, Precision = 10, Scale = 2 },
                Text("status", 20),
                new SqlColumn { Name = new("sold_from"), DataKind = SqlDataKind.Date },
                new SqlColumn { Name = new("sold_to"), DataKind = SqlDataKind.Date },
            ],
            KeyColumns = [new("code")],
        };
        await References.CreateAsync(products);
        return products;
    }

    private static readonly SqlCheckCondition PriceAtLeastZero = new()
    {
        Kind = SqlCheckKind.Compare, Column = new("price"), Comparison = SqlComparison.GreaterThanOrEqual, Values = ["0"],
    };

    private static readonly SqlCheckCondition ActiveOrRetired = new()
    {
        Kind = SqlCheckKind.OneOf, Column = new("status"), Values = ["active", "retired"],
    };

    private static readonly SqlCheckCondition SoldToAfterSoldFrom = new()
    {
        Kind = SqlCheckKind.CompareColumns,
        Column = new("sold_to"),
        Comparison = SqlComparison.GreaterThanOrEqual,
        OtherColumn = new("sold_from"),
    };

    private async Task<ReferenceData> ReadAsync(ReferenceData reference) => (await References.GetAsync(reference.Id))!;

    /// <summary>Each check of a reference on one line: its name, then what it asks in words.</summary>
    private async Task<string[]> ChecksAsync(ReferenceData reference)
    {
        var read = await ReadAsync(reference);
        return read.Checks.Select(check => $"{check.Check.Name}: {check.Describe(read.Columns)}").ToArray();
    }

    private Task InsertAsync(ReferenceData reference, string[] columns, params object?[][] rows) =>
        Controller.ExecuteAsync(new InsertRowsCommand(
            reference.Table, columns.Select(column => new SqlColumnName(column)).ToArray(), rows));

    // Adding and reading

    [Fact]
    public async Task ACheckIsNamedByTheReferenceToldInWordsAndRecordedInTheHistoryOfItsDefinition()
    {
        var products = await CreateProductsAsync();
        Assert.Empty((await ReadAsync(products)).Checks);

        await References.AddCheckAsync(products.Id, PriceAtLeastZero, new SqlContext { User = "ada", Comment = "Prices are never negative" });
        await References.AddCheckAsync(products.Id, ActiveOrRetired);
        await References.AddCheckAsync(products.Id, SoldToAfterSoldFrom);

        Assert.Equal(
            [
                $"{products.Id}__ck_1: price is at least 0",
                $"{products.Id}__ck_2: status is one of \"active\", \"retired\"",
                $"{products.Id}__ck_3: sold_to is at least sold_from",
            ],
            await ChecksAsync(products));
        var read = await ReadAsync(products);
        Assert.True(read.Checks[0].Condition!.SameAs(PriceAtLeastZero));
        Assert.Equal([new SqlColumnName("sold_from"), new SqlColumnName("sold_to")], read.Checks[2].Check.Columns);

        var entries = await References.GetDefinitionChangesAsync(products.Id);
        Assert.Equal(
            [
                (ReferenceDataChangeKind.CheckAdded, "sold_to is at least sold_from"),
                (ReferenceDataChangeKind.CheckAdded, "status is one of \"active\", \"retired\""),
                (ReferenceDataChangeKind.CheckAdded, "price is at least 0"),
                (ReferenceDataChangeKind.Created, (string?)null),
            ],
            entries.Select(entry => (entry.Kind, entry.Detail)));
        Assert.Equal(("ada", "Prices are never negative"), (entries[2].ChangedBy, entries[2].Comment));
    }

    [Fact]
    public async Task ARowThatDoesNotMeetACheckIsRefusedInTheWordsOfTheCheckAndNullMeetsIt()
    {
        var products = await CreateProductsAsync();
        await References.AddCheckAsync(products.Id, PriceAtLeastZero);
        await InsertAsync(products, ["code", "price"], ["free", 0m], ["unpriced", null]);

        var refused = await AssertBreaksAsync(
            SqlConstraintKind.BrokenCheck, () => InsertAsync(products, ["code", "price"], ["A1", -1m]));
        Assert.Equal(
            $"Cannot add rows to reference.{products.Id} because a row would not meet the check that price is at least 0.",
            (await ReadAsync(products)).InWords(refused).Message);
        Assert.Equal(2, (await RowsAsync(products.Table, "code")).Length);
    }

    [Fact]
    public async Task ACheckThatRowsDoNotMeetIsRefusedWithTheirKeysAndNothingIsRecorded()
    {
        var products = await CreateProductsAsync();
        await InsertAsync(products, ["code", "status"], ["A2", "sold out"], ["A1", "active"], ["A3", "Active"]);

        var refusal = await Assert.ThrowsAsync<SqlBatchException>(
            () => References.AddCheckAsync(products.Id, ActiveOrRetired));

        Assert.Equal(
            $"Cannot add the check that status is one of \"active\", \"retired\" to reference.{products.Id} because " +
            "2 rows do not meet it: the rows with the key \"A2\", \"A3\".",
            refusal.Failure.Reason);
        Assert.Empty((await ReadAsync(products)).Checks);
        Assert.Equal(
            [ReferenceDataChangeKind.Created],
            (await References.GetDefinitionChangesAsync(products.Id)).Select(entry => entry.Kind));
    }

    [Fact]
    public async Task TheSameCheckTwiceIsRefusedAndANewOneTakesTheNumberAfterTheHighestInUse()
    {
        var products = await CreateProductsAsync();
        await References.AddCheckAsync(products.Id, PriceAtLeastZero);
        await References.AddCheckAsync(products.Id, ActiveOrRetired);

        var twice = await Assert.ThrowsAsync<InvalidOperationException>(
            () => References.AddCheckAsync(products.Id, PriceAtLeastZero));
        Assert.Equal($"Reference '{products.Id}' already has the check that price is at least 0.", twice.Message);

        await References.DropCheckAsync(products.Id, $"{products.Id}__ck_1");
        await References.AddCheckAsync(products.Id, PriceAtLeastZero);

        Assert.Equal(
            [
                $"{products.Id}__ck_2: status is one of \"active\", \"retired\"",
                $"{products.Id}__ck_3: price is at least 0",
            ],
            await ChecksAsync(products));
    }

    [Fact]
    public async Task AConditionThatBreaksARuleIsRefusedBeforeAnythingIsChanged()
    {
        var products = await CreateProductsAsync();

        var refused = await Assert.ThrowsAsync<ArgumentException>(() => References.AddCheckAsync(
            products.Id,
            new SqlCheckCondition { Kind = SqlCheckKind.Between, Column = new("sold_from"), Values = ["2026-12-31", "2026-01-01"] }));

        Assert.Contains("needs the smaller one first", refused.Message);
        Assert.Empty((await ReadAsync(products)).Checks);
    }

    // Dropping

    [Fact]
    public async Task ADroppedCheckLetsRowsInAndIsRecordedInWords()
    {
        var products = await CreateProductsAsync();
        await References.AddCheckAsync(products.Id, PriceAtLeastZero);

        await References.DropCheckAsync(products.Id, $"{products.Id}__ck_1", new SqlContext { User = "ada", Comment = "Credits are negative" });

        Assert.Empty((await ReadAsync(products)).Checks);
        await InsertAsync(products, ["code", "price"], ["credit", -5m]);
        var dropped = (await References.GetDefinitionChangesAsync(products.Id))[0];
        Assert.Equal(
            (ReferenceDataChangeKind.CheckDropped, "price is at least 0", "Credits are negative"),
            (dropped.Kind, dropped.Detail, dropped.Comment));

        var missing = await Assert.ThrowsAsync<InvalidOperationException>(
            () => References.DropCheckAsync(products.Id, $"{products.Id}__ck_1"));
        Assert.Equal($"Reference '{products.Id}' has no check named '{products.Id}__ck_1'.", missing.Message);
    }

    [Fact]
    public async Task AddingAndDroppingArePlannedAsTheCheckItsConditionAndItsRecordTellingTheCheckByWhatItAsks()
    {
        var products = await CreateProductsAsync();
        await References.AddCheckAsync(products.Id, PriceAtLeastZero);
        await InsertAsync(products, ["code", "status"], ["A1", "gone"]);

        var adding = await Controller.QueryAsync(new PreviewBatchQuery(
            (await References.PlanAddCheckAsync(products.Id, SoldToAfterSoldFrom)).Commands));
        var refused = await Controller.QueryAsync(new PreviewBatchQuery(
            (await References.PlanAddCheckAsync(products.Id, ActiveOrRetired)).Commands));
        var dropping = await Controller.QueryAsync(new PreviewBatchQuery(
            (await References.PlanDropCheckAsync(products.Id, $"{products.Id}__ck_1")).Commands));

        Assert.True(adding.WouldSucceed, adding.Failure?.Reason);
        Assert.Equal(
            [
                $"Create a check on table reference.{products.Id} that sold_to is at least sold_from",
                "Insert 1 row into table reference_registry.reference_check",
                "Insert 1 row into table reference_registry.reference_change",
                $"Insert {products.Columns.Count} rows into table reference_registry.reference_change_column",
            ],
            adding.Steps.Select(step => step.Description));
        Assert.Single(adding.Steps.SelectMany(step => step.Statements), statement => statement.Contains($"{products.Id}__ck_2"));
        Assert.False(refused.WouldSucceed);
        Assert.EndsWith("1 row does not meet it: the row with the key \"A1\".", refused.Failure!.Reason);
        Assert.True(dropping.WouldSucceed, dropping.Failure?.Reason);
        Assert.Equal(
            [
                $"Drop a check from table reference.{products.Id} if it exists",
                "Delete the rows filtered on reference_id, name of table reference_registry.reference_check",
                "Insert 1 row into table reference_registry.reference_change",
                $"Insert {products.Columns.Count} rows into table reference_registry.reference_change_column",
            ],
            dropping.Steps.Select(step => step.Description));

        // Nothing was changed by looking.
        Assert.Equal([$"{products.Id}__ck_1: price is at least 0"], await ChecksAsync(products));
    }

    // What a check keeps its columns from

    [Fact]
    public async Task AColumnACheckReadsCanBeRenamedAndTheCheckGoesOnReadingItUnderItsNewName()
    {
        var products = await CreateProductsAsync();
        await References.AddCheckAsync(products.Id, PriceAtLeastZero);
        await References.AddCheckAsync(products.Id, SoldToAfterSoldFrom);
        var columns = (await ReadAsync(products)).Columns;
        SqlColumn Renamed(string name, string to)
        {
            var column = columns.Single(candidate => candidate.Name.Name == name);
            return new SqlColumn
            {
                Name = new(to),
                DataKind = column.DataKind,
                IsNullable = column.IsNullable,
                Precision = column.Precision,
                Scale = column.Scale,
            };
        }

        await References.AlterAsync(
            products.Id,
            [],
            [],
            [new SqlColumnChange(new("price"), Renamed("price", "amount")), new SqlColumnChange(new("sold_from"), Renamed("sold_from", "on_sale"))]);

        Assert.Equal(
            [$"{products.Id}__ck_1: amount is at least 0", $"{products.Id}__ck_2: sold_to is at least on_sale"],
            await ChecksAsync(products));
        await AssertBreaksAsync(SqlConstraintKind.BrokenCheck, () => InsertAsync(products, ["code", "amount"], ["A1", -1m]));
        await AssertBreaksAsync(
            SqlConstraintKind.BrokenCheck,
            () => InsertAsync(products, ["code", "on_sale", "sold_to"], ["A2", new DateOnly(2026, 2, 1), new DateOnly(2026, 1, 1)]));
        Assert.Equal(
            ReferenceDataChangeKind.ColumnsChanged, (await References.GetDefinitionChangesAsync(products.Id))[0].Kind);
    }

    [Fact]
    public async Task AColumnACheckReadsCanStopAllowingNullButNotBeDroppedNorChangeItsKindOrSize()
    {
        var products = await CreateProductsAsync();
        await References.AddCheckAsync(products.Id, PriceAtLeastZero);
        await InsertAsync(products, ["code", "price"], ["A1", 1m]);

        var dropped = await Assert.ThrowsAsync<InvalidOperationException>(
            () => References.AlterAsync(products.Id, [], [new("price")], []));
        Assert.Equal(
            $"Column 'price' of reference '{products.Id}' cannot be dropped because the check that price is at least 0 " +
            "reads it. Drop the check first.",
            dropped.Message);

        var resized = await Assert.ThrowsAsync<InvalidOperationException>(() => References.AlterAsync(
            products.Id,
            [],
            [],
            [new SqlColumnChange(new("price"), new SqlColumn { Name = new("price"), DataKind = SqlDataKind.Decimal, Precision = 12, Scale = 2 })]));
        Assert.Equal(
            $"Column 'price' of reference '{products.Id}' cannot change its kind or size because the check that price " +
            "is at least 0 reads it. Drop the check first.",
            resized.Message);

        await References.AlterAsync(
            products.Id,
            [],
            [],
            [new SqlColumnChange(new("price"), new SqlColumn { Name = new("price"), DataKind = SqlDataKind.Decimal, Precision = 10, Scale = 2, IsNullable = false })]);

        var read = await ReadAsync(products);
        Assert.False(read.Columns.Single(column => column.Name.Name == "price").IsNullable);
        Assert.Equal([$"{products.Id}__ck_1: price is at least 0"], await ChecksAsync(products));
    }

    [Fact]
    public async Task ACheckMadeByOtherMeansIsToldByItsSqlCanBeDroppedAndKeepsItsColumnFromBeingRenamed()
    {
        var products = await CreateProductsAsync();
        var outside = Unique("made_elsewhere");
        await Controller.ExecuteAsync(new CreateCheckCommand(products.Table, outside, PriceAtLeastZero));

        var check = Assert.Single((await ReadAsync(products)).Checks);
        Assert.Null(check.Condition);
        Assert.Equal(check.Check.Definition, check.Describe(products.Columns));

        var renamed = await Assert.ThrowsAsync<InvalidOperationException>(() => References.AlterAsync(
            products.Id,
            [],
            [],
            [new SqlColumnChange(new("price"), new SqlColumn { Name = new("amount"), DataKind = SqlDataKind.Decimal, Precision = 10, Scale = 2 })]));
        Assert.Equal(
            $"Column 'price' of reference '{products.Id}' cannot be renamed because the check {check.Check.Definition} " +
            "reads it. Drop the check first.",
            renamed.Message);

        await References.DropCheckAsync(products.Id, outside);
        Assert.Empty((await ReadAsync(products)).Checks);
        Assert.Equal(check.Check.Definition, (await References.GetDefinitionChangesAsync(products.Id))[0].Detail);
    }

    [Fact]
    public async Task ADroppedReferenceTakesTheConditionsOfItsChecksAlong()
    {
        var products = await CreateProductsAsync();
        await References.AddCheckAsync(products.Id, PriceAtLeastZero);

        await References.DropAsync(products.Id);
        await References.CreateAsync(products);
        await Controller.ExecuteAsync(
            new CreateCheckCommand(products.Table, $"{products.Id}__ck_1", PriceAtLeastZero with { Values = ["5"] }));

        // A check of the same name, over the same column, made by other means is not taken for
        // the one that went.
        var check = Assert.Single((await ReadAsync(products)).Checks);
        Assert.Null(check.Condition);
    }

    [Fact]
    public async Task AReferenceIsCreatedWithoutChecks()
    {
        var refused = await Assert.ThrowsAsync<ArgumentException>(() => References.CreateAsync(new ReferenceData
        {
            Id = Unique("prod"),
            Columns = [Text("code", 10, isNullable: false)],
            KeyColumns = [new("code")],
            Checks = [new ReferenceDataCheck(new SqlCheck("ck", [new("code")], "code <> ''"), null)],
        }));

        Assert.Contains("is created without checks", refused.Message);
    }
}
