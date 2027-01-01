using AbcDw.Engine.ContractTests;
using AbcDw.Engine.SqlServer.Tests;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Networks;
using Microsoft.Data.SqlClient;
using Testcontainers.MsSql;
using Xunit;

// One SQL Server container serves every test class in this project.
[assembly: AssemblyFixture(typeof(SqlServerFixture))]

namespace AbcDw.Engine.SqlServer.Tests;

/// <summary>Runs the contract tests against SQL Server in a throwaway container.</summary>
public sealed class SqlServerFixture : SqlEngineFixture
{
    /// <summary>
    /// The image both servers are made from: SQL Server, with a test authority that its system
    /// trusts and a certificate that authority issued for <see cref="SourceName"/>. It is built
    /// from Links/Image the first time and kept by Docker from then on.
    /// </summary>
    public const string Image = "abcdw-test-mssql:2025";

    /// <summary>The name the second server is reached by, which its certificate is issued for.</summary>
    public const string SourceName = "abcdw-source-sqlserver";

    /// <summary>
    /// The most memory the server under test takes, in megabytes: it holds the databases of
    /// every class, so it is given more than a second server is.
    /// </summary>
    private const string ServerMegabytes = "3072";

    private readonly INetwork _network = new NetworkBuilder().Build();
    private MsSqlContainer? _server;
    private SqlServerSqlDbController? _controller;

    private MsSqlContainer Container =>
        _server ?? throw new InvalidOperationException("The fixture has not been initialized.");

    public override ISqlDbController Controller =>
        _controller ?? throw new InvalidOperationException("The fixture has not been initialized.");

    public override async ValueTask InitializeAsync()
    {
        await new ImageFromDockerfileBuilder()
            .WithDockerfileDirectory(
                CommonDirectoryPath.GetGitDirectory(),
                Path.Combine("tests", "engines", "AbcDw.Engine.SqlServer.Tests", "Links", "Image"))
            .WithDockerfile("Dockerfile")
            .WithName(Image)
            .WithCleanUp(false)
            .Build()
            .CreateAsync();
        await DockerMemory.MakeRoomForConnectionsAsync(Image);
        await _network.CreateAsync();
        _server = await StartedAsync(
            () => new MsSqlBuilder(Image).WithNetwork(_network).WithEnvironment(SqlServerMemoryLimit, ServerMegabytes).Build());
        _controller = new SqlServerSqlDbController(AdministratorConnectionString);
        await new AbcDwDatabase(_controller).SetUpAsync();
    }

    // A second server, for links to reach. It is started when a test first asks for it.
    private readonly Lazy<Task<MsSqlContainer>> _source;

    public SqlServerFixture() =>
        _source = new(() => StartedAsync(() =>
            new MsSqlBuilder(Image)
                .WithNetwork(_network)
                .WithNetworkAliases(SourceName)
                .WithEnvironment(SqlServerMemoryLimit, SecondSqlServerMegabytes)
                .Build()));

