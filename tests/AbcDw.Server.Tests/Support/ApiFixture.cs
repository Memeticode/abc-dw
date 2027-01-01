using AbcDw.Engine.ContractTests;
using AbcDw.Engine.Postgres;
using AbcDw.Server.Tests;
using DotNet.Testcontainers.Builders;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Testcontainers.MsSql;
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
/// <para>
/// Every test shares one API and its database. A test that needs a database of its own
/// creates one with <see cref="CreateDatabaseAsync"/> and runs another API over it with
/// <see cref="StartApiAsync"/>.
/// </para>
/// <para>
/// The client of an API is signed in as <see cref="UserName"/>, an administrator, so that a
/// test of anything but signing in need not think of it. <see cref="TestApi"/> gives clients
/// that are signed in as someone else, or as nobody.
/// </para>
/// </remarks>
public sealed class ApiFixture : IAsyncLifetime
{
    /// <summary>The password of the container's login. No answer of the API may show it.</summary>
    public const string Password = "not-for-showing";

    /// <summary>The administrator the client of an API is signed in as, under whose name its changes are recorded.</summary>
    public const string UserName = "test_admin";

    /// <summary>Settings for a server that is not there. Nothing listens on port 1, so it is refused at once.</summary>
    public const string UnreachableConnectionString =
        "Host=127.0.0.1;Port=1;Database=nowhere;Username=nobody;Password=nothing;Timeout=3";

    // Every API a test starts over a database of its own keeps a few connections open, and
    // the classes run side by side, so the server is told to take more than the hundred it
    // takes when nobody says. The server is made from the image AbcDw's database runs on in
    // development, .dev/postgres, which adds what connections to a SQL Server need. The image
    // is built the first time, which takes the network once, and is kept by Docker from then on.
    private PostgreSqlContainer? _server;

    private PostgreSqlContainer Container =>
        _server ?? throw new InvalidOperationException("The fixture has not been initialized.");

    private TestApi? _api;

    private TestApi Api => _api ?? throw new InvalidOperationException("The fixture has not been initialized.");

    /// <summary>Sends requests to the API, as <see cref="UserName"/>.</summary>
    public HttpClient Client => Api.Client;

    /// <summary>The API every test shares, for a client that is signed in as someone else, or as nobody.</summary>
    public TestApi Shared => Api;

    /// <summary>
    /// The one directory that every API a test starts lets be read, as a deployment's setting
    /// would list it. A test makes a directory of its own under it.
    /// </summary>
    public string AllowedDirectory { get; } = Directory.CreateTempSubdirectory("abcdw-api-files-").FullName;

    /// <summary>The controller the API uses, for setup that the API has no endpoint for.</summary>
    public ISqlDbController Sql => Api.Sql;

    /// <summary>
    /// How long a connection of the tests waits to be let in, in seconds. A whole run keeps the
    /// machine busy, and on a busy machine a connection is now and then accepted and then not
    /// answered for longer than the fifteen seconds a client waits when nobody says, which
    /// failed the test that asked for it. On Windows, where Docker runs in a machine of its
    /// own, a minute proved too short: the engines' fixture says what was measured, and
    /// <see cref="DockerMemory"/> what closes such a connection and what a run does about it.
    /// </summary>
    private const int SecondsToConnect = 180;

    /// <summary>
    /// The settings the shared API connects with: those the container gives, with the time for
    /// a connection to be let in that a busy machine asks for. Every database a test makes for
    /// itself is connected to with settings made from these.
    /// </summary>
    public string ConnectionString =>
        new NpgsqlConnectionStringBuilder(Container.GetConnectionString()) { Timeout = SecondsToConnect }.ConnectionString;

    public async ValueTask InitializeAsync()
    {
        const string image = "abcdw-test-postgres:17";
        await new ImageFromDockerfileBuilder()
            .WithDockerfileDirectory(CommonDirectoryPath.GetGitDirectory(), Path.Combine(".dev", "postgres"))
            .WithDockerfile("Dockerfile")
            .WithName(image)
            .WithCleanUp(false)
            .Build()
            .CreateAsync();
        await DockerMemory.MakeRoomForConnectionsAsync(image);
        _server = new PostgreSqlBuilder(image).WithPassword(Password).WithCommand("-c", "max_connections=300").Build();
        await Container.StartAsync();
        _api = await StartApiAsync(ConnectionString);

        // The shared database is set up the way a deployment is, before any test uses it, and
        // holds shapes, for which the image has PostGIS.
        await ExecuteAsync("CREATE EXTENSION postgis");
        await new AbcDwDatabase(Sql).SetUpAsync();
    }

