using AbcDw.Engine.ContractTests;
using AbcDw.Engine.Postgres.Tests;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

// One PostgreSQL container serves every test class in this project.
[assembly: AssemblyFixture(typeof(PostgresFixture))]

namespace AbcDw.Engine.Postgres.Tests;

/// <summary>Runs the contract tests against PostgreSQL in a throwaway container.</summary>
public sealed class PostgresFixture : SqlEngineFixture
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17").Build();
    private PostgresSqlDbController? _controller;

    public override ISqlDbController Controller =>
        _controller ?? throw new InvalidOperationException("The fixture has not been initialized.");

    public override async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        _controller = new PostgresSqlDbController(_container.GetConnectionString());
        await new AbcDwDatabase(_controller).SetUpAsync();
    }

    public override async ValueTask DisposeAsync()
    {
        if (_controller is not null)
        {
            await _controller.DisposeAsync();
        }

        await _container.DisposeAsync();
    }

    public override async Task<ISqlDbController> CreateEmptyDatabaseAsync()
    {
        var name = Unique("empty");
        await ExecuteAsync($"CREATE DATABASE \"{name}\"");
        return new PostgresSqlDbController(
            new NpgsqlConnectionStringBuilder(_container.GetConnectionString()) { Database = name }.ConnectionString);
    }

    // Nothing listens on port 1, so the connection is refused at once.
    public override ISqlDbController CreateUnreachableController() => new PostgresSqlDbController(
        "Host=127.0.0.1;Port=1;Database=nowhere;Username=nobody;Password=nothing;Timeout=3");

    public override string ParameterReference(string parameterName) => parameterName;

    public override Task CreateTableWithUnsupportedColumnAsync(SqlObjectName table) => ExecuteAsync(
        $"""
        CREATE TABLE "{table.Schema}"."{table.Name}" (id bigint, outline point);
        INSERT INTO "{table.Schema}"."{table.Name}" VALUES (7, point(1, 2));
        """);

    /// <summary>Runs SQL directly, for setup that PostgreSQL-only tests need.</summary>
    public async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_container.GetConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
