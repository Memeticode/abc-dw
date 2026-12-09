using AbcDw.Engine.ContractTests;
using Xunit;

namespace AbcDw.Engine.Postgres.Tests;

/// <summary>
/// Behaviour specific to PostgreSQL: two keys of text that differ only in their capitals are
/// two keys, so an import brings in a row for each.
/// </summary>
public sealed class PostgresEngineReferenceDataImportTests(PostgresFixture postgres)
{
    [Fact]
    public async Task ARowWhoseKeyDiffersFromOneThatIsThereOnlyInItsCapitalsIsAddedBesideIt()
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
        await new ReferenceDataController(postgres.Controller).CreateAsync(countries);
        await postgres.Controller.ExecuteAsync(
            new InsertRowsCommand(countries.Table, [new("code"), new("label")], [["NO", "Norge"]]));

        var result = await new ReferenceDataImportController(postgres.Controller).ImportAsync(countries.Id, new ReferenceDataImport
        {
            Mode = ReferenceDataImportMode.AddOrChange,
            Columns = ["code", "label"],
            Rows = [new ReferenceDataImportRow(1, ["no", "Norway"]), new ReferenceDataImportRow(2, ["NO", "Norge"])],
        });

        Assert.True(result.Imported);
        Assert.Empty(result.Problems);
        Assert.Equal((1, 0, 1), (result.Added, result.Changed, result.Unchanged));
        var rows = await postgres.Controller.QueryAsync(new GetRowsQuery(countries.Table, GetRowsQuery.MaxLimit));
        Assert.Equal(
            new object?[][] { ["NO", "Norge"], ["no", "Norway"] },
            rows.Rows.Select(row => row.ToArray()).OrderBy(row => (string)row[0]!, StringComparer.Ordinal).ToArray());
    }
}