    /// <summary>Runs an API over the database the settings name. The caller disposes it.</summary>
    /// <param name="connectionString">The settings that connect to the database.</param>
    /// <param name="secrets">
    /// What the deployment is given for its secrets: a key, and secrets from outside. Left
    /// out, it is a deployment that was given neither, which keeps no secret.
    /// </param>
    /// <param name="clock">What tells the API the time, for a test that moves it. Left out, it is the time it is.</param>
    /// <param name="signedIn">
    /// Whether the API's client is signed in as <see cref="UserName"/>, for which the database
    /// is given the tables that keep users, and those alone. False leaves the database as it
    /// is and the client signed in as nobody.
    /// </param>
    /// <param name="https">
    /// What the host is told of how it is reached over HTTPS. Left out, it is a host outside
    /// development with no proxy and no public address, as a host is told nothing. A client of
    /// the test server comes from no address, as one on the host's own machine can.
    /// </param>
    /// <param name="provider">
    /// What stands in the place of the network when the API asks the provider of a sign-in
    /// method, such as a <see cref="FakeProvider"/>. Left out, the API asks over the network.
    /// </param>
    /// <param name="agent">
    /// What answers for the agent, such as a <see cref="ScriptedAgentProvider"/>. Left out, the
    /// host can ask no provider: no test asks one over the network.
    /// </param>
    /// <param name="schedules">
    /// Whether the host starts the refreshes that schedules say are due, and how often it
    /// looks. Left out, it starts none, so that no test has a host look through its database.
    /// </param>
    public async Task<TestApi> StartApiAsync(
        string connectionString,
        SecretStoreSettings? secrets = null,
        TimeProvider? clock = null,
        bool signedIn = true,
        HttpsSettings? https = null,
        HttpMessageHandler? provider = null,
        IAgentProvider? agent = null,
        RefreshScheduleSettings? schedules = null)
    {
        var controller = new PostgresSqlDbController(connectionString);
        var log = new RecordedLog();

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(log);
        if (secrets is not null)
        {
            builder.Services.AddSingleton(secrets);
        }

        if (clock is not null)
        {
            builder.Services.AddSingleton(clock);
        }

        builder.Services.AddSingleton(schedules ?? RefreshScheduleSettings.Off);
        builder.Services.AddSingleton(new AllowedDirectories([AllowedDirectory], [AppContext.BaseDirectory]));
        builder.Services.AddAbcDwHttps(https ?? new HttpsSettings());
        builder.Services.AddAbcDwApi();
        builder.Services.AddSingleton<ISqlDbController>(controller);
        if (provider is not null)
        {
            builder.Services.AddHttpClient(TestApi.SignInClient).ConfigurePrimaryHttpMessageHandler(() => provider);
        }

        if (agent is not null)
        {
            builder.Services.AddSingleton(agent);
        }

        var app = builder.Build();
        app.UseAbcDwHttps();
        app.MapAbcDwApi();
        await app.StartAsync();
        var api = new TestApi(app, controller, log);
        if (signedIn)
        {
            await api.SignInAsync();
        }

        return api;
    }

    /// <summary>Creates an empty database in the container and returns the settings that connect to it.</summary>
    public async Task<string> CreateDatabaseAsync()
    {
        var name = $"db_{Guid.NewGuid():N}";
        await ExecuteAsync($"CREATE DATABASE \"{name}\"");
        return new NpgsqlConnectionStringBuilder(ConnectionString) { Database = name }.ConnectionString;
    }

    /// <summary>
    /// Creates a database that is set up already and holds nothing else, and returns the
    /// settings that connect to it. It is a copy of one that was set up once, when the first
    /// such database was asked for: setting a database up creates every table of AbcDw's own,
    /// and the many tests that only need one that is set up would otherwise each have the
    /// server do that work again, which, taken together, is more than it does in time.
    /// </summary>
    public async Task<string> CreateSetUpDatabaseAsync()
    {
        var template = await _setUpTemplate.Value;
        var name = $"db_{Guid.NewGuid():N}";
        await ExecuteAsync($"CREATE DATABASE \"{name}\" TEMPLATE \"{template}\"");
        return new NpgsqlConnectionStringBuilder(ConnectionString) { Database = name }.ConnectionString;
    }

