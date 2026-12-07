using AbcDw.Engine.Postgres;
using AbcDw.Server.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

// One PostgreSQL container and one running API serve every test class in this project.
[assembly: AssemblyFixture(typeof(ApiFixture))]

namespace AbcDw.Server.Tests;

/// <summary>
/// Runs the API in this process, set up the way the host sets it up, against PostgreSQL in a
/// throwaway container. The engines are tested apart from the API, so one engine is enough here.
/// </summary>
/// <remarks>
/// Every test shares one API and its database. A test that needs a database of its own
/// creates one with <see cref="CreateDatabaseAsync"/> and runs another API over it with
/// <see cref="StartApiAsync"/>.
/// </remarks>
public sealed class ApiFixture : IAsyncLifetime
{
    /// <summary>The password of the container's login. No answer of the API may show it.</summary>
    public const string Password = "not-for-showing";

    /// <summary>Settings for a server that is not there. Nothing listens on port 1, so it is refused at once.</summary>
    public const string UnreachableConnectionString =
        "Host=127.0.0.1;Port=1;Database=nowhere;Username=nobody;Password=nothing;Timeout=3";

    private readonly PostgreSqlContainer _container =
        new PostgreSqlBuilder("postgres:17").WithPassword(Password).Build();

    private TestApi? _api;

    private TestApi Api => _api ?? throw new InvalidOperationException("The fixture has not been initialized.");

    /// <summary>Sends requests to the API.</summary>
    public HttpClient Client => Api.Client;

    /// <summary>The controller the API uses, for setup that the API has no endpoint for.</summary>
    public ISqlDbController Sql => Api.Sql;

    /// <summary>The settings the shared API connects with.</summary>
    public string ConnectionString => _container.GetConnectionString();

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        _api = await StartApiAsync(ConnectionString);

        // Tests create references at the same time, and each would try to create the schema.
        await Sql.ExecuteAsync(new CreateSchemaCommand(ReferenceData.Schema));
        await Sql.ExecuteAsync(new CreateSchemaCommand("warehouse"));
    }

    /// <summary>Runs an API over the database the settings name. The caller disposes it.</summary>
    public async Task<TestApi> StartApiAsync(string connectionString)
    {
        var controller = new PostgresSqlDbController(connectionString);

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddAbcDwApi();
        builder.Services.AddSingleton<ISqlDbController>(controller);

        var app = builder.Build();
        app.MapAbcDwApi();
        await app.StartAsync();
        return new TestApi(app, controller);
    }

    /// <summary>Creates an empty database in the container and returns the settings that connect to it.</summary>
    public async Task<string> CreateDatabaseAsync()
    {
        var name = $"db_{Guid.NewGuid():N}";
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", connection);
        await command.ExecuteNonQueryAsync();
        return new NpgsqlConnectionStringBuilder(ConnectionString) { Database = name }.ConnectionString;
    }

    public async ValueTask DisposeAsync()
    {
        if (_api is not null)
        {
            await _api.DisposeAsync();
        }

        await _container.DisposeAsync();
    }
}

/// <summary>An API running in this process, and the controller it works through.</summary>
public sealed class TestApi(WebApplication app, PostgresSqlDbController controller) : IAsyncDisposable
{
    /// <summary>Sends requests to the API.</summary>
    public HttpClient Client { get; } = app.GetTestClient();

    /// <summary>The controller the API uses, for setup and checks that the API has no endpoint for.</summary>
    public ISqlDbController Sql => controller;

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await app.DisposeAsync();
        await controller.DisposeAsync();
    }
}
