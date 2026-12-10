using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// How what a column is used for limits an <see cref="AlterTableCommand"/>: a column of the
/// table's key, of an index, or of a foreign key, a column that a view reads, and an identity
/// column. The engines disagree on what they allow there, so the same is allowed everywhere.
/// </summary>
public abstract class ColumnUseContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private static SqlColumn Text(string name, int? maxLength = null, bool allowsNull = true) =>
        new() { Name = new(name), DataKind = SqlDataKind.String, MaxLength = maxLength, IsNullable = allowsNull };

    private static SqlColumn Whole(string name, SqlDataKind kind = SqlDataKind.Int32, bool allowsNull = true) =>
        new() { Name = new(name), DataKind = kind, IsNullable = allowsNull };

    private static SqlColumnChange Change(string column, SqlColumn to) => new(new(column), to);

    /// <summary>Creates a countries table keyed on <c>code</c>, a text column of three characters, holding two rows.</summary>
    private async Task<SqlObjectName> CreateCountriesAsync()
    {
        var name = new SqlObjectName("warehouse", Unique("countries"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = name,
            Columns = [Text("code", 3), Text("label", 40), Whole("rank"), Text("notes")],
            KeyColumns = [new("code")],
        }));
        await Engine.InsertRowsAsync(
            name, ["code", "label", "rank", "notes"], ["NO", "Norway", 1, "Fjords"], ["SE", "Sweden", 2, null]);
        return name;
    }

    private Task ChangeAsync(SqlObjectName table, params SqlColumnChange[] changes) =>
        Controller.ExecuteAsync(new AlterTableCommand(table) { ChangeColumns = changes });

    private async Task<SqlTable> TableAsync(SqlObjectName name) =>
        await Controller.QueryAsync(new GetTableQuery(name)) ?? throw new InvalidOperationException("No table.");

    private async Task<SqlColumn> ColumnAsync(SqlObjectName table, string name) =>
        (await TableAsync(table)).Columns.Single(column => column.Name.Name == name);

    private async Task<string> RefusalAsync(SqlObjectName table, params SqlColumnChange[] changes) =>
        (await Assert.ThrowsAsync<InvalidOperationException>(() => ChangeAsync(table, changes))).Message;

    private async Task<SqlObjectName> CreateViewAsync(string prefix, string definition)
    {
        var view = new SqlObjectName("transform", Unique(prefix));
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView { Name = view, Definition = definition }));
        return view;
    }

    // The key

    [Fact]
    public async Task KeyColumnCanBeRenamedAndRowsAreStillMatchedOnIt()
    {
        var countries = await CreateCountriesAsync();

        await ChangeAsync(countries, Change("code", Text("iso", 3)));

        var table = await TableAsync(countries);
        Assert.Equal(new[] { new SqlColumnName("iso") }, table.KeyColumns);
        Assert.False(table.Columns[0].IsNullable);
        await Controller.ExecuteAsync(new UpsertRowsCommand(
            countries, [new("iso"), new("label")], [["NO", "Norge"], ["DK", "Denmark"]]));
        Assert.Equal(
            new object?[][] { new object?[] { "DK", "Denmark" }, new object?[] { "NO", "Norge" }, new object?[] { "SE", "Sweden" } },
            await RowsAsync(countries, "iso", "label"));
    }

    [Fact]
    public async Task TextKeyColumnCanBeGivenALargerMaxLength()
    {
        var countries = await CreateCountriesAsync();

        await ChangeAsync(countries, Change("code", Text("code", 5)));

        var table = await TableAsync(countries);
        Assert.Equal(5, table.Columns[0].MaxLength);
        Assert.Equal(new[] { new SqlColumnName("code") }, table.KeyColumns);
        await Engine.InsertRowsAsync(countries, ["code", "label"], ["NO-03", "Oslo"]);
        await AssertBreaksAsync(
            SqlConstraintKind.DuplicateKey, () => Engine.InsertRowsAsync(countries, ["code", "label"], ["NO", "Norway"]));
    }

    [Fact]
    public async Task KeyColumnCannotChangeInAnyOtherWay()
    {
        var countries = await CreateCountriesAsync();
        var refusal =
            $"Column 'code' of {countries.Schema}.{countries.Name} is part of the table's key, so it can only be " +
            "renamed or given a larger max length.";

        Assert.Equal(refusal, await RefusalAsync(countries, Change("code", Text("code", 2))));
        Assert.Equal(refusal, await RefusalAsync(countries, Change("code", Text("code"))));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ChangeAsync(countries, Change("code", Whole("code"))));
        await Assert.ThrowsAsync<ArgumentException>(
            () => ChangeAsync(countries, Change("code", Text("code", SqlColumnRules.MaxIndexedLength + 1))));

        Assert.Equal(3, (await ColumnAsync(countries, "code")).MaxLength);
    }

    [Fact]
    public async Task KeyColumnOfWholeNumbersCanOnlyBeRenamed()
    {
        var orders = new SqlObjectName("warehouse", Unique("orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(orders)));

        await ChangeAsync(orders, Change("order_id", Whole("id", SqlDataKind.Int64)));
        var refusal = await RefusalAsync(orders, Change("id", Whole("id", SqlDataKind.Int32)));

        Assert.Equal(
            $"Column 'id' of {orders.Schema}.{orders.Name} is part of the table's key, so it can only be renamed.",
            refusal);
        Assert.Equal(new[] { new SqlColumnName("id") }, (await TableAsync(orders)).KeyColumns);
    }

    // Indexes

    private async Task<string> CreateLabelIndexAsync(SqlObjectName countries)
    {
        var index = Unique("ix_label");
        await Controller.ExecuteAsync(new CreateIndexCommand(countries, new SqlIndex
        {
            Name = index,
            KeyColumns = [new SqlSort(new("label"))],
            IncludedColumns = [new("rank")],
        }));
        return index;
    }

    [Fact]
    public async Task IndexedColumnCanBeRenamedAndTheIndexFollows()
    {
        var countries = await CreateCountriesAsync();
        var index = await CreateLabelIndexAsync(countries);

        await ChangeAsync(countries, Change("label", Text("name", 40)), Change("rank", Whole("position")));

        var read = await Controller.QueryAsync(new GetIndexQuery(countries, index));
        Assert.Equal(new[] { new SqlSort(new("name")) }, read!.KeyColumns);
        Assert.Equal(new[] { new SqlColumnName("position") }, read.IncludedColumns);
    }

    [Fact]
    public async Task IndexedTextColumnCanBeGivenALargerMaxLength()
    {
        var countries = await CreateCountriesAsync();
        var index = await CreateLabelIndexAsync(countries);

        await ChangeAsync(countries, Change("label", Text("label", 80)));

        Assert.Equal(80, (await ColumnAsync(countries, "label")).MaxLength);
        Assert.NotNull(await Controller.QueryAsync(new GetIndexQuery(countries, index)));
    }

    [Fact]
    public async Task IndexedColumnCannotChangeInAnyOtherWayUntilTheIndexIsDropped()
    {
        var countries = await CreateCountriesAsync();
        var index = await CreateLabelIndexAsync(countries);
        var label = $"Column 'label' of {countries.Schema}.{countries.Name} is part of the index ordered by label";

        Assert.Equal(
            $"{label}, so it can only be renamed or given a larger max length.",
            await RefusalAsync(countries, Change("label", Text("label", 20))));
        await RefusalAsync(countries, Change("label", Text("label", 40, allowsNull: false)));
        // A column the index only carries along is held to the same.
        Assert.Equal(
            $"Column 'rank' of {countries.Schema}.{countries.Name} is part of the index ordered by label, so it can " +
            "only be renamed.",
            await RefusalAsync(countries, Change("rank", Whole("rank", SqlDataKind.Int64))));
        await RefusalAsync(countries, Change("rank", Whole("rank", allowsNull: false)));

        await Controller.ExecuteAsync(new DropIndexCommand(countries, index));
        await ChangeAsync(
            countries,
            Change("label", Text("label", 20, allowsNull: false)),
            Change("rank", Whole("rank", SqlDataKind.Int64, allowsNull: false)));

        var changed = await ColumnAsync(countries, "label");
        Assert.Equal((20, false), (changed.MaxLength, changed.IsNullable));
        Assert.Equal(SqlDataKind.Int64, (await ColumnAsync(countries, "rank")).DataKind);
    }

    // Foreign keys

    /// <summary>Creates a cities table whose <c>country</c> refers to the key of a countries table.</summary>
    private async Task<(SqlObjectName Cities, string ForeignKey)> CreateCitiesAsync(SqlObjectName countries)
    {
        var cities = new SqlObjectName("warehouse", Unique("cities"));
        var foreignKey = Unique("fk_country");
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = cities,
            Columns = [Text("city", 40), Text("country", 3)],
            KeyColumns = [new("city")],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = foreignKey,
                    Columns = [new("country")],
                    ReferencedTable = countries,
                    ReferencedColumns = [new("code")],
                },
            ],
        }));
        await Engine.InsertRowsAsync(cities, ["city", "country"], ["Oslo", "NO"], ["Malmo", "SE"]);
        return (cities, foreignKey);
    }

    [Fact]
    public async Task ForeignKeyColumnCanBeRenamedAndStopAllowingNullAndTheForeignKeyFollows()
    {
        var countries = await CreateCountriesAsync();
        var (cities, foreignKey) = await CreateCitiesAsync(countries);

        await ChangeAsync(cities, Change("country", Text("land", 3, allowsNull: false)));

        var read = await Controller.QueryAsync(new GetForeignKeyQuery(cities, foreignKey));
        Assert.Equal(new[] { new SqlColumnName("land") }, read!.Columns);
        Assert.False((await ColumnAsync(cities, "land")).IsNullable);
        await AssertBreaksAsync(
            SqlConstraintKind.MissingReferencedRow, () => Engine.InsertRowsAsync(cities, ["city", "land"], ["Paris", "FR"]));
    }

    [Fact]
    public async Task ForeignKeyColumnCannotChangeItsKindOrSizeUntilTheForeignKeyIsDropped()
    {
        var countries = await CreateCountriesAsync();
        var (cities, foreignKey) = await CreateCitiesAsync(countries);

        Assert.Equal(
            $"Column 'country' of {cities.Schema}.{cities.Name} cannot change its kind or size because " +
            $"it is part of a foreign key that refers to {countries.Schema}.{countries.Name}.",
            await RefusalAsync(cities, Change("country", Text("country", 5))));
        Assert.Equal(3, (await ColumnAsync(cities, "country")).MaxLength);

        // Both sides can be given the new size once nothing ties them together, in one batch.
        await Controller.ExecuteAsync(new BatchCommand(
        [
            new DropForeignKeyCommand(cities, foreignKey),
            new AlterTableCommand(countries) { ChangeColumns = [Change("code", Text("code", 5))] },
            new AlterTableCommand(cities) { ChangeColumns = [Change("country", Text("country", 5))] },
            new CreateForeignKeyCommand(cities, new SqlForeignKey
            {
                Name = foreignKey,
                Columns = [new("country")],
                ReferencedTable = countries,
                ReferencedColumns = [new("code")],
            }),
        ]));

        Assert.Equal(5, (await ColumnAsync(cities, "country")).MaxLength);
        Assert.Equal(5, (await ColumnAsync(countries, "code")).MaxLength);
        Assert.NotNull(await Controller.QueryAsync(new GetForeignKeyQuery(cities, foreignKey)));
    }

    [Fact]
    public async Task ColumnThatAForeignKeyRefersToCanBeRenamedButNotResized()
    {
        var countries = await CreateCountriesAsync();
        var (cities, foreignKey) = await CreateCitiesAsync(countries);

        Assert.Equal(
            $"Column 'code' of {countries.Schema}.{countries.Name} cannot change its kind or size because " +
            $"a foreign key of {cities.Schema}.{cities.Name} refers to it.",
            await RefusalAsync(countries, Change("code", Text("code", 5))));

        await ChangeAsync(countries, Change("code", Text("iso", 3)));

        var read = await Controller.QueryAsync(new GetForeignKeyQuery(cities, foreignKey));
        Assert.Equal(new[] { new SqlColumnName("iso") }, read!.ReferencedColumns);
        await AssertBreaksAsync(
            SqlConstraintKind.StillReferenced,
            () => Controller.ExecuteAsync(new DeleteRowsCommand(countries) { AllRows = true }));
    }

    // Views

    [Fact]
    public async Task ColumnThatAViewReadsCanOnlyChangeWhetherItAllowsNull()
    {
        var countries = await CreateCountriesAsync();
        var view = await CreateViewAsync(
            "v_countries", $"SELECT c.label FROM {countries.Schema}.{countries.Name} AS c WHERE c.rank > 0");
        var because = $"because view {view.Schema}.{view.Name} reads it.";
        var label = $"Column 'label' of {countries.Schema}.{countries.Name}";
        var rank = $"Column 'rank' of {countries.Schema}.{countries.Name}";

        Assert.Equal($"{label} cannot be renamed {because}", await RefusalAsync(countries, Change("label", Text("name", 40))));
        Assert.Equal(
            $"{label} cannot change its kind or size {because}", await RefusalAsync(countries, Change("label", Text("label", 80))));
        // A column the view only filters on is read by it all the same.
        Assert.Equal(
            $"{rank} cannot change its kind or size {because}",
            await RefusalAsync(countries, Change("rank", Whole("rank", SqlDataKind.Int64))));

        await ChangeAsync(
            countries, Change("label", Text("label", 40, allowsNull: false)), Change("rank", Whole("rank", allowsNull: false)));

        Assert.False((await ColumnAsync(countries, "label")).IsNullable);
        Assert.Equal(
            new object?[][] { new object?[] { "Norway" }, new object?[] { "Sweden" } },
            (await RowsAsync(view, "label")).OrderBy(row => row[0]).ToArray());
    }

    [Fact]
    public async Task ColumnThatAViewReadsCannotBeDropped()
    {
        var countries = await CreateCountriesAsync();
        var view = await CreateViewAsync("v_countries", $"SELECT code, label FROM {countries.Schema}.{countries.Name}");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Controller.ExecuteAsync(
            new AlterTableCommand(countries) { DropColumns = [new("notes"), new("label")] }));

        Assert.Equal(
            $"Cannot drop columns of {countries.Schema}.{countries.Name} that a view reads: " +
            $"label ({view.Schema}.{view.Name}).",
            error.Message);
        Assert.Equal(new[] { "code", "label", "rank", "notes" }, ColumnNames((await TableAsync(countries)).Columns));
        Assert.Equal(2, (await RowsAsync(view, "label")).Length);
    }

    [Fact]
    public async Task ColumnThatNoViewReadsCanBeChangedAndDroppedBesideOneThatIsRead()
    {
        var countries = await CreateCountriesAsync();
        var view = await CreateViewAsync("v_countries", $"SELECT code, label FROM {countries.Schema}.{countries.Name}");

        await Controller.ExecuteAsync(new AlterTableCommand(countries)
        {
            ChangeColumns = [Change("rank", Whole("position", SqlDataKind.Int64))],
            DropColumns = [new("notes")],
        });

        Assert.Equal(new[] { "code", "label", "position" }, ColumnNames((await TableAsync(countries)).Columns));
        Assert.Equal(2, (await RowsAsync(view, "label")).Length);
    }

    [Fact]
    public async Task ColumnCanBeChangedOnceTheViewThatReadsItIsGone()
    {
        var countries = await CreateCountriesAsync();
        var view = await CreateViewAsync("v_countries", $"SELECT code, label FROM {countries.Schema}.{countries.Name}");
        await RefusalAsync(countries, Change("label", Text("name", 80)));

        await Controller.ExecuteAsync(new DropObjectCommand(view, SqlObjectKind.View));
        await ChangeAsync(countries, Change("label", Text("name", 80)));

        Assert.Equal(80, (await ColumnAsync(countries, "name")).MaxLength);
    }

    [Fact]
    public async Task RefusalNamesEveryViewThatReadsTheColumnInNameOrder()
    {
        var countries = await CreateCountriesAsync();
        var second = await CreateViewAsync("v_b", $"SELECT label FROM {countries.Schema}.{countries.Name}");
        var first = await CreateViewAsync("v_a", $"SELECT code, label FROM {countries.Schema}.{countries.Name}");

        var refusal = await RefusalAsync(countries, Change("label", Text("name", 40)));

        Assert.Equal(
            $"Column 'label' of {countries.Schema}.{countries.Name} cannot be renamed because views " +
            $"{first.Schema}.{first.Name}, {second.Schema}.{second.Name} read it.",
            refusal);
    }

    [Fact]
    public async Task ViewThatReadsAnotherViewDoesNotCountAsReadingTheTable()
    {
        var countries = await CreateCountriesAsync();
        var inner = await CreateViewAsync("v_inner", $"SELECT code, label FROM {countries.Schema}.{countries.Name}");
        await CreateViewAsync("v_outer", $"SELECT label FROM {inner.Schema}.{inner.Name}");

        var refusal = await RefusalAsync(countries, Change("label", Text("name", 40)));

        Assert.EndsWith($"because view {inner.Schema}.{inner.Name} reads it.", refusal);
    }

    [Fact]
    public async Task ViewWrittenWithAStarReadsTheColumnsTheTableHadWhenItWasMade()
    {
        // One engine fixes the columns of such a view when it is made. Another says the view
        // reads whatever columns the table has now, while still returning the old ones.
        var countries = await CreateCountriesAsync();
        var view = await CreateViewAsync("v_all", $"SELECT * FROM {countries.Schema}.{countries.Name}");
        await Controller.ExecuteAsync(new AlterTableCommand(countries) { AddColumns = [Text("continent", 20)] });

        await RefusalAsync(countries, Change("notes", Text("remarks")));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new AlterTableCommand(countries) { DropColumns = [new("notes")] }));

        // The column that arrived later is not one the view returns.
        await ChangeAsync(countries, Change("continent", Text("region", 30)));
        await Controller.ExecuteAsync(new AlterTableCommand(countries) { DropColumns = [new("region")] });

        Assert.Equal(new[] { "code", "label", "rank", "notes" }, ColumnNames((await TableAsync(countries)).Columns));
        Assert.Equal(2, (await RowsAsync(view, "code")).Length);
    }

    // Identity columns

    private async Task<SqlObjectName> CreateEventsAsync()
    {
        var events = new SqlObjectName("warehouse", Unique("events"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = events,
            Columns =
            [
                new SqlColumn
                {
                    Name = new("event_id"),
                    DataKind = SqlDataKind.Int32,
                    IsIdentity = true,
                    IdentitySeed = 100,
                    IdentityIncrement = 5,
                },
                Text("label"),
                Whole("sequence", SqlDataKind.Int64),
            ],
        }));
        await Engine.InsertRowsAsync(events, ["label"], ["first"]);
        return events;
    }

    [Fact]
    public async Task IdentityColumnCanBeRenamedAndGoesOnCountingWhereItWas()
    {
        var events = await CreateEventsAsync();

        // Its seed and increment can be left out, or given as they are.
        await ChangeAsync(events, Change("event_id", new SqlColumn
        {
            Name = new("number"),
            DataKind = SqlDataKind.Int32,
            IsIdentity = true,
        }));
        await ChangeAsync(events, Change("number", new SqlColumn
        {
            Name = new("number"),
            DataKind = SqlDataKind.Int32,
            IsIdentity = true,
            IdentitySeed = 100,
            IdentityIncrement = 5,
        }));
        await Engine.InsertRowsAsync(events, ["label"], ["second"]);

        var number = await ColumnAsync(events, "number");
        Assert.True(number.IsIdentity);
        Assert.Equal((100L, 5L), (number.IdentitySeed, number.IdentityIncrement));
        Assert.Equal(
            new object?[][] { new object?[] { 100, "first" }, new object?[] { 105, "second" } },
            (await RowsAsync(events, "number", "label")).OrderBy(row => row[0]).ToArray());
    }

    [Fact]
    public async Task IdentityColumnCannotChangeInAnyOtherWayAndNoColumnCanBecomeOne()
    {
        var events = await CreateEventsAsync();
        SqlColumn Identity(SqlDataKind kind = SqlDataKind.Int32, long? seed = null, long? increment = null) => new()
        {
            Name = new("event_id"),
            DataKind = kind,
            IsIdentity = true,
            IdentitySeed = seed,
            IdentityIncrement = increment,
        };

        Assert.Equal(
            $"Column 'event_id' of {events.Schema}.{events.Name} is an identity column, so it can only be renamed. " +
            "Its kind, seed, and increment stay as they are.",
            await RefusalAsync(events, Change("event_id", Identity(SqlDataKind.Int64))));
        await RefusalAsync(events, Change("event_id", Identity(seed: 1)));
        await RefusalAsync(events, Change("event_id", Identity(increment: 1)));
        Assert.Equal(
            $"Column 'event_id' of {events.Schema}.{events.Name} is an identity column and cannot stop being one.",
            await RefusalAsync(events, Change("event_id", Whole("event_id"))));
        Assert.Equal(
            $"Column 'sequence' of {events.Schema}.{events.Name} cannot become an identity column. " +
            "An identity column can only be created with its table.",
            await RefusalAsync(events, Change("sequence", new SqlColumn
            {
                Name = new("sequence"),
                DataKind = SqlDataKind.Int64,
                IsIdentity = true,
            })));

        var column = await ColumnAsync(events, "event_id");
        Assert.Equal((SqlDataKind.Int32, 100L, 5L), (column.DataKind, column.IdentitySeed, column.IdentityIncrement));
        Assert.False((await ColumnAsync(events, "sequence")).IsIdentity);
    }
}