    // Asked for by several classes at once, it is still made once: one of them makes it, and the others wait for that.
    private Lazy<Task<string>> _setUpTemplate =>
        LazyInitializer.EnsureInitialized(ref _template, () => new Lazy<Task<string>>(CreateSetUpTemplateAsync));

    private Lazy<Task<string>>? _template;

    /// <summary>The database the ones that are set up already are copies of. Nothing stays connected to it, or it could not be copied.</summary>
    private async Task<string> CreateSetUpTemplateAsync()
    {
        const string name = "set_up_template";
        await ExecuteAsync($"CREATE DATABASE \"{name}\"");
        var settings = new NpgsqlConnectionStringBuilder(ConnectionString) { Database = name, Pooling = false };
        await using var controller = new PostgresSqlDbController(settings.ConnectionString);
        await new AbcDwDatabase(controller).SetUpAsync();
        return name;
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

    /// <summary>
    /// Asks the shared database one thing in PostgreSQL's own words, as the superuser of the
    /// container, and answers with the first value of the first row as text.
    /// </summary>
    public async Task<string?> ScalarAsync(string statement)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(statement, connection);
        return (await command.ExecuteScalarAsync())?.ToString();
    }

    // What connection tests need: a server to connect to, a login on it, and its log.

    /// <summary>
    /// The address the server has inside the container's network. A connection that goes
    /// there reaches this same server over the network, which asks for a password, as another
    /// server would. A connection to localhost is let in without one.
    /// </summary>
    public string ServerAddress => Container.IpAddress;

    // A SQL Server, for connections of that kind. It is started when a test first asks for it.
    // SQL Server now and then stops while it starts for the first time, more often on a
    // machine that a whole run keeps busy, so it is given three tries. And it is told how much
    // memory to take at most, in megabytes: left to itself it takes up to four fifths of what
    // it finds, and more the longer it works, which a machine that runs it beside everything
    // else does not have.
    private readonly Lazy<Task<MsSqlContainer>> _sqlServer = new(async () =>
    {
        for (var attempt = 1; ; attempt++)
        {
            var container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2025-latest")
                .WithEnvironment("MSSQL_MEMORY_LIMIT_MB", "2048")
                .Build();
            try
            {
                await container.StartAsync();
                return container;
            }
            catch (Exception) when (attempt < 3)
            {
                await container.DisposeAsync();
            }
        }
    });

    /// <summary>
    /// Creates a database on a SQL Server, with a table <c>dbo.Orders</c> of two rows and a table
    /// <c>dbo.OrderLines</c> that refers to it, and a login that may read them, and returns the
    /// server's address as the PostgreSQL server reaches it, the database, and the login with
    /// its password.
    /// </summary>
    public async Task<(string Address, string Database, string Login, string Password)> CreateSqlServerToConnectToAsync()
    {
        var container = await _sqlServer.Value;
        var database = $"sales_{Guid.NewGuid():N}";
        var login = $"reader_{Guid.NewGuid():N}";
        var password = $"Pw-{Guid.NewGuid():N}";
        var result = await container.ExecScriptAsync(
            $"""
            CREATE LOGIN [{login}] WITH PASSWORD = '{password}', CHECK_POLICY = OFF;
            CREATE DATABASE [{database}];
            GO
            USE [{database}];
            CREATE TABLE dbo.Orders (
                OrderId int CONSTRAINT PK_Orders PRIMARY KEY, Customer nvarchar(40) NOT NULL, Total decimal(10, 2), PlacedAt datetime2);
            INSERT INTO dbo.Orders VALUES (1, N'Müller', 12.50, '2026-11-02T09:15:00'), (2, N'Acme', 899.00, NULL);
            CREATE TABLE dbo.OrderLines (
                OrderId int NOT NULL CONSTRAINT FK_OrderLines_Orders REFERENCES dbo.Orders (OrderId),
                Line smallint NOT NULL,
                Product nvarchar(40) NOT NULL,
                Quantity int NOT NULL CONSTRAINT CK_OrderLines_Quantity CHECK (Quantity > 0),
                CONSTRAINT PK_OrderLines PRIMARY KEY (OrderId, Line));
            CREATE INDEX IX_OrderLines_Product ON dbo.OrderLines (Product) INCLUDE (Quantity);
            INSERT INTO dbo.OrderLines VALUES (1, 1, N'Oak planks', 40), (1, 2, N'Screws', 3), (2, 1, N'Anvil', 1);
            CREATE USER [{login}] FOR LOGIN [{login}];
            ALTER ROLE db_datareader ADD MEMBER [{login}];
            """);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"The SQL Server refused the script: {result.Stderr}{result.Stdout}");
        }

        return (container.IpAddress, database, login, password);
    }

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
        var (stdout, stderr) = await Container.GetLogsAsync();
        return stdout + stderr;
    }

    public async ValueTask DisposeAsync()
    {
        if (_api is not null)
        {
            await _api.DisposeAsync();
        }

        // A SQL Server that never started has nothing to dispose.
        if (_sqlServer.IsValueCreated && _sqlServer.Value.IsCompletedSuccessfully)
        {
            await _sqlServer.Value.Result.DisposeAsync();
        }

        if (_server is not null)
        {
            await _server.DisposeAsync();
        }

        Directory.Delete(AllowedDirectory, recursive: true);
    }
}

