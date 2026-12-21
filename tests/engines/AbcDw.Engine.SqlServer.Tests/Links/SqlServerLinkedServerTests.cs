using AbcDw.Engine.ContractTests;
using Xunit;

namespace AbcDw.Engine.SqlServer.Tests;

/// <summary>
/// Links from a database on SQL Server to another SQL Server, through linked servers: enabling
/// them, making, trying, changing, copying, and dropping one, what is outside a batch's
/// transaction and undone with it, reading the other server, and reading it as the engineer.
/// </summary>
/// <remarks>
/// Each test has a database of its own, set up by a login that owns nothing on the server and
/// may make linked servers and logins, as a deployment's login may. The step only an
/// administrator of the server may take is taken as the container's administrator, from what
/// the state of the kind says. The other server is a second container, reached by the name its
/// certificate is issued for.
/// </remarks>
public sealed class SqlServerLinkedServerTests(SqlServerFixture sqlServer) : IAsyncLifetime
{
    private SqlServerSqlDbController _controller = null!;
    private (string Database, string Login, string Password) _remote;
    private string _database = "";

    private ISqlDbController Controller => _controller;

    private static readonly SqlObjectName Orders = new("dbo", "Orders");

    public async ValueTask InitializeAsync()
    {
        _remote = await sqlServer.CreateSourceDatabaseAsync();
        await sqlServer.SourceAsync(
            $"""
            USE [{_remote.Database}];
            CREATE TABLE dbo.Orders (
                OrderId int PRIMARY KEY, Customer nvarchar(40) NOT NULL, Amount decimal(10, 2), PlacedAt datetimeoffset(7),
                Flag bit, Notes nvarchar(max), Shape geography);
            INSERT INTO dbo.Orders (OrderId, Customer, Amount, PlacedAt, Flag) VALUES
                (1, N'Müller', 12.50, '2026-11-02T09:15:00+01:00', 1), (2, N'Acme', 899.00, NULL, 0), (3, N'Zeta', NULL, NULL, NULL);
            GO
            CREATE VIEW dbo.OrderNames AS SELECT OrderId, Customer FROM dbo.Orders;
            GO
            EXEC sp_addextendedproperty N'MS_Description', N'Every order.', N'SCHEMA', N'dbo', N'TABLE', N'Orders';
            EXEC sp_addextendedproperty N'MS_Description', N'Who ordered.', N'SCHEMA', N'dbo', N'TABLE', N'Orders', N'COLUMN', N'Customer';
            """);
        _controller = await sqlServer.CreateLinkingDatabaseAsync();
        _database = _controller.Connection.Database!;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<SqlLinkKindState> KindAsync() =>
        Assert.Single(await Controller.QueryAsync(new GetLinkKindsQuery()), kind => kind.Kind == SqlLinkKind.SqlServer);

    /// <summary>
    /// Enables links to a SQL Server, and has the server trust what the database signs with,
    /// as an administrator of the server does with the statement the state of the kind gives.
    /// </summary>
    private async Task EnableAsync()
    {
        await Controller.ExecuteAsync(new EnableLinkKindCommand(SqlLinkKind.SqlServer));
        var state = await KindAsync();
        const string with = "An administrator of the server can trust it with: ";
        Assert.Equal(SqlLinkAvailability.NotAvailable, state.Availability);
        await sqlServer.ExecuteAsync(state.Reason![(state.Reason.IndexOf(with, StringComparison.Ordinal) + with.Length)..]);
        Assert.Equal(SqlLinkAvailability.Available, (await KindAsync()).Availability);
    }

    private SqlLink LinkTo(string? database = null, int port = 1433) => new()
    {
        Name = SqlEngineFixture.Unique("link"),
        Kind = SqlLinkKind.SqlServer,
        Server = SqlServerFixture.SourceName,
        Port = port,
        Database = database ?? _remote.Database,
        User = _remote.Login,
        Encryption = SqlLinkEncryption.VerifyFull,
    };

    private SqlSecret Password => new(_remote.Password);

    private async Task<SqlLink> CreateLinkAsync()
    {
        var link = LinkTo();
        await Controller.ExecuteAsync(new CreateLinkCommand(link, Password));
        return link;
    }

    private string LinkedServerOf(string link) => $"{_database}.{link}";

    private async Task<bool> LinkedServerExistsAsync(string link) =>
        (await sqlServer.ReadAsync($"SELECT COUNT(*) FROM sys.servers WHERE name = N'{LinkedServerOf(link)}'"))[0] == "1";

    // Whether links can be made

    [Fact]
    public async Task EnablingTiesTheEngineerToALoginSignsWhatRunsAsItAndAnAdministratorHasTheServerTrustIt()
    {
        var before = await KindAsync();
        Assert.Equal(SqlLinkAvailability.CanBeEnabled, before.Availability);
        Assert.StartsWith("This database does not run the SQL of transformations as a login of its own yet", before.Reason);
        Assert.Equal([SqlLinkEncryption.VerifyFull], before.Encryptions);
        Assert.StartsWith("SQL Server lets only a system administrator use a linked server", before.EncryptionNote);
        Assert.Equal(SqlLinkAvailability.NotAvailable, before.Definitions);

        await Controller.ExecuteAsync(new EnableLinkKindCommand(SqlLinkKind.SqlServer));

        // What the database keeps is in place: the engineer's user is a login's, which is
        // disabled, and the routine that runs as it is signed.
        var login = $"{_database}.run_as_abcdw_engineer";
        Assert.Equal(
            [login],
            await sqlServer.ReadAsync("SELECT SUSER_SNAME(sid) FROM sys.database_principals WHERE name = N'run_as_abcdw_engineer'", _database));
        Assert.Equal(["True"], await sqlServer.ReadAsync($"SELECT is_disabled FROM sys.server_principals WHERE name = N'{login}'"));
        Assert.Equal(
            ["1"],
            await sqlServer.ReadAsync(
                "SELECT COUNT(*) FROM sys.crypt_properties WHERE major_id = OBJECT_ID(N'transform.up_run_as_engineer')", _database));

        // A login that may not vouch for logins on the whole server is told what an administrator does.
        var waiting = await KindAsync();
        Assert.Equal(SqlLinkAvailability.NotAvailable, waiting.Availability);
        Assert.StartsWith(
            "The server does not trust the certificate this database signs the engineer's procedures with yet, so the " +
            $"SQL of transformations cannot read through a linked server. An administrator of the server can trust it " +
            $"with: USE [{_database}]; DECLARE @certificate",
            waiting.Reason);

        await sqlServer.ExecuteAsync(waiting.Reason![(waiting.Reason.IndexOf("with: ", StringComparison.Ordinal) + 6)..]);
        var after = await KindAsync();
        Assert.Equal(SqlLinkAvailability.Available, after.Availability);
        Assert.Null(after.Reason);
    }

    [Fact]
    public async Task ALinkIsRefusedUntilItsKindIsEnabledAndThenWhenItIsToBeEncryptedAnotherWay()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new CreateLinkCommand(LinkTo(), Password)));
        Assert.StartsWith("A link to a SQL Server cannot be made here. This database does not run", refused.Message);

        await EnableAsync();
        foreach (var encryption in new[] { SqlLinkEncryption.Prefer, SqlLinkEncryption.Require })
        {
            var other = await Assert.ThrowsAsync<InvalidOperationException>(
                () => Controller.ExecuteAsync(new CreateLinkCommand(LinkTo() with { Encryption = encryption }, Password)));
            Assert.StartsWith(
                $"A link to a SQL Server is encrypted here as VerifyFull only, not as {encryption}. SQL Server lets only",
                other.Message);
        }
    }

    // Making and trying a link

    [Fact]
    public async Task ALinkIsALinkedServerOfItsOwnThatOnlyAbcDwAndTheEngineerSignInThrough()
    {
        await EnableAsync();
        var link = await CreateLinkAsync();

        Assert.Equal(link, await Controller.QueryAsync(new GetLinkQuery(link.Name)));
        var server = LinkedServerOf(link.Name);
        Assert.Equal(
            [$"{SqlServerFixture.SourceName},1433|0|0|"],
            await sqlServer.ReadAsync(
                "SELECT CONCAT(data_source, N'|', is_rpc_out_enabled, N'|', is_remote_login_enabled, N'|', provider_string) " +
                $"FROM sys.servers WHERE name = N'{server}'"));
        var mapped = await sqlServer.ReadAsync(
            "SELECT CONCAT(SUSER_NAME(l.local_principal_id), N'>', l.remote_name) FROM sys.linked_logins l " +
            $"JOIN sys.servers s ON s.server_id = l.server_id WHERE s.name = N'{server}' ORDER BY 1");
        Assert.Equal(2, mapped.Count);
        Assert.Contains($"{_database}.run_as_abcdw_engineer>{_remote.Login}", mapped);
        Assert.DoesNotContain(mapped, each => each!.StartsWith('>'));
    }

    [Fact]
    public async Task ALinkReachesTheOtherServerAndSeesItsDatabases()
    {
        await EnableAsync();
        var link = await CreateLinkAsync();

        var test = await Controller.QueryAsync(new TestLinkQuery(link.Name));

        Assert.True(test.Reached, test.Error);
        Assert.StartsWith("2025", test.Version);
        Assert.Contains(_remote.Database, test.Databases);
        Assert.DoesNotContain("master", test.Databases);
    }

    [Fact]
    public async Task ALinkThatDoesNotReachIsMadeAllTheSameAndSaysWhy()
    {
        await EnableAsync();
        var wrongPassword = LinkTo();
        var noSuchDatabase = LinkTo(database: "no_such_database");
        var nothingListening = LinkTo(port: 1);
        await Controller.ExecuteAsync(new CreateLinkCommand(wrongPassword, new SqlSecret("Wrong-password-1")));
        await Controller.ExecuteAsync(new CreateLinkCommand(noSuchDatabase, Password));
        await Controller.ExecuteAsync(new CreateLinkCommand(nothingListening, Password));

        var refused = await Controller.QueryAsync(new TestLinkQuery(wrongPassword.Name));
        var missing = await Controller.QueryAsync(new TestLinkQuery(noSuchDatabase.Name));
        var silent = await Controller.QueryAsync(new TestLinkQuery(nothingListening.Name));

        Assert.All([refused, missing, silent], test =>
        {
            Assert.False(test.Reached);
            Assert.Null(test.Version);
            Assert.DoesNotContain("Wrong-password-1", test.Error);
            Assert.DoesNotContain(_remote.Password, test.Error);
        });
        Assert.Contains($"Login failed for user '{_remote.Login}'.", refused.Error);
        Assert.Contains("no_such_database", missing.Error);
        Assert.NotEmpty(silent.Error!);
    }

    [Fact]
    public async Task ALinkedServerThatIsMadeForABatchThatIsUndoneIsDroppedAgainAndAPreviewLeavesNone()
    {
        await EnableAsync();
        var previewed = LinkTo();
        var preview = await Controller.QueryAsync(new PreviewBatchQuery([new CreateLinkCommand(previewed, Password)]));
        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        Assert.Contains(preview.Steps.Single().Statements, statement => statement.StartsWith("EXEC sys.sp_addlinkedserver", StringComparison.Ordinal));
        Assert.DoesNotContain(preview.Steps.Single().Statements, statement => statement.Contains(_remote.Password, StringComparison.Ordinal));
        Assert.False(await LinkedServerExistsAsync(previewed.Name));

        var failing = LinkTo();
        await Assert.ThrowsAsync<SqlBatchException>(() => Controller.ExecuteAsync(new BatchCommand(
        [
            new CreateLinkCommand(failing, Password),
            new CreateLinkedTableCommand(new SqlObjectName("dbo", "nothing"), "no_such_link", Orders, [new("OrderId")]),
        ])));
        Assert.False(await LinkedServerExistsAsync(failing.Name));
        Assert.Null(await Controller.QueryAsync(new GetLinkQuery(failing.Name)));
    }

    [Fact]
    public async Task ALinkIsRepointedOnlyOnceTheBatchIsKeptAndItsLoginChangesOnlyWithAPassword()
    {
        await EnableAsync();
        var link = await CreateLinkAsync();

        // A preview of a change changes nothing.
        await Controller.QueryAsync(new PreviewBatchQuery([new AlterLinkCommand(link with { Port = 1 })]));
        Assert.Equal(link, await Controller.QueryAsync(new GetLinkQuery(link.Name)));

        await Controller.ExecuteAsync(new AlterLinkCommand(link with { Port = 1 }));
        Assert.Equal(1, (await Controller.QueryAsync(new GetLinkQuery(link.Name)))!.Port);
        Assert.False((await Controller.QueryAsync(new TestLinkQuery(link.Name))).Reached);

        // Back where it was, with the password it kept.
        await Controller.ExecuteAsync(new AlterLinkCommand(link));
        Assert.True((await Controller.QueryAsync(new TestLinkQuery(link.Name))).Reached);

        var other = await sqlServer.CreateSourceDatabaseAsync();
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new AlterLinkCommand(link with { User = other.Login, Database = other.Database })));
        Assert.StartsWith("A linked server keeps a login only together with its password", refused.Message);

        var signedIn = link with { User = other.Login, Database = other.Database };
        await Controller.ExecuteAsync(new AlterLinkCommand(signedIn, new SqlSecret(other.Password)));
        Assert.Equal(signedIn, await Controller.QueryAsync(new GetLinkQuery(link.Name)));
        var test = await Controller.QueryAsync(new TestLinkQuery(link.Name));
        Assert.True(test.Reached, test.Error);
    }

    [Fact]
    public async Task ACopyIsTheSameLinkedServerWithAnotherDatabaseAndItIsDroppedOnlyAfterTheCopies()
    {
        await EnableAsync();
        var link = await CreateLinkAsync();
        var other = await sqlServer.CreateSourceDatabaseAsync();
        await sqlServer.SourceAsync(
            $"USE [{other.Database}]; CREATE USER [{_remote.Login}] FOR LOGIN [{_remote.Login}]; " +
            $"ALTER ROLE db_datareader ADD MEMBER [{_remote.Login}];");
        var copy = SqlEngineFixture.Unique("link");

        await Controller.ExecuteAsync(new CopyLinkCommand(link.Name, copy, other.Database));

        Assert.Equal(link with { Name = copy, Database = other.Database }, await Controller.QueryAsync(new GetLinkQuery(copy)));
        Assert.True((await Controller.QueryAsync(new TestLinkQuery(copy))).Reached);
        Assert.False(await LinkedServerExistsAsync(copy));

        var kept = await Assert.ThrowsAsync<InvalidOperationException>(() => Controller.ExecuteAsync(new DropLinkCommand(link.Name)));
        Assert.Equal($"Link {link.Name} cannot be dropped because something still reads through it.", kept.Message);

        await Controller.ExecuteAsync(new DropLinkCommand(copy));
        Assert.Null(await Controller.QueryAsync(new GetLinkQuery(copy)));
        Assert.True(await LinkedServerExistsAsync(link.Name));

        await Controller.ExecuteAsync(new DropLinkCommand(link.Name));
        Assert.Null(await Controller.QueryAsync(new GetLinkQuery(link.Name)));
        Assert.False(await LinkedServerExistsAsync(link.Name));
    }

    // What is on the other server

    [Fact]
    public async Task ItsTablesColumnsCommentsAndRowsAreReadThere()
    {
        await EnableAsync();
        var link = await CreateLinkAsync();

        var relations = await Controller.QueryAsync(new GetLinkRelationsQuery(link.Name));
        Assert.Contains(new SqlRelation(Orders, SqlRelationKind.Table), relations);
        Assert.Contains(new SqlRelation(new SqlObjectName("dbo", "OrderNames"), SqlRelationKind.View), relations);

        var columns = (await Controller.QueryAsync(new GetLinkRelationColumnsQuery(link.Name, Orders)))!;
        Assert.Equal(["OrderId", "Customer", "Amount", "PlacedAt", "Flag", "Notes", "Shape"], columns.Select(column => column.Name));
        Assert.Equal(
            [SqlDataKind.Int32, SqlDataKind.String, SqlDataKind.Decimal, SqlDataKind.DateTimeOffset, SqlDataKind.Boolean,
             SqlDataKind.String, null],
            columns.Select(column => column.Column?.DataKind));
        Assert.Equal(40, columns[1].Column!.MaxLength);
        Assert.Equal("Who ordered.", columns[1].Comment);
        Assert.Equal((10, 2), (columns[2].Column!.Precision, columns[2].Column!.Scale));
        Assert.Equal("No data kind represents its type, geography.", columns[6].Unusable);
        Assert.Equal("Every order.", await Controller.QueryAsync(new GetLinkRelationCommentQuery(link.Name, Orders)));

        var page = (await Controller.QueryAsync(new GetLinkRowsQuery(link.Name, Orders, limit: 2)))!;
        Assert.Equal(3, page.TotalRowCount);
        Assert.Equal([1, 2], page.Rows.Select(row => (int)row[0]!));
        Assert.Equal("Müller", page.Rows[0][1]);
        Assert.Equal(new DateTimeOffset(2026, 11, 2, 8, 15, 0, TimeSpan.Zero), page.Rows[0][3]);

        var last = (await Controller.QueryAsync(
            new GetLinkRowsQuery(link.Name, Orders, limit: 2, offset: 0) { Sorts = [new SqlSort(new("Customer"), Descending: true)] }))!;
        Assert.Equal([3, 1], last.Rows.Select(row => (int)row[0]!));
    }

    // Reading it from transformations

    [Fact]
    public async Task ADatasetOfTheOtherServerIsReadByTheSqlOfATransformationAsTheEngineer()
    {
        await EnableAsync();
        var connection = new DataConnection
        {
            Id = SqlEngineFixture.Unique("mssql"),
            Kind = SqlLinkKind.SqlServer,
            Server = SqlServerFixture.SourceName,
            Port = 1433,
            Database = "master",
            Login = _remote.Login,
            Encryption = SqlLinkEncryption.VerifyFull,
        };
        await new DataConnectionController(Controller).CreateAsync(connection, Password);
        var sources = new DataSourceController(Controller);
        var source = new DataSource { Id = SqlEngineFixture.Unique("sales"), ConnectionId = connection.Id, Database = _remote.Database };
        await sources.CreateAsync(source);
        await sources.RegisterAsync(source.Id, "orders", Orders, [new("OrderId"), new("Customer"), new("PlacedAt")]);

        Assert.Null(await sources.GetReadRefusalAsync((await sources.GetDatasetAsync(source.Id, "orders"))!));
        var rows = await new DataTransformationController(Controller).PreviewRowsAsync(
            $"SELECT OrderId, Customer FROM [{source.Schema}].[orders] WHERE OrderId = 1", 10);
        Assert.Equal("Müller", Assert.Single(rows.Rows)[1]);

        // What stands behind the dataset is read through it only, and the other server not directly.
        var behind = await Assert.ThrowsAnyAsync<Exception>(() => new DataTransformationController(Controller).PreviewRowsAsync(
            $"SELECT OrderId FROM [{source.LinkedSchema}].[orders]", 10));
        Assert.Contains("not a registered dataset", behind.Message);
        var direct = await Assert.ThrowsAnyAsync<Exception>(() => new DataTransformationController(Controller).PreviewRowsAsync(
            $"SELECT * FROM OPENQUERY([{LinkedServerOf(connection.Link)}], 'SELECT 1 AS one')", 10));
        Assert.Contains("OPENQUERY asks another server directly", direct.Message);

        // A refresh loads its table through the link, as the engineer, in a transaction of its own.
        var transformation = new DataTransformation
        {
            Id = SqlEngineFixture.Unique("orders"),
            InputSql = $"SELECT OrderId AS id, Customer AS customer FROM [{source.Schema}].[orders]",
            Columns =
            [
                new SqlColumn { Name = new("id"), DataKind = SqlDataKind.Int32 },
                new SqlColumn { Name = new("customer"), DataKind = SqlDataKind.String, MaxLength = 40 },
            ],
            MergeKeyColumns = [new("id")],
        };
        await new DataTransformationController(Controller).RegisterAsync(transformation);
        var refreshes = new DataRefreshController(Controller);
        Assert.Equal(DataRefreshStatus.Succeeded, (await refreshes.RefreshAsync(transformation.Id)).Status);
        var loaded = await Controller.QueryAsync(
            new GetRowsQuery(DataTransformationInternalDefinition.OutputTableOf(transformation.Id), 10) { Sorts = [new SqlSort(new("id"))] });
        Assert.Equal(["Müller", "Acme", "Zeta"], loaded.Rows.Select(row => (string?)row[1]));

        // When the other server refuses the rows, the refresh fails and says why, as any other
        // does. (A login that is denied a table, and may not see its definition either, sees
        // nothing of it, and its dataset no longer agrees with what was registered.)
        await sqlServer.SourceAsync(
            $"USE [{_remote.Database}]; GRANT VIEW DEFINITION ON dbo.Orders TO [{_remote.Login}]; " +
            $"DENY SELECT ON dbo.Orders TO [{_remote.Login}];");
        var refused = await refreshes.RefreshAsync(transformation.Id);
        Assert.Equal(DataRefreshStatus.Failed, refused.Status);
        Assert.True(
            refused.Executions[0].Reason!.Contains(
                "The other server refused what it was asked, as it does when the login of the connection may not read " +
                "a table it names.",
                StringComparison.Ordinal),
            refused.Executions[0].Reason);
        Assert.DoesNotContain("linked server \"", refused.Executions[0].Reason, StringComparison.Ordinal);

        await sqlServer.SourceAsync($"USE [{_remote.Database}]; REVOKE SELECT ON dbo.Orders TO [{_remote.Login}];");
        Assert.Equal(DataRefreshStatus.Succeeded, (await refreshes.RefreshAsync(transformation.Id)).Status);
    }

    [Fact]
    public async Task ADatasetOfATableTheLoginMayNotReadIsRefusedBeforeAnythingIsMade()
    {
        await EnableAsync();
        var link = await CreateLinkAsync();
        await sqlServer.SourceAsync(
            $"USE [{_remote.Database}]; GRANT VIEW DEFINITION ON dbo.OrderNames TO [{_remote.Login}]; " +
            $"DENY SELECT ON dbo.OrderNames TO [{_remote.Login}];");
        var schema = SqlEngineFixture.Unique("remote");
        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Controller.ExecuteAsync(
            new CreateLinkedTableCommand(new SqlObjectName(schema, "names"), link.Name, new SqlObjectName("dbo", "OrderNames"), [new("OrderId")])));

        Assert.StartsWith(
            $"dbo.OrderNames in database {_remote.Database} on {SqlServerFixture.SourceName} cannot be read as {_remote.Login}. ",
            refused.Message);
        Assert.Contains("the current user does not have permissions on that object.", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("linked server \"", refused.Message, StringComparison.Ordinal);
        Assert.Null(await Controller.QueryAsync(new GetRelationColumnsQuery(new SqlObjectName(schema, "names"))));
    }
}
