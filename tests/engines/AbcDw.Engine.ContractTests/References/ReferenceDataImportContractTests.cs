using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Bringing many rows into a reference in one go with <see cref="ReferenceDataImportController"/>:
/// what an import adds, changes, leaves alone, and removes, what keeps it from being made, and
/// what the audit table records of it.
/// </summary>
public abstract class ReferenceDataImportContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private static readonly string[] CodeLabelRank = ["code", "label", "rank"];

    private ReferenceDataController References => new(Controller);

    private ReferenceDataImportController Imports => new(Controller);

    private static SqlColumnName[] Names(params string[] columns) =>
        columns.Select(column => new SqlColumnName(column)).ToArray();

    /// <summary>Creates a reference of countries keyed on a text <c>code</c>, holding the rows given.</summary>
    private async Task<ReferenceData> CreateCountriesAsync(params object?[][] rows)
    {
        var countries = new ReferenceData
        {
            Id = Unique("ref"),
            Columns =
            [
                new SqlColumn { Name = new("code"), DataKind = SqlDataKind.String, IsNullable = false },
                new SqlColumn { Name = new("label"), DataKind = SqlDataKind.String },
                new SqlColumn { Name = new("rank"), DataKind = SqlDataKind.Int32 },
                new SqlColumn { Name = new("valid_from"), DataKind = SqlDataKind.Date },
            ],
            KeyColumns = [new("code")],
        };
        await References.CreateAsync(countries);
        if (rows.Length > 0)
        {
            await Controller.ExecuteAsync(new InsertRowsCommand(countries.Table, Names(CodeLabelRank), rows));
        }

        return countries;
    }

    /// <summary>Norway under its own name and Sweden, as two rows a reference holds before an import.</summary>
    private Task<ReferenceData> CreateNorwayAndSwedenAsync() =>
        CreateCountriesAsync(["NO", "Norge", 1], ["SE", "Sweden", 2]);

    /// <summary>An import of rows that were typed: each is on the line of its place among them.</summary>
    private static ReferenceDataImport Import(ReferenceDataImportMode mode, string[] columns, params string?[][] rows) => new()
    {
        Mode = mode,
        Columns = columns,
        Rows = rows.Select((cells, index) => new ReferenceDataImportRow(index + 1, cells)).ToArray(),
    };

    private Task<object?[][]> CountriesAsync(ReferenceData reference) => RowsAsync(reference.Table, CodeLabelRank);

    /// <summary>
    /// The changes recorded for a reference, each as the kind of change and the code of the row,
    /// sorted. The order they were recorded in is not looked at: for rows that one statement
    /// changes it is the database's own, and differs between engines.
    /// </summary>
    private async Task<string[]> ChangesAsync(ReferenceData reference)
    {
        var changes = await References.GetChangesAsync(reference.Id);
        var names = ColumnNames(changes.Columns).ToList();
        return changes.Rows
            .Select(row => $"{row[names.IndexOf("__audit_event")]} {row[names.IndexOf("code")]}")
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    private async Task<long> ChangeCountAsync(ReferenceData reference) =>
        (await Controller.QueryAsync(new GetRowsQuery(reference.AuditTable, 1))).TotalRowCount;

    private static (int? Line, string? Column)[] Places(ReferenceDataImportResult result) =>
        result.Problems.Select(problem => (problem.Line, problem.Column)).ToArray();

    private static void AssertCounts(ReferenceDataImportResult result, int added, int changed, int unchanged, int removed)
    {
        Assert.Empty(result.Problems);
        Assert.Equal((added, changed, unchanged, removed), (result.Added, result.Changed, result.Unchanged, result.Removed));
    }

    // Adding and changing

    [Fact]
    public async Task ACheckSaysWhatAnImportWouldDoAndChangesNothing()
    {
        var countries = await CreateNorwayAndSwedenAsync();
        var import = Import(
            ReferenceDataImportMode.AddOrChange,
            CodeLabelRank,
            ["NO", "Norway", "1"], ["SE", "Sweden", "2"], ["FI", "Suomi", null]);

        var check = await Imports.CheckAsync(countries.Id, import);

        Assert.False(check.Imported);
        Assert.Equal(3, check.Rows);
        AssertCounts(check, added: 1, changed: 1, unchanged: 1, removed: 0);
        Assert.Equal(new object?[][] { ["NO", "Norge", 1], ["SE", "Sweden", 2] }, await CountriesAsync(countries));
        Assert.Equal(new[] { "created NO", "created SE" }, await ChangesAsync(countries));
    }

    [Fact]
    public async Task AnImportAddsTheNewRowsChangesTheOnesThatDifferAndLeavesTheOthersAlone()
    {
        var countries = await CreateNorwayAndSwedenAsync();
        var import = Import(
            ReferenceDataImportMode.AddOrChange,
            CodeLabelRank,
            ["NO", "Norway", "1"], ["SE", "Sweden", "2"], ["FI", "Suomi", null]);

        var result = await Imports.ImportAsync(countries.Id, import);

        Assert.True(result.Imported);
        Assert.Equal(3, result.Rows);
        AssertCounts(result, added: 1, changed: 1, unchanged: 1, removed: 0);
        Assert.Equal(
            new object?[][] { ["FI", "Suomi", null], ["NO", "Norway", 1], ["SE", "Sweden", 2] },
            await CountriesAsync(countries));

        // Nothing is recorded for Sweden, which the import found as it gave it.
        Assert.Equal(new[] { "created FI", "created NO", "created SE", "updated NO" }, await ChangesAsync(countries));
    }

    [Fact]
    public async Task AnImportThatIsMadeAgainFindsEveryRowAsItGaveItAndRecordsNothing()
    {
        var countries = await CreateCountriesAsync();
        var import = Import(ReferenceDataImportMode.AddOrChange, CodeLabelRank, ["NO", "Norway", "1"], ["SE", "Sweden", "2"]);

        var first = await Imports.ImportAsync(countries.Id, import);
        var second = await Imports.ImportAsync(countries.Id, import);

        AssertCounts(first, added: 2, changed: 0, unchanged: 0, removed: 0);
        Assert.True(second.Imported);
        AssertCounts(second, added: 0, changed: 0, unchanged: 2, removed: 0);
        Assert.Equal(new[] { "created NO", "created SE" }, await ChangesAsync(countries));
    }

    [Fact]
    public async Task WhoMadeAnImportAndWhyIsRecordedWithEveryRowItTouches()
    {
        var countries = await CreateNorwayAndSwedenAsync();
        var import = Import(
            ReferenceDataImportMode.Replace, CodeLabelRank, ["NO", "Norway", "1"], ["FI", "Suomi", null]);

        await Imports.ImportAsync(countries.Id, import, new SqlContext { User = "ada", Comment = "The spring list." });

        var changes = await References.GetChangesAsync(countries.Id);
        var names = ColumnNames(changes.Columns).ToList();
        var recorded = changes.Rows
            .Select(row => (
                Event: (string)row[names.IndexOf("__audit_event")]!,
                Code: (string)row[names.IndexOf("code")]!,
                By: (string?)row[names.IndexOf("__audit_event_by")],
                Comment: (string?)row[names.IndexOf("__audit_event_comment")]))
            .Where(change => change.By is not null)
            .OrderBy(change => change.Code, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(
            new[]
            {
                ("created", "FI", (string?)"ada", (string?)"The spring list."),
                ("updated", "NO", "ada", "The spring list."),
                ("deleted", "SE", "ada", "The spring list."),
            },
            recorded);
    }

    [Fact]
    public async Task AColumnThatIsNotNamedKeepsItsValueInARowThatIsChangedAndIsNullInOneThatIsAdded()
    {
        var countries = await CreateNorwayAndSwedenAsync();
        var import = Import(ReferenceDataImportMode.AddOrChange, ["code", "label"], ["NO", "Norway"], ["DK", "Denmark"]);

        var result = await Imports.ImportAsync(countries.Id, import);

        AssertCounts(result, added: 1, changed: 1, unchanged: 0, removed: 0);
        Assert.Equal(
            new object?[][] { ["DK", "Denmark", null], ["NO", "Norway", 1], ["SE", "Sweden", 2] },
            await CountriesAsync(countries));
    }

    [Fact]
    public async Task ACellWithNothingInItIsNullAndTextOfNoLengthIsText()
    {
        var countries = await CreateCountriesAsync(["NO", "Norge", 1]);
        var import = Import(
            ReferenceDataImportMode.AddOrChange, CodeLabelRank, ["NO", null, "  "], ["SE", "", "2"]);

        var result = await Imports.ImportAsync(countries.Id, import);

        AssertCounts(result, added: 1, changed: 1, unchanged: 0, removed: 0);
        Assert.Equal(new object?[][] { ["NO", null, null], ["SE", "", 2] }, await CountriesAsync(countries));
    }

    [Fact]
    public async Task ColumnsCanBeNamedInOtherCapitalsAndInAnyOrder()
    {
        var countries = await CreateCountriesAsync();
        var import = Import(ReferenceDataImportMode.Add, [" Rank ", "LABEL", "Code"], ["1", "Norway", "NO"]);

        var result = await Imports.ImportAsync(countries.Id, import);

        AssertCounts(result, added: 1, changed: 0, unchanged: 0, removed: 0);
        Assert.Equal(new object?[][] { ["NO", "Norway", 1] }, await CountriesAsync(countries));
    }

    // Adding only

    [Fact]
    public async Task AddingOnlyAddsEveryRowWhenNoneOfTheirKeysIsThere()
    {
        var countries = await CreateNorwayAndSwedenAsync();
        var import = Import(ReferenceDataImportMode.Add, CodeLabelRank, ["DK", "Denmark", "3"], ["FI", "Suomi", "4"]);

        var check = await Imports.CheckAsync(countries.Id, import);
        var result = await Imports.ImportAsync(countries.Id, import);

        AssertCounts(check, added: 2, changed: 0, unchanged: 0, removed: 0);
        Assert.True(result.Imported);
        AssertCounts(result, added: 2, changed: 0, unchanged: 0, removed: 0);
        Assert.Equal(4, (await CountriesAsync(countries)).Length);
    }

    [Fact]
    public async Task AddingOnlyIsRefusedForEveryRowWhoseKeyIsAlreadyThereAndAddsNothing()
    {
        var countries = await CreateNorwayAndSwedenAsync();
        var import = Import(
            ReferenceDataImportMode.Add,
            CodeLabelRank,
            ["DK", "Denmark", "3"], ["NO", "Norway", "1"], ["FI", "Suomi", "4"], ["SE", "Sweden", "2"]);

        var result = await Imports.ImportAsync(countries.Id, import);

        Assert.False(result.Imported);
        Assert.Equal(new (int?, string?)[] { (2, null), (4, null) }, Places(result));
        Assert.Equal("A row with code = NO is already there.", result.Problems[0].Message);
        Assert.Equal((0, 0, 0, 0), (result.Added, result.Changed, result.Unchanged, result.Removed));
        Assert.Equal(new object?[][] { ["NO", "Norge", 1], ["SE", "Sweden", 2] }, await CountriesAsync(countries));
        Assert.Equal(new[] { "created NO", "created SE" }, await ChangesAsync(countries));
    }

    // Replacing everything

    [Fact]
    public async Task ReplacingEverythingRemovesTheRowsThatAreNotGiven()
    {
        var countries = await CreateCountriesAsync(["NO", "Norge", 1], ["SE", "Sweden", 2], ["DK", "Denmark", 3]);
        var import = Import(
            ReferenceDataImportMode.Replace, CodeLabelRank, ["NO", "Norway", "1"], ["FI", "Suomi", null], ["SE", "Sweden", "2"]);

        var check = await Imports.CheckAsync(countries.Id, import);
        var result = await Imports.ImportAsync(countries.Id, import);

        AssertCounts(check, added: 1, changed: 1, unchanged: 1, removed: 1);
        Assert.Equal(3, (await CountriesAsync(countries)).Length);
        Assert.True(result.Imported);
        AssertCounts(result, added: 1, changed: 1, unchanged: 1, removed: 1);
        Assert.Equal(
            new object?[][] { ["FI", "Suomi", null], ["NO", "Norway", 1], ["SE", "Sweden", 2] },
            await CountriesAsync(countries));
        Assert.Equal(
            new[] { "created DK", "created FI", "created NO", "created SE", "deleted DK", "updated NO" },
            await ChangesAsync(countries));
    }

    [Fact]
    public async Task ReplacingEverythingWithTheRowsThatAreThereChangesNothing()
    {
        var countries = await CreateNorwayAndSwedenAsync();
        var import = Import(ReferenceDataImportMode.Replace, CodeLabelRank, ["SE", "Sweden", "2"], ["NO", "Norge", "1"]);

        var result = await Imports.ImportAsync(countries.Id, import);

        Assert.True(result.Imported);
        AssertCounts(result, added: 0, changed: 0, unchanged: 2, removed: 0);
        Assert.Equal(new[] { "created NO", "created SE" }, await ChangesAsync(countries));
    }

    // What keeps an import from being made

    [Fact]
    public async Task EveryRowThatCannotBeReadIsSaidWithItsLineAndColumnAndNothingIsImported()
    {
        var countries = await CreateCountriesAsync();
        var import = Import(
            ReferenceDataImportMode.AddOrChange,
            ["code", "label", "rank", "valid_from"],
            ["NO", "Norway", "1", "2026-03-31"],
            ["SE", "Sweden", "second", null],
            [null, "Denmark", "3", null],
            ["FI", "Suomi", "4.5", "31/03/2026"],
            ["IS", "Iceland", "5"],
            ["NO", "Norge", "6", null]);

        var check = await Imports.CheckAsync(countries.Id, import);
        var result = await Imports.ImportAsync(countries.Id, import);

        foreach (var answer in new[] { check, result })
        {
            Assert.False(answer.Imported);
            Assert.Equal(6, answer.Rows);
            Assert.False(answer.HasMoreProblems);
            Assert.Equal(
                new (int?, string?)[] { (2, "rank"), (3, "code"), (4, "rank"), (4, "valid_from"), (5, null), (6, null) },
                Places(answer));
            Assert.Equal(
                "'second' is not a valid value for column 'rank', which holds Int32 values, written in digits, like 42.",
                answer.Problems[0].Message);
            Assert.Equal("Column 'code' does not allow null.", answer.Problems[1].Message);
            Assert.Contains("written like 2026-03-31", answer.Problems[3].Message);
            Assert.Equal("The row has 3 cells, but 4 columns are named.", answer.Problems[4].Message);
            Assert.Equal("The row has the same key as row 1: code = NO.", answer.Problems[5].Message);
        }

        Assert.Empty(await CountriesAsync(countries));
        Assert.Empty(await ChangesAsync(countries));
    }

    [Fact]
    public async Task AValueThatDoesNotFitItsColumnIsAProblemOfItsRow()
    {
        var sized = new ReferenceData
        {
            Id = Unique("ref"),
            Columns =
            [
                new SqlColumn { Name = new("code"), DataKind = SqlDataKind.String, IsNullable = false, MaxLength = 2 },
                new SqlColumn { Name = new("price"), DataKind = SqlDataKind.Decimal, Precision = 6, Scale = 2 },
                new SqlColumn { Name = new("small"), DataKind = SqlDataKind.Int16 },
                new SqlColumn { Name = new("details"), DataKind = SqlDataKind.JSON },
            ],
            KeyColumns = [new("code")],
        };
        await References.CreateAsync(sized);
        var import = Import(
            ReferenceDataImportMode.Add,
            ["code", "price", "small", "details"],
            ["NOR", "1.5", "1", null],
            ["SE", "1.555", "1", null],
            ["DK", "1.5", "70000", null],
            ["FI", "1.5", "1", "{not json}"],
            ["IS", "1.50", "-7", "{\"ok\": true}"]);

        var result = await Imports.CheckAsync(sized.Id, import);

        Assert.Equal(new (int?, string?)[] { (1, "code"), (2, "price"), (3, "small"), (4, "details") }, Places(result));
        Assert.Contains("has 3 characters, but the column holds at most 2", result.Problems[0].Message);
        Assert.Contains("has 3 decimal places, but the column holds at most 2", result.Problems[1].Message);
        Assert.Contains("does not fit column 'small'", result.Problems[2].Message);
        Assert.Equal("The value for column 'details' is not valid JSON.", result.Problems[3].Message);
    }

    [Fact]
    public async Task ColumnsThatCannotBeUsedAreSaidAndNoRowIsReadForThem()
    {
        var countries = await CreateCountriesAsync();
        var import = Import(
            ReferenceDataImportMode.Add, ["code", "nope", "label", "Label", ""], ["NO", "x", "Norway", "Norge", "y"]);

        var result = await Imports.CheckAsync(countries.Id, import);

        Assert.Equal(new (int?, string?)[] { (null, "nope"), (null, "label"), (null, null) }, Places(result));
        Assert.Equal($"Reference '{countries.Id}' has no column named 'nope'.", result.Problems[0].Message);
        Assert.Equal("Column 'label' is named more than once.", result.Problems[1].Message);
        Assert.Equal("The column in place 5 has no name.", result.Problems[2].Message);
    }

    [Fact]
    public async Task TheKeyAndEveryOtherColumnThatNeedsAValueHaveToBeNamed()
    {
        var strict = new ReferenceData
        {
            Id = Unique("ref"),
            Columns =
            [
                new SqlColumn { Name = new("code"), DataKind = SqlDataKind.String, IsNullable = false },
                new SqlColumn { Name = new("label"), DataKind = SqlDataKind.String, IsNullable = false },
                new SqlColumn { Name = new("rank"), DataKind = SqlDataKind.Int32 },
            ],
            KeyColumns = [new("code")],
        };
        await References.CreateAsync(strict);

        var noLabel = await Imports.CheckAsync(
            strict.Id, Import(ReferenceDataImportMode.AddOrChange, ["code", "rank"], ["NO", "1"]));
        var onlyRank = await Imports.CheckAsync(strict.Id, Import(ReferenceDataImportMode.Add, ["rank"], ["1"]));
        var noColumns = await Imports.CheckAsync(strict.Id, Import(ReferenceDataImportMode.Add, [], []));

        Assert.Equal(
            "The rows need a value for every column that does not allow null: label.", Assert.Single(noLabel.Problems).Message);
        Assert.Equal(
            "The rows need a value for every column that does not allow null: code, label.",
            Assert.Single(onlyRank.Problems).Message);
        Assert.Equal(new[] { "No columns were named.", "No rows were given." }, noColumns.Problems.Select(problem => problem.Message));
    }

    [Fact]
    public async Task AnImportWithoutRowsOrWithMoreThanItTakesIsNotMade()
    {
        var countries = await CreateNorwayAndSwedenAsync();
        var none = Import(ReferenceDataImportMode.Replace, CodeLabelRank);
        var cut = new ReferenceDataImport
        {
            Mode = ReferenceDataImportMode.Add,
            Columns = CodeLabelRank,
            Rows = [new ReferenceDataImportRow(1, ["FI", "Suomi", null])],
            HasMoreRows = true,
        };

        var empty = await Imports.ImportAsync(countries.Id, none);
        var tooMany = await Imports.ImportAsync(countries.Id, cut);

        // Replacing everything with nothing would empty the reference, which no import does.
        Assert.False(empty.Imported);
        Assert.Equal("No rows were given.", Assert.Single(empty.Problems).Message);
        Assert.False(tooMany.Imported);
        Assert.Equal(
            "More than 100,000 rows were given. One import takes at most 100,000 rows.",
            Assert.Single(tooMany.Problems).Message);
        Assert.Equal(new object?[][] { ["NO", "Norge", 1], ["SE", "Sweden", 2] }, await CountriesAsync(countries));
    }

    [Fact]
    public async Task OnlySoManyProblemsAreListedAndTheAnswerSaysThatThereMayBeMore()
    {
        var countries = await CreateCountriesAsync();
        var rows = Enumerable.Range(1, 150).Select(number => new string?[] { $"C{number}", "label", "not a number" }).ToArray();

        var result = await Imports.CheckAsync(countries.Id, Import(ReferenceDataImportMode.Add, CodeLabelRank, rows));

        Assert.Equal(150, result.Rows);
        Assert.Equal(ReferenceDataImportResult.MaxProblems, result.Problems.Count);
        Assert.True(result.HasMoreProblems);
        Assert.Equal(Enumerable.Range(1, 100).Select(line => (int?)line), result.Problems.Select(problem => problem.Line));
    }

    [Fact]
    public async Task AProblemOfTheTextARowWasReadFromIsOnTheLineOfTheText()
    {
        var countries = await CreateCountriesAsync();
        var import = ReferenceDataImport.FromText(
            ReferenceDataImportMode.AddOrChange,
            "code;label;rank\nNO;\"Norway; the\nkingdom\";1\n\nSE;Sweden;two\nDK;Denmark;3\n");

        var check = await Imports.CheckAsync(countries.Id, import);
        var problem = Assert.Single(check.Problems);

        Assert.Equal(3, check.Rows);
        Assert.Equal((5, "rank"), (problem.Line, problem.Column));
    }

    [Fact]
    public async Task ARowOfAFileIsOnALineAndARowThatWasTypedHasAPlaceAndEmptyRowsAreNoRows()
    {
        var countries = await CreateCountriesAsync();
        var file = ReferenceDataImport.FromText(
            ReferenceDataImportMode.Add, "code,label,rank\nNO,Norway,1\n\n,,\nSE,Sweden,2\nNO,Norge,3\n");
        var typed = ReferenceDataImport.FromCells(
            ReferenceDataImportMode.Add,
            CodeLabelRank,
            [["NO", "Norway", "1"], [null, null, null], null, ["SE", "Sweden", "2"], ["NO", "Norge", "3"]]);

        var ofFile = Assert.Single((await Imports.CheckAsync(countries.Id, file)).Problems);
        var ofTyped = Assert.Single((await Imports.CheckAsync(countries.Id, typed)).Problems);

        // The rows that hold nothing are passed over, and the others are still where they were given.
        Assert.Equal(3, file.Rows.Count);
        Assert.Equal((6, "The row has the same key as the row on line 2: code = NO."), (ofFile.Line, ofFile.Message));
        Assert.Equal(new[] { 1, 4, 5 }, typed.Rows.Select(row => row.Line));
        Assert.Equal((5, "The row has the same key as row 1: code = NO."), (ofTyped.Line, ofTyped.Message));
    }

    [Fact]
    public async Task TheTextOfAFileIsImported()
    {
        var countries = await CreateNorwayAndSwedenAsync();
        var import = ReferenceDataImport.FromText(
            ReferenceDataImportMode.Replace,
            "code,label,rank,valid_from\r\nNO,\"Norway, the kingdom\",1,2026-03-31\r\nFI,Suomi,,\r\n");

        var result = await Imports.ImportAsync(countries.Id, import);

        Assert.True(result.Imported);
        AssertCounts(result, added: 1, changed: 1, unchanged: 0, removed: 1);
        Assert.Equal(
            new object?[][] { ["FI", "Suomi", null, null], ["NO", "Norway, the kingdom", 1, new DateOnly(2026, 3, 31)] },
            await RowsAsync(countries.Table, "code", "label", "rank", "valid_from"));
    }

    [Fact]
    public async Task AnImportIntoAReferenceThatDoesNotExistFails()
    {
        var import = Import(ReferenceDataImportMode.Add, CodeLabelRank, ["NO", "Norway", "1"]);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Imports.CheckAsync(Unique("nope"), import));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Imports.ImportAsync(Unique("nope"), import));
    }

    // What counts as the same row

    [Fact]
    public async Task ARowIsFoundAsItWasGivenHoweverItsValuesAreWritten()
    {
        var kinds = new ReferenceData
        {
            Id = Unique("ref"),
            Columns =
            [
                new SqlColumn { Name = new("id"), DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = new("label"), DataKind = SqlDataKind.String },
                new SqlColumn { Name = new("amount"), DataKind = SqlDataKind.Decimal, Precision = 10, Scale = 2 },
                new SqlColumn { Name = new("flag"), DataKind = SqlDataKind.Boolean },
                new SqlColumn { Name = new("small"), DataKind = SqlDataKind.Int16 },
                new SqlColumn { Name = new("big"), DataKind = SqlDataKind.Int64 },
                new SqlColumn { Name = new("ratio"), DataKind = SqlDataKind.Float64 },
                new SqlColumn { Name = new("day"), DataKind = SqlDataKind.Date },
                new SqlColumn { Name = new("clock"), DataKind = SqlDataKind.Time },
                new SqlColumn { Name = new("moment"), DataKind = SqlDataKind.DateTime },
                new SqlColumn { Name = new("instant"), DataKind = SqlDataKind.DateTimeOffset },
                new SqlColumn { Name = new("uid"), DataKind = SqlDataKind.Uuid },
                new SqlColumn { Name = new("bytes"), DataKind = SqlDataKind.Binary },
                new SqlColumn { Name = new("details"), DataKind = SqlDataKind.JSON },
            ],
            KeyColumns = [new("id")],
        };
        await References.CreateAsync(kinds);
        var columns = ColumnNames(kinds.Columns);
        string?[] asGiven =
        [
            "1", "Norway", "1.50", "true", "7", "9000000000", "0.25", "2026-01-05", "13:45:30", "2026-01-05T10:00:00",
            "2026-01-05T10:00:00Z", "0f8fad5b-d9cb-469f-a165-70867728950e", "AQID", "{\"b\": 2, \"a\": [1, 2]}",
        ];
        string?[] writtenDifferently =
        [
            " 1 ", "Norway", "1.5", "TRUE", "07", "9000000000", "2.5E-1", "2026-01-05", "13:45:30.0", "2026-01-05 10:00",
            "2026-01-05T12:00:00+02:00", "0F8FAD5B-D9CB-469F-A165-70867728950E", "AQID", "{\"a\":[1,2],\"b\":2}",
        ];

        var first = await Imports.ImportAsync(kinds.Id, Import(ReferenceDataImportMode.Add, columns, asGiven));
        var again = await Imports.ImportAsync(kinds.Id, Import(ReferenceDataImportMode.AddOrChange, columns, writtenDifferently));

        AssertCounts(first, added: 1, changed: 0, unchanged: 0, removed: 0);
        AssertCounts(again, added: 0, changed: 0, unchanged: 1, removed: 0);
        Assert.Equal(1, await ChangeCountAsync(kinds));
    }

    [Theory]
    [InlineData("label", "norway")]
    [InlineData("label", "Norway ")]
    [InlineData("label", null)]
    [InlineData("amount", "1.51")]
    [InlineData("flag", "false")]
    [InlineData("day", "2026-01-06")]
    [InlineData("instant", "2026-01-05T10:00:00+02:00")]
    [InlineData("details", "{\"a\": [2, 1], \"b\": 2}")]
    public async Task ARowWithOneValueThatDiffersIsChanged(string column, string? value)
    {
        var kinds = new ReferenceData
        {
            Id = Unique("ref"),
            Columns =
            [
                new SqlColumn { Name = new("id"), DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = new("label"), DataKind = SqlDataKind.String },
                new SqlColumn { Name = new("amount"), DataKind = SqlDataKind.Decimal, Precision = 10, Scale = 2 },
                new SqlColumn { Name = new("flag"), DataKind = SqlDataKind.Boolean },
                new SqlColumn { Name = new("day"), DataKind = SqlDataKind.Date },
                new SqlColumn { Name = new("instant"), DataKind = SqlDataKind.DateTimeOffset },
                new SqlColumn { Name = new("details"), DataKind = SqlDataKind.JSON },
            ],
            KeyColumns = [new("id")],
        };
        await References.CreateAsync(kinds);
        var columns = ColumnNames(kinds.Columns);
        string?[] row = ["1", "Norway", "1.50", "true", "2026-01-05", "2026-01-05T10:00:00Z", "{\"a\": [1, 2], \"b\": 2}"];
        await Imports.ImportAsync(kinds.Id, Import(ReferenceDataImportMode.Add, columns, row));
        row[Array.IndexOf(columns, column)] = value;

        // A change that is only in capitals, or in the spaces at the end, is a change like any other.
        var result = await Imports.ImportAsync(kinds.Id, Import(ReferenceDataImportMode.AddOrChange, columns, row));

        AssertCounts(result, added: 0, changed: 1, unchanged: 0, removed: 0);
        Assert.Equal(2, await ChangeCountAsync(kinds));
    }

    [Fact]
    public async Task AKeyOfSeveralColumnsIsMatchedAsAWhole()
    {
        var prices = new ReferenceData
        {
            Id = Unique("ref"),
            Columns =
            [
                new SqlColumn { Name = new("region"), DataKind = SqlDataKind.String, IsNullable = false },
                new SqlColumn { Name = new("year"), DataKind = SqlDataKind.Int16, IsNullable = false },
                new SqlColumn { Name = new("price"), DataKind = SqlDataKind.Decimal, Precision = 10, Scale = 2 },
            ],
            KeyColumns = [new("region"), new("year")],
        };
        await References.CreateAsync(prices);
        string[] columns = ["region", "year", "price"];
        await Imports.ImportAsync(prices.Id, Import(
            ReferenceDataImportMode.Add, columns, ["north", "2025", "1"], ["north", "2026", "2"], ["south", "2025", "3"]));

        var duplicate = await Imports.CheckAsync(prices.Id, Import(
            ReferenceDataImportMode.AddOrChange, columns, ["north", "2025", "1"], ["south", "2026", "4"], ["north", "2025", "9"]));
        var result = await Imports.ImportAsync(prices.Id, Import(
            ReferenceDataImportMode.Replace, columns, ["north", "2025", "1.00"], ["north", "2026", "2.5"], ["south", "2026", "4"]));

        Assert.Equal(
            "The row has the same key as row 1: region = north, year = 2025.",
            Assert.Single(duplicate.Problems).Message);
        AssertCounts(result, added: 1, changed: 1, unchanged: 1, removed: 1);
        Assert.Equal(
            new object?[][] { ["north", (short)2025, 1m], ["north", (short)2026, 2.5m], ["south", (short)2026, 4m] },
            await RowsAsync(prices.Table, columns));
    }

    // An identity key

    [Fact]
    public async Task RowsOfAReferenceWhoseKeyTheDatabaseFillsInCanOnlyBeAdded()
    {
        var notes = new ReferenceData
        {
            Id = Unique("ref"),
            Columns =
            [
                new SqlColumn { Name = new("id"), DataKind = SqlDataKind.Int64, IsNullable = false, IsIdentity = true },
                new SqlColumn { Name = new("label"), DataKind = SqlDataKind.String, IsNullable = false },
            ],
            KeyColumns = [new("id")],
        };
        await References.CreateAsync(notes);
        var rows = new[] { new string?[] { "one" }, new string?[] { "two" } };

        var named = await Imports.CheckAsync(notes.Id, Import(ReferenceDataImportMode.Add, ["id", "label"], ["1", "one"]));
        var changing = await Imports.CheckAsync(notes.Id, Import(ReferenceDataImportMode.AddOrChange, ["label"], rows));
        var replacing = await Imports.ImportAsync(notes.Id, Import(ReferenceDataImportMode.Replace, ["label"], rows));
        var check = await Imports.CheckAsync(notes.Id, Import(ReferenceDataImportMode.Add, ["label"], rows));
        var added = await Imports.ImportAsync(notes.Id, Import(ReferenceDataImportMode.Add, ["label"], rows));
        var addedAgain = await Imports.ImportAsync(notes.Id, Import(ReferenceDataImportMode.Add, ["label"], rows));

        Assert.Equal((null, "id"), Places(named).Single());
        Assert.Contains("is an identity column, which the database fills in", named.Problems[0].Message);
        Assert.Equal((null, "id"), Places(changing).Single());
        Assert.Contains("can only be added", changing.Problems[0].Message);
        Assert.False(replacing.Imported);
        AssertCounts(check, added: 2, changed: 0, unchanged: 0, removed: 0);
        AssertCounts(added, added: 2, changed: 0, unchanged: 0, removed: 0);
        AssertCounts(addedAgain, added: 2, changed: 0, unchanged: 0, removed: 0);

        // A check writes nothing, so it uses up none of the numbers the database gives out.
        Assert.Equal(
            new object?[][] { [1L, "one"], [2L, "two"], [3L, "one"], [4L, "two"] },
            await RowsAsync(notes.Table, "id", "label"));
    }

    // Many rows

    [Fact]
    public async Task MoreRowsThanOneCommandTakesAreImportedAsOneUnit()
    {
        var countries = await CreateCountriesAsync();
        string?[] Row(int number, string label) => [$"C{number:D5}", label, number.ToString()];
        var all = Enumerable.Range(1, 2500).Select(number => Row(number, $"label {number}")).ToArray();

        var added = await Imports.ImportAsync(countries.Id, Import(ReferenceDataImportMode.Add, CodeLabelRank, all));

        Assert.True(added.Imported);
        AssertCounts(added, added: 2500, changed: 0, unchanged: 0, removed: 0);
        Assert.Equal(2500, (await Controller.QueryAsync(new GetRowsQuery(countries.Table, 1))).TotalRowCount);

        // Three rows are given another label, two are new, and the others come as they are.
        var next = all.Select(row => row.ToArray()).ToList();
        foreach (var at in new[] { 0, 1200, 2499 })
        {
            next[at][1] = "changed";
        }

        next.Add(Row(2501, "new"));
        next.Add(Row(2502, "new"));
        var changed = await Imports.ImportAsync(
            countries.Id, Import(ReferenceDataImportMode.AddOrChange, CodeLabelRank, [.. next]));

        Assert.True(changed.Imported);
        AssertCounts(changed, added: 2, changed: 3, unchanged: 2497, removed: 0);
        Assert.Equal(2505, await ChangeCountAsync(countries));

        // Ten rows are given and nothing else is to stay, so the others go, over several commands.
        var replaced = await Imports.ImportAsync(
            countries.Id, Import(ReferenceDataImportMode.Replace, CodeLabelRank, [.. next.Take(10)]));

        Assert.True(replaced.Imported);
        AssertCounts(replaced, added: 0, changed: 0, unchanged: 10, removed: 2492);
        Assert.Equal(10, (await CountriesAsync(countries)).Length);
        Assert.Equal(2505 + 2492, await ChangeCountAsync(countries));
    }

    [Fact]
    public async Task AnImportTheDatabaseRefusesBringsInNothingAndSaysWhy()
    {
        var countries = await CreateNorwayAndSwedenAsync();
        var cities = new SqlObjectName("warehouse", Unique("cities"));
        var foreignKey = Unique("fk_country");
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = cities,
            Columns =
            [
                new SqlColumn { Name = new("city"), DataKind = SqlDataKind.String, IsNullable = false },
                new SqlColumn { Name = new("country"), DataKind = SqlDataKind.String },
            ],
            KeyColumns = [new("city")],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = foreignKey,
                    Columns = [new("country")],
                    ReferencedTable = countries.Table,
                    ReferencedColumns = [new("code")],
                },
            ],
        }));
        await Controller.ExecuteAsync(new InsertRowsCommand(cities, Names("city", "country"), [["Stockholm", "SE"]]));
        var import = Import(ReferenceDataImportMode.Replace, CodeLabelRank, ["NO", "Norway", "1"], ["FI", "Suomi", null]);

        // What only the database can refuse is found when the import is made, not when it is checked.
        var check = await Imports.CheckAsync(countries.Id, import);
        var result = await Imports.ImportAsync(countries.Id, import);

        AssertCounts(check, added: 1, changed: 1, unchanged: 0, removed: 1);
        Assert.False(result.Imported);
        var problem = Assert.Single(result.Problems);
        Assert.Equal((null, null), (problem.Line, problem.Column));
        Assert.Equal(
            $"Cannot remove rows of reference.{countries.Id} because rows of {cities.Schema}.{cities.Name} refer to " +
            "them through country.",
            problem.Message);
        Assert.Equal((0, 0, 0, 0), (result.Added, result.Changed, result.Unchanged, result.Removed));
        Assert.Equal(new object?[][] { ["NO", "Norge", 1], ["SE", "Sweden", 2] }, await CountriesAsync(countries));
        Assert.Equal(new[] { "created NO", "created SE" }, await ChangesAsync(countries));
    }

    // Shapes

    [Fact]
    public async Task ShapesAreImportedAsTheyAreWrittenAndOneThatIsWrittenAnotherWayIsTheSameShape()
    {
        var places = new ReferenceData
        {
            Id = Unique("ref"),
            Columns =
            [
                new SqlColumn { Name = new("code"), DataKind = SqlDataKind.String, IsNullable = false },
                new SqlColumn { Name = new("spot"), DataKind = SqlDataKind.Geography },
                new SqlColumn { Name = new("plan"), DataKind = SqlDataKind.Geometry },
            ],
            KeyColumns = [new("code")],
        };
        await References.CreateAsync(places);
        string[] columns = ["code", "spot", "plan"];
        await Controller.ExecuteAsync(new InsertRowsCommand(
            places.Table, Names(columns), [["RTM", "POINT (4.47917 51.9225)", "POINT (1 2)"]]));

        // Other capitals, other spaces, and an area whose ring runs the other way round.
        var import = Import(
            ReferenceDataImportMode.AddOrChange,
            columns,
            ["RTM", " point(4.47917  51.9225) ", "POINT(1 2)"],
            ["ARA", "POLYGON((4 51,4 52,5 52,5 51,4 51))", "SRID=28992;LINESTRING(0 0,3 4)"],
            ["LYS", "", null]);

        var check = await Imports.CheckAsync(places.Id, import);
        var first = await Imports.ImportAsync(places.Id, import);
        var second = await Imports.ImportAsync(places.Id, import);

        AssertCounts(check, added: 2, changed: 0, unchanged: 1, removed: 0);
        AssertCounts(first, added: 2, changed: 0, unchanged: 1, removed: 0);
        AssertCounts(second, added: 0, changed: 0, unchanged: 3, removed: 0);
        Assert.Equal(
            new object?[][]
            {
                ["ARA", "POLYGON ((4 51, 5 51, 5 52, 4 52, 4 51))", "SRID=28992;LINESTRING (0 0, 3 4)"],
                ["LYS", null, null],
                ["RTM", "POINT (4.47917 51.9225)", "POINT (1 2)"],
            },
            await RowsAsync(places.Table, columns));

        // A cell that is no shape is said with its line and column, and nothing is imported.
        var bad = await Imports.ImportAsync(
            places.Id, Import(ReferenceDataImportMode.AddOrChange, columns, ["NEW", "POINT (1 2)", null], ["BAD", "4.4, 51.9", null]));
        Assert.False(bad.Imported);
        Assert.Equal([(2, "spot")], Places(bad));
        Assert.Contains("written like POINT (4.47917 51.9225)", Assert.Single(bad.Problems).Message);
        Assert.Equal(3, (await RowsAsync(places.Table, "code")).Length);
    }
}
