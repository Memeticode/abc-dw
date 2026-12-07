using AbcDw.Engine.ContractTests;
using Xunit;

namespace AbcDw.Engine.Postgres.Tests;

/// <summary>
/// What PostgreSQL has beyond tables and views that rows can be read from, and how names that
/// the model cannot use are dealt with.
/// </summary>
public sealed class PostgresEngineRelationTests(PostgresFixture postgres)
{
    private ISqlDbController Controller => postgres.Controller;

    private async Task<string> CreateSchemaAsync()
    {
        var schema = SqlEngineFixture.Unique("relations");
        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));
        return schema;
    }

    private async Task<SqlRelation[]> RelationsOfAsync(string schema) =>
        (await Controller.QueryAsync(new GetRelationsQuery())).Where(relation => relation.Name.Schema == schema).ToArray();

    [Fact]
    public async Task MaterializedViewsForeignTablesAndPartitionedTablesAreListedByTheirKind()
    {
        var schema = await CreateSchemaAsync();
        await postgres.ExecuteAsync(
            $"""
            CREATE TABLE "{schema}".orders (order_id bigint, region text) PARTITION BY LIST (region);
            CREATE TABLE "{schema}".orders_north PARTITION OF "{schema}".orders FOR VALUES IN ('north');
            CREATE MATERIALIZED VIEW "{schema}".order_totals AS SELECT region, count(*) AS orders FROM "{schema}".orders GROUP BY region;
            CREATE EXTENSION IF NOT EXISTS file_fdw;
            CREATE SERVER "{schema}_files" FOREIGN DATA WRAPPER file_fdw;
            CREATE FOREIGN TABLE "{schema}".imported (line text) SERVER "{schema}_files" OPTIONS (program 'echo hello');
            """);

        var relations = await RelationsOfAsync(schema);

        // A partition is read through the table it is part of, so it is not listed on its own.
        Assert.Equal(
            [
                new SqlRelation(new(schema, "imported"), SqlRelationKind.ForeignTable),
                new SqlRelation(new(schema, "order_totals"), SqlRelationKind.MaterializedView),
                new SqlRelation(new(schema, "orders"), SqlRelationKind.Table),
            ],
            relations);
    }

    [Fact]
    public async Task ColumnsOfAMaterializedViewAndOfAForeignTableAreRead()
    {
        var schema = await CreateSchemaAsync();
        await postgres.ExecuteAsync(
            $"""
            CREATE TABLE "{schema}".orders (order_id bigint, region text);
            CREATE MATERIALIZED VIEW "{schema}".order_totals AS SELECT region, count(*) AS orders FROM "{schema}".orders GROUP BY region;
            CREATE EXTENSION IF NOT EXISTS file_fdw;
            CREATE SERVER "{schema}_files" FOREIGN DATA WRAPPER file_fdw;
            CREATE FOREIGN TABLE "{schema}".imported (line text, amount numeric) SERVER "{schema}_files" OPTIONS (program 'echo hello');
            """);

        var stored = await Controller.QueryAsync(new GetRelationColumnsQuery(new(schema, "order_totals")));
        var foreign = await Controller.QueryAsync(new GetRelationColumnsQuery(new(schema, "imported")));

        Assert.Equal(["region:String", "orders:Int64"], stored!.Select(column => $"{column.Name}:{column.Column!.DataKind}"));
        Assert.Equal(["line:String", "amount:Decimal"], foreign!.Select(column => $"{column.Name}:{column.Column!.DataKind}"));
    }

    [Fact]
    public async Task ARelationWhoseNameTheModelCannotUseIsLeftOut()
    {
        var schema = await CreateSchemaAsync();
        await postgres.ExecuteAsync(
            $"""
            CREATE TABLE "{schema}"."Order Details" (id bigint);
            CREATE TABLE "{schema}".orders (id bigint);
            CREATE SCHEMA "{schema} two";
            CREATE TABLE "{schema} two".orders (id bigint);
            """);

        var relations = await Controller.QueryAsync(new GetRelationsQuery());

        Assert.Equal([new SqlRelation(new(schema, "orders"), SqlRelationKind.Table)], await RelationsOfAsync(schema));
        Assert.DoesNotContain(relations, relation => relation.Name.Schema.Contains(' ') || relation.Name.Name.Contains(' '));
    }

    [Fact]
    public async Task AColumnWhoseNameTheModelCannotUseIsReportedAndTheOthersAreStillRead()
    {
        var schema = await CreateSchemaAsync();
        await postgres.ExecuteAsync($"""CREATE TABLE "{schema}".orders (id bigint, "Unit Price" numeric, "Total" numeric)""");

        var columns = await Controller.QueryAsync(new GetRelationColumnsQuery(new(schema, "orders")));

        Assert.NotNull(columns);
        Assert.Equal(["id", "Unit Price", "Total"], columns.Select(column => column.Name));
        Assert.Null(columns[0].Unusable);
        Assert.Null(columns[1].Column);
        Assert.Equal("Its name has characters that a column name cannot have here.", columns[1].Unusable);

        // A name in capitals is one the model can use: it is quoted wherever it is written.
        Assert.Equal(SqlDataKind.Decimal, columns[2].Column!.DataKind);
    }

    [Fact]
    public async Task APartitionedTableIsReadByTheViewsThatNameIt()
    {
        var schema = await CreateSchemaAsync();
        await postgres.ExecuteAsync(
            $"""
            CREATE TABLE "{schema}".orders (order_id bigint, region text) PARTITION BY LIST (region);
            CREATE MATERIALIZED VIEW "{schema}".order_totals AS SELECT region, count(*) AS orders FROM "{schema}".orders GROUP BY region;
            CREATE VIEW "{schema}".order_ids AS SELECT order_id FROM "{schema}".orders;
            """);

        var readers = await Controller.QueryAsync(new GetReadingViewsQuery(new(schema, "orders")));

        // A materialized view reads what it was made from, like any view.
        Assert.Equal([new SqlObjectName(schema, "order_ids"), new SqlObjectName(schema, "order_totals")], readers);
    }
}
