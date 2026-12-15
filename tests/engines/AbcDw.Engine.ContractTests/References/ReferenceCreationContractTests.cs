using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Creating a reference with the indexes, foreign keys, and checks it is to have: that they
/// are the same as ones added afterwards, named and refused the same way, that it is all
/// created or none of it, and that the history of the definition has one entry for it.
/// </summary>
public abstract class ReferenceCreationContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private ReferenceDataController References => new(Controller);

    private static SqlColumn Text(string name, int? maxLength, bool isNullable = true) =>
        new() { Name = new(name), DataKind = SqlDataKind.String, MaxLength = maxLength, IsNullable = isNullable };

    private static SqlSort By(string column, bool descending = false) => new(new SqlColumnName(column), descending);

    /// <summary>An index as a reference is created with it: what it is ordered by, and whether it is unique. It has no name.</summary>
    private static SqlIndex Index(bool isUnique, params SqlSort[] columns) =>
        new() { Name = "", KeyColumns = columns, IsUnique = isUnique };

    /// <summary>A foreign key as a reference is created with it: its columns and the reference they refer to. It has no name.</summary>
    private static SqlForeignKey ForeignKey(ReferenceData referenced, string[] columns, params string[] referencedColumns) => new()
    {
        Name = "",
        Columns = columns.Select(column => new SqlColumnName(column)).ToArray(),
        ReferencedTable = referenced.Table,
        ReferencedColumns = referencedColumns.Select(column => new SqlColumnName(column)).ToArray(),
    };

    /// <summary>A check as a reference is created with it: its condition, and nothing of the check itself.</summary>
    private static ReferenceDataCheck Check(SqlCheckCondition condition) => new(new SqlCheck("", [], ""), condition);

    private static readonly SqlCheckCondition PriceAtLeastZero = new()
    {
        Kind = SqlCheckKind.Compare, Column = new("price"), Comparison = SqlComparison.GreaterThanOrEqual, Values = ["0"],
    };

    private static readonly SqlCheckCondition ActiveOrRetired = new()
    {
        Kind = SqlCheckKind.OneOf, Column = new("status"), Values = ["active", "retired"],
    };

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
    /// A reference of products keyed on a text <c>code</c>, not yet created, with the indexes,
    /// foreign keys, and checks it is given here.
    /// </summary>
    private static ReferenceData Products(
        IReadOnlyList<SqlIndex>? indexes = null,
        IReadOnlyList<SqlForeignKey>? foreignKeys = null,
        IReadOnlyList<ReferenceDataCheck>? checks = null) => new()
    {
        Id = Unique("prod"),
        Description = "What we sell.",
        Columns =
        [
            Text("code", 20, isNullable: false),
            Text("region", 10),
            Text("label", 60),
            Text("notes", null),
            new SqlColumn { Name = new("price"), DataKind = SqlDataKind.Decimal, Precision = 10, Scale = 2 },
            Text("status", 20),
            new SqlColumn { Name = new("rank"), DataKind = SqlDataKind.Int32 },
        ],
        KeyColumns = [new("code")],
        Indexes = indexes ?? [],
        ForeignKeys = foreignKeys ?? [],
        Checks = checks ?? [],
    };

    /// <summary>What a reference has beyond its columns, a line for each, as the database has it.</summary>
    private async Task<string[]> HasAsync(ReferenceData reference)
    {
        var read = (await References.GetAsync(reference.Id))!;
        return
        [
            .. read.Indexes.Select(index =>
                $"{index.Name}: {SqlCommandDescriptions.OrderedBy(index)}{(index.IsUnique ? " (unique)" : "")}"),
            .. read.ForeignKeys.Select(foreignKey =>
                $"{foreignKey.Name}: {string.Join(", ", foreignKey.Columns.Select(column => column.Name))} -> " +
                $"{foreignKey.ReferencedTable.Name} ({string.Join(", ", foreignKey.ReferencedColumns.Select(column => column.Name))})"),
            .. read.Checks.Select(check => $"{check.Check.Name}: {check.Describe(read.Columns)}"),
        ];
    }

    private Task InsertAsync(ReferenceData reference, string[] columns, params object?[][] rows) =>
        Controller.ExecuteAsync(new InsertRowsCommand(
            reference.Table, columns.Select(column => new SqlColumnName(column)).ToArray(), rows));

    [Fact]
    public async Task AReferenceIsCreatedWithItsIndexesForeignKeysAndChecksEachNamedAsOneAddedAfterwardsIs()
    {
        var regions = await CreateRegionsAsync();
        var products = Products(
            indexes: [Index(false, By("region"), By("label")), Index(true, By("rank", descending: true))],
            foreignKeys: [ForeignKey(regions, ["region"])],
            checks: [Check(PriceAtLeastZero), Check(ActiveOrRetired)]);

        await References.CreateAsync(products, new SqlContext { User = "ada", Comment = "The catalogue starts here" });

        Assert.Equal(
            [
                $"{products.Id}__ix_1: region, label",
                $"{products.Id}__ix_2: rank descending (unique)",
                $"{products.Id}__fk_1: region -> {regions.Id} (code)",
                $"{products.Id}__ck_1: price is at least 0",
                $"{products.Id}__ck_2: status is one of \"active\", \"retired\"",
            ],
            await HasAsync(products));

        // Each is known as one that was given through AbcDw: a check by its condition.
        var read = (await References.GetAsync(products.Id))!;
        Assert.True(read.Checks[0].Condition!.SameAs(PriceAtLeastZero));
        Assert.True(read.Checks[1].Condition!.SameAs(ActiveOrRetired));
        Assert.Equal("What we sell.", read.Description);

        // One that is added afterwards gets the next number.
        await References.AddIndexAsync(products.Id, [By("status")]);
        await References.AddCheckAsync(
            products.Id,
            new SqlCheckCondition { Kind = SqlCheckKind.NotBlank, Column = new("label") });
        var has = await HasAsync(products);
        Assert.Contains($"{products.Id}__ix_3: status", has);
        Assert.Contains($"{products.Id}__ck_3: label is not blank", has);
    }

    [Fact]
    public async Task TheRowsOfAReferenceAreHeldToWhatItWasCreatedWith()
    {
        var regions = await CreateRegionsAsync();
        await InsertAsync(regions, ["code"], ["north"]);
        var products = Products(
            indexes: [Index(true, By("rank"))],
            foreignKeys: [ForeignKey(regions, ["region"], "code")],
            checks: [Check(PriceAtLeastZero)]);
        await References.CreateAsync(products);
        await InsertAsync(products, ["code", "region", "price", "rank"], ["A1", "north", 1m, 1]);

        await AssertBreaksAsync(
            SqlConstraintKind.DuplicateInUniqueIndex,
            () => InsertAsync(products, ["code", "rank"], ["A2", 1]));
        await AssertBreaksAsync(
            SqlConstraintKind.MissingReferencedRow,
            () => InsertAsync(products, ["code", "region"], ["A3", "south"]));
        var refused = await AssertBreaksAsync(
            SqlConstraintKind.BrokenCheck,
            () => InsertAsync(products, ["code", "price"], ["A4", -1m]));

        // In the words of the check, as the reference tells it.
        var read = (await References.GetAsync(products.Id))!;
        Assert.Contains("that price is at least 0", read.InWords(refused).Message);

        // And the reference that is referred to is kept while this one refers to it.
        await Assert.ThrowsAnyAsync<Exception>(() => References.DropAsync(regions.Id));
        Assert.NotNull(await References.GetAsync(regions.Id));

        // The history of its rows is as that of any reference.
        Assert.Equal(1L, (await Controller.QueryAsync(new GetRowsQuery(products.AuditTable, 10, 0))).TotalRowCount);
    }

    [Fact]
    public async Task TheHistoryOfTheDefinitionHasOneEntryForAReferenceAndWhatItWasCreatedWith()
    {
        var regions = await CreateRegionsAsync();
        var products = Products(
            indexes: [Index(true, By("rank", descending: true)), Index(false, By("region"))],
            foreignKeys: [ForeignKey(regions, ["region"])],
            checks: [Check(PriceAtLeastZero)]);

        await References.CreateAsync(products, new SqlContext { User = "ada", Comment = "The catalogue starts here" });

        var created = Assert.Single(await References.GetDefinitionChangesAsync(products.Id));
        Assert.Equal(ReferenceDataChangeKind.Created, created.Kind);
        Assert.Equal(1, created.Sequence);
        Assert.Equal(
            [
                $"Foreign key: region to reference '{regions.Id}' (code)",
                "Check: price is at least 0",
                "Index: unique, ordered by rank descending",
                "Index: ordered by region",
            ],
            created.Detail!.Split('\n'));
        Assert.Equal(("ada", "The catalogue starts here"), (created.ChangedBy, created.Comment));
        Assert.Equal("What we sell.", created.Description);
        Assert.Equal(
            ["code", "region", "label", "notes", "price", "status", "rank"],
            created.Columns.Select(column => column.Column.Name.Name));

        // One that is created with nothing more says nothing more.
        Assert.Null(Assert.Single(await References.GetDefinitionChangesAsync(regions.Id)).Detail);

        // What is added afterwards is an entry of its own, after that one.
        await References.AddIndexAsync(products.Id, [By("status")]);
        Assert.Equal(
            [(2, ReferenceDataChangeKind.IndexAdded, "ordered by status"), (1, ReferenceDataChangeKind.Created, created.Detail)],
            (await References.GetDefinitionChangesAsync(products.Id)).Select(entry => (entry.Sequence, entry.Kind, entry.Detail)));
    }

    [Fact]
    public async Task ThePlanOfCreatingAReferenceGivesTheTableEachThingAsAStepOfItsOwnAfterTheTableIsThere()
    {
        var regions = await CreateRegionsAsync();
        var products = Products(
            indexes: [Index(false, By("region"))],
            foreignKeys: [ForeignKey(regions, ["region"])],
            checks: [Check(PriceAtLeastZero)]);

        var plan = (await References.PlanCreateAsync(products)).Flatten();

        var steps = plan.Select(command => command.GetType().Name).ToList();
        Assert.Equal(2, steps.Count(step => step == nameof(CreateTableCommand)));
        // The constraints first and then the indexes, as the page of a reference has them.
        Assert.True(steps.LastIndexOf(nameof(CreateTableCommand)) < steps.IndexOf(nameof(CreateForeignKeyCommand)));
        Assert.Equal(
            [
                $"Create a foreign key from region of table reference.{products.Id} to code of table reference.{regions.Id}",
                $"Create a check on table reference.{products.Id} that price is at least 0",
                $"Create an index on table reference.{products.Id}, ordered by region",
            ],
            plan.Where(command => command is CreateIndexCommand or CreateForeignKeyCommand or CreateCheckCommand)
                .Select(SqlCommandDescriptions.Describe));

        // Planning creates nothing, and a preview of the plan says it would succeed.
        Assert.Null(await References.GetAsync(products.Id));
        var preview = await Controller.QueryAsync(new PreviewBatchQuery((await References.PlanCreateAsync(products)).Commands));
        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        Assert.Null(await References.GetAsync(products.Id));
    }

    [Fact]
    public async Task WhatAReferenceCannotBeGivenIsRefusedInTheWordsOfAddingItAndNothingIsCreated()
    {
        var regions = await CreateRegionsAsync();

        async Task RefusedAsync<TRefusal>(ReferenceData reference, string message)
            where TRefusal : Exception
        {
            var refusal = await Assert.ThrowsAsync<TRefusal>(() => References.CreateAsync(reference));
            Assert.Equal(message.Replace("{id}", reference.Id), refusal.Message);
            Assert.Null(await References.GetAsync(reference.Id));
            Assert.Null(await Controller.QueryAsync(new GetTableQuery(reference.AuditTable)));
            Assert.Empty(await References.GetDefinitionChangesAsync(reference.Id));
        }

        // An index
        await RefusedAsync<ArgumentException>(
            Products(indexes: [Index(false, By("colour"))]),
            "Reference '{id}' has no column named 'colour' to order an index by.");
        await RefusedAsync<ArgumentException>(
            Products(indexes: [Index(false, By("notes"))]),
            "An index of reference '{id}' cannot be ordered by column 'notes': it holds text of any length. " +
            "Give the column a max length of at most 450 first.");
        await RefusedAsync<ArgumentException>(
            Products(indexes: [Index(false)]),
            "An index of reference '{id}' needs at least one column to be ordered by.");
        await RefusedAsync<InvalidOperationException>(
            Products(indexes: [Index(false, By("region")), Index(true, By("region"))]),
            "Reference '{id}' already has an index ordered by region. Drop that one first to have another in its place.");

        // A foreign key
        await RefusedAsync<ArgumentException>(
            Products(foreignKeys: [ForeignKey(regions, ["label"])]),
            $"Column 'label' of reference '{{id}}' cannot refer to 'code' of reference '{regions.Id}': it holds at most " +
            "60 characters and 'code' holds at most 10. Both must hold text of the same length.");
        await RefusedAsync<ArgumentException>(
            Products(foreignKeys: [ForeignKey(regions, ["region"], "label")]),
            $"A foreign key to reference '{regions.Id}' refers to its key, which is code, and not to label.");
        await RefusedAsync<InvalidOperationException>(
            Products(foreignKeys: [ForeignKey(regions, ["region"]), ForeignKey(regions, ["region"], "code")]),
            $"Reference '{{id}}' already has a foreign key from region to reference '{regions.Id}'.");
        var nowhere = new ReferenceData { Id = Unique("gone"), Columns = regions.Columns, KeyColumns = regions.KeyColumns };
        await RefusedAsync<InvalidOperationException>(
            Products(foreignKeys: [ForeignKey(nowhere, ["region"])]),
            $"Reference '{nowhere.Id}', which reference '{{id}}' is to refer to, does not exist.");

        // A check
        await RefusedAsync<InvalidOperationException>(
            Products(checks: [Check(PriceAtLeastZero), Check(PriceAtLeastZero with { })]),
            "Reference '{id}' already has the check that price is at least 0.");
        var refused = await Assert.ThrowsAsync<ArgumentException>(() => References.CreateAsync(Products(
            checks: [Check(new SqlCheckCondition { Kind = SqlCheckKind.NotBlank, Column = new("colour") })])));
        Assert.Contains("has no column named 'colour' for a check to be about", refused.Message);

        // One thing that cannot be given keeps the rest from being created too.
        var mixed = Products(
            indexes: [Index(false, By("region"))],
            foreignKeys: [ForeignKey(regions, ["region"])],
            checks: [Check(PriceAtLeastZero), Check(new SqlCheckCondition { Kind = SqlCheckKind.NotBlank, Column = new("price") })]);
        await Assert.ThrowsAsync<ArgumentException>(() => References.CreateAsync(mixed));
        Assert.Null(await References.GetAsync(mixed.Id));
        Assert.Empty(await Controller.QueryAsync(new GetReferencingForeignKeysQuery(regions.Table)));
    }

    [Fact]
    public async Task AReferenceCannotReferToItselfWhenItIsCreated()
    {
        var products = Products();
        var itself = new ReferenceData
        {
            Id = products.Id,
            Columns = products.Columns,
            KeyColumns = products.KeyColumns,
            ForeignKeys = [ForeignKey(products, ["region"])],
        };

        var refusal = await Assert.ThrowsAsync<ArgumentException>(() => References.CreateAsync(itself));

        Assert.Equal(
            $"Reference '{products.Id}' cannot refer to itself. A foreign key refers to the key of another reference.",
            refusal.Message);
        Assert.Null(await References.GetAsync(products.Id));
    }

    [Fact]
    public async Task AReferenceThatWasReadCanBeCreatedAgainAsItWas()
    {
        var regions = await CreateRegionsAsync();
        var products = Products(
            indexes: [Index(false, By("region")), Index(true, By("rank"))],
            foreignKeys: [ForeignKey(regions, ["region"])],
            checks: [Check(PriceAtLeastZero), Check(ActiveOrRetired)]);
        await References.CreateAsync(products);

        // The first index goes, so the ones that are left do not count from 1 any more.
        await References.DropIndexAsync(products.Id, $"{products.Id}__ix_1");
        await References.DropCheckAsync(products.Id, $"{products.Id}__ck_1");
        var read = (await References.GetAsync(products.Id))!;
        Assert.Equal([$"{products.Id}__ix_2"], read.Indexes.Select(index => index.Name));

        await References.DropAsync(products.Id);
        await References.CreateAsync(read);

        // What it had, it has again, under names that count from 1: the names it was read
        // with are not kept.
        Assert.Equal(
            [
                $"{products.Id}__ix_1: rank (unique)",
                $"{products.Id}__fk_1: region -> {regions.Id} (code)",
                $"{products.Id}__ck_1: status is one of \"active\", \"retired\"",
            ],
            await HasAsync(products));
        var again = (await References.GetAsync(products.Id))!;
        Assert.True(again.Checks[0].Condition!.SameAs(ActiveOrRetired));
        Assert.Equal(
            [$"Foreign key: region to reference '{regions.Id}' (code)", "Check: status is one of \"active\", \"retired\"", "Index: unique, ordered by rank"],
            Assert.Single(await References.GetDefinitionChangesAsync(products.Id)).Detail!.Split('\n'));
    }

    [Fact]
    public async Task WhatIsLeftOfAReferenceThatWentByOtherMeansIsNotInTheWayOfTheChecksOfANewOne()
    {
        var products = Products(checks: [Check(PriceAtLeastZero)]);
        await References.CreateAsync(products);

        // Dropped behind AbcDw's back, the conditions of its checks and its history stay recorded.
        await Controller.ExecuteAsync(new BatchCommand(
        [
            new DropObjectCommand(products.Table, SqlObjectKind.Table),
            new DropObjectCommand(products.AuditTable, SqlObjectKind.Table),
        ]));
        Assert.Null(await References.GetAsync(products.Id));

        var again = new ReferenceData
        {
            Id = products.Id,
            Columns = products.Columns,
            KeyColumns = products.KeyColumns,
            Checks = [Check(ActiveOrRetired)],
        };
        await References.CreateAsync(again);

        // The check of the same name is the new one, with the new condition, and the history begins again.
        var check = Assert.Single((await References.GetAsync(products.Id))!.Checks);
        Assert.Equal($"{products.Id}__ck_1", check.Check.Name);
        Assert.True(check.Condition!.SameAs(ActiveOrRetired));
        Assert.Equal(
            "Check: status is one of \"active\", \"retired\"",
            Assert.Single(await References.GetDefinitionChangesAsync(products.Id)).Detail);
    }
}