    /// <summary>
    /// Starts a server. SQL Server now and then stops while it starts for the first time, more
    /// often on a machine that a whole run keeps busy, so each server is given three tries.
    /// </summary>
    /// <param name="make">Makes a container that has not started, anew for each try.</param>
    private static async Task<MsSqlContainer> StartedAsync(Func<MsSqlContainer> make)
    {
        for (var attempt = 1; ; attempt++)
        {
            var container = make();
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
    }

    /// <summary>
    /// The settings of a connection to the server as its administrator: those the container
    /// gives, with the time to be let in that a busy machine asks for
    /// (<see cref="SqlEngineFixture.SecondsToConnect"/>). And a connection that was not let in
    /// is not held against the next: left to itself the client refuses every connection of
    /// the same settings for a while after one failed, without trying.
    /// </summary>
    private string AdministratorConnectionString => new SqlConnectionStringBuilder(Container.GetConnectionString())
    {
        ConnectTimeout = SecondsToConnect,
        PoolBlockingPeriod = PoolBlockingPeriod.NeverBlock,
    }.ConnectionString;

    /// <summary>Runs T-SQL on the second server as its administrator, sa, and fails when it does.</summary>
    /// <param name="sql">The statements, with GO between batches where SQL Server needs them.</param>
    public async Task SourceAsync(string sql)
    {
        var result = await (await _source.Value).ExecScriptAsync(sql);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"The second server refused the script: {result.Stderr}{result.Stdout}");
        }
    }

    /// <summary>
    /// Creates a database of its own on the second server, and a login that may read it, and
    /// returns their names and the login's password. The database has no tables yet.
    /// </summary>
    public async Task<(string Database, string Login, string Password)> CreateSourceDatabaseAsync()
    {
        var made = (Database: Unique("source"), Login: Unique("reader"), Password: $"Pw-{Guid.NewGuid():N}!");
        await SourceAsync(
            $"""
            CREATE LOGIN [{made.Login}] WITH PASSWORD = '{made.Password}', CHECK_POLICY = OFF;
            CREATE DATABASE [{made.Database}];
            GO
            USE [{made.Database}];
            CREATE USER [{made.Login}] FOR LOGIN [{made.Login}];
            ALTER ROLE db_datareader ADD MEMBER [{made.Login}];
            """);
        return made;
    }

    /// <summary>
    /// Creates a database of its own with AbcDw set up in it, and a login that owns nothing
    /// on the server and may make linked servers and logins, as a deployment's login that
    /// reaches other SQL Servers may, and returns a controller signed in as that login. The
    /// caller disposes it.
    /// </summary>
    public async Task<SqlServerSqlDbController> CreateLinkingDatabaseAsync()
    {
        var name = Unique("linking");
        var login = Unique("login");
        var password = $"Pw-{Guid.NewGuid():N}!";
        await ExecuteAsync(
            $"CREATE DATABASE [{name}]; CREATE LOGIN [{login}] WITH PASSWORD = '{password}'; " +
            $"GRANT ALTER ANY LINKED SERVER TO [{login}]; GRANT ALTER ANY LOGIN TO [{login}];");
        await ExecuteAsync($"CREATE USER [{login}] FOR LOGIN [{login}]; ALTER ROLE db_owner ADD MEMBER [{login}];", name);
        var controller = new SqlServerSqlDbController(
            new SqlConnectionStringBuilder(AdministratorConnectionString)
            {
                InitialCatalog = name, UserID = login, Password = password,
            }.ConnectionString);
        await new AbcDwDatabase(controller).SetUpAsync();
        return controller;
    }

    public override async ValueTask DisposeAsync()
    {
        await DisposeOwnDatabasesAsync();
        // A second server that never started has nothing to dispose.
        if (_source.IsValueCreated && _source.Value.IsCompletedSuccessfully)
        {
            await _source.Value.Result.DisposeAsync();
        }

        if (_server is not null)
        {
            await _server.DisposeAsync();
        }

        await _network.DisposeAsync();
    }

    public override async Task<ISqlDbController> CreateEmptyDatabaseAsync()
    {
        var name = Unique("empty");
        await ExecuteAsync($"CREATE DATABASE [{name}]");
        return new SqlServerSqlDbController(
            new SqlConnectionStringBuilder(AdministratorConnectionString) { InitialCatalog = name }.ConnectionString);
    }

    // Nothing listens on port 1, so the connection is refused.
    public override ISqlDbController CreateUnreachableController() => new SqlServerSqlDbController(
        "Server=127.0.0.1,1;Database=nowhere;User Id=nobody;Password=nothing;Connect Timeout=3;" +
        "ConnectRetryCount=0;TrustServerCertificate=True");

    // SQL Server alters a view whatever its columns become, and an altered view keeps its owner.
    public override bool GivesAViewMadeWithOtherColumnsToItsMaker => false;

    public override string ParameterReference(string parameterName) => $"@{parameterName}";

    public override string WaitSql(int seconds) => $"WAITFOR DELAY '00:00:{seconds:00}';";

    public override async Task<ISqlDbController> CreateControllerOfLimitedLoginAsync()
    {
        var login = Unique("login");
        var password = $"Pw-{Guid.NewGuid():N}!";
        await ExecuteAsync($"CREATE LOGIN [{login}] WITH PASSWORD = '{password}'; CREATE USER [{login}] FOR LOGIN [{login}];");
        return new SqlServerSqlDbController(
            new SqlConnectionStringBuilder(AdministratorConnectionString) { UserID = login, Password = password }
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

    /// <summary>
    /// Creates a database of its own with nothing of AbcDw's in it, and a login that may do
    /// everything in that database without being its owner or anything on the server, and
    /// returns a controller that is signed in as that login. The caller disposes it.
    /// </summary>
    public async Task<ISqlDbController> CreateEmptyDatabaseOfLimitedLoginAsync()
    {
        var name = Unique("limited");
        var login = Unique("login");
        var password = $"Pw-{Guid.NewGuid():N}!";
        await ExecuteAsync($"CREATE DATABASE [{name}]; CREATE LOGIN [{login}] WITH PASSWORD = '{password}';");
        await ExecuteAsync($"CREATE USER [{login}] FOR LOGIN [{login}]; ALTER ROLE db_owner ADD MEMBER [{login}];", name);
        return new SqlServerSqlDbController(
            new SqlConnectionStringBuilder(AdministratorConnectionString)
            {
                InitialCatalog = name, UserID = login, Password = password,
            }.ConnectionString);
    }

    /// <summary>The settings of a connection as the container's administrator, to a database of the server.</summary>
    /// <param name="database">The database, or null for the one every class shares.</param>
    /// <param name="isPooled">
    /// False for a connection that is closed for good when it is done with, as one must be that
    /// was made another user and may not have been made the administrator again.
    /// </param>
    private string ConnectionString(string? database, bool isPooled = true)
    {
        var settings = new SqlConnectionStringBuilder(AdministratorConnectionString) { Pooling = isPooled };
        if (database is not null)
        {
            settings.InitialCatalog = database;
        }

        return settings.ConnectionString;
    }

    /// <summary>Runs SQL directly, for setup that SQL Server-only tests need.</summary>
    /// <param name="sql">The SQL.</param>
    /// <param name="database">The database to run it in, or null for the one every class shares.</param>
    public override string DropRunAsRoutineSql(SqlRunAs runAs) => $"DROP PROCEDURE {runAs.Routine.Schema}.{runAs.Routine.Name}";

    // The consumer reads every table of a schema it was given, so one of them is refused by name.
    public override string RefuseReadSql(SqlObjectName relation, string role) =>
        $"DENY SELECT ON {relation.Schema}.{relation.Name} TO {role}";

    public override Task RunSqlAsync(ISqlDbController database, string sql) => ExecuteAsync(sql, database.Connection.Database);

    public async Task ExecuteAsync(string sql, string? database = null)
    {
        await using var connection = new SqlConnection(ConnectionString(database));
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// Runs a query directly and returns the first value of each row as text, for what
    /// SQL Server-only tests need to see that the model does not show.
    /// </summary>
    /// <param name="sql">The query.</param>
    /// <param name="database">The database to run it in, or null for the one every class shares.</param>
    /// <param name="asUser">
    /// A user of the database to run it as, with the rights of that user and no others, or
    /// null to run it as the container's administrator.
    /// </param>
    public async Task<List<string?>> ReadAsync(string sql, string? database = null, string? asUser = null)
    {
        await using var connection = new SqlConnection(ConnectionString(database, isPooled: asUser is null));
        await connection.OpenAsync();
        if (asUser is not null)
        {
            sql = $"EXECUTE AS USER = N'{asUser}';\n{sql}";
        }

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
