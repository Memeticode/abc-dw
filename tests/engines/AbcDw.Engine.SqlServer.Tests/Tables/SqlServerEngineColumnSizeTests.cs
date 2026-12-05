using AbcDw.Engine.ContractTests;
using Xunit;

namespace AbcDw.Engine.SqlServer.Tests;

/// <summary>
/// Behaviour specific to SQL Server: a text column that is given a foreign key after its table
/// was created is given the size of the column it refers to, and columns made outside ABCDw
/// read back with the sizes they have.
/// </summary>
public sealed class SqlServerEngineColumnSizeTests(SqlServerFixture sqlServer)
{
    private static SqlColumn Text(string name, int? maxLength = null) =>
        new() { Name = new(name), DataKind = SqlDataKind.String, MaxLength = maxLength };

    private async Task<Dictionary<string, SqlColumn>> ColumnsAsync(SqlObjectName table)
    {
        var read = await sqlServer.Controller.QueryAsync(new GetTableQuery(table));
        return read!.Columns.ToDictionary(column => column.Name.Name);
    }

    [Fact]
    public async Task TextColumnGivenAForeignKeyLaterGetsTheSizeOfTheColumnItRefersTo()
    {
        // SQL Server wants both columns of a foreign key to be the same size, and lets a column
        // that a view reads be resized.
        var countries = new SqlObjectName("warehouse", SqlEngineFixture.Unique("countries"));
        await sqlServer.Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = countries,
            Columns = [Text("code", 3)],
            KeyColumns = [new("code")],
        }));
        await sqlServer.InsertRowsAsync(countries, ["code"], ["NO"]);
        var cities = new SqlObjectName("warehouse", SqlEngineFixture.Unique("cities"));
        await sqlServer.Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = cities,
            Columns = [Text("city"), Text("country")],
        }));
        await sqlServer.InsertRowsAsync(cities, ["city", "country"], ["Oslo", "NO"]);
        var view = new SqlObjectName("transform", SqlEngineFixture.Unique("v_cities"));
        await sqlServer.Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = view,
            Definition = $"SELECT city, country FROM {cities.Schema}.{cities.Name}",
        }));

        await sqlServer.Controller.ExecuteAsync(new CreateForeignKeyCommand(cities, new SqlForeignKey
        {
            Name = SqlEngineFixture.Unique("fk"),
            Columns = [new("country")],
            ReferencedTable = countries,
            ReferencedColumns = [new("code")],
        }));

        var columns = await ColumnsAsync(cities);
        Assert.Equal(3, columns["country"].MaxLength);
        Assert.Null(columns["city"].MaxLength);
        var error = await Assert.ThrowsAsync<ArgumentException>(
            () => sqlServer.InsertRowsAsync(cities, ["city", "country"], ["Bergen", "NORWAY"]));
        Assert.Contains("at most 3", error.Message);
    }

    [Fact]
    public async Task ForeignKeyAddedLaterFailsAndChangesNothingWhenAValueIsLongerThanTheColumnItRefersTo()
    {
        var countries = new SqlObjectName("warehouse", SqlEngineFixture.Unique("countries"));
        await sqlServer.Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = countries,
            Columns = [Text("code", 3)],
            KeyColumns = [new("code")],
        }));
        var cities = new SqlObjectName("warehouse", SqlEngineFixture.Unique("cities"));
        await sqlServer.Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = cities,
            Columns = [Text("country")],
        }));
        await sqlServer.InsertRowsAsync(cities, ["country"], ["NORWAY"]);
        var foreignKey = new SqlForeignKey
        {
            Name = SqlEngineFixture.Unique("fk"),
            Columns = [new("country")],
            ReferencedTable = countries,
            ReferencedColumns = [new("code")],
        };

        await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(
            () => sqlServer.Controller.ExecuteAsync(new CreateForeignKeyCommand(cities, foreignKey)));

        Assert.Null(await sqlServer.Controller.QueryAsync(new GetForeignKeyQuery(cities, foreignKey.Name)));
        Assert.Null((await ColumnsAsync(cities))["country"].MaxLength);
    }

    [Fact]
    public async Task ColumnsMadeOutsideTheModelReadBackWithTheSizesTheyHave()
    {
        var name = new SqlObjectName("warehouse", SqlEngineFixture.Unique("sizes"));
        await sqlServer.ExecuteAsync(
            $"""
            CREATE TABLE [{name.Schema}].[{name.Name}] (
                whole decimal(12), exact numeric(10, 2), cash money,
                any_text nvarchar(max), short nvarchar(20), narrow varchar(30), padded nchar(2), id bigint);
            """);

        var columns = await ColumnsAsync(name);

        Assert.Equal((12, 0), (columns["whole"].Precision, columns["whole"].Scale));
        Assert.Equal((10, 2), (columns["exact"].Precision, columns["exact"].Scale));
        Assert.Equal((19, 4), (columns["cash"].Precision, columns["cash"].Scale));
        Assert.Null(columns["any_text"].MaxLength);
        Assert.Equal(20, columns["short"].MaxLength);
        Assert.Equal(30, columns["narrow"].MaxLength);
        Assert.Equal(2, columns["padded"].MaxLength);
        Assert.Equal((null, null, null), (columns["id"].MaxLength, columns["id"].Precision, columns["id"].Scale));
    }
}