/// <summary>An API running in this process, and the controller it works through.</summary>
public sealed class TestApi(WebApplication app, PostgresSqlDbController controller, RecordedLog log) : IAsyncDisposable
{
    /// <summary>The name of the cookie that holds a session's token.</summary>
    public const string SessionCookie = "abcdw_session";

    /// <summary>The header a request that is not a GET carries.</summary>
    public const string RequestHeader = "X-AbcDw-Request";

    /// <summary>The name of the HTTP client the API asks the providers of sign-in methods with.</summary>
    public const string SignInClient = "AbcDw.SignIn";

    /// <summary>The name of the cookie that holds an attempt to sign in with a method while its browser is at the provider.</summary>
    public const string SignInAttemptCookie = "abcdw_sign_in";

    /// <summary>The name of the cookie that says why signing in with a method did not work.</summary>
    public const string SignInProblemCookie = "abcdw_sign_in_problem";

    private readonly List<HttpClient> _others = [];

    /// <summary>
    /// Sends requests to the API as <see cref="ApiFixture.UserName"/>, an administrator, once
    /// <see cref="SignInAsync"/> has signed it in.
    /// </summary>
    public HttpClient Client { get; } = NewClient(app);

    /// <summary>The controller the API uses, for setup and checks that the API has no endpoint for.</summary>
    public ISqlDbController Sql => controller;

    /// <summary>What the host wrote to its log.</summary>
    public RecordedLog Log => log;

    /// <summary>The setup code the host wrote to its log, by which the first administrator is made.</summary>
    public string SetupCode =>
        Log.Messages
            .Select(message => System.Text.RegularExpressions.Regex.Match(message, @"setup code to make one: (\S+)"))
            .LastOrDefault(match => match.Success)?.Groups[1].Value
        ?? throw new InvalidOperationException("The host has not written a setup code to its log.");

    /// <summary>
    /// Signs <see cref="Client"/> in as an administrator, without a password: the database is
    /// given the tables that keep users when it lacks them, the user when it lacks them, and
    /// a session.
    /// </summary>
    public async Task SignInAsync() =>
        Client.DefaultRequestHeaders.Add(
            "Cookie", $"{SessionCookie}={await BeginSessionAsync(ApiFixture.UserName, UserRole.Administrator)}");

