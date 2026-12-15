using AbcDw.Engine.ContractTests;
using AbcDw.Engine.SqlServer.Tests;
using Microsoft.Data.SqlClient;
using Testcontainers.MsSql;
using Xunit;

// One SQL Server container serves every test class in this project.
[assembly: AssemblyFixture(typeof(SqlServerFixture))]

namespace AbcDw.Engine.SqlServer.Tests;

/// <summary>Runs the contract tests against SQL Server in a throwaway container.</summary>
public sealed class SqlServerFixture : SqlEngineFixture
{
    private readonly MsSqlContainer _container =
        new MsSqlBuilder("mcr.microsoft.com/mssql/server:2025-latest").Build();

    private SqlServerSqlDbController? _controller;

    public override ISqlDbController Controller =>
        _controller ?? throw new InvalidOperationException("The fixture has not been initialized.");

    public override async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        _controller = new SqlServerSqlDbController(_container.GetConnectionString());
        await new AbcDwDatabase(_controller).SetUpAsync();
    }

    public override async ValueTask DisposeAsync()
    {
        await DisposeOwnDatabasesAsync();
        await _container.DisposeAsync();
    }

    public override async Task<ISqlDbController> CreateEmptyDatabaseAsync()
    {
        var name = Unique("empty");
        await ExecuteAsync($"CREATE DATABASE [{name}]");
        return new SqlServerSqlDbController(
            new SqlConnectionStringBuilder(_container.GetConnectionString()) { InitialCatalog = name }.ConnectionString);
    }

    // Nothing listens on port 1, so the connection is refused.
    public override ISqlDbController CreateUnreachableController() => new SqlServerSqlDbController(
        "Server=127.0.0.1,1;Database=nowhere;User Id=nobody;Password=nothing;Connect Timeout=3;" +
        "ConnectRetryCount=0;TrustServerCertificate=True");

    public override string ParameterReference(string parameterName) => $"@{parameterName}";

    public override string WaitSql(int seconds) => $"WAITFOR DELAY '00:00:{seconds:00}';";

    public override async Task<ISqlDbController> CreateControllerOfLimitedLoginAsync()
    {
        var login = Unique("login");
        var password = $"Pw-{Guid.NewGuid():N}!";
        await ExecuteAsync($"CREATE LOGIN [{login}] WITH PASSWORD = '{password}'; CREATE USER [{login}] FOR LOGIN [{login}];");
        return new SqlServerSqlDbController(
            new SqlConnectionStringBuilder(_container.GetConnectionString()) { UserID = login, Password = password }
                .ConnectionString);
    }

    // SQL Server finds these whatever capitals they are written with, so they are refused with any.
    public override IReadOnlyList<SqlObjectName> CatalogRelations { get; } =
    [
        new("sys", "objects"),
        new("sys", "sql_logins"),
        new("sys", "dm_exec_sessions"),
        new("SYS", "objects"),
        new("INFORMATION_SCHEMA", "TABLES"),
        new("information_schema", "tables"),
    ];

    public override Task CreateTableWithUnsupportedColumnAsync(SqlObjectName table) => ExecuteAsync(
        $"""
        CREATE TABLE [{table.Schema}].[{table.Name}] (id bigint, outline xml);
        INSERT INTO [{table.Schema}].[{table.Name}] VALUES (7, '<point x="1" y="2" />');
        """);

    // The comment is the extended property that tools made by Microsoft show as a column's
    // description, on a view's column as on a table's.
    public override Task CommentOnColumnAsync(SqlObjectName relation, string column, string comment) => ExecuteAsync(
        $"""
        DECLARE @kind varchar(128) = CASE OBJECTPROPERTY(OBJECT_ID(N'[{relation.Schema}].[{relation.Name}]'), 'IsView')
            WHEN 1 THEN 'VIEW' ELSE 'TABLE' END;
        EXEC sys.sp_addextendedproperty @name = N'MS_Description', @value = N'{comment.Replace("'", "''")}',
            @level0type = N'SCHEMA', @level0name = N'{relation.Schema}',
            @level1type = @kind, @level1name = N'{relation.Name}',
            @level2type = N'COLUMN', @level2name = N'{column}';
        """);

    public override Task CommentOnRelationAsync(SqlObjectName relation, string comment) => ExecuteAsync(
        $"""
        DECLARE @kind varchar(128) = CASE OBJECTPROPERTY(OBJECT_ID(N'[{relation.Schema}].[{relation.Name}]'), 'IsView')
            WHEN 1 THEN 'VIEW' ELSE 'TABLE' END;
        EXEC sys.sp_addextendedproperty @name = N'MS_Description', @value = N'{comment.Replace("'", "''")}',
            @level0type = N'SCHEMA', @level0name = N'{relation.Schema}',
            @level1type = @kind, @level1name = N'{relation.Name}';
        """);

    /// <summary>Runs SQL directly, for setup that SQL Server-only tests need.</summary>
    public async Task ExecuteAsync(string sql)
    {
        await using var connection = new SqlConnection(_container.GetConnectionString());
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// Runs a query directly and returns the first value of each row as text, for what
    /// SQL Server-only tests need to see that the model does not show.
    /// </summary>
    public async Task<List<string?>> ReadAsync(string sql)
    {
        await using var connection = new SqlConnection(_container.GetConnectionString());
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var values = new List<string?>();
        while (await reader.ReadAsync())
        {
            values.Add(reader.IsDBNull(0) ? null : Convert.ToString(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture));
        }

        return values;
    }
}
