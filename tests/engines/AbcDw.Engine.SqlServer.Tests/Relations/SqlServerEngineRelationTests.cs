using AbcDw.Engine.ContractTests;
using Xunit;

namespace AbcDw.Engine.SqlServer.Tests;

/// <summary>
/// What SQL Server has beyond tables and views that rows can be read from, and how names that
/// the model cannot use are dealt with.
/// </summary>
public sealed class SqlServerEngineRelationTests(SqlServerFixture sqlServer)
{
    private ISqlDbController Controller => sqlServer.Controller;

    private async Task<string> CreateSchemaAsync()
    {
        var schema = SqlEngineFixture.Unique("relations");
        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));
        return schema;
    }

    private async Task<SqlRelation[]> RelationsOfAsync(string schema) =>
        (await Controller.QueryAsync(new GetRelationsQuery())).Where(relation => relation.Name.Schema == schema).ToArray();

    [Fact]
    public async Task ASynonymIsListedAndItsColumnsAreThoseOfWhatItNames()
    {
        var schema = await CreateSchemaAsync();
        await sqlServer.ExecuteAsync(
            $"""
            CREATE TABLE [{schema}].[orders] (order_id bigint NOT NULL, customer nvarchar(40), amount decimal(12, 2));
            CREATE SYNONYM [{schema}].[erp_orders] FOR [{schema}].[orders];
            """);

        var relations = await RelationsOfAsync(schema);
        var columns = await Controller.QueryAsync(new GetRelationColumnsQuery(new(schema, "erp_orders")));

        Assert.Equal(
            [
                new SqlRelation(new(schema, "erp_orders"), SqlRelationKind.Synonym),
                new SqlRelation(new(schema, "orders"), SqlRelationKind.Table),
            ],
            relations);
        Assert.Equal(
            ["order_id:Int64:False", "customer:String:True", "amount:Decimal:True"],
            columns!.Select(column => $"{column.Name}:{column.Column!.DataKind}:{column.Column.IsNullable}"));
    }

    [Fact]
    public async Task RowsCanBeReadThroughASynonym()
    {
        var schema = await CreateSchemaAsync();
        await sqlServer.ExecuteAsync(
            $"""
            CREATE TABLE [{schema}].[orders] (order_id bigint NOT NULL, customer nvarchar(40));
            INSERT INTO [{schema}].[orders] VALUES (1, N'acme'), (2, N'globex');
            CREATE SYNONYM [{schema}].[erp_orders] FOR [{schema}].[orders];
            """);

        var rows = await Controller.QueryAsync(new GetRowsQuery(new(schema, "erp_orders"), 10)
        {
            Sorts = [new SqlSort(new("order_id"))],
        });

        Assert.Equal(2, rows.TotalRowCount);
        Assert.Equal(["acme", "globex"], rows.Rows.Select(row => row[1]));
    }

    [Fact]
    public async Task ASynonymForSomethingThatIsGoneSaysSoWhenItsColumnsAreAsked()
    {
        var schema = await CreateSchemaAsync();
        await sqlServer.ExecuteAsync($"CREATE SYNONYM [{schema}].[lost] FOR [{schema}].[never_there];");

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.QueryAsync(new GetRelationColumnsQuery(new(schema, "lost"))));

        Assert.StartsWith($"Synonym {schema}.lost cannot be read:", failure.Message);
    }

    [Fact]
    public async Task AViewThatReadsASynonymIsAReaderOfTheSynonym()
    {
        var schema = await CreateSchemaAsync();
        await sqlServer.ExecuteAsync(
            $"""
            CREATE TABLE [{schema}].[orders] (order_id bigint NOT NULL);
            CREATE SYNONYM [{schema}].[erp_orders] FOR [{schema}].[orders];
            """);
        await sqlServer.ExecuteAsync($"CREATE VIEW [{schema}].[v_orders] AS SELECT order_id FROM [{schema}].[erp_orders];");

        Assert.Equal(
            [new SqlObjectName(schema, "v_orders")],
            await Controller.QueryAsync(new GetReadingViewsQuery(new(schema, "erp_orders"))));
        Assert.Empty(await Controller.QueryAsync(new GetReadingViewsQuery(new(schema, "orders"))));
    }

    [Fact]
    public async Task ARelationWhoseNameTheModelCannotUseIsLeftOut()
    {
        var schema = await CreateSchemaAsync();
        await sqlServer.ExecuteAsync(
            $"""
            CREATE TABLE [{schema}].[Order Details] (id bigint);
            CREATE TABLE [{schema}].[orders] (id bigint);
            """);

        Assert.Equal([new SqlRelation(new(schema, "orders"), SqlRelationKind.Table)], await RelationsOfAsync(schema));
    }

    [Fact]
    public async Task AColumnWhoseNameTheModelCannotUseIsReportedAndTheOthersAreStillRead()
    {
        var schema = await CreateSchemaAsync();
        await sqlServer.ExecuteAsync($"CREATE TABLE [{schema}].[orders] (id bigint, [Unit Price] money, [Total] money);");

        var columns = await Controller.QueryAsync(new GetRelationColumnsQuery(new(schema, "orders")));

        Assert.NotNull(columns);
        Assert.Equal(["id", "Unit Price", "Total"], columns.Select(column => column.Name));
        Assert.Null(columns[0].Unusable);
        Assert.Null(columns[1].Column);
        Assert.Equal("Its name has characters that a column name cannot have here.", columns[1].Unusable);
        Assert.Equal(SqlDataKind.Decimal, columns[2].Column!.DataKind);
    }
}