    /// <summary>A client that is signed in as a user of a role, who is added when there is none of the name.</summary>
    public async Task<HttpClient> SignedInAsAsync(UserRole role, string? name = null)
    {
        var client = Anonymous();
        client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie}={await BeginSessionAsync(name ?? $"test_{role.ToString().ToLowerInvariant()}", role)}");
        return client;
    }

    /// <summary>A client that is signed in as nobody.</summary>
    public HttpClient Anonymous()
    {
        var client = NewClient(app);
        _others.Add(client);
        return client;
    }

    /// <summary>A client that holds the session an answer gave its cookie for, as a browser would.</summary>
    public HttpClient Holding(HttpResponseMessage answer)
    {
        var client = Anonymous();
        client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie}={SessionTokenOf(answer)}");
        return client;
    }

    /// <summary>
    /// Sends a request that a test makes as it wants it, down to the address it comes from,
    /// which a client cannot say: a client's request comes from no address. The answer is in
    /// the response of what is returned.
    /// </summary>
    public Task<Microsoft.AspNetCore.Http.HttpContext> SendAsync(Action<Microsoft.AspNetCore.Http.HttpContext> make) =>
        app.GetTestServer().SendAsync(make);

    /// <summary>
    /// Has the server say it listens on addresses, as a host's server does once it listens,
    /// where a test server listens on none. Said before the first request, it is what the
    /// API goes by.
    /// </summary>
    public void SayListeningOn(params string[] addresses)
    {
        var listening = new Microsoft.AspNetCore.Hosting.Server.Features.ServerAddressesFeature();
        foreach (var address in addresses)
        {
            listening.Addresses.Add(address);
        }

        app.GetTestServer().Features.Set<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>(listening);
    }

    /// <summary>The token of the session an answer gave its cookie for.</summary>
    public static string SessionTokenOf(HttpResponseMessage answer) =>
        SessionCookieOf(answer).Split(';')[0][(SessionCookie.Length + 1)..];

    /// <summary>The cookie an answer set for a session, with everything it says of how the browser is to keep it.</summary>
    public static string SessionCookieOf(HttpResponseMessage answer) =>
        answer.Headers.TryGetValues("Set-Cookie", out var cookies)
            ? cookies.Single(cookie => cookie.StartsWith($"{SessionCookie}=", StringComparison.Ordinal))
            : throw new InvalidOperationException("The answer set no cookie.");

    /// <summary>Every endpoint of the API, as its method and its path with something in the place of each parameter.</summary>
    public IReadOnlyList<(string Method, string Path)> Endpoints =>
    [
        .. ((Microsoft.AspNetCore.Routing.IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText?.StartsWith("/api/", StringComparison.Ordinal) == true)
            .SelectMany(endpoint =>
                (endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods ?? [])
                .Select(method => (method, PathOf(endpoint.RoutePattern.RawText!))))
            .Distinct()
            .OrderBy(endpoint => endpoint.Item2, StringComparer.Ordinal)
            .ThenBy(endpoint => endpoint.method, StringComparer.Ordinal),
    ];

    // A parameter that is to be a number or an identifier is given one, and any other a name nothing has.
    private static string PathOf(string pattern) => System.Text.RegularExpressions.Regex.Replace(
        pattern.TrimEnd('/'),
        @"\{(\w+)(:(\w+))?\}",
        parameter => parameter.Groups[3].Value switch
        {
            "guid" => "00000000-0000-0000-0000-000000000001",
            "int" => "1",
            _ => parameter.Groups[1].Value == "kind" ? "Postgres" : "nothing_of_this_name",
        });

    private async Task<string> BeginSessionAsync(string name, UserRole role)
    {
        // The tables that keep users, and nothing else: the rest of the database is as a test wants it.
        const string schema = "access_registry";
        await new AbcDwDatabase(
            controller,
            AbcDwDatabase.OwnSchemas.Where(own => own.Name == schema).ToArray(),
            AbcDwDatabase.OwnTables.Where(own => own.Name.Schema == schema).ToArray()).SetUpAsync();

        var users = new UserController(controller);
        if (await users.FindAsync(name) is null)
        {
            try
            {
                await users.AddAsync(name, role);
            }
            catch (Exception)
            {
                // Another API over the same database may have added the user in the meantime: the next line tells.
            }
        }

        return await new UserSessions(controller).StartAsync(await users.GetAsync(name));
    }

    private static HttpClient NewClient(WebApplication app)
    {
        var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add(RequestHeader, "1");
        return client;
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        foreach (var other in _others)
        {
            other.Dispose();
        }

        // Stopped as a host is stopped, so that what it is in the middle of is brought to an end.
        await app.StopAsync();
        await app.DisposeAsync();
        await controller.DisposeAsync();
    }
}

/// <summary>A clock that stands still until a test moves it, for what depends on how much time has gone by.</summary>
public sealed class MovableClock : TimeProvider
{
    // To the second, so that a time that went through the database and came back is the time it was.
    private DateTimeOffset _now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

    public override DateTimeOffset GetUtcNow() => _now;

    /// <summary>Lets time go by.</summary>
    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>Keeps what a host writes to its log, for a test to read.</summary>
public sealed class RecordedLog : ILoggerProvider
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _messages = new();

    /// <summary>What was written, in order, each with what went wrong when something did.</summary>
    public IReadOnlyList<string> Messages => [.. _messages];

    public ILogger CreateLogger(string categoryName) => new Recorder(_messages);

    public void Dispose()
    {
    }

    private sealed class Recorder(System.Collections.Concurrent.ConcurrentQueue<string> messages) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                messages.Enqueue(exception is null ? formatter(state, exception) : $"{formatter(state, exception)} {exception}");
            }
        }
    }
}
