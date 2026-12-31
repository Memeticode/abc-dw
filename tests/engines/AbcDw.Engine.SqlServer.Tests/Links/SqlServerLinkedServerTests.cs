using AbcDw.Engine.ContractTests;
using Xunit;

namespace AbcDw.Engine.SqlServer.Tests;

/// <summary>
/// Links from a database on SQL Server to another SQL Server, through linked servers: enabling
/// them, making, trying, changing, copying, and dropping one, what is outside a batch's
/// transaction and undone with it, reading the other server, the constraints and indexes of
/// what it holds, and reading it as the engineer.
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
                Flag bit, Notes nvarchar(max), Branch hierarchyid);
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

    // A linked server is asked anew each time a statement reads through it, so a key that is
    // checked and the rows it is checked for could be of two moments: such a key is not checked.
    [Fact]
    public async Task WhatAStatementReadsTwiceThroughALinkedServerIsNotSaidToBeOfOneMoment() =>
        Assert.False((await KindAsync()).ReadsOneState);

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
        var reason = state.Reason!;
        await sqlServer.ExecuteAsync(reason[(reason.IndexOf(with, StringComparison.Ordinal) + with.Length)..]);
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

        // The constraints and indexes of what is there are read through the same linked server,
        // so they can be read when a link can be made.
        Assert.Equal(SqlLinkAvailability.CanBeEnabled, before.Definitions);
        Assert.Equal(before.Reason, before.DefinitionsReason);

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

        var statement = waiting.Reason!;
        await sqlServer.ExecuteAsync(statement[(statement.IndexOf("with: ", StringComparison.Ordinal) + 6)..]);
        var after = await KindAsync();
        Assert.Equal(SqlLinkAvailability.Available, after.Availability);
        Assert.Null(after.Reason);
        Assert.Equal(SqlLinkAvailability.Available, after.Definitions);
        Assert.Null(after.DefinitionsReason);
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
        Assert.Equal(["OrderId", "Customer", "Amount", "PlacedAt", "Flag", "Notes", "Branch"], columns.Select(column => column.Name));
        Assert.Equal(
            [SqlDataKind.Int32, SqlDataKind.String, SqlDataKind.Decimal, SqlDataKind.DateTimeOffset, SqlDataKind.Boolean,
             SqlDataKind.String, null],
            columns.Select(column => column.Column?.DataKind));
        Assert.Equal(40, columns[1].Column!.MaxLength);
        Assert.Equal("Who ordered.", columns[1].Comment);
        Assert.Equal((10, 2), (columns[2].Column!.Precision, columns[2].Column!.Scale));
        Assert.Equal("No data kind represents its type, hierarchyid.", columns[6].Unusable);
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

    [Fact]
    public async Task ItsShapesAreReadThereAndThroughADatasetAsThoseOfThisDatabaseAre()
    {
        await EnableAsync();
        await sqlServer.SourceAsync(
            $"""
            USE [{_remote.Database}];
            CREATE TABLE dbo.Places (Id int PRIMARY KEY, Name nvarchar(40), Spot geography, FloorPlan geometry);
            INSERT INTO dbo.Places VALUES
                (1, N'Rotterdam', geography::Point(51.9225, 4.47917, 4326), geometry::STGeomFromText('POINT (1 2 NULL 4)', 28992)),
                (2, N'Arc', geography::STGeomFromText('CIRCULARSTRING(4 51, 4.5 51.5, 5 51)', 4326), NULL),
                (3, N'Nothing', NULL, NULL);
            CREATE TABLE dbo.Halves (Id int PRIMARY KEY, Area geography);
            INSERT INTO dbo.Halves VALUES (1, geography::STGeomFromText('POLYGON((4 51, 4 52, 5 52, 5 51, 4 51))', 4326));
            """);
        var places = new SqlObjectName("dbo", "Places");
        var connection = new DataConnection
        {
            Id = SqlEngineFixture.Unique("mssql"),
            Kind = SqlLinkKind.SqlServer,
            Server = SqlServerFixture.SourceName,
            Port = 1433,
            Database = _remote.Database,
            Login = _remote.Login,
            Encryption = SqlLinkEncryption.VerifyFull,
        };
        await new DataConnectionController(Controller).CreateAsync(connection, Password);
        var source = new DataSource { Id = SqlEngineFixture.Unique("src"), ConnectionId = connection.Id, Database = _remote.Database };
        var sources = new DataSourceController(Controller);
        var databases = new DatabaseSourceController(Controller);
        await databases.CreateAsync(source);

        var columns = (await databases.GetRelationColumnsAsync(source, places))!;
        Assert.Equal(
            ["Id:Int32", "Name:String", "Spot:Geography", "FloorPlan:Geometry"],
            columns.Select(column => $"{column.Name}:{column.Column?.DataKind}"));
        object?[][] expected =
        [
            [1, "Rotterdam", "POINT (4.47917 51.9225)", "SRID=28992;POINT M (1 2 4)"],
            [2, "Arc", "CIRCULARSTRING (4 51, 4.5 51.5, 5 51)", null],
            [3, "Nothing", null, null],
        ];
        Assert.Equal(expected, (await databases.GetRelationRowsAsync(source, places, 10))!.Rows.Select(row => row.ToArray()).ToArray());

        await databases.RegisterAsync(source.Id, "places", places, [new("Id"), new("Name"), new("Spot"), new("FloorPlan")]);
        var dataset = (await sources.GetDatasetAsync(source.Id, "places"))!;
        Assert.Equal(expected, (await sources.GetRowsAsync(dataset, 10)).Rows.Select(row => row.ToArray()).ToArray());
        Assert.Empty(await sources.GetProblemsAsync(dataset));

        // An area that is the larger side of its ring there is refused, with the reason.
        var half = await Assert.ThrowsAsync<InvalidOperationException>(
            () => databases.GetRelationRowsAsync(source, new SqlObjectName("dbo", "Halves"), 10));
        Assert.EndsWith(
            "A shape of column Area covers more than half the earth. An area on the earth is the smaller side of its ring " +
            "here, whichever way round the ring is written.",
            half.Message);
    }

    // The constraints and indexes of what is there

    /// <summary>
    /// Gives the database on the other server the schema <see cref="SqlServerSales"/> describes.
    /// The login of the links reads it, and may not see definitions.
    /// </summary>
    private Task CreateSalesAsync() => sqlServer.SourceAsync(SqlServerSales.Script(_remote.Database));

    private Task LetTheLoginSeeDefinitionsAsync() =>
        sqlServer.SourceAsync(SqlServerSales.LetSeeDefinitions(_remote.Database, _remote.Login));

    private async Task<IEnumerable<string>> ConstraintsAsync(SqlLink link, SqlObjectName relation) =>
        (await Controller.QueryAsync(new GetLinkRelationConstraintsQuery(link.Name, relation)))!.Select(RelationText.Of);

    private async Task<IEnumerable<string>> IndexesAsync(SqlLink link, SqlObjectName relation) =>
        (await Controller.QueryAsync(new GetLinkRelationIndexesQuery(link.Name, relation)))!.Select(RelationText.Of);

    [Fact]
    public async Task ItsConstraintsAndIndexesAreReadThereAsThisDatabaseWritesItsOwn()
    {
        await EnableAsync();
        Assert.Equal(SqlLinkAvailability.Available, (await KindAsync()).Definitions);
        await CreateSalesAsync();
        await LetTheLoginSeeDefinitionsAsync();
        var link = await CreateLinkAsync();

        Assert.Equal(SqlServerSales.ConstraintsOfCustomers(), await ConstraintsAsync(link, SqlServerSales.Customers));
        Assert.Equal(SqlServerSales.ConstraintsOfOrders, await ConstraintsAsync(link, SqlServerSales.Orders));
        Assert.Equal(SqlServerSales.IndexesOfCustomers, await IndexesAsync(link, SqlServerSales.Customers));
        Assert.Equal(SqlServerSales.IndexesOfOrders(), await IndexesAsync(link, SqlServerSales.Orders));

        // A source reads another database of the server through the linked server of its
        // connection, and is told what that database holds, not what the connection's does.
        var other = await sqlServer.CreateSourceDatabaseAsync();
        await sqlServer.SourceAsync(
            $"""
            USE [{other.Database}];
            CREATE USER [{_remote.Login}] FOR LOGIN [{_remote.Login}];
            ALTER ROLE db_datareader ADD MEMBER [{_remote.Login}];
            GO
            CREATE SCHEMA sales;
            GO
            CREATE TABLE sales.Orders (OrderId int NOT NULL CONSTRAINT PK_Elsewhere PRIMARY KEY);
            """);
        var copy = SqlEngineFixture.Unique("link");
        await Controller.ExecuteAsync(new CopyLinkCommand(link.Name, copy, other.Database));
        Assert.Equal(
            ["PK_Elsewhere | PrimaryKey | OrderId | - | PRIMARY KEY CLUSTERED ([OrderId]) | validated"],
            (await Controller.QueryAsync(new GetLinkRelationConstraintsQuery(copy, SqlServerSales.Orders)))!.Select(RelationText.Of));
        Assert.Null(await Controller.QueryAsync(new GetLinkRelationIndexesQuery(copy, SqlServerSales.Customers)));
    }

    [Fact]
    public async Task AConditionIsShownOnlyToALoginThatMaySeeDefinitionsThereAndIsSaidToBeThereOtherwise()
    {
        await EnableAsync();
        await CreateSalesAsync();
        var link = await CreateLinkAsync();
        var hidden = SqlServerSales.Hidden(_remote.Login);

        // A login that only reads the rows is told that there is a check, and which columns it
        // is about, and that an index holds only some of the rows, but not the condition.
        Assert.Equal(SqlServerSales.ConstraintsOfCustomers(hidden), await ConstraintsAsync(link, SqlServerSales.Customers));
        Assert.Equal(SqlServerSales.IndexesOfOrders(hidden), await IndexesAsync(link, SqlServerSales.Orders));

        await LetTheLoginSeeDefinitionsAsync();

        Assert.Equal(SqlServerSales.ConstraintsOfCustomers(), await ConstraintsAsync(link, SqlServerSales.Customers));
        Assert.Equal(SqlServerSales.IndexesOfOrders(), await IndexesAsync(link, SqlServerSales.Orders));
    }

    [Fact]
    public async Task TheKeysOfManyRelationsAreReadTogetherInAsManyQuestionsAsTheyNeed()
    {
        await EnableAsync();
        await CreateSalesAsync();
        var link = await CreateLinkAsync();

        // More names than one question to the other server has room for, most of which are not
        // there, and the customers after all of them.
        var missing = Enumerable.Range(0, 150)
            .Select(i => new SqlObjectName("sales", $"Missing_{i}_{new string('x', 60)}"))
            .ToArray();
        var keys = await Controller.QueryAsync(new GetLinkRelationKeysQuery(
            link.Name, [SqlServerSales.Orders, SqlServerSales.OpenOrders, .. missing, SqlServerSales.Customers]));

        // The keys, and only those: the checks and the unique constraint are left out, and the view has none.
        Assert.Equal([SqlServerSales.Customers, SqlServerSales.Orders], keys.Select(relation => relation.Relation));
        Assert.Equal([SqlServerSales.ConstraintsOfCustomers()[1]], keys[0].Keys.Select(RelationText.Of));
        Assert.Equal(SqlServerSales.KeysOfOrders, keys[1].Keys.Select(RelationText.Of));
    }

    [Fact]
    public async Task AViewHasNoneAndARelationThatIsNotThereHasNothingToRead()
    {
        await EnableAsync();
        await CreateSalesAsync();
        var link = await CreateLinkAsync();
        var missing = new SqlObjectName("sales", "Nothing");

        Assert.Empty(await ConstraintsAsync(link, SqlServerSales.OpenOrders));
        Assert.Empty(await IndexesAsync(link, SqlServerSales.OpenOrders));
        Assert.Null(await Controller.QueryAsync(new GetLinkRelationConstraintsQuery(link.Name, missing)));
        Assert.Null(await Controller.QueryAsync(new GetLinkRelationIndexesQuery(link.Name, missing)));
        Assert.Empty(await Controller.QueryAsync(new GetLinkRelationKeysQuery(link.Name, [SqlServerSales.OpenOrders, missing])));

        // A table of that name in this database is not what is asked about.
        Assert.Null(await Controller.QueryAsync(
            new GetLinkRelationConstraintsQuery(link.Name, new SqlObjectName("data_source_registry", "dataset"))));
    }

    [Fact]
    public async Task TheOtherServerIsAskedInsideABatchWhichGoesOn()
    {
        await EnableAsync();
        await CreateSalesAsync();
        var link = await CreateLinkAsync();
        var schema = SqlEngineFixture.Unique("after");

        await using (var batch = await Controller.BeginBatchAsync())
        {
            await batch.ExecuteAsync(new CreateSchemaCommand(schema));
            var constraints = await batch.QueryAsync(new GetLinkRelationConstraintsQuery(link.Name, SqlServerSales.Orders));
            var indexes = await batch.QueryAsync(new GetLinkRelationIndexesQuery(link.Name, SqlServerSales.Orders));
            var keys = await batch.QueryAsync(new GetLinkRelationKeysQuery(link.Name, [SqlServerSales.Orders]));
            await batch.CommitAsync();

            Assert.Equal(4, constraints!.Count);
            Assert.Equal(3, indexes!.Count);
            Assert.Equal(SqlServerSales.KeysOfOrders, Assert.Single(keys).Keys.Select(RelationText.Of));
        }

        // The other server was asked on a connection of its own, and what the batch made is kept.
        Assert.Equal(["1"], await sqlServer.ReadAsync($"SELECT COUNT(*) FROM sys.schemas WHERE name = N'{schema}'", _database));
    }

    [Fact]
    public async Task AServerThatDoesNotAnswerSaysSoWhenItsConstraintsAndIndexesAreAskedFor()
    {
        await EnableAsync();
        var link = LinkTo(port: 1);
        await Controller.ExecuteAsync(new CreateLinkCommand(link, Password));
        var start = $"Database {_remote.Database} on {SqlServerFixture.SourceName} could not be read. ";

        var constraints = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.QueryAsync(new GetLinkRelationConstraintsQuery(link.Name, Orders)));
        var indexes = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.QueryAsync(new GetLinkRelationIndexesQuery(link.Name, Orders)));
        var keys = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.QueryAsync(new GetLinkRelationKeysQuery(link.Name, [Orders])));

        // Each says why in the other server's words, without the name of the linked server AbcDw made.
        Assert.All([constraints, indexes, keys], refused =>
        {
            Assert.StartsWith(start, refused.Message);
            Assert.True(refused.Message.Length > start.Length, refused.Message);
            Assert.DoesNotContain("linked server \"", refused.Message, StringComparison.Ordinal);
        });
        Assert.Equal(constraints.Message, indexes.Message);
        Assert.Equal(constraints.Message, keys.Message);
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
        var databases = new DatabaseSourceController(Controller);
        var source = new DataSource { Id = SqlEngineFixture.Unique("sales"), ConnectionId = connection.Id, Database = _remote.Database };
        await databases.CreateAsync(source);
        await databases.RegisterAsync(source.Id, "orders", Orders, [new("OrderId"), new("Customer"), new("PlacedAt")]);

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
