using AbcDw.Engine.ContractTests;
using Xunit;

namespace AbcDw.Engine.SqlServer.Tests;

/// <summary>
/// What is particular to SQL Server about transformations: a view can name what SQL Server
/// cannot tell the place of, and what a view reads can be dropped while the view is there.
/// </summary>
public sealed class SqlServerTransformationTests(SqlServerFixture sqlServer)
{
    private ISqlDbController Controller => sqlServer.Controller;

    private DataTransformationController Transformations => new(Controller);

    private static SqlColumn Column(string name, SqlDataKind kind, bool isNullable = true, int? maxLength = null) =>
        new() { Name = new(name), DataKind = kind, IsNullable = isNullable, MaxLength = maxLength };

    /// <summary>A data source with one dataset, <c>orders</c>, of two orders, and the view an input reads it through.</summary>
    private async Task<SqlObjectName> CreateOrdersDatasetAsync()
    {
        var sources = new DataSourceController(Controller);
        var source = new DataSource { Id = SqlEngineFixture.Unique("erp") };
        await sources.CreateAsync(source);
        var table = new SqlObjectName(SqlEngineFixture.Unique("landed"), "orders");
        await sqlServer.ExecuteAsync(
            $"""
            EXEC('CREATE SCHEMA [{table.Schema}]');
            CREATE TABLE [{table.Schema}].[orders] (order_id bigint NOT NULL PRIMARY KEY, customer nvarchar(40) NOT NULL);
            INSERT INTO [{table.Schema}].[orders] VALUES (1, N'acme'), (2, N'globex');
            """);
        await sources.RegisterAsync(
            source.Id, "orders", table, [new(new("order_id"), new("order_id")), new(new("customer"), new("customer"))]);
        return SourceDataset.RelationOf(source.Id, "orders");
    }

    // What SQL Server cannot tell the place of

    [Fact]
    public async Task AnInputThatReadsATableOfAnotherDatabaseIsRefused()
    {
        var other = SqlEngineFixture.Unique("other");
        await sqlServer.ExecuteAsync($"CREATE DATABASE [{other}]");
        await sqlServer.ExecuteAsync($"CREATE TABLE [{other}].dbo.items (id int NOT NULL PRIMARY KEY)");

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Transformations.InspectAsync($"SELECT i.id FROM [{other}].dbo.items i"));

