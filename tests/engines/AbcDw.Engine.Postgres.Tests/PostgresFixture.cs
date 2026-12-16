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
    // The one server is both ends of every link the tests make, and the test classes run side
    // by side, so it takes more connections at once than a server allows as it comes.
    private readonly PostgreSqlContainer _container =
        new PostgreSqlBuilder("postgres:17").WithCommand("-c", "max_connections=300").Build();
    private PostgresSqlDbController? _controller;

    public override ISqlDbController Controller =>
        _controller ?? throw new InvalidOperationException("The fixture has not been initialized.");

    public override async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        _controller = new PostgresSqlDbController(_container.GetConnectionString());
        await new AbcDwDatabase(_controller).SetUpAsync();
    }

    // A second server, which offers encryption as the first does not, with the certificate
    // the image comes with: one that no authority issued, and that names no server. It is
    // started when a test first asks for it.
    private readonly Lazy<Task<PostgreSqlContainer>> _encrypted = new(async () =>
    {
        var container = new PostgreSqlBuilder("postgres:17")
            .WithCommand(
                "-c", "ssl=on",
                "-c", "ssl_cert_file=/etc/ssl/certs/ssl-cert-snakeoil.pem",
                "-c", "ssl_key_file=/etc/ssl/private/ssl-cert-snakeoil.key")
            .Build();
        await container.StartAsync();
        return container;
    });

    /// <summary>
    /// Another server, which offers encryption, with a certificate that no authority issued:
    /// its address as the first server reaches it, and a login with its password.
    /// </summary>
    public async Task<(string Address, string Login, string Password)> GetEncryptedServerAsync()
    {
        var container = await _encrypted.Value;
        var settings = new NpgsqlConnectionStringBuilder(container.GetConnectionString());
        return (container.IpAddress, settings.Username!, settings.Password!);
    }

    public override async ValueTask DisposeAsync()
    {
        if (_encrypted.IsValueCreated)
        {
            await (await _encrypted.Value).DisposeAsync();
        }

        await DisposeOwnDatabasesAsync();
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

    // PostgreSQL replaces a view in place only when its columns stay as they were.
    public override bool GivesAViewMadeWithOtherColumnsToItsMaker => true;

    public override string ParameterReference(string parameterName) => parameterName;

    public override string WaitSql(int seconds) => $"PERFORM pg_sleep({seconds});";

    public override async Task<ISqlDbController> CreateControllerOfLimitedLoginAsync() =>
        ControllerFor(await CreateLoginAsync());

    public override IReadOnlyList<SqlObjectName> CatalogRelations { get; } =
    [
        new("pg_catalog", "pg_roles"),
        new("pg_catalog", "pg_user_mappings"),
        new("pg_catalog", "pg_shadow"),
        new("pg_catalog", "pg_stat_activity"),
        new("information_schema", "tables"),
        new("information_schema", "user_mapping_options"),
    ];

    public override Task CreateTableWithUnsupportedColumnAsync(SqlObjectName table) => ExecuteAsync(
        $"""
        CREATE TABLE "{table.Schema}"."{table.Name}" (id bigint, outline point);
        INSERT INTO "{table.Schema}"."{table.Name}" VALUES (7, point(1, 2));
        """);

    public override Task CommentOnColumnAsync(SqlObjectName relation, string column, string comment) => ExecuteAsync(
        $"""COMMENT ON COLUMN "{relation.Schema}"."{relation.Name}"."{column}" IS '{comment.Replace("'", "''")}'""");

    public override Task CommentOnRelationAsync(SqlObjectName relation, string comment) => ExecuteAsync(
        $"""
        DO $$ BEGIN
          EXECUTE format('COMMENT ON %s %I.%I IS %L',
            CASE (SELECT c.relkind FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                  WHERE n.nspname = '{relation.Schema}' AND c.relname = '{relation.Name}')
              WHEN 'v' THEN 'VIEW' WHEN 'm' THEN 'MATERIALIZED VIEW' WHEN 'f' THEN 'FOREIGN TABLE' ELSE 'TABLE' END,
            '{relation.Schema}', '{relation.Name}', '{comment.Replace("'", "''")}');
        END $$
        """);

    /// <summary>Runs SQL directly, for setup that PostgreSQL-only tests need.</summary>
    /// <param name="sql">The statements to run, as the superuser of the container.</param>
    /// <param name="database">The database to run them in, or null for the one the controller under test uses.</param>
    public async Task ExecuteAsync(string sql, string? database = null)
    {
        await using var connection = new NpgsqlConnection(SettingsFor(database).ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Runs a query directly, as the superuser of the container, and returns its one value as text.</summary>
    public async Task<string?> ScalarAsync(string sql, string? database = null)
    {
        await using var connection = new NpgsqlConnection(SettingsFor(database).ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (await command.ExecuteScalarAsync())?.ToString();
    }

    // What link tests need: a server to link to, and logins that are not superusers.

    /// <summary>
    /// The address the server has inside the container's network. A link that goes there
    /// reaches this same server over the network, which asks for a password, as another
    /// server would. A connection to localhost is let in without one.
    /// </summary>
    public string ServerAddress => _container.IpAddress;

    /// <summary>The port the server listens on at <see cref="ServerAddress"/>.</summary>
    public const int ServerPort = 5432;

    /// <summary>The name of the database the controller under test uses.</summary>
    public string DatabaseName => SettingsFor(null).Database!;

    /// <summary>
    /// Creates a login that is not a superuser, with a password of its own, and returns its
    /// name and password. It may connect to every database and owns nothing.
    /// </summary>
    public async Task<(string Name, string Password)> CreateLoginAsync()
    {
        var login = (Name: Unique("login"), Password: $"pw-{Guid.NewGuid():N}");
        await ExecuteAsync($"CREATE ROLE \"{login.Name}\" LOGIN PASSWORD '{login.Password}'");
        return login;
    }

    /// <summary>A controller that connects to a database as the given login. The caller disposes it.</summary>
    public PostgresSqlDbController ControllerFor((string Name, string Password) login, string? database = null)
    {
        var settings = SettingsFor(database);
        settings.Username = login.Name;
        settings.Password = login.Password;
        return new PostgresSqlDbController(settings.ConnectionString);
    }

    /// <summary>
    /// Creates a database of its own on the server, with a table <c>public.items</c> of two
    /// rows that the given login may read, and returns the database's name.
    /// </summary>
    public async Task<string> CreateDatabaseWithItemsAsync(string reader)
    {
        var name = Unique("remote");
        await ExecuteAsync($"CREATE DATABASE \"{name}\"");
        await ExecuteAsync(
            $"""
            CREATE TABLE public.items (id integer PRIMARY KEY, label text);
            INSERT INTO public.items VALUES (1, 'one'), (2, 'two');
            GRANT SELECT ON public.items TO "{reader}";
            """,
            name);
        return name;
    }

    /// <summary>
    /// Runs a query directly and returns the first value of each row as text, for what
    /// PostgreSQL-only tests need to see that the model does not show.
    /// </summary>
    public async Task<List<string?>> ReadAsync(string sql, string? database = null)
    {
        await using var connection = new NpgsqlConnection(SettingsFor(database).ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var values = new List<string?>();
        while (await reader.ReadAsync())
        {
            values.Add(reader.IsDBNull(0) ? null : reader.GetValue(0).ToString());
        }

        return values;
    }

    /// <summary>Everything the server has written to its log since the container started.</summary>
    public async Task<string> ReadServerLogAsync()
    {
        var (stdout, stderr) = await _container.GetLogsAsync();
        return stdout + stderr;
    }

    private NpgsqlConnectionStringBuilder SettingsFor(string? database)
    {
        var settings = new NpgsqlConnectionStringBuilder(_container.GetConnectionString());
        if (database is not null)
        {
            settings.Database = database;
        }

        return settings;
    }
}
