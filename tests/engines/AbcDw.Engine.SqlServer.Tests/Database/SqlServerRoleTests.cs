using System.Data.Common;
using System.Diagnostics;
using AbcDw.Engine.ContractTests;
using Xunit;

namespace AbcDw.Engine.SqlServer.Tests;

/// <summary>
/// The roles AbcDw keeps in its database, and that SQL a user wrote runs as the engineer's:
/// whatever it calls, it reads what that role may read, which is neither what the server
/// keeps of its logins, nor a file of the server, nor a table that was not given to the role.
/// </summary>
/// <remarks>
/// <para>
/// The container's administrator, whom the tests connect as, is held to no rule of the
/// server: asked as that login, each of those is answered. So what a test is refused, or
/// handed as nothing, it is refused as the engineer.
/// </para>
/// <para>
/// The tests have a database of their own, since they refresh, and one refresh runs at a time.
/// </para>
/// </remarks>
public sealed class SqlServerRoleTests(SqlServerFixture sqlServer) : IAsyncLifetime
{
    /// <summary>The user SQL is run as for the engineer's role.</summary>
    private const string EngineerUser = "run_as_abcdw_engineer";

    private DataSource _source = null!;
    private string _landed = null!;
    private string _otherLogin = null!;
    private ISqlDbController? _database;

    private ISqlDbController Controller =>
        _database ?? throw new InvalidOperationException("The test has not been initialized.");

    private string Database => Controller.Connection.Database!;

    private DataTransformationController Transformations => new(Controller);

    private DataRefreshController Refreshes => new(Controller);

    private DataValidationController Validations => new(Controller);

    /// <summary>SQL that reads the hash of another login's password, as text, which the server hands a system administrator.</summary>
    private string PasswordHash =>
        $"CONVERT(varchar(200), CAST(LOGINPROPERTY(N'{_otherLogin}', 'PasswordHash') AS varbinary(256)), 1)";

    /// <summary>SQL that reads a file of the server, as text.</summary>
    private const string TransactionLog = "(SELECT TOP (1) CAST([Current LSN] AS nvarchar(40)) FROM sys.fn_dblog(NULL, NULL))";

    private const string ServerFile = "(SELECT f.BulkColumn FROM OPENROWSET(BULK N'/etc/hostname', SINGLE_CLOB) AS f)";

