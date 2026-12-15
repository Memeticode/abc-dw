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

        // The shared database is set up the way a deployment is, before any test uses it.
        await new AbcDwDatabase(Sql).SetUpAsync();
    }

    /// <summary>Runs an API over the database the settings name. The caller disposes it.</summary>
    /// <param name="connectionString">The settings that connect to the database.</param>
    /// <param name="secrets">
    /// What the deployment is given for its secrets: a key, and secrets from outside. Left
    /// out, it is a deployment that was given neither, which keeps no secret.
    /// </param>
    public async Task<TestApi> StartApiAsync(string connectionString, SecretStoreSettings? secrets = null)
    {
        var controller = new PostgresSqlDbController(connectionString);

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        if (secrets is not null)
        {
            builder.Services.AddSingleton(secrets);
        }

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
        await ExecuteAsync($"CREATE DATABASE \"{name}\"");
        return new NpgsqlConnectionStringBuilder(ConnectionString) { Database = name }.ConnectionString;
    }

    /// <summary>
    /// Runs a statement in PostgreSQL's own words, for setup that the SQL model has no command
    /// for, such as a column of a type it does not know.
    /// </summary>
    /// <param name="statement">The statement, run as the superuser of the container.</param>
    /// <param name="database">The database to run it in, or null for the shared one.</param>
    public async Task ExecuteAsync(string statement, string? database = null)
    {
        var settings = new NpgsqlConnectionStringBuilder(ConnectionString);
        if (database is not null)
        {
            settings.Database = database;
        }

        await using var connection = new NpgsqlConnection(settings.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(statement, connection);
        await command.ExecuteNonQueryAsync();
    }

    // What connection tests need: a server to connect to, a login on it, and its log.

    /// <summary>
    /// The address the server has inside the container's network. A connection that goes
    /// there reaches this same server over the network, which asks for a password, as another
    /// server would. A connection to localhost is let in without one.
    /// </summary>
    public string ServerAddress => _container.IpAddress;

    /// <summary>
    /// Creates a login that is not a superuser, with a password of its own, and a database
    /// with a table <c>public.items</c> of two rows that the login may read.
    /// </summary>
    public async Task<(string Login, string LoginPassword, string Database)> CreateServerToConnectToAsync()
    {
        var login = $"reader_{Guid.NewGuid():N}";
        var password = $"pw-{Guid.NewGuid():N}";
        var database = $"remote_{Guid.NewGuid():N}";
        await ExecuteAsync($"CREATE ROLE \"{login}\" LOGIN PASSWORD '{password}'");
        await ExecuteAsync($"CREATE DATABASE \"{database}\"");
        await ExecuteAsync(
            $"""
            CREATE TABLE public.items (id integer PRIMARY KEY, label text);
            INSERT INTO public.items VALUES (1, 'one'), (2, 'two');
            GRANT SELECT ON public.items TO "{login}";
            """,
            database);
        return (login, password, database);
    }

    /// <summary>Everything the server has written to its log since the container started.</summary>
    public async Task<string> ReadServerLogAsync()
    {
        var (stdout, stderr) = await _container.GetLogsAsync();
        return stdout + stderr;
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

        // Stopped as a host is stopped, so that what it is in the middle of is brought to an end.
        await app.StopAsync();
        await app.DisposeAsync();
        await controller.DisposeAsync();
    }
}