        Assert.Equal(
            $"The SQL reads something that cannot be followed. {other}.dbo.items is outside this database, so what a " +
            "view reads there cannot be told.",
            refusal.Message);
    }

    // SQL Server keeps no record of a view reading what SQL Server itself provides, so that
    // is not something an input is refused for.
    [Fact]
    public async Task AnInputCanUseWhatSqlServerItselfProvides()
    {
        var dataset = await CreateOrdersDatasetAsync();

        var inspection = await Transformations.InspectAsync(
            $"""
            WITH shouted AS (SELECT order_id, UPPER(customer) AS customer, SYSUTCDATETIME() AS seen FROM [{dataset.Schema}].[{dataset.Name}])
            SELECT s.order_id, s.customer, s.seen, g.value AS copy
            FROM shouted s CROSS JOIN GENERATE_SERIES(1, 2) AS g
            """);

        Assert.Equal(["order_id", "customer", "seen", "copy"], inspection.Columns.Select(column => column.Name.Name));
        Assert.Equal(
            [SqlDataKind.Int64, SqlDataKind.String, SqlDataKind.DateTime, SqlDataKind.Int32],
            inspection.Columns.Select(column => column.DataKind));

        // SQL Server tells which columns can be null from the statement, not only from the table.
        Assert.Equal([false, true, false, false], inspection.Columns.Select(column => column.IsNullable));
        Assert.Equal([dataset], inspection.Dependencies.Select(read => read.Relation));
    }

    [Fact]
    public async Task AnInputThatNamesATableWithoutItsSchemaIsRefused()
    {
        var name = SqlEngineFixture.Unique("loose");
        await sqlServer.ExecuteAsync($"CREATE TABLE dbo.[{name}] (order_id bigint NOT NULL PRIMARY KEY)");

        var refusal = await Assert.ThrowsAnyAsync<InvalidOperationException>(
            () => Transformations.InspectAsync($"SELECT order_id FROM {name}"));

        Assert.StartsWith($"The input reads dbo.{name}, which is not a registered dataset", refusal.Message);
    }

    [Fact]
    public async Task AnInputThatReadsASynonymIsRefusedLikeAnythingElseThatIsNotManaged()
    {
        var dataset = await CreateOrdersDatasetAsync();
        var schema = SqlEngineFixture.Unique("names");
        await sqlServer.ExecuteAsync(
            $"""
            EXEC('CREATE SCHEMA [{schema}]');
            CREATE SYNONYM [{schema}].[orders] FOR [{dataset.Schema}].[{dataset.Name}];
            """);

        var refusal = await Assert.ThrowsAnyAsync<InvalidOperationException>(
            () => Transformations.InspectAsync($"SELECT order_id FROM [{schema}].[orders]"));

        Assert.StartsWith($"The input reads {schema}.orders, which is not a registered dataset", refusal.Message);
    }

    [Fact]
    public async Task ViewDependenciesStillListATableThatWasDroppedSince()
    {
        var schema = SqlEngineFixture.Unique("deps");
        await sqlServer.ExecuteAsync(
            $"""
            EXEC('CREATE SCHEMA [{schema}]');
            CREATE TABLE [{schema}].[kept] (id int);
            CREATE TABLE [{schema}].[dropped] (id int);
            EXEC('CREATE VIEW [{schema}].[both] AS SELECT k.id FROM [{schema}].[kept] k JOIN [{schema}].[dropped] d ON d.id = k.id');
            DROP TABLE [{schema}].[dropped];
            """);

        var reads = await Controller.QueryAsync(new GetViewDependenciesQuery(new(schema, "both")));

        Assert.Equal([new SqlObjectName(schema, "dropped"), new SqlObjectName(schema, "kept")], reads);
    }

    // What a view reads can be dropped while the view is there

    [Fact]
    public async Task ATableThatWasDroppedUnderAnInputIsReported()
    {
        var dataset = await CreateOrdersDatasetAsync();
        var regions = new ReferenceData
        {
            Id = SqlEngineFixture.Unique("region"),
            Columns = [Column("customer", SqlDataKind.String, isNullable: false, maxLength: 40), Column("region", SqlDataKind.String, maxLength: 20)],
            KeyColumns = [new("customer")],
        };
        await new ReferenceDataController(Controller).CreateAsync(regions);
        var byRegion = new DataTransformation
        {
            Id = SqlEngineFixture.Unique("by_region"),
            InputSql =
                $"SELECT o.order_id, r.region FROM [{dataset.Schema}].[{dataset.Name}] o " +
                $"LEFT JOIN [{regions.Table.Schema}].[{regions.Table.Name}] r ON r.customer = o.customer",
            Columns = [Column("order_id", SqlDataKind.Int64), Column("region", SqlDataKind.String, maxLength: 20)],
            IdColumns = [new("order_id")],
        };
        await Transformations.RegisterAsync(byRegion);
        Assert.Empty(await Transformations.GetProblemsAsync(byRegion.Id));

        // SQL Server lets the table go, and leaves a view that no longer works.
        await sqlServer.ExecuteAsync($"DROP TABLE [{regions.Table.Schema}].[{regions.Table.Name}]");
        var problems = await Transformations.GetProblemsAsync(byRegion.Id);

        var reference = $"{regions.Table.Schema}.{regions.Table.Name}";
        Assert.Equal(3, problems.Count);
        Assert.StartsWith($"Its input view, transform.v_input_{byRegion.Id}, can no longer be read. ", problems[0]);
        Assert.Equal($"{reference}, which its input reads, is no longer a reference.", problems[1]);
        Assert.StartsWith("Its registered SQL can no longer be made into a view. ", problems[2]);
        Assert.Contains(reference, problems[2]);
    }
}
