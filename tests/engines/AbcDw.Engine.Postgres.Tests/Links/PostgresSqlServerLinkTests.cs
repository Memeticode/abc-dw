using AbcDw.Engine.ContractTests;
using Xunit;

namespace AbcDw.Engine.Postgres.Tests;

/// <summary>
/// Links to a SQL Server, through the extension tds_fdw: enabling them, making, trying,
/// changing, copying, and dropping one, reading the other server's tables, their columns and
/// rows, their constraints and indexes, and a linked table that a role without a login of its
/// own reads.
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

        // The constraints and indexes of its tables are read through the same extension, so
        // they can be read when a link can be made, and need nothing more.
        var before = await KindAsync(empty);
        Assert.Equal(SqlLinkAvailability.CanBeEnabled, before.Availability);
        Assert.Equal("The extension tds_fdw is not installed in this database.", before.Reason);
        Assert.Equal(SqlLinkAvailability.CanBeEnabled, before.Definitions);
        Assert.Equal(before.Reason, before.DefinitionsReason);

        await empty.ExecuteAsync(new EnableLinkKindCommand(SqlLinkKind.SqlServer));

        var after = await KindAsync(empty);
        Assert.Equal(SqlLinkAvailability.Available, after.Availability);
        Assert.Null(after.Reason);
        Assert.Equal(SqlLinkAvailability.Available, after.Definitions);
        Assert.Null(after.DefinitionsReason);

        // It is encrypted as FreeTDS is set up, always.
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

    // The constraints and indexes of what is there

    /// <summary>
    /// Gives the database on the SQL Server the schema <see cref="SqlServerSales"/> describes.
    /// The login of the links reads it, and may not see definitions.
    /// </summary>
    private Task CreateSalesAsync() => postgres.SqlServerAsync(SqlServerSales.Script(_remote.Database));

    private Task LetTheLoginSeeDefinitionsAsync() =>
        postgres.SqlServerAsync(SqlServerSales.LetSeeDefinitions(_remote.Database, _remote.Login));

    private async Task<IEnumerable<string>> ConstraintsAsync(SqlLink link, SqlObjectName relation) =>
        (await Controller.QueryAsync(new GetLinkRelationConstraintsQuery(link.Name, relation)))!.Select(RelationText.Of);

    private async Task<IEnumerable<string>> IndexesAsync(SqlLink link, SqlObjectName relation) =>
        (await Controller.QueryAsync(new GetLinkRelationIndexesQuery(link.Name, relation)))!.Select(RelationText.Of);

    [Fact]
    public async Task ItsConstraintsAreReadAndWrittenAsSqlServerDeclaresThem()
    {
        await CreateSalesAsync();
        await LetTheLoginSeeDefinitionsAsync();
        var link = await CreateLinkAsync();

        Assert.Equal(SqlServerSales.ConstraintsOfCustomers(), await ConstraintsAsync(link, SqlServerSales.Customers));
        Assert.Equal(SqlServerSales.ConstraintsOfOrders, await ConstraintsAsync(link, SqlServerSales.Orders));
    }

    [Fact]
    public async Task ItsIndexesAreReadWithWhatTheyAreOrderedByHoldAndEnforce()
    {
        await CreateSalesAsync();
        await LetTheLoginSeeDefinitionsAsync();
        var link = await CreateLinkAsync();

        Assert.Equal(SqlServerSales.IndexesOfCustomers, await IndexesAsync(link, SqlServerSales.Customers));
        Assert.Equal(SqlServerSales.IndexesOfOrders(), await IndexesAsync(link, SqlServerSales.Orders));
    }

    [Fact]
    public async Task AConditionIsShownOnlyToALoginThatMaySeeDefinitionsThereAndIsSaidToBeThereOtherwise()
    {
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
    public async Task TheKeysOfSeveralRelationsAreReadTogether()
    {
        await CreateSalesAsync();
        var link = await CreateLinkAsync();

        var keys = await Controller.QueryAsync(new GetLinkRelationKeysQuery(
            link.Name,
            [SqlServerSales.Orders, SqlServerSales.OpenOrders, new SqlObjectName("sales", "Missing"), SqlServerSales.Customers]));

        // The keys, and only those: the checks and the unique constraint are left out, and the view has none.
        Assert.Equal([SqlServerSales.Customers, SqlServerSales.Orders], keys.Select(relation => relation.Relation));
        Assert.Equal([SqlServerSales.ConstraintsOfCustomers()[1]], keys[0].Keys.Select(RelationText.Of));
        Assert.Equal(SqlServerSales.KeysOfOrders, keys[1].Keys.Select(RelationText.Of));
    }

    [Fact]
    public async Task AViewHasNoneAndARelationThatIsNotThereHasNothingToRead()
    {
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
    public async Task TheSqlServerIsAskedInsideABatchWhichGoesOnAndKeepsNothingOfTheQuestion()
    {
        await CreateSalesAsync();
        var link = await CreateLinkAsync();
        var schema = SqlEngineFixture.Unique("after");

        await using (var batch = await Controller.BeginBatchAsync())
        {
            var constraints = await batch.QueryAsync(new GetLinkRelationConstraintsQuery(link.Name, SqlServerSales.Orders));
            var indexes = await batch.QueryAsync(new GetLinkRelationIndexesQuery(link.Name, SqlServerSales.Orders));
            await batch.ExecuteAsync(new CreateSchemaCommand(schema));
            await batch.CommitAsync();

            Assert.Equal(4, constraints!.Count);
            Assert.Equal(3, indexes!.Count);
        }

        // What the batch made after asking is kept. The tables an answer was read through are not.
        Assert.Equal("1", await postgres.ScalarAsync($"SELECT count(*) FROM pg_namespace WHERE nspname = '{schema}'"));
        Assert.Equal("0", await postgres.ScalarAsync("SELECT count(*) FROM pg_class WHERE relname LIKE 'abcdw\\_ask\\_%'"));
    }

    [Fact]
    public async Task ASqlServerThatRefusesSaysWhyWhenItsConstraintsAndIndexesAreAskedFor()
    {
        var link = LinkTo();
        await Controller.ExecuteAsync(new CreateLinkCommand(link, new SqlSecret($"wrong-{Guid.NewGuid():N}")));
        var reason =
            $"Database {_remote.Database} on {_server.Address} could not be read. Login failed for user '{_remote.Login}'.";

        var constraints = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.QueryAsync(new GetLinkRelationConstraintsQuery(link.Name, Kinds)));
        var indexes = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.QueryAsync(new GetLinkRelationIndexesQuery(link.Name, Kinds)));
        var keys = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.QueryAsync(new GetLinkRelationKeysQuery(link.Name, [Kinds])));

        Assert.Equal(reason, constraints.Message);
        Assert.Equal(reason, indexes.Message);
        Assert.Equal(reason, keys.Message);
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

    // Shapes

    /// <summary>
    /// A table <c>dbo.Places</c> on the SQL Server with a shape on the earth and a flat one in
    /// each row, of the forms SQL Server has, and one row with neither.
    /// </summary>
    private Task CreatePlacesAsync() => postgres.SqlServerAsync(
        $"""
        USE [{_remote.Database}];
        CREATE TABLE dbo.Places (Id int PRIMARY KEY, Name nvarchar(40), Spot geography, FloorPlan geometry);
        INSERT INTO dbo.Places VALUES
            (1, N'Rotterdam', geography::Point(51.9225, 4.47917, 4326), geometry::Point(10, 20, 0)),
            (2, N'Area', geography::STGeomFromText('POLYGON((4 51, 5 51, 5 52, 4 52, 4 51))', 4326),
                geometry::STGeomFromText('LINESTRING(0 0, 3 4)', 28992)),
            (3, N'Nothing', NULL, NULL),
            (4, N'High', geography::STGeomFromText('POINT(4.4 51.9 12.5)', 4326), geometry::STGeomFromText('POINT(1 2 NULL 4)', 0)),
            (5, N'Precise', geography::Point(51.123456789012345, 4.000000000000001, 4269),
                geometry::STGeomFromText('CIRCULARSTRING(0 0, 1 1, 2 0)', 0));
        """);

    private static readonly SqlObjectName Places = new("dbo", "Places");

    [Fact]
    public async Task ItsShapesAreReadAsShapesAreWrittenAndALinkedTableHandsThemOverAsPostGisKeepsThem()
    {
        await CreatePlacesAsync();
        var link = await CreateLinkAsync();

        var columns = (await Controller.QueryAsync(new GetLinkRelationColumnsQuery(link.Name, Places)))!;
        Assert.Equal(
            ["Id:int:Int32", "Name:nvarchar:String", "Spot:geography:Geography", "FloorPlan:geometry:Geometry"],
            columns.Select(column => $"{column.Name}:{column.TypeName}:{column.Column?.DataKind}"));
        Assert.All(columns, column => Assert.Null(column.Readings));

        // A page of the table as it is, before anything is registered.
        object?[][] expected =
        [
            [1, "Rotterdam", "POINT (4.47917 51.9225)", "POINT (10 20)"],
            [2, "Area", "POLYGON ((4 51, 5 51, 5 52, 4 52, 4 51))", "SRID=28992;LINESTRING (0 0, 3 4)"],
            [3, "Nothing", null, null],
            [4, "High", "POINT Z (4.4 51.9 12.5)", "POINT M (1 2 4)"],
            [5, "Precise", "SRID=4269;POINT (4.000000000000001 51.123456789012344)", "CIRCULARSTRING (0 0, 1 1, 2 0)"],
        ];
        var page = (await Controller.QueryAsync(new GetLinkRowsQuery(link.Name, Places, limit: 10)))!;
        Assert.Equal(
            [SqlDataKind.Int32, SqlDataKind.String, SqlDataKind.Geography, SqlDataKind.Geometry],
            page.Columns.Select(column => column.DataKind));
        Assert.Equal(expected, page.Rows.Select(row => row.ToArray()).ToArray());

        // A linked table, and the view a dataset reads it through.
        var schema = SqlEngineFixture.Unique("linked");
        var table = new SqlObjectName(schema, "places");
        var view = new SqlObjectName(schema, "v_places");
        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));
        await Controller.ExecuteAsync(new CreateLinkedTableCommand(
            table, link.Name, Places, [new("Id"), new("Name"), new("Spot"), new("FloorPlan")]));
        var registered = columns
            .Select(column => new SqlColumn { Name = new(column.Name), DataKind = column.Column!.DataKind })
            .ToArray();
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = view,
            Definition =
                $"SELECT {string.Join(", ", registered.Select(column => Controller.Dialect.ReadAs(column)))} " +
                $"FROM {Controller.Dialect.Quote(table)}",
        }));

        var read = await Controller.QueryAsync(new GetRowsQuery(view, 10) { Sorts = [new SqlSort(new("Id"))] });
        Assert.Equal(
            [SqlDataKind.Int32, SqlDataKind.String, SqlDataKind.Geography, SqlDataKind.Geometry],
            read.Columns.Select(column => column.DataKind));
        Assert.Equal(expected, read.Rows.Select(row => row.ToArray()).ToArray());

        // What is asked of the other columns is still asked of the SQL Server, and a shape that
        // is not there is not there.
        var filtered = await Controller.QueryAsync(new GetRowsQuery(view, 10)
        {
            Columns = [new("Id")],
            Filters = [new SqlFilter(new("Name"), SqlFilterOperator.Equal, "Area")],
        });
        Assert.Equal(2, Assert.Single(filtered.Rows)[0]);
        var missing = await Controller.QueryAsync(new GetRowsQuery(view, 10)
        {
            Columns = [new("Id")],
            Filters = [new SqlFilter(new("Spot"), SqlFilterOperator.IsNull, null)],
        });
        Assert.Equal(3, Assert.Single(missing.Rows)[0]);
    }

    [Fact]
    public async Task AShapeThatPostgreSqlCannotHoldIsRefusedWithTheReasonAndALargeOneArrivesWhole()
    {
        // The corners of a ring of 6,000 points around the north of the earth, which is more
        // text than FreeTDS hands over of a column unless it is told otherwise.
        var ring = string.Join(", ", Enumerable.Range(0, 6000).Select(i => FormattableString.Invariant($"{i * 0.06 - 180:0.##} 60")));
        await postgres.SqlServerAsync(
            $"""
            USE [{_remote.Database}];
            CREATE TABLE dbo.Regions (Id int PRIMARY KEY, Area geography);
            INSERT INTO dbo.Regions VALUES (1, geography::STGeomFromText('POLYGON((4 51, 5 51, 5 52, 4 52, 4 51))', 4326));
            CREATE TABLE dbo.Halves (Id int PRIMARY KEY, Area geography);
            INSERT INTO dbo.Halves VALUES (1, geography::STGeomFromText('POLYGON((4 51, 4 52, 5 52, 5 51, 4 51))', 4326));
            CREATE TABLE dbo.Arcs (Id int PRIMARY KEY, Way geography);
            INSERT INTO dbo.Arcs VALUES (1, geography::STGeomFromText('CIRCULARSTRING(4 51, 4.5 51.5, 5 51)', 4326));
            CREATE TABLE dbo.Far (Id int PRIMARY KEY, Spot geography);
            INSERT INTO dbo.Far VALUES (1, geography::STGeomFromText('POINT (200 51.9)', 4326));
            CREATE TABLE dbo.Caps (Id int PRIMARY KEY, Area geography);
            INSERT INTO dbo.Caps VALUES (1, geography::STGeomFromText('POLYGON(({ring}, -180 60))', 4326));
            """);
        var link = await CreateLinkAsync();
        Task<SqlRowSet?> PageAsync(string table) =>
            Controller.QueryAsync(new GetLinkRowsQuery(link.Name, new SqlObjectName("dbo", table), limit: 10));

        // The same four corners the other way round are the whole earth but that area to SQL
        // Server, and the small area to PostGIS, which would take the one for the other.
        Assert.Equal("POLYGON ((4 51, 5 51, 5 52, 4 52, 4 51))", (await PageAsync("Regions"))!.Rows[0][1]);
        var half = await Assert.ThrowsAsync<InvalidOperationException>(() => PageAsync("Halves"));
        Assert.Equal(
            $"Database {_remote.Database} on {_server.Address} could not be read. A shape of column Area covers more " +
            "than half the earth, which PostgreSQL cannot hold.",
            half.Message);

        // SQL Server takes a longitude beyond 180, which PostGIS would move onto the earth without a word.
        var far = await Assert.ThrowsAsync<InvalidOperationException>(() => PageAsync("Far"));
        Assert.Equal(
            $"Database {_remote.Database} on {_server.Address} could not be read. The shape POINT(200 51.9) of column " +
            "'Spot' is not on the earth: a longitude is from -180 to 180 and a latitude from -90 to 90.",
            far.Message);

        // PostGIS itself refuses an arc on the earth.
        var arc = await Assert.ThrowsAsync<InvalidOperationException>(() => PageAsync("Arcs"));
        Assert.Contains("CircularString", arc.Message);

        var cap = (string)(await PageAsync("Caps"))!.Rows[0][1]!;
        Assert.StartsWith("POLYGON ((-180 60, -179.94 60, ", cap);
        Assert.Equal(6001, cap.Split(',').Length);

        // A dataset's rows are refused in the same words.
        var schema = SqlEngineFixture.Unique("linked");
        var table = new SqlObjectName(schema, "halves");
        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));
        await Controller.ExecuteAsync(new CreateLinkedTableCommand(
            table, link.Name, new SqlObjectName("dbo", "Halves"), [new("Id"), new("Area")]));
        var refused = await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(
            () => Controller.QueryAsync(new GetRowsQuery(table, 10)));
        Assert.EndsWith(
            "A shape of column Area covers more than half the earth, which PostgreSQL cannot hold.", refused.Message);

        // And so is a load that reads them, which hears what the SQL Server said while it ran.
        var into = new SqlTable
        {
            Name = new SqlObjectName(schema, "kept"),
            Columns =
            [
                new SqlColumn { Name = new("Id"), DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = new("Area"), DataKind = SqlDataKind.Geography },
            ],
            KeyColumns = [new("Id")],
        };
        var load = new SqlObjectName(schema, "up_load_kept");
        await Controller.ExecuteAsync(new CreateTableCommand(into));
        await Controller.ExecuteAsync(new CreateOrReplaceProcedureCommand(new SqlProcedure
        {
            Name = load,
            Definition = Controller.Dialect.LoadSql(table, into),
        }));
        var failed = await Assert.ThrowsAsync<SqlBatchException>(
            () => Controller.ExecuteAsync(new BatchCommand([new ExecuteProcedureCommand(load)])));
        Assert.Equal(
            "A shape of column Area covers more than half the earth, which PostgreSQL cannot hold.", failed.Failure.Reason);
        Assert.IsType<SqlLoadException>(failed.InnerException);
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
