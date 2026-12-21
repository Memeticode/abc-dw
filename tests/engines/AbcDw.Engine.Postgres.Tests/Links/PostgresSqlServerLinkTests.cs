using AbcDw.Engine.ContractTests;
using Xunit;

namespace AbcDw.Engine.Postgres.Tests;

/// <summary>
/// Links to a SQL Server, through the extension tds_fdw: enabling them, making, trying,
/// changing, copying, and dropping one, reading the other server's tables, their columns and
/// rows, and a linked table that a role without a login of its own reads.
/// </summary>
/// <remarks>
/// The SQL Server is a container of its own, which the PostgreSQL container reaches at its
/// address in the containers' network. The PostgreSQL server is made from the image in
/// <c>.dev/postgres</c>, which has the extension and sets FreeTDS up.
/// </remarks>
public sealed class PostgresSqlServerLinkTests(PostgresFixture postgres) : IAsyncLifetime
{
    private (string Address, int Port) _server;
    private (string Database, string Login, string Password) _remote;

    private ISqlDbController Controller => postgres.Controller;

    private static readonly SqlObjectName Kinds = new("dbo", "Kinds");

    /// <summary>A database on the SQL Server with a table of most of its types, and a login that may read it.</summary>
    public async ValueTask InitializeAsync()
    {
        _server = await postgres.GetSqlServerAsync();
        _remote = await postgres.CreateSqlServerDatabaseAsync();
        await postgres.SqlServerAsync(
            $"""
            USE [{_remote.Database}];
            CREATE TABLE dbo.Kinds (
                Id int PRIMARY KEY, Tiny tinyint, Flag bit, Amount decimal(12, 3), Price money, Ratio float,
                Code char(3), Name nvarchar(20), Notes nvarchar(max), Born date, StartsAt time(7), Stamp datetime2(7),
                Moment datetimeoffset(7), Guid uniqueidentifier, Bytes varbinary(8), Tags sql_variant);
            INSERT INTO dbo.Kinds (Id, Tiny, Flag, Amount, Price, Ratio, Code, Name, Notes, Born, StartsAt, Stamp, Moment, Guid, Bytes)
            VALUES (1, 255, 1, 123.456, 12.3456, 1.25, 'abc', N'Ünïcode ñ', N'long', '2026-02-03', '13:14:15.1234567',
                    '2026-02-03T04:05:06.1234567', '2026-02-03T04:05:06+02:00', 'a5c1d2e3-0000-4000-8000-000000000001', 0x0102);
            INSERT INTO dbo.Kinds (Id, Name) VALUES (2, N'two'), (3, N'three');
            GO
            CREATE VIEW dbo.KindNames AS SELECT Id, Name FROM dbo.Kinds;
            GO
            EXEC sp_addextendedproperty N'MS_Description', N'Every kind of column.', N'SCHEMA', N'dbo', N'TABLE', N'Kinds';
            EXEC sp_addextendedproperty N'MS_Description', N'What it is called.', N'SCHEMA', N'dbo', N'TABLE', N'Kinds', N'COLUMN', N'Name';
            """);
        await Controller.ExecuteAsync(new EnableLinkKindCommand(SqlLinkKind.SqlServer));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private SqlLink LinkTo(string? database = null, int? port = null, string? server = null) => new()
    {
        Name = SqlEngineFixture.Unique("link"),
        Kind = SqlLinkKind.SqlServer,
        Server = server ?? _server.Address,
        Port = port ?? _server.Port,
        Database = database ?? _remote.Database,
        User = _remote.Login,
        Encryption = SqlLinkEncryption.Require,
    };

    private SqlSecret Password => new(_remote.Password);

    private async Task<SqlLink> CreateLinkAsync()
    {
        var link = LinkTo();
        await Controller.ExecuteAsync(new CreateLinkCommand(link, Password));
        return link;
    }

    private static async Task<SqlLinkKindState> KindAsync(ISqlDbController controller) =>
        Assert.Single(await controller.QueryAsync(new GetLinkKindsQuery()), kind => kind.Kind == SqlLinkKind.SqlServer);

    // Whether links can be made

    [Fact]
    public async Task ADatabaseWithoutTheExtensionIsGivenItByALoginThatMayInstallIt()
    {
        var empty = await postgres.CreateEmptyDatabaseAsync();
        await using var disposal = empty as IAsyncDisposable;

        var before = await KindAsync(empty);
        Assert.Equal(SqlLinkAvailability.CanBeEnabled, before.Availability);
        Assert.Equal("The extension tds_fdw is not installed in this database.", before.Reason);

        await empty.ExecuteAsync(new EnableLinkKindCommand(SqlLinkKind.SqlServer));

        var after = await KindAsync(empty);
        Assert.Equal(SqlLinkAvailability.Available, after.Availability);
        Assert.Null(after.Reason);

        // Its constraints and indexes are not read yet, and it is encrypted as FreeTDS is set up, always.
        Assert.Equal(SqlLinkAvailability.NotAvailable, after.Definitions);
        Assert.Equal("AbcDw does not read the constraints and indexes of tables on a SQL Server yet.", after.DefinitionsReason);
        Assert.Equal([SqlLinkEncryption.Require], after.Encryptions);
        Assert.StartsWith("This database reaches a SQL Server through FreeTDS", after.EncryptionNote);
    }

    [Fact]
    public async Task ALoginThatMayNotInstallTheExtensionIsToldWhatAnAdministratorCanDo()
    {
        var empty = await postgres.CreateEmptyDatabaseAsync();
        await using var disposal = empty as IAsyncDisposable;
        var login = await postgres.CreateLoginAsync();
        await using var limited = postgres.ControllerFor(login, empty.Connection.Database!);

        var kind = await KindAsync(limited);

        Assert.Equal(SqlLinkAvailability.NotAvailable, kind.Availability);
        Assert.Equal(
            $"The extension tds_fdw is not installed in this database, and the login {login.Name} may not install it. " +
            $"An administrator of the database can, with: CREATE EXTENSION tds_fdw; GRANT USAGE ON FOREIGN DATA " +
            $"WRAPPER tds_fdw TO {login.Name}",
            kind.Reason);
    }

    // Making and trying a link

    [Fact]
    public async Task ALinkIsReadBackAsItWasMadeAndIsAlwaysEncrypted()
    {
        var link = await CreateLinkAsync();

        Assert.Equal(link, await Controller.QueryAsync(new GetLinkQuery(link.Name)));
    }

    [Fact]
    public async Task ALinkThatIsToBeEncryptedInAnotherWayIsRefusedWithTheWayItCanBe()
    {
        foreach (var encryption in new[] { SqlLinkEncryption.Prefer, SqlLinkEncryption.VerifyFull })
        {
            var link = LinkTo() with { Encryption = encryption };

            var refused = await Assert.ThrowsAsync<InvalidOperationException>(
                () => Controller.ExecuteAsync(new CreateLinkCommand(link, Password)));

            Assert.StartsWith(
                $"A link to a SQL Server is encrypted here as Require only, not as {encryption}. This database reaches",
                refused.Message);
            Assert.Null(await Controller.QueryAsync(new GetLinkQuery(link.Name)));
        }
    }

    [Fact]
    public async Task ALinkReachesTheSqlServerAndSeesItsDatabases()
    {
        var link = await CreateLinkAsync();

        var test = await Controller.QueryAsync(new TestLinkQuery(link.Name));

        Assert.True(test.Reached, test.Error);
        Assert.StartsWith("2025", test.Version);
        Assert.Contains(_remote.Database, test.Databases);
        Assert.DoesNotContain("master", test.Databases);
        Assert.DoesNotContain("tempdb", test.Databases);
        Assert.Equal(test.Databases.Order(StringComparer.Ordinal), test.Databases);
    }

    [Fact]
    public async Task ALinkThatDoesNotReachIsMadeAllTheSameAndSaysWhyInTheServersOwnWords()
    {
        var secret = $"wrong-{Guid.NewGuid():N}";
        var wrongPassword = LinkTo();
        var noSuchDatabase = LinkTo(database: "no_such_database");
        var nothingListening = LinkTo(port: 1);
        var noSuchHost = LinkTo(server: "no-such-host.invalid");
        await Controller.ExecuteAsync(new CreateLinkCommand(wrongPassword, new SqlSecret(secret)));
        await Controller.ExecuteAsync(new CreateLinkCommand(noSuchDatabase, Password));
        await Controller.ExecuteAsync(new CreateLinkCommand(nothingListening, Password));
        await Controller.ExecuteAsync(new CreateLinkCommand(noSuchHost, Password));

        var refused = await Controller.QueryAsync(new TestLinkQuery(wrongPassword.Name));
        var missing = await Controller.QueryAsync(new TestLinkQuery(noSuchDatabase.Name));
        var silent = await Controller.QueryAsync(new TestLinkQuery(nothingListening.Name));
        var unknown = await Controller.QueryAsync(new TestLinkQuery(noSuchHost.Name));

        Assert.All([refused, missing, silent, unknown], test =>
        {
            Assert.False(test.Reached);
            Assert.Null(test.Version);
            Assert.Empty(test.Databases);
            Assert.DoesNotContain(secret, test.Error);
            Assert.DoesNotContain(_remote.Password, test.Error);
            Assert.DoesNotContain("\n", test.Error);
        });
        Assert.Equal($"Login failed for user '{_remote.Login}'.", refused.Error);
        Assert.Equal(
            "Cannot open database \"no_such_database\" requested by the login. The login failed. " +
            $"Login failed for user '{_remote.Login}'.",
            missing.Error);
        Assert.StartsWith("Unable to connect: the server is unavailable or does not exist", silent.Error);
        Assert.Equal("Unknown host machine name.", unknown.Error);
    }

    [Fact]
    public async Task ALinkIsRepointedAndKeepsItsPasswordUnlessGivenANewOne()
    {
        var link = await CreateLinkAsync();
        var other = await postgres.CreateSqlServerDatabaseAsync();

        // Its login cannot open the other database, so the link reaches it once it has the other login.
        var repointed = link with { Database = other.Database };
        await Controller.ExecuteAsync(new AlterLinkCommand(repointed));
        Assert.Equal(repointed, await Controller.QueryAsync(new GetLinkQuery(link.Name)));
        Assert.False((await Controller.QueryAsync(new TestLinkQuery(link.Name))).Reached);

        var signedIn = repointed with { User = other.Login };
        await Controller.ExecuteAsync(new AlterLinkCommand(signedIn, new SqlSecret(other.Password)));
        var test = await Controller.QueryAsync(new TestLinkQuery(link.Name));
        Assert.True(test.Reached, test.Error);

        // And it stays a link to a SQL Server.
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new AlterLinkCommand(signedIn with { Kind = SqlLinkKind.Postgres })));
        Assert.Equal(
            $"Link {link.Name} goes to a SQL Server, and cannot be changed to go to a PostgreSQL server.", refused.Message);
    }

    [Fact]
    public async Task ACopyGoesToAnotherDatabaseWithThePasswordOfTheLinkItWasCopiedFrom()
    {
        var link = await CreateLinkAsync();
        var copy = SqlEngineFixture.Unique("link");
        var other = await postgres.CreateSqlServerDatabaseAsync();
        await postgres.SqlServerAsync(
            $"""
            USE [{other.Database}];
            CREATE USER [{_remote.Login}] FOR LOGIN [{_remote.Login}];
            ALTER ROLE db_datareader ADD MEMBER [{_remote.Login}];
            """);

        await Controller.ExecuteAsync(new CopyLinkCommand(link.Name, copy, other.Database));

        Assert.Equal(
            link with { Name = copy, Database = other.Database },
            await Controller.QueryAsync(new GetLinkQuery(copy)));
        var test = await Controller.QueryAsync(new TestLinkQuery(copy));
        Assert.True(test.Reached, test.Error);
    }

    [Fact]
    public async Task DroppingALinkDropsItsLoginAndThePasswordWithIt()
    {
        var link = await CreateLinkAsync();

        await Controller.ExecuteAsync(new DropLinkCommand(link.Name));

        Assert.Null(await Controller.QueryAsync(new GetLinkQuery(link.Name)));
        Assert.Equal("0", await postgres.ScalarAsync($"SELECT count(*) FROM pg_user_mappings WHERE srvname = '{link.Name}'"));
    }

    [Fact]
    public async Task ThePasswordIsKeptForEveryoneAndCanBeReadBackByTheLinksOwnerOnly()
    {
        var link = await CreateLinkAsync();
        var other = await postgres.CreateLoginAsync();

        Assert.Equal(
            $"{{username={_remote.Login},password={_remote.Password}}}",
            await postgres.ScalarAsync($"SELECT umoptions::text FROM pg_user_mappings WHERE srvname = '{link.Name}' AND umuser = 0"));
        Assert.Null(await postgres.ScalarAsAsync(
            other, $"SELECT umoptions::text FROM pg_user_mappings WHERE srvname = '{link.Name}' AND umuser = 0"));
    }

    // What is on the other server

    [Fact]
    public async Task ItsTablesAndViewsAreListedAndTheirColumnsMappedToDataKinds()
    {
        var link = await CreateLinkAsync();

        var relations = await Controller.QueryAsync(new GetLinkRelationsQuery(link.Name));
        Assert.Contains(new SqlRelation(Kinds, SqlRelationKind.Table), relations);
        Assert.Contains(new SqlRelation(new SqlObjectName("dbo", "KindNames"), SqlRelationKind.View), relations);

        var columns = (await Controller.QueryAsync(new GetLinkRelationColumnsQuery(link.Name, Kinds)))!;
        Assert.Equal(
            ["Id", "Tiny", "Flag", "Amount", "Price", "Ratio", "Code", "Name", "Notes", "Born", "StartsAt", "Stamp",
             "Moment", "Guid", "Bytes", "Tags"],
            columns.Select(column => column.Name));

        // Each is shown with SQL Server's name for its type.
        Assert.Equal(
            ["int", "tinyint", "bit", "decimal", "money", "float", "char", "nvarchar", "nvarchar", "date", "time",
             "datetime2", "datetimeoffset", "uniqueidentifier", "varbinary", "sql_variant"],
            columns.Select(column => column.TypeName));
        Assert.Equal(
            [SqlDataKind.Int32, SqlDataKind.Int16, SqlDataKind.Boolean, SqlDataKind.Decimal, SqlDataKind.Decimal,
             SqlDataKind.Float64, SqlDataKind.String, SqlDataKind.String, SqlDataKind.String, SqlDataKind.Date,
             SqlDataKind.Time, SqlDataKind.DateTime, null, SqlDataKind.Uuid, SqlDataKind.Binary, null],
            columns.Select(column => column.Column?.DataKind));

        var name = columns.Single(column => column.Name == "Name");
        Assert.Equal(20, name.Column!.MaxLength);
        Assert.Equal("What it is called.", name.Comment);
        Assert.Null(columns.Single(column => column.Name == "Notes").Column!.MaxLength);
        var amount = columns.Single(column => column.Name == "Amount").Column!;
        Assert.Equal((12, 3), (amount.Precision, amount.Scale));
        Assert.False(columns.Single(column => column.Name == "Id").Column!.IsNullable);

        // A datetimeoffset would lose its offset on the way, so it is not read.
        Assert.Equal(
            "No data kind represents its type, datetimeoffset.", columns.Single(column => column.Name == "Moment").Unusable);

        Assert.Equal("Every kind of column.", await Controller.QueryAsync(new GetLinkRelationCommentQuery(link.Name, Kinds)));
        Assert.Null(await Controller.QueryAsync(new GetLinkRelationColumnsQuery(link.Name, new SqlObjectName("dbo", "Nothing"))));
    }

    [Fact]
    public async Task ItsRowsAreReadAPageAtATimeSortedAndCountedThere()
    {
        var link = await CreateLinkAsync();

        var first = (await Controller.QueryAsync(new GetLinkRowsQuery(link.Name, Kinds, limit: 2)))!;
        Assert.Equal(3, first.TotalRowCount);
        Assert.DoesNotContain(first.Columns, column => column.Name.Name is "Moment" or "Tags");
        Assert.Equal([1, 2], first.Rows.Select(row => (int)row[0]!));

        var row = first.Rows[0];
        object? Value(string column) => row[first.Columns.ToList().FindIndex(each => each.Name.Name == column)];
        Assert.Equal((short)255, Value("Tiny"));
        Assert.Equal(true, Value("Flag"));
        Assert.Equal(123.456m, Value("Amount"));
        Assert.Equal(12.3456m, Value("Price"));
        Assert.Equal("Ünïcode ñ", Value("Name"));
        Assert.Equal(new DateOnly(2026, 2, 3), Value("Born"));
        Assert.Equal(new DateTime(2026, 2, 3, 4, 5, 6, 123).AddTicks(4570), Value("Stamp"));
        Assert.Equal(Guid.Parse("a5c1d2e3-0000-4000-8000-000000000001"), Value("Guid"));
        Assert.Equal(new byte[] { 1, 2 }, Value("Bytes"));

        var last = (await Controller.QueryAsync(new GetLinkRowsQuery(link.Name, Kinds, limit: 2, offset: 2)))!;
        Assert.Equal([3], last.Rows.Select(each => (int)each[0]!));

        var byName = (await Controller.QueryAsync(
            new GetLinkRowsQuery(link.Name, Kinds, limit: 3) { Sorts = [new SqlSort(new SqlColumnName("Id"), Descending: true)] }))!;
        Assert.Equal([3, 2, 1], byName.Rows.Select(each => (int)each[0]!));
    }

    // Linked tables

    [Fact]
    public async Task ALinkedTableIsReadByARoleThatHasNoLoginOfItsOwnOnTheLink()
    {
        var link = await CreateLinkAsync();
        var schema = SqlEngineFixture.Unique("linked");
        var table = new SqlObjectName(schema, "kinds");
        var reader = await postgres.CreateLoginAsync();
        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));

        await Controller.ExecuteAsync(new CreateLinkedTableCommand(
            table, link.Name, Kinds, [new("Id"), new("Name"), new("Stamp")]));

        // A transformation reads it as the engineer's role and a BI tool as a login of its own,
        // neither of which made the link.
        await postgres.ExecuteAsync($"GRANT USAGE ON SCHEMA \"{schema}\" TO \"{reader.Name}\"; GRANT SELECT ON \"{schema}\".kinds TO \"{reader.Name}\"");
        Assert.Equal(
            "Ünïcode ñ", await postgres.ScalarAsAsync(reader, $"SELECT \"Name\" FROM \"{schema}\".kinds WHERE \"Id\" = 1"));
        Assert.Equal("3", await postgres.ScalarAsAsync(reader, $"SELECT count(*) FROM \"{schema}\".kinds"));
    }

    [Fact]
    public async Task ALinkedTableOfAColumnThatCannotBeReadOrThatTheLoginMayNotReadIsRefused()
    {
        var link = await CreateLinkAsync();
        var schema = SqlEngineFixture.Unique("linked");
        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));

        var unreadable = await Assert.ThrowsAsync<InvalidOperationException>(() => Controller.ExecuteAsync(
            new CreateLinkedTableCommand(new SqlObjectName(schema, "moments"), link.Name, Kinds, [new("Id"), new("Moment")])));
        Assert.Equal(
            $"Column 'Moment' of dbo.Kinds in database {_remote.Database} on {_server.Address} cannot be read here. " +
            "No data kind represents its type, datetimeoffset.",
            unreadable.Message);

        // A login that is denied a table sees nothing of it, unless it may see its definition.
        await postgres.SqlServerAsync(
            $"USE [{_remote.Database}]; GRANT VIEW DEFINITION ON dbo.KindNames TO [{_remote.Login}]; " +
            $"DENY SELECT ON dbo.KindNames TO [{_remote.Login}];");
        var denied = await Assert.ThrowsAsync<InvalidOperationException>(() => Controller.ExecuteAsync(
            new CreateLinkedTableCommand(
                new SqlObjectName(schema, "names"), link.Name, new SqlObjectName("dbo", "KindNames"), [new("Id")])));
        Assert.Equal(
            $"dbo.KindNames in database {_remote.Database} on {_server.Address} cannot be read as {_remote.Login}. " +
            $"The SELECT permission was denied on the object 'KindNames', database '{_remote.Database}', schema 'dbo'.",
            denied.Message);
        Assert.Null(await Controller.QueryAsync(new GetRelationColumnsQuery(new SqlObjectName(schema, "names"))));
    }
}
