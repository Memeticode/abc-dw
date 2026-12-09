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

    public override Task CreateTableWithUnsupportedColumnAsync(SqlObjectName table) => ExecuteAsync(
        $"""
        CREATE TABLE [{table.Schema}].[{table.Name}] (id bigint, outline xml);
        INSERT INTO [{table.Schema}].[{table.Name}] VALUES (7, '<point x="1" y="2" />');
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
