using AbcDw.Engine.ContractTests;
using Xunit;

namespace AbcDw.Engine.Postgres.Tests;

/// <summary>
/// Behaviour specific to PostgreSQL: a text column that is indexed after its table was created
/// keeps its size, and columns made outside ABCDw read back with the sizes they have.
/// </summary>
public sealed class PostgresEngineColumnSizeTests(PostgresFixture postgres)
{
    private static SqlColumn Text(string name, int? maxLength = null) =>
        new() { Name = new(name), DataKind = SqlDataKind.String, MaxLength = maxLength };

    private async Task<Dictionary<string, SqlColumn>> ColumnsAsync(SqlObjectName table)
    {
        var read = await postgres.Controller.QueryAsync(new GetTableQuery(table));
        return read!.Columns.ToDictionary(column => column.Name.Name);
    }

    [Fact]
    public async Task TextColumnIndexedOrGivenAForeignKeyLaterKeepsHavingNoMaxLength()
    {
        // PostgreSQL can index text of any length, and cannot change the type of a column that
        // a view reads. So the column is left alone, where SQL Server has to give it a size.
        var countries = new SqlObjectName("warehouse", SqlEngineFixture.Unique("countries"));
        await postgres.Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = countries,
            Columns = [Text("code", 3)],
            KeyColumns = [new("code")],
        }));
        var cities = new SqlObjectName("warehouse", SqlEngineFixture.Unique("cities"));
        await postgres.Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = cities,
            Columns = [Text("city"), Text("country")],
        }));
        var view = new SqlObjectName("transform", SqlEngineFixture.Unique("v_cities"));
        await postgres.Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = view,
            Definition = $"SELECT city, country FROM {cities.Schema}.{cities.Name}",
        }));

        await postgres.Controller.ExecuteAsync(new CreateIndexCommand(
            cities, new SqlIndex { Name = SqlEngineFixture.Unique("ix"), KeyColumns = [new SqlSort(new("city"))] }));
        await postgres.Controller.ExecuteAsync(new CreateForeignKeyCommand(cities, new SqlForeignKey
        {
            Name = SqlEngineFixture.Unique("fk"),
            Columns = [new("country")],
            ReferencedTable = countries,
            ReferencedColumns = [new("code")],
        }));

        var columns = await ColumnsAsync(cities);
        Assert.Null(columns["city"].MaxLength);
        Assert.Null(columns["country"].MaxLength);
        await postgres.InsertRowsAsync(cities, ["city", "country"], [new string('x', 451), null]);
    }

    [Fact]
    public async Task ColumnsMadeOutsideTheModelReadBackWithTheSizesTheyHave()
    {
        var name = new SqlObjectName("warehouse", SqlEngineFixture.Unique("sizes"));
        await postgres.ExecuteAsync(
            $"""
            CREATE TABLE "{name.Schema}"."{name.Name}" (
                any_number numeric, whole numeric(12), exact numeric(10, 2),
                any_text text, any_varchar varchar, short varchar(20), padded char(2), id bigint);
            """);

        var columns = await ColumnsAsync(name);

        // A numeric with no precision holds any number of digits, which the model says by saying nothing.
        Assert.Equal((null, null), (columns["any_number"].Precision, columns["any_number"].Scale));
        Assert.Equal((12, 0), (columns["whole"].Precision, columns["whole"].Scale));
        Assert.Equal((10, 2), (columns["exact"].Precision, columns["exact"].Scale));
        Assert.Null(columns["any_text"].MaxLength);
        Assert.Null(columns["any_varchar"].MaxLength);
        Assert.Equal(20, columns["short"].MaxLength);
        Assert.Equal(2, columns["padded"].MaxLength);
        Assert.Equal((null, null, null), (columns["id"].MaxLength, columns["id"].Precision, columns["id"].Scale));

        // A value is checked against the size the column has, and not at all when it has none.
        await postgres.InsertRowsAsync(name, ["any_number", "short"], [0.123456789012345678m, "fits"]);
        await Assert.ThrowsAsync<ArgumentException>(
            () => postgres.InsertRowsAsync(name, ["exact"], [1.239m]));
        await Assert.ThrowsAsync<ArgumentException>(
            () => postgres.InsertRowsAsync(name, ["short"], [new string('x', 21)]));
    }
}
