using AbcDw.Engine.ContractTests;
using Xunit;

namespace AbcDw.Engine.SqlServer.Tests;

/// <summary>
/// Behaviour specific to SQL Server: as most of its databases are set up, two keys of text
/// that differ only in their capitals are one key. An import does not take it on itself to
/// say which of the two spellings is meant.
/// </summary>
public sealed class SqlServerEngineReferenceDataImportTests(SqlServerFixture sqlServer)
{
    private static readonly SqlColumnName[] CodeAndLabel = [new("code"), new("label")];

    private async Task<ReferenceData> CreateCountriesAsync()
    {
        var countries = new ReferenceData
        {
            Id = SqlEngineFixture.Unique("ref"),
            Columns =
            [
                new SqlColumn { Name = new("code"), DataKind = SqlDataKind.String, IsNullable = false },
                new SqlColumn { Name = new("label"), DataKind = SqlDataKind.String },
            ],
            KeyColumns = [new("code")],
        };
        await new ReferenceDataController(sqlServer.Controller).CreateAsync(countries);
        return countries;
    }

    private static ReferenceDataImport Import(ReferenceDataImportMode mode, params string?[][] rows) => new()
    {
        Mode = mode,
        Columns = ["code", "label"],
        Rows = rows.Select((cells, index) => new ReferenceDataImportRow(index + 1, cells)).ToArray(),
    };

    private async Task<object?[][]> RowsAsync(ReferenceData countries) =>
        (await sqlServer.Controller.QueryAsync(new GetRowsQuery(countries.Table, GetRowsQuery.MaxLimit)))
            .Rows.Select(row => row.ToArray()).ToArray();

    [Fact]
    public async Task ARowWhoseKeyTheReferenceHoldsInOtherCapitalsIsNotBroughtInAndTheImportSaysWhichRowThatIs()
    {
        var countries = await CreateCountriesAsync();
        await sqlServer.Controller.ExecuteAsync(new InsertRowsCommand(countries.Table, CodeAndLabel, [["NO", "Norge"]]));
        var imports = new ReferenceDataImportController(sqlServer.Controller);

        var check = await imports.CheckAsync(
            countries.Id, Import(ReferenceDataImportMode.AddOrChange, ["no", "Norway"], ["SE", "Sweden"]));
        var changing = await imports.ImportAsync(
            countries.Id, Import(ReferenceDataImportMode.AddOrChange, ["no", "Norway"], ["SE", "Sweden"]));
        var adding = await imports.ImportAsync(
            countries.Id, Import(ReferenceDataImportMode.Add, ["no", "Norway"], ["SE", "Sweden"]));

        foreach (var result in new[] { check, changing, adding })
        {
            Assert.False(result.Imported);
            var problem = Assert.Single(result.Problems);
            Assert.Null(problem.Line);
            Assert.Equal(
                "The reference holds a row with code = NO, which the database takes for the same key as that of a row " +
                "given, though it is written differently there. Write the key as the reference holds it.",
                problem.Message);
        }

        Assert.Equal(new object?[][] { ["NO", "Norge"] }, await RowsAsync(countries));
    }

    [Fact]
    public async Task RowsGivenWhoseKeysDifferOnlyInCapitalsAreRefusedByTheDatabaseAndNoneIsBroughtIn()
    {
        var countries = await CreateCountriesAsync();
        var imports = new ReferenceDataImportController(sqlServer.Controller);

        // They are two keys as far as their text goes, so only the database finds them to be one.
        var result = await imports.ImportAsync(
            countries.Id, Import(ReferenceDataImportMode.AddOrChange, ["NO", "Norway"], ["SE", "Sweden"], ["no", "Norge"]));

        Assert.False(result.Imported);
        Assert.NotEmpty(result.Problems);
        Assert.Empty(await RowsAsync(countries));
    }
}