    public async ValueTask InitializeAsync()
    {
        _database = await sqlServer.GetOwnDatabaseAsync(nameof(SqlServerRoleTests));
        _otherLogin = SqlEngineFixture.Unique("other");
        await sqlServer.ExecuteAsync($"CREATE LOGIN [{_otherLogin}] WITH PASSWORD = 'Pw-{Guid.NewGuid():N}!'");
        (_source, _landed) = await RegisterItemsAsync(Controller);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>
    /// A data source of the database itself with one dataset, <c>items</c>, of two rows that
    /// landed in a schema of their own, which nothing is given to anyone in.
    /// </summary>
    private async Task<(DataSource Source, string Landed)> RegisterItemsAsync(ISqlDbController controller)
    {
        var landed = SqlEngineFixture.Unique("landed");
        await sqlServer.ExecuteAsync(
            $"""
            EXEC('CREATE SCHEMA [{landed}]');
            CREATE TABLE [{landed}].[items] (id int NOT NULL PRIMARY KEY, label nvarchar(40) NOT NULL);
            INSERT INTO [{landed}].[items] VALUES (1, N'one'), (2, N'two');
            """,
            controller.Connection.Database);
        var source = new DataSource { Id = SqlEngineFixture.Unique("src") };
        var databases = new DatabaseSourceController(controller);
        await databases.CreateAsync(source);
        await databases.RegisterAsync(source.Id, "items", new SqlObjectName(landed, "items"), [new("id"), new("label")]);
        return (source, landed);
    }

    /// <summary>Asks the database something directly, as the administrator of the container, in the tests' own database.</summary>
    private async Task<string?> AskAsync(string sql) => (await sqlServer.ReadAsync(sql, Database)).FirstOrDefault();

    private Task ExecuteAsync(string sql) => sqlServer.ExecuteAsync(sql, Database);

    /// <summary>A transformation over the dataset, with a third column of text that its SQL says.</summary>
    private DataTransformation Items(string third = "label") => ItemsOf(_source, third);

    private static DataTransformation ItemsOf(DataSource source, string third = "label") => new()
    {
        Id = SqlEngineFixture.Unique("items"),
        InputSql = $"SELECT id, label, {third} AS note FROM [{source.Schema}].[items]",
        Columns =
        [
            new SqlColumn { Name = new("id"), DataKind = SqlDataKind.Int32 },
            new SqlColumn { Name = new("label"), DataKind = SqlDataKind.String, MaxLength = 40 },
            new SqlColumn { Name = new("note"), DataKind = SqlDataKind.String },
        ],
        MergeKeyColumns = [new("id")],
    };

    private Task<string?[]> NotesAsync(string id) => NotesAsync(Controller, id);

    private static async Task<string?[]> NotesAsync(ISqlDbController controller, string id)
    {
        var rows = await controller.QueryAsync(
            new GetRowsQuery(DataTransformationInternalDefinition.OutputTableOf(id), 100) { Sorts = [new SqlSort(new("id"))] });
        return rows.Rows.Select(row => (string?)row[2]).ToArray();
    }

    /// <summary>Whom a view or a procedure belongs to.</summary>
    private Task<string?> OwnerAsync(string name) => AskAsync(
        $"""
        SELECT USER_NAME(COALESCE(o.principal_id, s.principal_id))
        FROM sys.objects o JOIN sys.schemas s ON s.schema_id = o.schema_id
        WHERE o.object_id = OBJECT_ID(N'{name}')
        """);

    // The roles, and what each is given

    [Fact]
    public async Task WhatAPersonAsksOfTheDataIsReadThroughARoutineOfTheConsumersWhichADatabaseSetUpBeforeLacks()
    {
        var database = new AbcDwDatabase(Controller);
        Assert.True(await Controller.QueryAsync(new RunAsRoutineExistsQuery(AbcDwRoles.ConsumerReads)));

        // The routine runs as a user nobody signs in as, which has the consumer's role and no other.
        Assert.Equal(
            "run_as_abcdw_consumer",
            await AskAsync("SELECT USER_NAME(execute_as_principal_id) FROM sys.sql_modules WHERE object_id = OBJECT_ID(N'transform.up_run_as_consumer')"));
        Assert.Equal(
            ["abcdw_consumer"],
            await sqlServer.ReadAsync(
                """
                SELECT USER_NAME(role_principal_id) FROM sys.database_role_members
                WHERE member_principal_id = DATABASE_PRINCIPAL_ID(N'run_as_abcdw_consumer')
                """,
                Database));

        // Through it a table of the warehouse is read, and a table of AbcDw's own is not.
        var table = new SqlObjectName("warehouse", SqlEngineFixture.Unique("orders"));
        var own = AbcDwDatabase.OwnTables[0].Name;
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = table,
            Columns = [new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.Int64, IsNullable = false }],
            KeyColumns = [new("order_id")],
        }));
        await Controller.ExecuteAsync(new InsertRowsCommand(table, [new("order_id")], [[7L]]));
        async Task<long> ReadAsync(SqlObjectName source) =>
            (await Controller.QueryAsync(new GetRowsQuery(source, 10) { RunAs = AbcDwRoles.ConsumerReads })).TotalRowCount;
        Assert.Equal(1, await ReadAsync(table));
        Assert.Null(await Controller.QueryAsync(new GetReadRefusalQuery(table, AbcDwRoles.ConsumerReads)));
        Assert.NotNull(await Controller.QueryAsync(new GetReadRefusalQuery(own, AbcDwRoles.ConsumerReads)));
        await Assert.ThrowsAnyAsync<Exception>(() => ReadAsync(own));

        // A database that an earlier version of AbcDw set up has the roles and not the routine: it lacks that alone.
        await sqlServer.ExecuteAsync("DROP PROCEDURE transform.up_run_as_consumer", Database);
        try
        {
            var before = await database.GetStateAsync();
            Assert.Equal(["abcdw_consumer"], before.MissingRoles);
            Assert.False(before.IsSetUp);
            Assert.Equal(
                ["Create or replace routine transform.up_run_as_consumer, through which SQL is run as role abcdw_consumer"],
                (await database.PlanSetUpAsync()).Commands.Select(SqlCommandDescriptions.Describe));
        }
        finally
        {
            await database.SetUpAsync();
        }

        Assert.True((await database.GetStateAsync()).IsSetUp);
        Assert.Equal(1, await ReadAsync(table));
    }

    [Fact]
    public async Task SettingADatabaseUpMakesTheThreeRolesEachWithTheOneBeforeItAndAUserNobodySignsInAsToRunSqlAsTheEngineer()
    {
        var state = await new AbcDwDatabase(Controller).GetStateAsync();
        Assert.Empty(state.MissingRoles);
        Assert.True(state.IsSetUp);
        Assert.Empty((await new AbcDwDatabase(Controller).PlanSetUpAsync()).Commands);

        Assert.Equal(
            ["abcdw_administrator", "abcdw_consumer", "abcdw_engineer"],
            await sqlServer.ReadAsync(
                "SELECT name FROM sys.database_principals WHERE type = 'R' AND name LIKE 'abcdw[_]%' ORDER BY name", Database));
        Assert.Equal("1", await AskAsync("SELECT IS_ROLEMEMBER('abcdw_consumer', 'abcdw_engineer')"));
        Assert.Equal("1", await AskAsync("SELECT IS_ROLEMEMBER('abcdw_engineer', 'abcdw_administrator')"));
        Assert.Equal("0", await AskAsync("SELECT IS_ROLEMEMBER('abcdw_engineer', 'abcdw_consumer')"));
        Assert.Equal("0", await AskAsync("SELECT IS_ROLEMEMBER('abcdw_administrator', 'abcdw_engineer')"));

        // SQL Server runs a statement as a user, so the engineer's role has one: nobody signs
        // in as it, and it has that role and no other.
        Assert.Equal(
            "NONE",
            await AskAsync($"SELECT authentication_type_desc FROM sys.database_principals WHERE name = '{EngineerUser}' AND type = 'S'"));
        Assert.Equal(
            ["abcdw_engineer"],
            await sqlServer.ReadAsync(
                $"""
                SELECT USER_NAME(role_principal_id) FROM sys.database_role_members
                WHERE member_principal_id = DATABASE_PRINCIPAL_ID(N'{EngineerUser}')
                """,
                Database));

        // A database that has nothing yet is told all of it, in words, before any of it is done.
        var empty = await sqlServer.CreateEmptyDatabaseAsync();
        await using var disposal = empty as IAsyncDisposable;
        var steps = (await new AbcDwDatabase(empty).PlanSetUpAsync()).Commands.Select(SqlCommandDescriptions.Describe).ToArray();
        Assert.Equal(
            [
                "Create role abcdw_consumer if it does not exist",
                "Create role abcdw_engineer if it does not exist",
                "Create role abcdw_administrator if it does not exist",
                "Give role abcdw_consumer to role abcdw_engineer",
                "Give role abcdw_engineer to role abcdw_administrator",
                "Give role abcdw_administrator to the login AbcDw connects with",
                "Let role abcdw_consumer read what schema transform holds",
                "Let role abcdw_consumer read what schema warehouse holds",
                "Let role abcdw_consumer read what schema reference holds",
                "Let role abcdw_consumer read what schema validation holds",
                "Let role abcdw_engineer change the rows of the tables in schema warehouse",
                "Let role abcdw_engineer own objects in schema transform",
                "Let role abcdw_engineer own objects in schema validation",
                "Create or replace routine transform.up_run_as_consumer, through which SQL is run as role abcdw_consumer",
                "Create or replace routine transform.up_run_as_engineer, through which SQL is run as role abcdw_engineer",
            ],
            steps.SkipWhile(step => !step.StartsWith("Create role", StringComparison.Ordinal)));
        Assert.Equal(AbcDwRoles.All.Select(role => role.Name), (await new AbcDwDatabase(empty).GetStateAsync()).MissingRoles);
    }

    [Fact]
    public async Task AConsumerReadsTheDataSourcesAndTheWarehouseAndAnEngineerAlsoLoadsItAndNeitherReachesWhatIsAbcDwsOwn()
    {
        var items = Items();
        await Transformations.RegisterAsync(items);
        var table = $"[warehouse].[{items.Id}]";
        var view = $"[transform].[v_input_{items.Id}]";
        var load = $"[transform].[up_load_{items.Id}]";
        var dataset = $"[{_source.Schema}].[items]";

        // Someone of each role, and someone of none, as a login that is given the role would be.
        var (consumer, engineer, nobody) = (SqlEngineFixture.Unique("c"), SqlEngineFixture.Unique("e"), SqlEngineFixture.Unique("n"));
        await ExecuteAsync(
            $"""
            CREATE USER [{consumer}] WITHOUT LOGIN; ALTER ROLE abcdw_consumer ADD MEMBER [{consumer}];
            CREATE USER [{engineer}] WITHOUT LOGIN; ALTER ROLE abcdw_engineer ADD MEMBER [{engineer}];
            CREATE USER [{nobody}] WITHOUT LOGIN;
            """);
        async Task<bool> MayAsync(string user, string permission, string securable, string kind = "OBJECT") =>
            (await sqlServer.ReadAsync($"SELECT HAS_PERMS_BY_NAME(N'{securable}', N'{kind}', N'{permission}')", Database, user))[0] == "1";

        foreach (var user in new[] { consumer, engineer })
        {
            // The data, where it comes from and what was made of it.
            Assert.True(await MayAsync(user, "SELECT", dataset), $"{user} reads a dataset");
            Assert.True(await MayAsync(user, "SELECT", table), $"{user} reads a transformation's table");
            Assert.True(await MayAsync(user, "SELECT", view), $"{user} reads an input view");
            Assert.True(await MayAsync(user, "SELECT", "reference", "SCHEMA"), $"{user} reads references");
            Assert.Equal(["2"], await sqlServer.ReadAsync($"SELECT COUNT(*) FROM {dataset}", Database, user));
            Assert.Equal(["2"], await sqlServer.ReadAsync($"SELECT COUNT(*) FROM {view}", Database, user));

            // Nothing that describes the data or the deployment, and not what landed behind a source's views.
            foreach (var schema in new[]
            {
                "data_source_registry", "transformation_registry", "validation_registry", "reference_registry", "semantic_registry",
                "report_registry", "deployment_registry", "access_registry", "agent_registry", _landed,
            })
            {
                Assert.False(await MayAsync(user, "SELECT", schema, "SCHEMA"), $"{user} is let into {schema}");
            }

            Assert.False(await MayAsync(user, "SELECT", "[access_registry].[user_password]"));
            Assert.False(await MayAsync(user, "SELECT", "[deployment_registry].[secret]"));
            var refused = await Assert.ThrowsAnyAsync<DbException>(
                () => sqlServer.ReadAsync("SELECT COUNT(*) FROM [access_registry].[user_password]", Database, user));
            Assert.Contains("SELECT permission was denied", refused.Message);
        }

        // Only an engineer changes the rows of the warehouse, and loads a table.
        foreach (var change in new[] { "INSERT", "UPDATE", "DELETE" })
        {
            Assert.False(await MayAsync(consumer, change, table), $"a consumer may {change}");
            Assert.True(await MayAsync(engineer, change, table), $"an engineer may {change}");
        }

        Assert.False(await MayAsync(consumer, "EXECUTE", load));
        Assert.True(await MayAsync(engineer, "EXECUTE", load));

        // The routine SQL is run through is for those who have the engineer's role, and for no consumer and nobody else.
        const string routine = "[transform].[up_run_as_engineer]";
        Assert.False(await MayAsync(consumer, "EXECUTE", routine));
        Assert.False(await MayAsync(nobody, "EXECUTE", routine));
        Assert.True(await MayAsync(engineer, "EXECUTE", routine));
        Assert.Equal(EngineerUser, await RunsAsAsync(routine));

        // What holds the user's SQL is the engineer's, and the table is loaded as the engineer.
        Assert.Equal("abcdw_engineer", await OwnerAsync(view));
        Assert.Equal(EngineerUser, await RunsAsAsync(load));
        Assert.Empty(await Transformations.GetProblemsAsync(items.Id));
    }

    /// <summary>The user a procedure is declared to run as.</summary>
    private Task<string?> RunsAsAsync(string procedure) => AskAsync(
        $"SELECT USER_NAME(execute_as_principal_id) FROM sys.sql_modules WHERE object_id = OBJECT_ID(N'{procedure}')");

    [Fact]
    public async Task ALoginThatIsNotTheOwnerOfItsDatabaseIsGivenTheAdministratorsRoleAndSetsItUpAndWorksInIt()
    {
        var limited = await sqlServer.CreateEmptyDatabaseOfLimitedLoginAsync();
        await using var disposal = limited as IAsyncDisposable;
        var database = new AbcDwDatabase(limited);

        await database.SetUpAsync();

        var state = await database.GetStateAsync();
        Assert.True(state.IsSetUp);
        Assert.False(state.Login!.IsSuperuser);
        Assert.Equal(
            ["1"],
            await sqlServer.ReadAsync(
                $"SELECT IS_ROLEMEMBER('abcdw_administrator', N'{limited.Connection.User}')", limited.Connection.Database));

        // What it makes is the database owner's, as what others landed in the database is, so
        // a dataset's view shows its table to those who may read the view.
        var (source, _) = await RegisterItemsAsync(limited);
        Assert.Equal(
            ["dbo", "dbo"],
            await sqlServer.ReadAsync(
                $"SELECT USER_NAME(principal_id) FROM sys.schemas WHERE name IN (N'{source.Schema}', N'transform')",
                limited.Connection.Database));
        var transformations = new DataTransformationController(limited);
        var preview = await transformations.PreviewRowsAsync($"SELECT id, label FROM [{source.Schema}].[items]", 10);
        Assert.Equal(2L, preview.TotalRowCount);
        var items = ItemsOf(source);
        await transformations.RegisterAsync(items);
        Assert.Equal(DataRefreshStatus.Succeeded, (await new DataRefreshController(limited).RefreshAsync(items.Id)).Status);
        Assert.Equal(["one", "two"], await NotesAsync(limited, items.Id));
        Assert.Empty(await transformations.GetProblemsAsync(items.Id));
    }

    // SQL that a user wrote

    [Fact]
    public async Task APreviewReturnsItsRowsAsTheyAreAndReadsNeitherWhatTheServerKeepsOfItsLoginsNorAFileOfTheServer()
    {
        // What is asked of the SQL holds: both are there for the login AbcDw connects with to read.
        Assert.StartsWith("0x", await AskAsync($"SELECT {PasswordHash}"));
        Assert.False(string.IsNullOrWhiteSpace(await AskAsync($"SELECT {ServerFile}")));

        var plain = await Transformations.PreviewRowsAsync($"SELECT id, label, id * 1.5 AS half FROM [{_source.Schema}].[items]", 10);
        Assert.Equal(2L, plain.TotalRowCount);
        Assert.Equal(
            new object?[][] { [1, "one", 1.5m], [2, "two", 3.0m] },
            plain.Rows.OrderBy(row => (int)row[0]!).Select(row => row.ToArray()));

        // Run as the engineer's user, what the server keeps of another login is not handed over.
        var asked = await Transformations.PreviewRowsAsync($"SELECT id, {PasswordHash} AS note FROM [{_source.Schema}].[items]", 10);
        Assert.Equal(2L, asked.TotalRowCount);
        Assert.All(asked.Rows, row => Assert.Null(row[1]));

        // A file of the server is read with OPENROWSET, which AbcDw refuses before anything is
        // run, as it does every question that is sent to another server whole.
        var file = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Transformations.PreviewRowsAsync($"SELECT id, {ServerFile} AS note FROM [{_source.Schema}].[items]", 10));
        Assert.Contains("OPENROWSET asks another server directly", file.Message, StringComparison.Ordinal);

        // And were it run, the engineer's user may not do it at all: the server refuses, in its words.
        var bulk = await Assert.ThrowsAnyAsync<DbException>(() => sqlServer.ReadAsync(
            $"EXEC transform.up_run_as_engineer @statement = N'SELECT {ServerFile.Replace("'", "''")} AS note'"));
        Assert.Contains("bulk load", bulk.Message, StringComparison.OrdinalIgnoreCase);

        // What that user may not do at all is refused, in the server's words.

        var log = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Transformations.PreviewRowsAsync(
                $"SELECT id, (SELECT TOP (1) [Current LSN] FROM sys.fn_dblog(NULL, NULL)) AS note FROM [{_source.Schema}].[items]", 10));
        Assert.Contains("permission was denied on the object 'fn_dblog'", log.Message);
    }

    [Fact]
    public async Task AViewIsHeldToWhatTheEngineerMayReadOnlyWhenItIsTheEngineersAndIsReadAsTheEngineer()
    {
        // A table that nothing was given to anyone in, as a table of AbcDw's own is.
        var kept = SqlEngineFixture.Unique("kept");
        await ExecuteAsync(
            $"""
            EXEC('CREATE SCHEMA [{kept}]');
            CREATE TABLE [{kept}].[t] (x nvarchar(50) NOT NULL);
            INSERT INTO [{kept}].[t] VALUES (N'kept from the engineer');
            """);
        SqlView Reading(string? owner) => new()
        {
            Name = new("transform", SqlEngineFixture.Unique("v_kept")),
            Definition = $"SELECT x FROM [{kept}].[t]",
            Owner = owner,
        };
        var engineers = Reading(AbcDwRoles.Engineer);
        var logins = Reading(null);
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(engineers));
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(logins));
        Assert.Equal("abcdw_engineer", (await Controller.QueryAsync(new GetViewQuery(engineers.Name)))!.Owner);
        Assert.Equal("dbo", (await Controller.QueryAsync(new GetViewQuery(logins.Name)))!.Owner);

        // The engineer's, read as the engineer: SQL Server asks whether the engineer may read the table.
        var refused = await Assert.ThrowsAnyAsync<DbException>(
            () => Controller.QueryAsync(new GetRowsQuery(engineers.Name, 10) { RunAs = AbcDwRoles.UserSql }));
        Assert.Contains($"SELECT permission was denied on the object 't', database '{Database}', schema '{kept}'", refused.Message);

        // The engineer's, read as the login: it asks whether the login may, which it may.
        Assert.Equal(1L, (await Controller.QueryAsync(new GetRowsQuery(engineers.Name, 10))).TotalRowCount);

        // The login's, read as the engineer: the view and the table have one owner, and it does not ask at all.
        Assert.Equal(1L, (await Controller.QueryAsync(new GetRowsQuery(logins.Name, 10) { RunAs = AbcDwRoles.UserSql })).TotalRowCount);

        // Altered, the engineer's view is the engineer's still, and held as before.
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(
            new SqlView { Name = engineers.Name, Definition = $"SELECT x, 1 AS y FROM [{kept}].[t]" }));
        Assert.Equal("abcdw_engineer", (await Controller.QueryAsync(new GetViewQuery(engineers.Name)))!.Owner);
        await Assert.ThrowsAnyAsync<DbException>(
            () => Controller.QueryAsync(new GetRowsQuery(engineers.Name, 10) { RunAs = AbcDwRoles.UserSql }));
    }

    [Fact]
    public async Task ADatasetOverATableOfAnotherOwnerSaysThatSqlIsRefusedItUntilTheTableIsGivenToTheConsumers()
    {
        // A table that belongs to whoever landed it, and not to the owner of the database as a dataset's view does.
        var (lander, landed) = (SqlEngineFixture.Unique("lander"), SqlEngineFixture.Unique("theirs"));
        await ExecuteAsync(
            $"""
            CREATE USER [{lander}] WITHOUT LOGIN;
            EXEC('CREATE SCHEMA [{landed}] AUTHORIZATION [{lander}]');
            CREATE TABLE [{landed}].[parts] (id int NOT NULL PRIMARY KEY, label nvarchar(40) NOT NULL);
            INSERT INTO [{landed}].[parts] VALUES (1, N'bolt');
            """);
        var sources = new DataSourceController(Controller);
        var databases = new DatabaseSourceController(Controller);
        await databases.RegisterAsync(_source.Id, "parts", new SqlObjectName(landed, "parts"), [new("id"), new("label")]);
        var parts = (await sources.GetDatasetAsync(_source.Id, "parts"))!;
        var sql = $"SELECT id, label FROM [{_source.Schema}].[parts]";
        var denied = $"The SELECT permission was denied on the object 'parts', database '{Database}', schema '{landed}'.";

        // The view and the table have two owners, so SQL Server asks whether the engineer may read the
        // table. The dataset says so before any SQL is written, and is as it was registered all the while.
        Assert.Equal(denied, await sources.GetReadRefusalAsync(parts));
        Assert.Empty(await sources.GetProblemsAsync(parts));
        Assert.Equal(1L, (await sources.GetRowsAsync(parts, 10)).TotalRowCount);
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.PreviewRowsAsync(sql, 10));
        Assert.Equal($"The rows of the SQL could not be read. {denied}", refused.Message);

        // A dataset over a table of the database's owner, as its view is, has nothing to say.
        Assert.Null(await sources.GetReadRefusalAsync((await sources.GetDatasetAsync(_source.Id, "items"))!));

        await ExecuteAsync($"GRANT SELECT ON SCHEMA::[{landed}] TO abcdw_consumer");

        Assert.Null(await sources.GetReadRefusalAsync(parts));
        Assert.Equal(1L, (await Transformations.PreviewRowsAsync(sql, 10)).TotalRowCount);
    }

    [Fact]
    public async Task ReadAsTheEngineerADatabaseThatIsTheLoginsToReadAndLetsNoGuestsInIsNotReached()
    {
        var other = SqlEngineFixture.Unique("other");
        await sqlServer.ExecuteAsync($"CREATE DATABASE [{other}]");
        await sqlServer.ExecuteAsync("CREATE TABLE dbo.items (id int NOT NULL PRIMARY KEY); INSERT INTO dbo.items VALUES (7);", other);
        var view = new SqlView
        {
            Name = new("transform", SqlEngineFixture.Unique("v_other")),
            Definition = $"SELECT id FROM [{other}].dbo.items",
            Owner = AbcDwRoles.Engineer,
        };
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(view));

        Assert.Equal(1L, (await Controller.QueryAsync(new GetRowsQuery(view.Name, 10))).TotalRowCount);
        var refused = await Assert.ThrowsAnyAsync<DbException>(
            () => Controller.QueryAsync(new GetRowsQuery(view.Name, 10) { RunAs = AbcDwRoles.UserSql }));
        Assert.Contains($"is not able to access the database \"{other}\" under the current security context", refused.Message);

        // Nor through a dataset over a name that stands for the table there, which the login registers and reads.
        var names = SqlEngineFixture.Unique("names");
        await ExecuteAsync($"EXEC('CREATE SCHEMA [{names}]'); CREATE SYNONYM [{names}].[far_items] FOR [{other}].dbo.items;");
        var sources = new DataSourceController(Controller);
        var databases = new DatabaseSourceController(Controller);
        await databases.RegisterAsync(_source.Id, "far", new SqlObjectName(names, "far_items"), [new("id")]);
        var dataset = SourceDataset.RelationOf(_source.Id, "far");
        Assert.Equal(1L, (await Controller.QueryAsync(new GetRowsQuery(dataset, 10))).TotalRowCount);

        var through = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Transformations.PreviewRowsAsync($"SELECT id FROM [{dataset.Schema}].[{dataset.Name}]", 10));
        Assert.Contains($"is not able to access the database \"{other}\" under the current security context", through.Message);

        // Which the dataset says before any SQL is written.
        Assert.Contains(
            $"is not able to access the database \"{other}\" under the current security context",
            await sources.GetReadRefusalAsync((await sources.GetDatasetAsync(_source.Id, "far"))!));
    }

    [Fact]
    public async Task RowsReadAsTheEngineerAreFoundByAValueOfEveryKindAsTheyAreWhenReadAsTheLogin()
    {
        var table = new SqlObjectName("warehouse", SqlEngineFixture.Unique("every"));
        SqlColumn Column(string name, SqlDataKind kind, int? maxLength = null) =>
            new() { Name = new(name), DataKind = kind, IsNullable = name != "id", MaxLength = maxLength };
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = table,
            Columns =
            [
                Column("id", SqlDataKind.Int32),
                Column("flag", SqlDataKind.Boolean),
                Column("small", SqlDataKind.Int16),
                Column("big", SqlDataKind.Int64),
                Column("single", SqlDataKind.Float32),
                Column("twice", SqlDataKind.Float64),
                new SqlColumn { Name = new("amount"), DataKind = SqlDataKind.Decimal, Precision = 30, Scale = 14 },
                Column("label", SqlDataKind.String),
                Column("code", SqlDataKind.String, 40),
                Column("uid", SqlDataKind.Uuid),
                Column("day", SqlDataKind.Date),
                Column("clock", SqlDataKind.Time),
                Column("at", SqlDataKind.DateTime),
                Column("at_offset", SqlDataKind.DateTimeOffset),
            ],
            KeyColumns = [new("id")],
        }));

        // Values that a type narrower than the one they were sent as would lose something of.
        var longText = new string('x', 5000) + " ends here";
        var uid = Guid.NewGuid();
        var day = new DateOnly(2026, 12, 16);
        var clock = new TimeOnly(10, 11, 12).Add(TimeSpan.FromTicks(1234567));
        var at = new DateTime(2026, 12, 16, 10, 11, 12, DateTimeKind.Unspecified).AddTicks(1234567);
        var atOffset = new DateTimeOffset(2026, 12, 16, 10, 11, 12, TimeSpan.Zero).AddTicks(1234567);
        string[] columns = ["id", "flag", "small", "big", "single", "twice", "amount", "label", "code", "uid", "day", "clock", "at", "at_offset"];
        await Controller.ExecuteAsync(new InsertRowsCommand(
            table,
            columns.Select(column => new SqlColumnName(column)).ToArray(),
            [
                [1, true, (short)7, 9_000_000_000L, 1.5f, 0.1 + 0.2, 1234.56789012345678m, longText, "A-1", uid, day, clock, at, atOffset],
                [
                    2, false, (short)8, 9_000_000_001L, 2.5f, 0.3, 1234.56789012345679m, new string('x', 5000) + " ends there", "B-2",
                    Guid.NewGuid(), day.AddDays(1), clock.Add(TimeSpan.FromTicks(1)), at.AddTicks(1), atOffset.AddTicks(1),
                ],
            ]));
        var view = new SqlView
        {
            Name = new("transform", SqlEngineFixture.Unique("v_every")),
            Definition = $"SELECT * FROM [{table.Schema}].[{table.Name}]",
            Owner = AbcDwRoles.Engineer,
        };
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(view));

        SqlFilter[] filters =
        [
            new(new("id"), SqlFilterOperator.Equal, 1),
            new(new("flag"), SqlFilterOperator.Equal, true),
            new(new("small"), SqlFilterOperator.Equal, (short)7),
            new(new("big"), SqlFilterOperator.LessThan, 9_000_000_001L),
            new(new("single"), SqlFilterOperator.Equal, 1.5f),
            new(new("twice"), SqlFilterOperator.Equal, 0.1 + 0.2),
            new(new("amount"), SqlFilterOperator.Equal, 1234.56789012345678m),
            new(new("label"), SqlFilterOperator.Equal, longText),
            new(new("label"), SqlFilterOperator.Contains, "ENDS HERE"),
            new(new("code"), SqlFilterOperator.StartsWith, "a-"),
            new(new("uid"), SqlFilterOperator.Equal, uid),
            new(new("day"), SqlFilterOperator.Equal, day),
            new(new("clock"), SqlFilterOperator.Equal, clock),
            new(new("at"), SqlFilterOperator.Equal, at),
            new(new("at_offset"), SqlFilterOperator.Equal, atOffset),
        ];

        async Task<object?[]> FoundAsync(SqlRunAs? runAs, params SqlFilter[] by) =>
            (await Controller.QueryAsync(new GetRowsQuery(view.Name, 10) { Filters = by, RunAs = runAs }))
                .Rows.Select(row => row[0]).ToArray();

        foreach (var filter in filters)
        {
            Assert.True(
                (await FoundAsync(null, filter)) is [1], $"As the login, the row is found by {filter.Column.Name} {filter.Operator}.");
            Assert.True(
                (await FoundAsync(AbcDwRoles.UserSql, filter)) is [1],
                $"As the engineer, the row is found by {filter.Column.Name} {filter.Operator}.");
        }

        Assert.True((await FoundAsync(AbcDwRoles.UserSql, filters)) is [1], "As the engineer, the row is found by all of them at once.");

        // And a page of them is the page it is for the login.
        var page = await Controller.QueryAsync(
            new GetRowsQuery(view.Name, 1, 1) { Sorts = [new SqlSort(new("id"))], RunAs = AbcDwRoles.UserSql });
        Assert.Equal(2L, page.TotalRowCount);
        Assert.Equal(2, Assert.Single(page.Rows)[0]);
        Assert.Equal(longText[..^4] + "there", Assert.Single(page.Rows)[7]);
    }

    // A read that is stopped and goes on all the same ends by itself, as the slow view below
    // does, and is then reported. The limit is for whatever else could keep the test waiting.
    [Fact(Timeout = 180_000)]
    public async Task AfterAReadAsTheEngineerThatWasRefusedOrStoppedEveryConnectionIsTheLoginsAgain()
    {
        var login = (await Controller.QueryAsync(new GetLoginQuery())).Name;
        var refusedView = new SqlView
        {
            Name = new("transform", SqlEngineFixture.Unique("v_refused")),
            Definition = "SELECT name FROM [access_registry].[user_account]",
            Owner = AbcDwRoles.Engineer,
        };
        var slowView = new SqlView
        {
            Name = new("transform", SqlEngineFixture.Unique("v_slow")),
            // What is asked of the three together keeps SQL Server from counting each on its own.
            // It takes some fifteen seconds on a server with nothing else to do, far longer than
            // the reads below are given, and ends by itself, so a read that is not stopped when
            // it is told to be keeps the test waiting for a while and not for ever.
            Definition =
                "SELECT a.object_id AS id FROM sys.all_objects a CROSS JOIN sys.all_objects b " +
                "CROSS JOIN (SELECT TOP (10) object_id FROM sys.all_objects) c " +
                "WHERE CAST(a.object_id AS bigint) + b.object_id + c.object_id <> 0",
            Owner = AbcDwRoles.Engineer,
        };
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(refusedView));
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(slowView));

        for (var round = 0; round < 3; round++)
        {
            // Refused, with a value to hand over and without one.
            await Assert.ThrowsAnyAsync<DbException>(
                () => Controller.QueryAsync(new GetRowsQuery(refusedView.Name, 10) { RunAs = AbcDwRoles.UserSql }));
            await Assert.ThrowsAnyAsync<DbException>(
                () => Controller.QueryAsync(new GetRowsQuery(refusedView.Name, 10)
                {
                    Filters = [new SqlFilter(new("name"), SqlFilterOperator.Contains, "a")],
                    RunAs = AbcDwRoles.UserSql,
                }));

            // Stopped, by the time a batch gives a statement and by whoever asked, soon after
            // it is told to be: a read that went on until the view ended is reported as such.
            var timing = Stopwatch.StartNew();
            await using (var batch = await Controller.BeginBatchAsync(statementTimeout: TimeSpan.FromSeconds(1)))
            {
                await Assert.ThrowsAsync<TimeoutException>(
                    () => batch.QueryAsync(new GetRowsQuery(slowView.Name, 1) { RunAs = AbcDwRoles.UserSql }));
            }

            Assert.True(
                timing.Elapsed < TimeSpan.FromSeconds(10),
                $"A read that was given one second was stopped only after {timing.Elapsed.TotalSeconds:0} seconds.");

            timing.Restart();
            // Stopped as well when the test itself has run out of time.
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            stop.CancelAfter(TimeSpan.FromMilliseconds(500));
            await Assert.ThrowsAnyAsync<Exception>(
                () => Controller.QueryAsync(
                    new GetRowsQuery(slowView.Name, 1) { RunAs = AbcDwRoles.UserSql }, cancellationToken: stop.Token));
            Assert.True(
                timing.Elapsed < TimeSpan.FromSeconds(10),
                $"A read that was cancelled after half a second was stopped only after {timing.Elapsed.TotalSeconds:0} " +
                "seconds: the cancellation did not reach SQL Server, and it read on until the view ended.");

            // Whatever connection is taken next, alone or several at once, is the login's.
            var names = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Controller.QueryAsync(new GetLoginQuery())));
            Assert.All(names, found => Assert.Equal(login, found.Name));
            Assert.True((await new AbcDwDatabase(Controller).GetStateAsync()).IsSetUp);
        }

        // And a read as the engineer that is not refused goes on being answered.
        var items = await Transformations.PreviewRowsAsync($"SELECT id, label FROM [{_source.Schema}].[items]", 10);
        Assert.Equal(2L, items.TotalRowCount);
    }

    [Fact]
    public async Task ARefreshLoadsATableAsTheEngineerSoWhatItsInputCallsReadsNothingMoreThanAPreviewDoes()
    {
        var asking = Items(PasswordHash);
        await Transformations.RegisterAsync(asking);

        var loaded = await Refreshes.RefreshAsync(asking.Id);

        Assert.Equal(DataRefreshStatus.Succeeded, loaded.Status);
        Assert.Equal(new string?[] { null, null }, await NotesAsync(asking.Id));

        // What it may not do at all fails the load, with the reason, and leaves the table empty.
        // (A file of the server, read with OPENROWSET, is not even registered: AbcDw refuses
        // every question that is sent to another server whole.)
        var reading = Items(TransactionLog);
        await Transformations.RegisterAsync(reading);

        var failed = await Refreshes.RefreshAsync(reading.Id);

        Assert.Equal(DataRefreshStatus.Failed, failed.Status);
        Assert.Contains("permission was denied on the object 'fn_dblog'", failed.Executions[0].Reason, StringComparison.Ordinal);
        Assert.Empty(await NotesAsync(reading.Id));

        // And the connection the load ran on is the login's again, for whatever is refreshed next.
        var plain = Items();
        await Transformations.RegisterAsync(plain);
        Assert.Equal(DataRefreshStatus.Succeeded, (await Refreshes.RefreshAsync(plain.Id)).Status);
        Assert.Equal(["one", "two"], await NotesAsync(plain.Id));
    }

    [Fact]
    public async Task AValidationIsCheckedAndItsRowsReadAsTheEngineer()
    {
        var items = Items();
        await Transformations.RegisterAsync(items);
        await Refreshes.RefreshAsync(items.Id);
        var subject = DataValidationSubject.Transformation(items.Id);

        // Every row fails it, if what the server keeps of another login can be read from where the validation runs.
        var asking = await Validations.AddAsync(new DataValidation
        {
            Subject = subject,
            Name = "Reads the hash of a password",
            Sql = $"SELECT * FROM [warehouse].[{items.Id}] WHERE {PasswordHash} IS NOT NULL",
        });
        var plain = await Validations.AddAsync(new DataValidation
        {
            Subject = subject,
            Name = "No second row",
            Sql = $"SELECT * FROM [warehouse].[{items.Id}] WHERE id = 2",
        });

        Assert.Equal((DataValidationOutcome.Passed, 0L), await OutcomeAsync(asking.Number));
        Assert.Equal((DataValidationOutcome.Failed, 1L), await OutcomeAsync(plain.Number));
        var failing = await Validations.GetRowsAsync(
            subject, plain.Number, 10, filters: [new SqlFilter(new("label"), SqlFilterOperator.Contains, "TW")]);
        Assert.Equal(new object?[][] { [2, "two", "two"] }, failing.Rows.Select(row => row.ToArray()));
        Assert.Equal("abcdw_engineer", await OwnerAsync($"[validation].[{DataValidationView.NameOf(plain).Name}]"));

        async Task<(DataValidationOutcome, long?)> OutcomeAsync(int number)
        {
            var check = await Validations.CheckAsync(subject, number);
            return (check.Outcome, check.FailingRows);
        }
    }

    // A database that had transformations before it had the roles

    [Fact]
    public async Task ADatabaseThatWasSetUpBeforeThereWereRolesIsToldSoAndHandsWhatItHasToTheEngineerWhenItIsSetUpAgain()
    {
        var asking = Items(PasswordHash);
        await Transformations.RegisterAsync(asking);
        var view = $"transform.v_input_{asking.Id}";
        var load = $"transform.up_load_{asking.Id}";
        var asRegistered = new DataTransformationInternalDefinition(asking, Controller.Dialect, EnvironmentValues.None).LoadProcedure;

        // As it was before: what holds the user's SQL belongs to the owner of its schema, as
        // the tables do, and the load runs as whoever calls it.
        await ExecuteAsync($"ALTER AUTHORIZATION ON OBJECT::{view} TO SCHEMA OWNER");
        await Controller.ExecuteAsync(new CreateOrReplaceProcedureCommand(
            new SqlProcedure { Name = asRegistered.Name, Definition = asRegistered.Definition }));
        try
        {
            Assert.Equal(
                new[]
                {
                    $"Its input view, {view}, does not belong to role abcdw_engineer, so it reads with the rights of another.",
                    $"The procedure that loads its table, {load}, does not run as role abcdw_engineer, so what the input " +
                    "calls has the rights of whoever refreshes it. Setting up the database on the Administration page " +
                    "makes it again.",
                }.Order(),
                (await Transformations.GetProblemsAsync(asking.Id)).Order());

            // And nothing was made to run SQL as the engineer through.
            await ExecuteAsync("DROP PROCEDURE transform.up_run_as_engineer");
            var database = new AbcDwDatabase(Controller);
            Assert.Equal(AbcDwRoles.All.Select(role => role.Name), (await database.GetStateAsync()).MissingRoles);
            Assert.False((await database.GetStateAsync()).IsSetUp);

            // Until it is set up again nothing a user wrote is run, by a preview or by a refresh.
            var preview = await Assert.ThrowsAsync<DatabaseNotSetUpException>(
                () => Transformations.PreviewRowsAsync($"SELECT id FROM [{_source.Schema}].[items]", 10));
            Assert.Contains("role 'abcdw_engineer'", preview.Message);
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => Refreshes.RefreshAsync(asking.Id));

            var steps = (await database.PlanSetUpAsync()).Commands.Select(SqlCommandDescriptions.Describe).ToArray();
            Assert.Contains($"Let role abcdw_consumer read what schema {_source.Schema} holds", steps);
            Assert.Contains($"Create or replace view {view}", steps);
            Assert.Contains($"Create or replace procedure {load}", steps);
            await database.SetUpAsync();

            Assert.True((await database.GetStateAsync()).IsSetUp);
            Assert.Empty((await database.PlanSetUpAsync()).Commands);
            Assert.Empty(await Transformations.GetProblemsAsync(asking.Id));
            Assert.Equal("abcdw_engineer", await OwnerAsync(view));
            Assert.Equal(EngineerUser, await RunsAsAsync(load));

            // And what it had registered is loaded as the engineer from then on.
            Assert.Equal(DataRefreshStatus.Succeeded, (await Refreshes.RefreshAsync(asking.Id)).Status);
            Assert.Equal(new string?[] { null, null }, await NotesAsync(asking.Id));
        }
        finally
        {
            // The other tests of the class share the database.
            await new AbcDwDatabase(Controller).SetUpAsync();
        }
    }
}
