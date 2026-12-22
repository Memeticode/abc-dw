using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// A reference is a table, its audit table, and the triggers between them, managed as one by
/// <see cref="ReferenceDataController"/>. Its rows are changed with the ordinary row commands.
/// </summary>
public abstract class ReferenceDataContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private static readonly string[] AuditColumns =
        ["__audit_event_id", "__audit_event", "__audit_event_at", "__audit_event_by", "__audit_event_comment"];

    private static readonly SqlColumnName[] CodeAndLabel = [new("code"), new("label")];

    private ReferenceDataController References => new(Controller);

    /// <summary>A reference of countries keyed on a text <c>code</c>.</summary>
    private static ReferenceData Countries() => new()
    {
        Id = Unique("ref"),
        Columns =
        [
            new SqlColumn { Name = new("code"), DataKind = SqlDataKind.String, IsNullable = false },
            new SqlColumn { Name = new("label"), DataKind = SqlDataKind.String },
            new SqlColumn { Name = new("rank"), DataKind = SqlDataKind.Int32 },
            new SqlColumn { Name = new("details"), DataKind = SqlDataKind.JSON },
            new SqlColumn { Name = new("valid_from"), DataKind = SqlDataKind.Date },
        ],
        KeyColumns = [new("code")],
    };

    private async Task<ReferenceData> CreateCountriesAsync()
    {
        var countries = Countries();
        await References.CreateAsync(countries);
        return countries;
    }

    private Task InsertAsync(ReferenceData reference, params object?[][] rows) =>
        Controller.ExecuteAsync(new InsertRowsCommand(reference.Table, CodeAndLabel, rows));

    private Task SetLabelAsync(ReferenceData reference, string code, string label) =>
        Controller.ExecuteAsync(new UpdateRowsCommand(reference.Table, [new SqlColumnValue(new("label"), label)])
        {
            Filters = [new SqlFilter(new("code"), SqlFilterOperator.Equal, code)],
        });

    private Task DeleteAsync(ReferenceData reference, string code) =>
        Controller.ExecuteAsync(new DeleteRowsCommand(reference.Table)
        {
            Filters = [new SqlFilter(new("code"), SqlFilterOperator.Equal, code)],
        });

    /// <summary>The changes recorded for one row, oldest first, as the kind of change and the label.</summary>
    private async Task<(string Event, string? Label)[]> HistoryAsync(ReferenceData reference, string code)
    {
        var history = await References.GetRowHistoryAsync(reference.Id, [new SqlColumnValue(new("code"), code)]);
        var names = ColumnNames(history.Columns).ToList();
        return history.Rows
            .Select(row => ((string)row[names.IndexOf("__audit_event")]!, (string?)row[names.IndexOf("label")]))
            .ToArray();
    }

    // Creating, reading, dropping

    [Fact]
    public async Task CreatedReferenceHasItsTableAndAnAuditTableWithTheSameColumns()
    {
        var countries = await CreateCountriesAsync();

        var table = await Controller.QueryAsync(new GetTableQuery(countries.Table));
        Assert.NotNull(table);
        Assert.Equal(new[] { "code", "label", "rank", "details", "valid_from" }, ColumnNames(table.Columns));
        Assert.Equal(countries.KeyColumns, table.KeyColumns);

        var audit = await Controller.QueryAsync(new GetTableQuery(countries.AuditTable));
        Assert.NotNull(audit);
        Assert.Equal(
            (string[])[.. AuditColumns, "code", "label", "rank", "details", "valid_from"],
            ColumnNames(audit.Columns));
        Assert.Equal(
            new[]
            {
                SqlDataKind.Int64, SqlDataKind.String, SqlDataKind.DateTimeOffset, SqlDataKind.String, SqlDataKind.String,
                SqlDataKind.String, SqlDataKind.String, SqlDataKind.Int32, SqlDataKind.JSON, SqlDataKind.Date,
            },
            DataKinds(audit.Columns));
        Assert.Equal(new[] { new SqlColumnName("__audit_event_id") }, audit.KeyColumns);
        Assert.True(audit.Columns[0].IsIdentity);
        Assert.Empty((await Controller.QueryAsync(new GetRowsQuery(countries.AuditTable, 10))).Rows);
    }

    [Fact]
    public async Task ReferenceReadsBackAndIsListedWithoutItsAuditTable()
    {
        var countries = await CreateCountriesAsync();

        var actual = await References.GetAsync(countries.Id);
        Assert.NotNull(actual);
        Assert.Equal(countries.Id, actual.Id);
        Assert.Equal(ColumnNames(countries.Columns), ColumnNames(actual.Columns));
        Assert.Equal(DataKinds(countries.Columns), DataKinds(actual.Columns));
        Assert.Equal(countries.KeyColumns, actual.KeyColumns);

        var listed = (await References.ListAsync()).Select(reference => reference.Id).ToList();
        Assert.Contains(countries.Id, listed);
        Assert.DoesNotContain(countries.AuditTable.Name, listed);
        Assert.Equal(listed.Order(StringComparer.Ordinal), listed);

        Assert.Null(await References.GetAsync(Unique("ref")));
    }

    [Fact]
    public async Task CreatingAReferenceThatExistsFailsAndChangesNothing()
    {
        var countries = await CreateCountriesAsync();
        await InsertAsync(countries, ["NO", "Norway"]);

        await Assert.ThrowsAsync<SqlBatchException>(() => References.CreateAsync(countries));

        Assert.Equal(new[] { ("created", (string?)"Norway") }, await HistoryAsync(countries, "NO"));
    }

    [Fact]
    public async Task InvalidReferenceIsRejectedBeforeAnythingIsCreated()
    {
        var countries = Countries();
        var invalid = new ReferenceData { Id = countries.Id, Columns = countries.Columns, KeyColumns = [] };

        await Assert.ThrowsAsync<ArgumentException>(() => References.CreateAsync(invalid));

        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(countries.Table, SqlObjectKind.Table)));
    }

    [Fact]
    public async Task PlanCanBePreviewedWithoutCreatingAnything()
    {
        var countries = Countries();

        var plan = await References.PlanCreateAsync(countries);
        var preview = await Controller.QueryAsync(new PreviewBatchQuery(plan.Commands));

        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        Assert.All(preview.Steps, step => Assert.NotEmpty(step.Statements));
        Assert.Null(await References.GetAsync(countries.Id));
    }

    [Fact]
    public async Task ReferencesCannotBeCreatedOrListedUntilTheDatabaseIsSetUp()
    {
        var empty = await Engine.CreateEmptyDatabaseAsync();
        await using var disposal = empty as IAsyncDisposable;
        var references = new ReferenceDataController(empty);
        var countries = Countries();

        var refusal = await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => references.CreateAsync(countries));
        await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => references.PlanCreateAsync(countries));

        Assert.Equal("schema 'reference'", refusal.Missing);
        Assert.Equal(
            "The database is not set up for this yet: schema 'reference' is missing. " +
            "It is created when the database is set up.",
            refusal.Message);

        // Listing says the same, so that a database that is not set up is not taken for one
        // with no references yet. A single reference is simply not there.
        var unlisted = await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => references.ListAsync());
        Assert.Equal(refusal.Message, unlisted.Message);
        Assert.Null(await references.GetAsync(countries.Id));

        // Nothing was created on the way.
        Assert.False(await empty.QueryAsync(new SchemaExistsQuery(ReferenceData.Schema)));

        await new AbcDwDatabase(empty).SetUpAsync();
        Assert.Empty(await references.ListAsync());
        await references.CreateAsync(countries);
        Assert.Equal([new ReferenceDataSummary(countries.Id, null)], await references.ListAsync());
    }

    [Fact]
    public async Task DroppedReferenceIsGoneWithItsAuditTableAndDroppingAgainDoesNothing()
    {
        var countries = await CreateCountriesAsync();
        await InsertAsync(countries, ["NO", "Norway"]);

        await References.DropAsync(countries.Id);
        await References.DropAsync(countries.Id);

        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(countries.Table, SqlObjectKind.Table)));
        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(countries.AuditTable, SqlObjectKind.Table)));
        Assert.DoesNotContain(countries.Id, (await References.ListAsync()).Select(reference => reference.Id));

        // Nothing is left behind that would stop the same reference from being created again.
        await References.CreateAsync(countries);
        await InsertAsync(countries, ["NO", "Norway"]);
        Assert.Equal(new[] { ("created", (string?)"Norway") }, await HistoryAsync(countries, "NO"));
    }

    [Fact]
    public async Task ReferenceThatAForeignKeyRefersToCannotBeDropped()
    {
        var countries = await CreateCountriesAsync();
        var orders = new SqlObjectName("warehouse", Unique("orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = orders,
            Columns = [new SqlColumn { Name = new("country"), DataKind = SqlDataKind.String }],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = Unique("fk"),
                    Columns = [new("country")],
                    ReferencedTable = countries.Table,
                    ReferencedColumns = [new("code")],
                },
            ],
        }));

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => References.DropAsync(countries.Id));

        // Said by what refers to it and through which column. The foreign key is not named.
        Assert.Equal(
            $"Reference '{countries.Id}' cannot be dropped because table {orders.Schema}.{orders.Name} (through country) " +
            "refers to it. Drop that foreign key first.",
            refusal.Message);
        Assert.NotNull(await References.GetAsync(countries.Id));
        Assert.True(await Controller.QueryAsync(new ObjectExistsQuery(countries.AuditTable, SqlObjectKind.Table)));
    }

    // Not every engine stops a table from being dropped while a view reads it, and a
    // transformation reads a reference through the view that is its input.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReferenceThatAViewReadsCannotBeDropped(bool readsItsHistory)
    {
        var countries = await CreateCountriesAsync();
        await InsertAsync(countries, ["NO", "Norway"]);
        var read = readsItsHistory ? countries.AuditTable : countries.Table;
        var view = new SqlObjectName("transform", Unique("v_countries"));
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = view,
            Definition = $"SELECT code FROM {Controller.Dialect.Quote(read)}",
        }));

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => References.DropAsync(countries.Id));
        var planned = await Assert.ThrowsAsync<InvalidOperationException>(() => References.PlanDropAsync(countries.Id));

        Assert.Equal(
            $"Reference '{countries.Id}' cannot be dropped because view {view.Schema}.{view.Name} reads it.",
            refusal.Message);
        Assert.Equal(refusal.Message, planned.Message);
        Assert.NotNull(await References.GetAsync(countries.Id));
        Assert.True(await Controller.QueryAsync(new ObjectExistsQuery(countries.AuditTable, SqlObjectKind.Table)));
        Assert.Equal(new object?[][] { ["NO"] }, await RowsAsync(view, "code"));

        // Once nothing reads it, it can go.
        await Controller.ExecuteAsync(new DropObjectCommand(view, SqlObjectKind.View));
        await References.DropAsync(countries.Id);
        Assert.Null(await References.GetAsync(countries.Id));
    }

    // Recording changes

    [Fact]
    public async Task EveryKindOfChangeToARowIsRecordedInOrder()
    {
        var countries = await CreateCountriesAsync();
        var before = DateTimeOffset.UtcNow.AddMinutes(-5);

        await InsertAsync(countries, ["NO", "Norge"]);
        await SetLabelAsync(countries, "NO", "Norway");
        await DeleteAsync(countries, "NO");
        await InsertAsync(countries, ["NO", "Norway again"]);

        Assert.Equal(
            new[]
            {
                ("created", (string?)"Norge"),
                ("updated", "Norway"),
                ("deleted", "Norway"),
                ("undeleted", "Norway again"),
            },
            await HistoryAsync(countries, "NO"));

        // The time is filled in, and who and why are left empty for now.
        var history = await References.GetRowHistoryAsync(countries.Id, [new SqlColumnValue(new("code"), "NO")]);
        Assert.Equal(4, history.TotalRowCount);
        var ids = history.Rows.Select(row => (long)row[0]!).ToArray();
        Assert.Equal(ids.Distinct().Order(), ids);
        var times = history.Rows.Select(row => (DateTimeOffset)row[2]!).ToArray();
        Assert.All(times, time => Assert.InRange(time, before, DateTimeOffset.UtcNow.AddMinutes(5)));
        Assert.Equal(times.Order(), times);
        Assert.All(history.Rows, row => Assert.Null(row[3]));
        Assert.All(history.Rows, row => Assert.Null(row[4]));
    }

    [Fact]
    public async Task EveryColumnOfTheChangedRowIsCopied()
    {
        var countries = await CreateCountriesAsync();
        await Controller.ExecuteAsync(new InsertRowsCommand(
            countries.Table,
            [new("code"), new("label"), new("rank"), new("details"), new("valid_from")],
            [["NO", "Norway", 7, """{"capital":"Oslo"}""", new DateOnly(1905, 6, 7)]]));

        var history = await References.GetRowHistoryAsync(countries.Id, [new SqlColumnValue(new("code"), "NO")]);

        var row = Assert.Single(history.Rows);
        Assert.Equal("created", row[1]);
        Assert.Equal("NO", row[5]);
        Assert.Equal("Norway", row[6]);
        Assert.Equal(7, row[7]);
        Assert.Contains("Oslo", (string)row[8]!);
        Assert.Equal(new DateOnly(1905, 6, 7), row[9]);
    }

    [Fact]
    public async Task StatementThatChangesSeveralRowsRecordsEachOfThem()
    {
        var countries = await CreateCountriesAsync();
        await InsertAsync(countries, ["NO", "Norway"], ["SE", "Sweden"], ["DK", "Denmark"]);

        await Controller.ExecuteAsync(
            new UpdateRowsCommand(countries.Table, [new SqlColumnValue(new("rank"), 1)]) { AllRows = true });
        await Controller.ExecuteAsync(new DeleteRowsCommand(countries.Table) { AllRows = true });

        foreach (var (code, label) in new[] { ("NO", "Norway"), ("SE", "Sweden"), ("DK", "Denmark") })
        {
            Assert.Equal(
                new[] { ("created", (string?)label), ("updated", label), ("deleted", label) },
                await HistoryAsync(countries, code));
        }
    }

    [Fact]
    public async Task UpsertRecordsNewRowsAsCreatedAndExistingRowsAsUpdated()
    {
        var countries = await CreateCountriesAsync();
        await InsertAsync(countries, ["NO", "Norge"]);
        await InsertAsync(countries, ["FI", "Finland"]);
        await DeleteAsync(countries, "FI");

        await Controller.ExecuteAsync(new UpsertRowsCommand(
            countries.Table, CodeAndLabel, [["NO", "Norway"], ["SE", "Sweden"], ["FI", "Suomi"]]));

        Assert.Equal(new[] { ("created", (string?)"Norge"), ("updated", "Norway") }, await HistoryAsync(countries, "NO"));
        Assert.Equal(new[] { ("created", (string?)"Sweden") }, await HistoryAsync(countries, "SE"));
        Assert.Equal(
            new[] { ("created", (string?)"Finland"), ("deleted", "Finland"), ("undeleted", "Suomi") },
            await HistoryAsync(countries, "FI"));
    }

    [Fact]
    public async Task ChangingAKeyRecordsTheOldKeyAsDeletedAndTheNewOneAsCreated()
    {
        var countries = await CreateCountriesAsync();
        await InsertAsync(countries, ["UK", "United Kingdom"]);

        await Controller.ExecuteAsync(new UpdateRowsCommand(countries.Table, [new SqlColumnValue(new("code"), "GB")])
        {
            Filters = [new SqlFilter(new("code"), SqlFilterOperator.Equal, "UK")],
        });

        Assert.Equal(
            new[] { ("created", (string?)"United Kingdom"), ("deleted", "United Kingdom") },
            await HistoryAsync(countries, "UK"));
        Assert.Equal(new[] { ("created", (string?)"United Kingdom") }, await HistoryAsync(countries, "GB"));
    }

    [Fact]
    public async Task ChangeThatIsUndoneLeavesNoRecord()
    {
        var countries = await CreateCountriesAsync();
        await InsertAsync(countries, ["NO", "Norway"]);

        // The second insert repeats a key, so the whole batch is undone.
        await Assert.ThrowsAsync<SqlBatchException>(() => Controller.ExecuteAsync(new BatchCommand(
        [
            new InsertRowsCommand(countries.Table, CodeAndLabel, [["SE", "Sweden"]]),
            new InsertRowsCommand(countries.Table, CodeAndLabel, [["NO", "Again"]]),
        ])));

        Assert.Empty(await HistoryAsync(countries, "SE"));
        Assert.Equal(new[] { ("created", (string?)"Norway") }, await HistoryAsync(countries, "NO"));
    }

    [Fact]
    public async Task HistoryNeedsAValueForEachKeyColumnAndAnExistingReference()
    {
        var countries = await CreateCountriesAsync();

        await Assert.ThrowsAsync<ArgumentException>(() => References.GetRowHistoryAsync(countries.Id, []));
        await Assert.ThrowsAsync<ArgumentException>(
            () => References.GetRowHistoryAsync(countries.Id, [new SqlColumnValue(new("label"), "Norway")]));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => References.GetRowHistoryAsync(Unique("ref"), [new SqlColumnValue(new("code"), "NO")]));
    }

    [Fact]
    public async Task ChangeRecordsWhoMadeItAndWhyFromTheContextOfItsCommand()
    {
        var countries = await CreateCountriesAsync();
        var ada = new SqlContext { User = "ada@example.com", Comment = "Initial load" };
        var grace = new SqlContext { User = "grace@example.com" };

        await Controller.ExecuteAsync(new InsertRowsCommand(countries.Table, CodeAndLabel, [["NO", "Norge"]]), ada);
        await Controller.ExecuteAsync(
            new UpsertRowsCommand(countries.Table, CodeAndLabel, [["NO", "Norway"]]), grace);
        await SetLabelAsync(countries, "NO", "Kingdom of Norway");
        await Controller.ExecuteAsync(
            new DeleteRowsCommand(countries.Table) { AllRows = true },
            new SqlContext { Comment = "No longer needed" });

        var history = await References.GetRowHistoryAsync(countries.Id, [new SqlColumnValue(new("code"), "NO")]);
        Assert.Equal(
            new object?[][]
            {
                new object?[] { "created", "ada@example.com", "Initial load" },
                new object?[] { "updated", "grace@example.com", null },
                // A command with no context says nothing, also right after one that had a context.
                new object?[] { "updated", null, null },
                new object?[] { "deleted", null, "No longer needed" },
            },
            history.Rows.Select(row => new[] { row[1], row[3], row[4] }).ToArray());
    }

    [Fact]
    public async Task BatchRecordsItsOneContextForEveryChangeInIt()
    {
        var countries = await CreateCountriesAsync();
        var ada = new SqlContext { User = "ada", Comment = "Quarterly review" };

        await Controller.ExecuteAsync(
            new BatchCommand(
            [
                new InsertRowsCommand(countries.Table, CodeAndLabel, [["NO", "Norge"], ["SE", "Sweden"]]),
                new UpdateRowsCommand(countries.Table, [new SqlColumnValue(new("label"), "Norway")])
                {
                    Filters = [new SqlFilter(new("code"), SqlFilterOperator.Equal, "NO")],
                },
            ]),
            ada);
        await using (var batch = await Controller.BeginBatchAsync(new SqlContext { User = "grace" }))
        {
            await batch.ExecuteAsync(new DeleteRowsCommand(countries.Table)
            {
                Filters = [new SqlFilter(new("code"), SqlFilterOperator.Equal, "SE")],
            });
            await batch.CommitAsync();
        }

        var audit = await Controller.QueryAsync(new GetRowsQuery(countries.AuditTable, 10)
        {
            Columns = [new("__audit_event"), new("code"), new("__audit_event_by"), new("__audit_event_comment")],
        });
        Assert.Equal(
            new object?[][]
            {
                new object?[] { "created", "NO", "ada", "Quarterly review" },
                new object?[] { "updated", "NO", "ada", "Quarterly review" },
                new object?[] { "created", "SE", "ada", "Quarterly review" },
                new object?[] { "deleted", "SE", "grace", null },
            },
            // Rows added by one statement are numbered in no particular order, so the changes
            // are compared row by row.
            audit.Rows.Select(row => row.ToArray()).OrderBy(row => (string)row[1]!, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task ChangesCanBeReadNewestFirstForOneRowAndForTheWholeReference()
    {
        var countries = await CreateCountriesAsync();
        await InsertAsync(countries, ["NO", "Norge"]);
        await InsertAsync(countries, ["SE", "Sweden"]);
        await SetLabelAsync(countries, "NO", "Norway");
        await DeleteAsync(countries, "SE");
        SqlColumnValue[] norway = [new SqlColumnValue(new("code"), "NO")];

        var history = await References.GetRowHistoryAsync(countries.Id, norway, newestFirst: true);
        var latest = await References.GetRowHistoryAsync(countries.Id, norway, limit: 1, newestFirst: true);
        var all = await References.GetChangesAsync(countries.Id);
        var allNewestFirst = await References.GetChangesAsync(countries.Id, limit: 3, newestFirst: true);

        Assert.Equal(new object?[] { "updated", "created" }, history.Rows.Select(row => row[1]).ToArray());
        Assert.Equal("updated", Assert.Single(latest.Rows)[1]);
        Assert.Equal(2, latest.TotalRowCount);
        Assert.Equal(
            new object?[] { "created", "created", "updated", "deleted" }, all.Rows.Select(row => row[1]).ToArray());
        Assert.Equal(
            new object?[] { "deleted", "updated", "created" }, allNewestFirst.Rows.Select(row => row[1]).ToArray());
        Assert.Equal(4, allNewestFirst.TotalRowCount);
        await Assert.ThrowsAsync<InvalidOperationException>(() => References.GetChangesAsync(Unique("ref")));
    }

    // Changing columns

    [Fact]
    public async Task AddedColumnIsAddedToTheAuditTableAndRecordedFromThenOn()
    {
        var countries = await CreateCountriesAsync();
        await InsertAsync(countries, ["NO", "Norway"]);

        await References.AlterAsync(
            countries.Id, [new SqlColumn { Name = new("continent"), DataKind = SqlDataKind.String }], [], []);
        await Controller.ExecuteAsync(new UpdateRowsCommand(countries.Table, [new SqlColumnValue(new("continent"), "Europe")])
        {
            AllRows = true,
        });

        var audit = await Controller.QueryAsync(new GetTableQuery(countries.AuditTable));
        Assert.Equal("continent", audit!.Columns[^1].Name.Name);
        var history = await References.GetRowHistoryAsync(countries.Id, [new SqlColumnValue(new("code"), "NO")]);
        Assert.Equal(new object?[] { null, "Europe" }, history.Rows.Select(row => row[^1]).ToArray());
        Assert.Equal(new object?[] { "created", "updated" }, history.Rows.Select(row => row[1]).ToArray());
    }

    [Fact]
    public async Task DroppedColumnIsDroppedFromTheAuditTableAndChangesAreStillRecorded()
    {
        var countries = await CreateCountriesAsync();
        await InsertAsync(countries, ["NO", "Norge"]);

        await References.AlterAsync(countries.Id, [], [new("rank"), new("details")], []);
        await SetLabelAsync(countries, "NO", "Norway");

        var table = await Controller.QueryAsync(new GetTableQuery(countries.Table));
        Assert.Equal(new[] { "code", "label", "valid_from" }, ColumnNames(table!.Columns));
        var audit = await Controller.QueryAsync(new GetTableQuery(countries.AuditTable));
        Assert.Equal((string[])[.. AuditColumns, "code", "label", "valid_from"], ColumnNames(audit!.Columns));
        Assert.Equal(new[] { ("created", (string?)"Norge"), ("updated", "Norway") }, await HistoryAsync(countries, "NO"));
    }

    [Fact]
    public async Task ColumnChangeThatCannotBeMadeChangesNeitherTable()
    {
        var countries = await CreateCountriesAsync();

        // A key column cannot be dropped, a column cannot be added twice, and the audit
        // table's own names are kept for it.
        await Assert.ThrowsAsync<ArgumentException>(() => References.AlterAsync(countries.Id, [], [new("code")], []));
        await Assert.ThrowsAsync<ArgumentException>(() => References.AlterAsync(
            countries.Id, [new SqlColumn { Name = new("label"), DataKind = SqlDataKind.String }], [], []));
        await Assert.ThrowsAsync<ArgumentException>(() => References.AlterAsync(
            countries.Id, [new SqlColumn { Name = new("__audit_note"), DataKind = SqlDataKind.String }], [], []));
        await Assert.ThrowsAsync<InvalidOperationException>(() => References.AlterAsync(Unique("ref"), [], [], []));

        var table = await Controller.QueryAsync(new GetTableQuery(countries.Table));
        Assert.Equal(new[] { "code", "label", "rank", "details", "valid_from" }, ColumnNames(table!.Columns));
        var audit = await Controller.QueryAsync(new GetTableQuery(countries.AuditTable));
        Assert.Equal(
            (string[])[.. AuditColumns, "code", "label", "rank", "details", "valid_from"],
            ColumnNames(audit!.Columns));

        await InsertAsync(countries, ["NO", "Norway"]);
        Assert.Equal(new[] { ("created", (string?)"Norway") }, await HistoryAsync(countries, "NO"));
    }

    [Fact]
    public async Task ReferenceWithATwoColumnKeyKeepsEachRowsHistoryApart()
    {
        var prices = new ReferenceData
        {
            Id = Unique("ref"),
            Columns =
            [
                new SqlColumn { Name = new("product"), DataKind = SqlDataKind.Int64, IsNullable = false },
                new SqlColumn { Name = new("region"), DataKind = SqlDataKind.String, IsNullable = false },
                new SqlColumn { Name = new("price"), DataKind = SqlDataKind.Decimal },
            ],
            KeyColumns = [new("product"), new("region")],
        };
        await References.CreateAsync(prices);
        SqlColumnName[] columns = [new("product"), new("region"), new("price")];
        await Controller.ExecuteAsync(new InsertRowsCommand(prices.Table, columns, [[1L, "north", 10m], [1L, "south", 12m]]));
        await Controller.ExecuteAsync(new UpsertRowsCommand(prices.Table, columns, [[1L, "south", 13m]]));

        var south = await References.GetRowHistoryAsync(
            prices.Id, [new SqlColumnValue(new("region"), "south"), new SqlColumnValue(new("product"), 1L)]);
        var north = await References.GetRowHistoryAsync(
            prices.Id, [new SqlColumnValue(new("product"), 1L), new SqlColumnValue(new("region"), "north")]);

        Assert.Equal(new object?[] { "created", "updated" }, south.Rows.Select(row => row[1]).ToArray());
        Assert.Equal(new object?[] { 12m, 13m }, south.Rows.Select(row => row[^1]).ToArray());
        Assert.Equal(new object?[] { "created" }, north.Rows.Select(row => row[1]).ToArray());
    }

    // Identity keys and sizes

    /// <summary>A reference of products keyed on an identity column, with columns of a given size.</summary>
    private static ReferenceData Products() => new()
    {
        Id = Unique("ref"),
        Columns =
        [
            new SqlColumn { Name = new("id"), DataKind = SqlDataKind.Int64, IsIdentity = true },
            new SqlColumn { Name = new("sku"), DataKind = SqlDataKind.String, MaxLength = 8, IsNullable = false },
            new SqlColumn { Name = new("price"), DataKind = SqlDataKind.Decimal, Precision = 8, Scale = 2 },
            new SqlColumn { Name = new("note"), DataKind = SqlDataKind.String },
        ],
        KeyColumns = [new("id")],
    };

    private static readonly SqlColumnName[] SkuAndPrice = [new("sku"), new("price")];

    [Fact]
    public async Task ReferenceKeyedOnAnIdentityColumnNumbersItsRowsAndKeepsTheirHistoryByThatNumber()
    {
        var products = Products();
        await References.CreateAsync(products);

        await Controller.ExecuteAsync(
            new InsertRowsCommand(products.Table, SkuAndPrice, [["BOLT", 1.50m]]), new SqlContext { User = "ada" });
        await Controller.ExecuteAsync(new InsertRowsCommand(products.Table, SkuAndPrice, [["NUT", 0.25m]]));
        var rows = await RowsAsync(products.Table, "id", "sku");
        var bolt = (long)rows[0][0]!;
        var nut = (long)rows[1][0]!;
        Assert.True(nut > bolt);

        await Controller.ExecuteAsync(new UpdateRowsCommand(products.Table, [new SqlColumnValue(new("price"), 1.75m)])
        {
            Filters = [new SqlFilter(new("id"), SqlFilterOperator.Equal, bolt)],
            ExpectedRowCount = 1,
        });
        await Controller.ExecuteAsync(new DeleteRowsCommand(products.Table)
        {
            Filters = [new SqlFilter(new("id"), SqlFilterOperator.Equal, nut)],
            ExpectedRowCount = 1,
        });

        var boltHistory = await References.GetRowHistoryAsync(products.Id, [new SqlColumnValue(new("id"), bolt)]);
        var nutHistory = await References.GetRowHistoryAsync(products.Id, [new SqlColumnValue(new("id"), nut)]);
        var names = ColumnNames(boltHistory.Columns).ToList();
        Assert.Equal(new object?[] { "created", "updated" }, boltHistory.Rows.Select(row => row[1]).ToArray());
        Assert.Equal(new object?[] { 1.50m, 1.75m }, boltHistory.Rows.Select(row => row[names.IndexOf("price")]).ToArray());
        Assert.Equal(new object?[] { "ada", null }, boltHistory.Rows.Select(row => row[3]).ToArray());
        // The audit table holds the number the row was given, as an ordinary value.
        Assert.All(boltHistory.Rows, row => Assert.Equal(bolt, row[names.IndexOf("id")]));
        Assert.Equal(new object?[] { "created", "deleted" }, nutHistory.Rows.Select(row => row[1]).ToArray());
    }

    [Fact]
    public async Task IdentityKeyCannotBeGivenOrChangedAndRowsCannotBeMatchedOnIt()
    {
        var products = Products();
        await References.CreateAsync(products);
        await Controller.ExecuteAsync(new InsertRowsCommand(products.Table, SkuAndPrice, [["BOLT", 1.50m]]));
        SqlColumnName[] withId = [new("id"), new("sku")];

        await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new InsertRowsCommand(products.Table, withId, [[100L, "NUT"]])));
        await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new UpsertRowsCommand(products.Table, withId, [[100L, "NUT"]])));
        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(
            new UpdateRowsCommand(products.Table, [new SqlColumnValue(new("id"), 100L)]) { AllRows = true }));

        Assert.Equal("BOLT", Assert.Single(await RowsAsync(products.Table, "sku"))[0]);
        Assert.Equal(1, (await References.GetChangesAsync(products.Id)).TotalRowCount);
    }

    [Fact]
    public async Task IdentityAndSizesReadBackAndTheAuditTableCopiesTheSizesOnly()
    {
        var products = Products();
        await References.CreateAsync(products);

        var read = await References.GetAsync(products.Id);
        var audit = await Controller.QueryAsync(new GetTableQuery(products.AuditTable));

        Assert.NotNull(read);
        Assert.True(read.Columns[0].IsIdentity);
        Assert.False(read.Columns[0].IsNullable);
        Assert.Equal(8, read.Columns[1].MaxLength);
        Assert.Equal((8, 2), (read.Columns[2].Precision, read.Columns[2].Scale));
        Assert.Null(read.Columns[3].MaxLength);

        // The audit table has its own identity column, and holds the reference's as a plain number.
        var copies = audit!.Columns.ToDictionary(column => column.Name.Name);
        Assert.True(copies["__audit_event_id"].IsIdentity);
        Assert.False(copies["id"].IsIdentity);
        Assert.True(copies["id"].IsNullable);
        Assert.Equal(8, copies["sku"].MaxLength);
        Assert.True(copies["sku"].IsNullable);
        Assert.Equal((8, 2), (copies["price"].Precision, copies["price"].Scale));
        Assert.Null(copies["note"].MaxLength);
    }

    [Fact]
    public async Task TextKeyWithNoMaxLengthIsGivenTheSameOneInTheReferenceAndItsAuditTable()
    {
        var countries = await CreateCountriesAsync();

        var read = await References.GetAsync(countries.Id);
        var audit = await Controller.QueryAsync(new GetTableQuery(countries.AuditTable));

        Assert.Equal(SqlColumnRules.MaxIndexedLength, read!.Columns[0].MaxLength);
        Assert.Equal(SqlColumnRules.MaxIndexedLength, audit!.Columns.Single(column => column.Name.Name == "code").MaxLength);
        Assert.Null(read.Columns[1].MaxLength);
    }

    [Fact]
    public async Task ValueThatDoesNotFitItsColumnIsRefusedAndNotRecorded()
    {
        var products = Products();
        await References.CreateAsync(products);

        var tooLong = await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(
            new InsertRowsCommand(products.Table, SkuAndPrice, [["NINE CHAR", 1m]])));
        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(
            new InsertRowsCommand(products.Table, SkuAndPrice, [["BOLT", 1.005m]])));
        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(
            new InsertRowsCommand(products.Table, SkuAndPrice, [["BOLT", 1234567.00m]])));

        Assert.Contains("at most 8", tooLong.Message);
        Assert.Empty(await RowsAsync(products.Table, "sku"));
        Assert.Equal(0, (await References.GetChangesAsync(products.Id)).TotalRowCount);
    }

    [Fact]
    public async Task ColumnAddedLaterHasItsSizeInBothTablesAndCannotBeAnIdentityColumn()
    {
        var products = Products();
        await References.CreateAsync(products);

        await References.AlterAsync(
            products.Id,
            [
                new SqlColumn { Name = new("colour"), DataKind = SqlDataKind.String, MaxLength = 10 },
                new SqlColumn { Name = new("weight"), DataKind = SqlDataKind.Decimal, Precision = 9, Scale = 3 },
            ],
            [],
            []);
        await Assert.ThrowsAsync<ArgumentException>(() => References.AlterAsync(
            products.Id, [new SqlColumn { Name = new("serial"), DataKind = SqlDataKind.Int64, IsIdentity = true }], [], []));
        await Assert.ThrowsAsync<ArgumentException>(() => References.AlterAsync(
            products.Id, [new SqlColumn { Name = new("stock"), DataKind = SqlDataKind.Int32, MaxLength = 5 }], [], []));

        foreach (var table in new[] { products.Table, products.AuditTable })
        {
            var columns = (await Controller.QueryAsync(new GetTableQuery(table)))!.Columns
                .ToDictionary(column => column.Name.Name);
            Assert.Equal(10, columns["colour"].MaxLength);
            Assert.Equal((9, 3), (columns["weight"].Precision, columns["weight"].Scale));
            Assert.False(columns.ContainsKey("serial"));
            Assert.False(columns.ContainsKey("stock"));
        }
    }

    [Fact]
    public async Task ReferenceWhoseColumnsBreakARuleIsRejectedBeforeAnythingIsCreated()
    {
        var products = Products();
        var invalid = new ReferenceData
        {
            Id = products.Id,
            Columns = [.. products.Columns, new SqlColumn { Name = new("serial"), DataKind = SqlDataKind.Int32, IsIdentity = true }],
            KeyColumns = products.KeyColumns,
        };

        // Not a batch that failed: the reference is refused for what it says, before any SQL is run.
        await Assert.ThrowsAsync<ArgumentException>(() => References.CreateAsync(invalid));

        Assert.Null(await References.GetAsync(products.Id));
    }

    [Fact]
    public async Task RowThatBreaksARuleOfTheReferenceIsRefusedInPlainWordsAndNotRecorded()
    {
        var countries = await CreateCountriesAsync();
        await InsertAsync(countries, ["NO", "Norway"]);
        var cities = new SqlObjectName("warehouse", Unique("cities"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = cities,
            Columns = [new SqlColumn { Name = new("country"), DataKind = SqlDataKind.String }],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = Unique("fk"),
                    Columns = [new("country")],
                    ReferencedTable = countries.Table,
                    ReferencedColumns = [new("code")],
                },
            ],
        }));
        await Engine.InsertRowsAsync(cities, ["country"], ["NO"]);

        var repeated = await AssertBreaksAsync(SqlConstraintKind.DuplicateKey, () => InsertAsync(countries, ["NO", "Again"]));
        var referredTo = await AssertBreaksAsync(SqlConstraintKind.StillReferenced, () => DeleteAsync(countries, "NO"));

        Assert.Contains("the same key (code)", repeated.Message);
        Assert.Contains($"rows of {cities.Schema}.{cities.Name} refer to them", referredTo.Message);
        Assert.Equal(new[] { ("created", (string?)"Norway") }, await HistoryAsync(countries, "NO"));
    }

    // The history of the definition

    private static readonly SqlObjectName DefinitionChanges = new("reference_registry", "reference_change");
    private static readonly SqlObjectName DefinitionChangeColumns = new("reference_registry", "reference_change_column");

    /// <summary>The entries of a reference's definition, latest first, each as its kind and its columns told in short.</summary>
    private async Task<(ReferenceDataChangeKind Kind, string? Detail, string Columns)[]> DefinitionAsync(ReferenceData reference) =>
        (await References.GetDefinitionChangesAsync(reference.Id))
            .Select(change => (change.Kind, change.Detail, Describe(change.Columns)))
            .ToArray();

    /// <summary>
    /// Columns in short: each by name, with the name it had before after an arrow when that
    /// differs, a plus when it is new, its kind and size, ! when it does not allow null, a key
    /// place, and its comment in quotes.
    /// </summary>
    private static string Describe(IReadOnlyList<ReferenceDataChangeColumn> columns) => string.Join(
        " | ",
        columns.Select(column =>
            (column.PreviousName is null ? "+" : column.PreviousName != column.Column.Name ? $"{column.PreviousName.Value.Name}->" : "") +
            $"{column.Column.Name.Name} {SqlColumnRules.KindAndSize(column.Column)}" +
            (column.Column.IsNullable ? "" : "!") +
            (column.KeyPosition is { } key ? $" key{key}" : "") +
            (column.Column.Comment is { } comment ? $" \"{comment}\"" : "")));

    private static SqlColumn TextColumn(string name, int? maxLength = null, bool allowsNull = true, string? comment = null) => new()
    {
        Name = new(name),
        DataKind = SqlDataKind.String,
        MaxLength = maxLength,
        IsNullable = allowsNull,
        Comment = comment,
    };

    [Fact]
    public async Task NewReferenceBeginsTheHistoryOfItsDefinitionWithBeingCreatedByWhomAndWhy()
    {
        var countries = Countries();
        var ada = new SqlContext { User = "ada", Comment = "Countries we ship to" };
        var before = DateTimeOffset.UtcNow.AddMinutes(-1);

        await References.CreateAsync(countries, ada);

        var change = Assert.Single(await References.GetDefinitionChangesAsync(countries.Id));
        Assert.Equal((countries.Id, 1, ReferenceDataChangeKind.Created), (change.ReferenceId, change.Sequence, change.Kind));
        Assert.Equal(("ada", "Countries we ship to"), (change.ChangedBy, change.Comment));
        Assert.InRange(change.ChangedAt!.Value, before, DateTimeOffset.UtcNow.AddMinutes(1));
        Assert.Null(change.Detail);

        // The key's text is given the length the database gives it, so the entry says what the table has.
        Assert.Equal(
            "+code String(450)! key0 | +label String | +rank Int32 | +details JSON | +valid_from Date",
            Describe(change.Columns));
    }

    [Fact]
    public async Task ColumnThatIsAddedFilledAndThenRequiredIsThreeEntriesWithTheColumnsAfterEach()
    {
        var countries = await CreateCountriesAsync();
        await InsertAsync(countries, ["NO", "Norway"], ["SE", "Sweden"]);

        await References.AlterAsync(
            countries.Id,
            [TextColumn("currency", maxLength: 3, allowsNull: false, comment: "ISO 4217")],
            [],
            [],
            context: new SqlContext { User = "ada", Comment = "Prices are to be shown in it" });
        await Controller.ExecuteAsync(new UpdateRowsCommand(countries.Table, [new SqlColumnValue(new("currency"), "NOK")])
        {
            Filters = [new SqlFilter(new("currency"), SqlFilterOperator.IsNull)],
        });
        await References.AlterAsync(
            countries.Id,
            [],
            [],
            [new SqlColumnChange(new("currency"), TextColumn("currency", maxLength: 3, allowsNull: false, comment: "ISO 4217"))],
            context: new SqlContext { User = "grace", Comment = "Every country has one now" });

        var changes = await References.GetDefinitionChangesAsync(countries.Id);
        Assert.Equal([3, 2, 1], changes.Select(change => change.Sequence));
        Assert.Equal(
            [ReferenceDataChangeKind.ColumnsChanged, ReferenceDataChangeKind.ColumnsChanged, ReferenceDataChangeKind.Created],
            changes.Select(change => change.Kind));
        Assert.Equal(
            [("grace", "Every country has one now"), ("ada", "Prices are to be shown in it"), (null, null)],
            changes.Select(change => (change.ChangedBy, change.Comment)));

        // Added, it allows null whatever it asked for, since the rows there have no value for it.
        Assert.EndsWith(" | +currency String(3) \"ISO 4217\"", Describe(changes[1].Columns));
        Assert.EndsWith(" | currency String(3)! \"ISO 4217\"", Describe(changes[0].Columns));
        Assert.StartsWith("code String(450)! key0 | label String", Describe(changes[0].Columns));
    }

    [Fact]
    public async Task RenamedColumnSaysTheNameItHadAndAChangeThatChangesNothingIsNoEntry()
    {
        var countries = await CreateCountriesAsync();

        await References.AlterAsync(
            countries.Id,
            [],
            [new("details")],
            [
                new SqlColumnChange(new("label"), TextColumn("name", comment: "As the country calls itself")),
                new SqlColumnChange(new("code"), TextColumn("code", maxLength: 450, allowsNull: false, comment: "ISO 3166")),
            ]);

        // Saying every column again as it is, comments included, is no change.
        await References.AlterAsync(
            countries.Id,
            [],
            [],
            [new SqlColumnChange(new("name"), TextColumn("name", comment: "As the country calls itself"))]);

        var entries = await DefinitionAsync(countries);
        Assert.Equal(2, entries.Length);
        Assert.Equal(
            "code String(450)! key0 \"ISO 3166\" | label->name String \"As the country calls itself\" | rank Int32 | valid_from Date",
            entries[0].Columns);
        Assert.Equal(
            ["ISO 3166", "As the country calls itself", null, null],
            (await References.GetAsync(countries.Id))!.Columns.Select(column => column.Comment));
    }

    [Fact]
    public async Task IndexesAndForeignKeysThatComeAndGoAreEntriesToldByTheirColumnsAndNeverByTheirNames()
    {
        var countries = await CreateCountriesAsync();
        var cities = new ReferenceData
        {
            Id = Unique("ref"),
            Columns =
            [
                TextColumn("city", maxLength: 40, allowsNull: false),
                TextColumn("country", maxLength: 450),
            ],
            KeyColumns = [new("city")],
        };
        await References.CreateAsync(cities);

        await References.AddIndexAsync(cities.Id, [new SqlSort(new("country")), new SqlSort(new("city"), Descending: true)], isUnique: true);
        await References.AddForeignKeyAsync(cities.Id, [new("country")], countries.Id, context: new SqlContext { Comment = "Cities are in countries" });
        var reference = (await References.GetAsync(cities.Id))!;
        await References.DropForeignKeyAsync(cities.Id, reference.ForeignKeys[0].Name);
        await References.DropIndexAsync(cities.Id, reference.Indexes[0].Name);

        var entries = await DefinitionAsync(cities);
        Assert.Equal(
            [
                (ReferenceDataChangeKind.IndexDropped, "unique, ordered by country, city descending"),
                (ReferenceDataChangeKind.ForeignKeyDropped, $"country to reference '{countries.Id}' (code)"),
                (ReferenceDataChangeKind.ForeignKeyAdded, $"country to reference '{countries.Id}' (code)"),
                (ReferenceDataChangeKind.IndexAdded, "unique, ordered by country, city descending"),
                (ReferenceDataChangeKind.Created, null),
            ],
            entries.Select(entry => (entry.Kind, entry.Detail)));
        Assert.All(entries, entry => Assert.Equal("city String(40)! key0 | country String(450)", entry.Columns.Replace("+", "")));
        Assert.DoesNotContain(entries, entry => entry.Detail?.Contains("__") == true);
        Assert.Equal("Cities are in countries", (await References.GetDefinitionChangesAsync(cities.Id))[2].Comment);
    }

    [Fact]
    public async Task ReferenceFromBeforeItsDefinitionWasKeptHasOneEntryForWhatItIsUntilItsFirstChangeRecordsIt()
    {
        var countries = await CreateCountriesAsync();
        await Controller.ExecuteAsync(new DeleteRowsCommand(DefinitionChangeColumns)
        {
            Filters = [new SqlFilter(new("reference_id"), SqlFilterOperator.Equal, countries.Id)],
        });
        await Controller.ExecuteAsync(new DeleteRowsCommand(DefinitionChanges)
        {
            Filters = [new SqlFilter(new("reference_id"), SqlFilterOperator.Equal, countries.Id)],
        });

        var existing = Assert.Single(await References.GetDefinitionChangesAsync(countries.Id));
        Assert.Equal((1, ReferenceDataChangeKind.Existing), (existing.Sequence, existing.Kind));
        Assert.Equal((null, null, null), (existing.ChangedAt, existing.ChangedBy, existing.Comment));
        Assert.Equal(
            "+code String(450)! key0 | +label String | +rank Int32 | +details JSON | +valid_from Date",
            Describe(existing.Columns));

        await References.AlterAsync(countries.Id, [], [new("details")], [], context: new SqlContext { User = "ada" });

        var changes = await References.GetDefinitionChangesAsync(countries.Id);
        Assert.Equal(
            [(2, ReferenceDataChangeKind.ColumnsChanged, "ada"), (1, ReferenceDataChangeKind.Existing, null)],
            changes.Select(change => (change.Sequence, change.Kind, change.ChangedBy)));
        Assert.Null(changes[1].ChangedAt);
        Assert.Equal("code String(450)! key0 | label String | rank Int32 | valid_from Date", Describe(changes[0].Columns));
    }

    [Fact]
    public async Task TwoChangesPlannedFromTheSameDefinitionCannotBothBeRecordedAsTheNext()
    {
        var countries = await CreateCountriesAsync();
        var first = await References.PlanAlterAsync(countries.Id, [TextColumn("motto")], [], []);
        var second = await References.PlanAlterAsync(countries.Id, [TextColumn("anthem")], [], []);

        await Controller.ExecuteAsync(first);
        await Assert.ThrowsAsync<SqlBatchException>(() => Controller.ExecuteAsync(second));

        Assert.DoesNotContain("anthem", ColumnNames((await References.GetAsync(countries.Id))!.Columns));
        Assert.Equal(2, (await References.GetDefinitionChangesAsync(countries.Id)).Count);
    }

    [Fact]
    public async Task DroppedReferenceTakesTheHistoryOfItsDefinitionAlong()
    {
        var countries = await CreateCountriesAsync();
        await References.AlterAsync(countries.Id, [TextColumn("motto")], [], []);

        await References.DropAsync(countries.Id);

        Assert.Empty(await References.GetDefinitionChangesAsync(countries.Id));
        Assert.Empty((await Controller.QueryAsync(new GetRowsQuery(DefinitionChangeColumns, GetRowsQuery.MaxLimit)
        {
            Filters = [new SqlFilter(new("reference_id"), SqlFilterOperator.Equal, countries.Id)],
        })).Rows);

        // A reference of the same ID begins again with being created.
        await References.CreateAsync(countries);
        Assert.Equal(ReferenceDataChangeKind.Created, Assert.Single(await References.GetDefinitionChangesAsync(countries.Id)).Kind);
    }

    [Fact]
    public async Task EntriesLeftByAReferenceDroppedByOtherMeansAreNotTakenForThoseOfANewOne()
    {
        var countries = await CreateCountriesAsync();
        await References.AlterAsync(countries.Id, [TextColumn("motto")], [], []);
        await Controller.ExecuteAsync(new DropObjectCommand(countries.Table, SqlObjectKind.Table));
        await Controller.ExecuteAsync(new DropObjectCommand(countries.AuditTable, SqlObjectKind.Table));

        await References.CreateAsync(countries);

        var change = Assert.Single(await References.GetDefinitionChangesAsync(countries.Id));
        Assert.Equal((1, ReferenceDataChangeKind.Created), (change.Sequence, change.Kind));
        Assert.DoesNotContain("motto", Describe(change.Columns));
    }

    // Shapes

    [Fact]
    public async Task AReferenceKeepsShapesAndTheirHistoryAndTakesAColumnOfThemLater()
    {
        var places = new ReferenceData
        {
            Id = Unique("ref"),
            Columns =
            [
                new SqlColumn { Name = new("code"), DataKind = SqlDataKind.String, IsNullable = false },
                new SqlColumn { Name = new("spot"), DataKind = SqlDataKind.Geography },
            ],
            KeyColumns = [new("code")],
        };
        await References.CreateAsync(places);
        Task SetAsync(string column, object? value, string? code = null) =>
            Controller.ExecuteAsync(new UpdateRowsCommand(places.Table, [new SqlColumnValue(new(column), value)])
            {
                Filters = code is null ? [] : [new SqlFilter(new("code"), SqlFilterOperator.Equal, code)],
                AllRows = code is null,
            });

        // A shape is kept as it is written, whatever way it was given: an area with its ring the other way round too.
        await Controller.ExecuteAsync(new InsertRowsCommand(
            places.Table, [new("code"), new("spot")], [["RTM", "point(4.47917 51.9225)"], ["LYS", null]]));
        await SetAsync("spot", "POLYGON ((4 51, 4 52, 5 52, 5 51, 4 51))", "RTM");
        await References.AlterAsync(places.Id, [new SqlColumn { Name = new("plan"), DataKind = SqlDataKind.Geometry }], [], []);
        await SetAsync("plan", "SRID=28992;LINESTRING (0 0, 3 4)");
        await Controller.ExecuteAsync(new DeleteRowsCommand(places.Table)
        {
            Filters = [new SqlFilter(new("code"), SqlFilterOperator.Equal, "LYS")],
        });

        Assert.Equal(
            new object?[][] { ["RTM", "POLYGON ((4 51, 5 51, 5 52, 4 52, 4 51))", "SRID=28992;LINESTRING (0 0, 3 4)"] },
            await RowsAsync(places.Table, "code", "spot", "plan"));

        // The audit table has a copy of each column, and every value a row had.
        var audit = await Controller.QueryAsync(new GetTableQuery(places.AuditTable));
        Assert.Equal([SqlDataKind.String, SqlDataKind.Geography, SqlDataKind.Geometry], DataKinds(audit!.Columns.Skip(AuditColumns.Length)));
        var history = await References.GetRowHistoryAsync(places.Id, [new SqlColumnValue(new("code"), "RTM")]);
        Assert.Equal(
            new object?[][]
            {
                ["created", "POINT (4.47917 51.9225)", null],
                ["updated", "POLYGON ((4 51, 5 51, 5 52, 4 52, 4 51))", null],
                ["updated", "POLYGON ((4 51, 5 51, 5 52, 4 52, 4 51))", "SRID=28992;LINESTRING (0 0, 3 4)"],
            },
            history.Rows.Select(row => new[] { row[1], row[6], row[7] }).ToArray());
        var gone = await References.GetRowHistoryAsync(places.Id, [new SqlColumnValue(new("code"), "LYS")]);
        Assert.Equal(new object?[] { "created", "updated", "deleted" }, gone.Rows.Select(row => row[1]).ToArray());

        // What is no shape is refused and not recorded, and a shape is no key.
        await Assert.ThrowsAsync<ArgumentException>(() => SetAsync("spot", "4.47917, 51.9225", "RTM"));
        Assert.Equal(3, history.Rows.Count);
        var keyed = new ReferenceData
        {
            Id = Unique("ref"),
            Columns = [new SqlColumn { Name = new("spot"), DataKind = SqlDataKind.Geography, IsNullable = false }],
            KeyColumns = [new("spot")],
        };
        var refusal = await Assert.ThrowsAsync<ArgumentException>(() => References.CreateAsync(keyed));
        Assert.Equal(
            $"Column 'spot' of {keyed.Table.Schema}.{keyed.Table.Name} cannot be part of the key because it holds Geography " +
            "values, which are not compared.",
            refusal.Message);
        Assert.Null(await References.GetAsync(keyed.Id));
    }
}
