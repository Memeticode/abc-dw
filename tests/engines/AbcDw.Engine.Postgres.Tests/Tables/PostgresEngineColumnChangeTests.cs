using AbcDw.Engine.ContractTests;
using Xunit;

namespace AbcDw.Engine.Postgres.Tests;

/// <summary>
/// Behaviour specific to PostgreSQL when columns are changed: a materialized view reads
/// columns like any view, and a text column that was indexed after its table was created,
/// which PostgreSQL leaves without a max length, cannot be given one while it is indexed.
/// </summary>
public sealed class PostgresEngineColumnChangeTests(PostgresFixture postgres)
{
    private ISqlDbController Controller => postgres.Controller;

    private static SqlColumn Text(string name, int? maxLength = null) =>
        new() { Name = new(name), DataKind = SqlDataKind.String, MaxLength = maxLength };

    private async Task<SqlObjectName> CreateCountriesAsync()
    {
        var table = new SqlObjectName("warehouse", SqlEngineFixture.Unique("countries"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = table,
            Columns = [Text("code", 3), Text("label"), Text("notes")],
            KeyColumns = [new("code")],
        }));
        await postgres.InsertRowsAsync(table, ["code", "label", "notes"], ["NO", "Norway", "Fjords"]);
        return table;
    }

    private async Task<SqlColumn> ColumnAsync(SqlObjectName table, string name) =>
        (await Controller.QueryAsync(new GetTableQuery(table)))!.Columns.Single(column => column.Name.Name == name);

    private Task ChangeAsync(SqlObjectName table, string column, SqlColumn to) =>
        Controller.ExecuteAsync(new AlterTableCommand(table) { ChangeColumns = [new SqlColumnChange(new(column), to)] });

    [Fact]
    public async Task MaterializedViewCountsAsAViewThatReadsAColumn()
    {
        var table = await CreateCountriesAsync();
        var view = new SqlObjectName("transform", SqlEngineFixture.Unique("m_countries"));
        await postgres.ExecuteAsync(
            $"""CREATE MATERIALIZED VIEW "{view.Schema}"."{view.Name}" AS SELECT code, label FROM "{table.Schema}"."{table.Name}";""");

        var renamed = await Assert.ThrowsAsync<InvalidOperationException>(() => ChangeAsync(table, "label", Text("name")));
        var dropped = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new AlterTableCommand(table) { DropColumns = [new("label")] }));
        await ChangeAsync(table, "notes", Text("remarks", 100));

        Assert.Equal(
            $"Column 'label' of {table.Schema}.{table.Name} cannot be renamed because view {view.Schema}.{view.Name} reads it.",
            renamed.Message);
        Assert.Contains($"label ({view.Schema}.{view.Name})", dropped.Message);
        Assert.Equal(100, (await ColumnAsync(table, "remarks")).MaxLength);
    }

    [Fact]
    public async Task TextColumnIndexedLaterCanBeRenamedButNotGivenAMaxLengthWhileItIsIndexed()
    {
        // PostgreSQL left the column without a max length when the index was added. Giving it
        // one now would not make it longer, which is all an indexed column can be made.
        var table = await CreateCountriesAsync();
        var index = SqlEngineFixture.Unique("ix_label");
        await Controller.ExecuteAsync(
            new CreateIndexCommand(table, new SqlIndex { Name = index, KeyColumns = [new SqlSort(new("label"))] }));
        Assert.Null((await ColumnAsync(table, "label")).MaxLength);

        await ChangeAsync(table, "label", Text("name"));
        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => ChangeAsync(table, "name", Text("name", SqlColumnRules.MaxIndexedLength)));

        Assert.Equal(
            $"Column 'name' of {table.Schema}.{table.Name} is part of the index ordered by name, so it can only be " +
            "renamed or given a larger max length.",
            refusal.Message);
        var read = await Controller.QueryAsync(new GetIndexQuery(table, index));
        Assert.Equal(new[] { new SqlSort(new("name")) }, read!.KeyColumns);

        await Controller.ExecuteAsync(new DropIndexCommand(table, index));
        await ChangeAsync(table, "name", Text("name", 40));
        Assert.Equal(40, (await ColumnAsync(table, "name")).MaxLength);
    }

    [Fact]
    public async Task NumericColumnMadeWithNoPrecisionIsHeldToTheOneItIsGiven()
    {
        // A numeric column made outside ABCDw can hold any number of digits, and reads back
        // with no precision. Given one, it is checked like a column that had more room.
        var table = new SqlObjectName("warehouse", SqlEngineFixture.Unique("amounts"));
        await postgres.ExecuteAsync(
            $"""
            CREATE TABLE "{table.Schema}"."{table.Name}" (id bigint PRIMARY KEY, amount numeric);
            INSERT INTO "{table.Schema}"."{table.Name}" VALUES (1, 1.5), (2, 0.125), (3, 12345);
            """);
        SqlColumn Amount(int precision, int scale) =>
            new() { Name = new("amount"), DataKind = SqlDataKind.Decimal, Precision = precision, Scale = scale };

        var decimals = await Assert.ThrowsAsync<InvalidOperationException>(() => ChangeAsync(table, "amount", Amount(8, 2)));
        var digits = await Assert.ThrowsAsync<InvalidOperationException>(() => ChangeAsync(table, "amount", Amount(7, 3)));
        await ChangeAsync(table, "amount", Amount(8, 3));

        Assert.Contains("cannot become Decimal(8, 2) because 1 row holds a value that does not fit", decimals.Message);
        Assert.Contains("cannot become Decimal(7, 3) because 1 row holds a value that does not fit", digits.Message);
        var amount = await ColumnAsync(table, "amount");
        Assert.Equal((8, 3), (amount.Precision, amount.Scale));
    }
}
