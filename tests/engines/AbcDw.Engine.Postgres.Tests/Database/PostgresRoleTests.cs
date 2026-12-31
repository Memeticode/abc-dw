using AbcDw.Engine.ContractTests;
using Xunit;

namespace AbcDw.Engine.Postgres.Tests;

/// <summary>
/// The roles AbcDw keeps in its database, and that SQL a user wrote runs as the engineer's:
/// whatever it calls, it reads what that role may read, which is neither the password
/// PostgreSQL keeps for a link nor a table of AbcDw's own.
/// </summary>
/// <remarks>
/// <para>
/// The "other server" is the container's own server, reached at its address in the
/// container's network, where a connection is asked for a password. That password is what
/// the SQL here tries to read back, by a function of PostgreSQL's that runs SQL of its own.
/// </para>
/// <para>
/// The tests have a database of their own, since they refresh, and one refresh runs at a time.
/// </para>
/// </remarks>
public sealed class PostgresRoleTests(PostgresFixture postgres) : IAsyncLifetime
{
    private (string Name, string Password) _reader;
    private DataSource _source = null!;
    private ISqlDbController? _database;

    private ISqlDbController Controller =>
        _database ?? throw new InvalidOperationException("The test has not been initialized.");

    private DataTransformationController Transformations => new(Controller);

    private DataRefreshController Refreshes => new(Controller);

    private DataValidationController Validations => new(Controller);

    /// <summary>SQL that reads the password of every link this login has, as one column of text.</summary>
    private const string LinkPasswords =
        "query_to_xml($q$SELECT umoptions::text AS o FROM pg_user_mappings$q$, true, false, $e$$e$)::text";

    /// <summary>SQL that reads the hashes of the users' passwords, which no transformation may name.</summary>
    private const string PasswordHashes =
        "query_to_xml($q$SELECT password_hash FROM access_registry.user_password$q$, true, false, $e$$e$)::text";

    public async ValueTask InitializeAsync()
    {
        _database = await postgres.GetOwnDatabaseAsync(nameof(PostgresRoleTests));
        _reader = await postgres.CreateLoginAsync();
        var remote = await postgres.CreateDatabaseWithItemsAsync(_reader.Name);
        await Controller.ExecuteAsync(new EnableLinkKindCommand(SqlLinkKind.Postgres));
        var connection = new DataConnection
        {
            Id = SqlEngineFixture.Unique("pg"),
            Server = postgres.ServerAddress,
            Port = PostgresFixture.ServerPort,
            Database = postgres.DatabaseName,
            Login = _reader.Name,
        };
        await new DataConnectionController(Controller).CreateAsync(connection, new SqlSecret(_reader.Password));
        _source = new DataSource { Id = SqlEngineFixture.Unique("src"), ConnectionId = connection.Id, Database = remote };
        var databases = new DatabaseSourceController(Controller);
        await databases.CreateAsync(_source);
        await databases.RegisterAsync(_source.Id, "items", new SqlObjectName("public", "items"), [new("id"), new("label")]);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>Asks the database something directly, as the superuser of the container, in the tests' own database.</summary>
    private Task<string?> AskAsync(string sql) => postgres.ScalarAsync(sql, Controller.Connection.Database);

    private Task ExecuteAsync(string sql) => postgres.ExecuteAsync(sql, Controller.Connection.Database);

    /// <summary>A transformation over the dataset of the other server, with a third column of text that its SQL says.</summary>
    private DataTransformation Items(string third = "label") => new()
    {
        Id = SqlEngineFixture.Unique("items"),
        InputSql = $"SELECT id, label, {third} AS note FROM {_source.Schema}.items",
        Columns =
        [
            new SqlColumn { Name = new("id"), DataKind = SqlDataKind.Int32 },
            new SqlColumn { Name = new("label"), DataKind = SqlDataKind.String },
            new SqlColumn { Name = new("note"), DataKind = SqlDataKind.String },
        ],
        MergeKeyColumns = [new("id")],
    };

    private async Task<string?[]> NotesAsync(string id)
    {
        var rows = await Controller.QueryAsync(
            new GetRowsQuery(DataTransformationInternalDefinition.OutputTableOf(id), 100) { Sorts = [new SqlSort(new("id"))] });
        return rows.Rows.Select(row => (string?)row[2]).ToArray();
    }

    // The roles, and what each is given

    [Fact]
    public async Task SettingADatabaseUpMakesTheThreeRolesEachWithTheOneBeforeItAndNobodySignsInAsOne()
    {
        var state = await new AbcDwDatabase(Controller).GetStateAsync();
        Assert.Empty(state.MissingRoles);
        Assert.True(state.IsSetUp);
        Assert.Empty((await new AbcDwDatabase(Controller).PlanSetUpAsync()).Commands);
        Assert.Equal(["abcdw_consumer", "abcdw_engineer", "abcdw_administrator"], AbcDwRoles.All.Select(role => role.Name));

        Assert.Equal(
            "abcdw_administrator,abcdw_consumer,abcdw_engineer",
            await AskAsync("SELECT string_agg(rolname, ',' ORDER BY rolname) FROM pg_roles WHERE rolname LIKE 'abcdw\\_%' AND NOT rolcanlogin AND NOT rolsuper"));
        Assert.Equal("true", await AskAsync("SELECT pg_has_role('abcdw_engineer', 'abcdw_consumer', 'MEMBER')::text"));
        Assert.Equal("true", await AskAsync("SELECT pg_has_role('abcdw_administrator', 'abcdw_engineer', 'MEMBER')::text"));
        Assert.Equal("false", await AskAsync("SELECT pg_has_role('abcdw_consumer', 'abcdw_engineer', 'MEMBER')::text"));
        Assert.Equal("false", await AskAsync("SELECT pg_has_role('abcdw_engineer', 'abcdw_administrator', 'MEMBER')::text"));

        // A database that has nothing yet is told all of it, in words, before any of it is done.
        var empty = await postgres.CreateEmptyDatabaseAsync();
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
    public async Task WhatAPersonAsksOfTheDataIsReadThroughARoutineOfTheConsumersWhichADatabaseSetUpBeforeLacks()
    {
        var database = new AbcDwDatabase(Controller);
        Assert.True(await Controller.QueryAsync(new RunAsRoutineExistsQuery(AbcDwRoles.ConsumerReads)));
        Assert.Equal(
            "abcdw_consumer,true",
            await AskAsync("SELECT pg_get_userbyid(proowner) || ',' || prosecdef::text FROM pg_proc WHERE proname = 'up_run_as_consumer'"));

        // The consumer was let to make the routine its own for the moment that took: it makes nothing in the schema.
        Assert.Equal("false", await AskAsync("SELECT has_schema_privilege('abcdw_consumer', 'transform', 'CREATE')::text"));

        // PostgreSQL gives a statement one view of the data always, so there is nothing to turn on.
        Assert.True((await database.GetStateAsync()).SnapshotReads);
        await database.EnableSnapshotReadsAsync();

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
        await ExecuteAsync("DROP FUNCTION transform.up_run_as_consumer(text, text[])");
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
        Assert.Equal("false", await AskAsync("SELECT has_schema_privilege('abcdw_consumer', 'transform', 'CREATE')::text"));
    }

    // Text the database compares character for character, and text it was told not to

    [Fact]
    public async Task ATextColumnIsComparedAsItIsUnlessItsCollationTakesDifferentTextForTheSame()
    {
        // Two columns of the same words: one as PostgreSQL has text by default, one with a collation made to ignore capitals.
        var table = new SqlObjectName("warehouse", SqlEngineFixture.Unique("words"));
        await ExecuteAsync(
            $"""
            CREATE COLLATION IF NOT EXISTS public.abcdw_ignores_case (provider = icu, locale = 'und-u-ks-level2', deterministic = false);
            CREATE TABLE warehouse.{table.Name} (id int PRIMARY KEY, plain text, loose text COLLATE public.abcdw_ignores_case);
            INSERT INTO warehouse.{table.Name} VALUES (1, 'MA', 'MA'), (2, 'ma', 'ma'), (3, 'MA ', 'MA ');
            GRANT SELECT ON warehouse.{table.Name} TO abcdw_consumer;
            """);

        // The database says which is which.
        var columns = (await Controller.QueryAsync(new GetRelationColumnsQuery(table)))!.ToDictionary(column => column.Name);
        Assert.True(columns["plain"].ComparesExactly);
        Assert.False(columns["loose"].ComparesExactly);

        // Either is compared character for character by a read: the first as it is, the second through the expression that does.
        async Task<(int[] Found, string Statement)> FoundAsync(string column)
        {
            var read = new ReadQuery
            {
                Read = new()
                {
                    From = new(table, "t0"),
                    Where = new SqlReadComparison(
                        SqlReadComparisonOperator.Equal,
                        new SqlReadColumn("t0", new(column), SqlDataKind.String) { ComparesExactly = columns[column].ComparesExactly },
                        new SqlReadParameter("word", SqlDataKind.String)),
                    Outputs = [new SqlReadColumn("t0", new("id"), SqlDataKind.Int32)],
                    OrderBy = [new(0)],
                },
                Values = [new("word", SqlDataKind.String, "MA")],
                Limit = 10,
                RunAs = AbcDwRoles.ConsumerReads,
            };
            return (
                (await Controller.QueryAsync(read)).Rows.Select(row => (int)row[0]!).ToArray(),
                (await Controller.QueryAsync(new GetReadStatementQuery(read))).Sql);
        }

        var plain = await FoundAsync("plain");
        var loose = await FoundAsync("loose");
        Assert.Equal([1], plain.Found);
        Assert.Equal([1], loose.Found);
        Assert.Contains("""WHERE t0."plain" = @p0""" + "\n", plain.Statement);
        Assert.DoesNotContain("COLLATE", plain.Statement);
        Assert.Contains("""COLLATE "C" """.TrimEnd(), loose.Statement);

        // Left to itself, the second column takes "ma" for "MA": that is what the expression is there against.
        Assert.Equal("2", await AskAsync($"SELECT count(*) FROM warehouse.{table.Name} WHERE loose = 'MA'"));
    }

    // What is read from another PostgreSQL, twice in one statement

    [Fact]
    public async Task OneStatementSeesADatasetOfAnotherPostgreSqlAsOfOneMomentHoweverOftenItReadsIt()
    {
        var remote = _source.Database!;
        var dataset = $"{_source.Schema}.items";

        // One statement, run through the consumer's routine as a query is, counts the rows of the
        // dataset, waits, and counts them again. A row is added at the other end while it waits.
        var twice =
            $"""
            SELECT a::text || ',' || b::text
            FROM transform.up_run_as_consumer(
                'SELECT (SELECT count(*) FROM {dataset})::bigint, pg_sleep(2)::text, (SELECT count(*) FROM {dataset})::bigint',
                ARRAY[]::text[]) AS read (a bigint, waited text, b bigint)
            """;
        try
        {
            var reading = AskAsync(twice);
            await Task.Delay(TimeSpan.FromMilliseconds(700));
            await postgres.ExecuteAsync("INSERT INTO public.items VALUES (901, 'added while the statement ran')", remote);

            // The row was there before the second count, and the statement did not see it: both counts are of one moment.
            Assert.Equal("3", await postgres.ScalarAsync("SELECT count(*) FROM public.items", remote));
            Assert.Equal("2,2", await reading);

            // The next statement sees it.
            Assert.Equal("3,3", await AskAsync(twice));
        }
        finally
        {
            await postgres.ExecuteAsync("DELETE FROM public.items WHERE id = 901", remote);
        }

        // The database says so of connections to a PostgreSQL, which is what lets a key of such a dataset be checked.
        var kinds = await Controller.QueryAsync(new GetLinkKindsQuery());
        Assert.True(kinds.Single(kind => kind.Kind == SqlLinkKind.Postgres).ReadsOneState);
        Assert.False(kinds.Single(kind => kind.Kind == SqlLinkKind.SqlServer).ReadsOneState);
    }

    [Fact]
    public async Task APopulationMappedToADatasetOfAnotherPostgreSqlIsReadWithItsKeyMadeSureOfThere()
    {
        var remote = _source.Database!;

        // A table at the other end that nothing holds to a key, registered as a dataset.
        await postgres.ExecuteAsync(
            $"""
            CREATE TABLE public.loose (id integer, label text);
            INSERT INTO public.loose VALUES (1, 'one'), (2, 'two'), (3, 'three');
            GRANT SELECT ON public.loose TO "{_reader.Name}";
            """,
            remote);
        await new DatabaseSourceController(Controller).RegisterAsync(_source.Id, "loose", new SqlObjectName("public", "loose"), [new("id"), new("label")]);
        var semantic = new AbcDw.Semantic.SemanticController(Controller);
        await semantic.SaveAsync(new AbcDw.Semantic.Population
        {
            SingularId = "item",
            PluralId = "items",
            EntityAttributeFields =
            [
                new() { Id = "id", Kind = AbcDw.Semantic.ValueKind.Integer }, new() { Id = "label", Kind = AbcDw.Semantic.ValueKind.Text },
            ],
            KeyFields = ["id"],
        });
        await semantic.SaveAsync(new AbcDw.Semantic.PopulationMapping
        {
            Population = "items",
            Core = new() { Dataset = SourceDataset.RelationOf(_source.Id, "loose"), Fields = [new("id", new("id")), new("label", new("label"))] },
        });
        var query = AbcDw.Semantic.SemanticQueryDocument.ReadQuery(
            """{ "root": { "id": "items", "kind": "members", "source": { "population": "items" }, "fields": [{ "id": "label", "path": "label" }] } }""",
            out var errors)!;
        Assert.Empty(errors);
        Task<AbcDw.Semantic.QueryPage> PageAsync() => semantic.ExecuteAsync(query, null, new() { Node = "items" });

        // The dataset is a view over what the other server holds: its key is checked as it is read, in the same statement.
        var page = await PageAsync();
        Assert.True(page.IsRead, page.Failure?.Message);
        Assert.Equal(new object?[] { "one", "two", "three" }, page.Rows.Select(row => row.Values["label"]));
        Assert.Equal(new object?[] { 1L, 2L, 3L }, page.Rows.Select(row => row.Identity["id"]));

        // A second row for a key at the other end is found by that check, and nothing is read.
        await postgres.ExecuteAsync("INSERT INTO public.loose VALUES (2, 'two again')", remote);
        var repeated = await PageAsync();
        Assert.Equal(AbcDw.Semantic.QueryPageFailureCode.KeyDoesNotHold, repeated.Failure?.Code);
        Assert.Empty(repeated.Rows);
    }

    [Fact]
    public async Task AConsumerReadsTheDataSourcesAndTheWarehouseAndAnEngineerAlsoLoadsItAndNeitherReachesWhatIsAbcDwsOwn()
    {
        var items = Items();
        await Transformations.RegisterAsync(items);
        var table = $"warehouse.{items.Id}";
        var view = $"transform.v_input_{items.Id}";
        var dataset = $"{_source.Schema}.items";
        async Task<bool> MayAsync(string role, string check) => await AskAsync($"SELECT {check.Replace("@", $"'{role}'")}::text") == "true";

        foreach (var role in new[] { "abcdw_consumer", "abcdw_engineer" })
        {
            // The data, where it comes from and what was made of it.
            Assert.True(await MayAsync(role, $"has_table_privilege(@, '{dataset}', 'SELECT')"), $"{role} reads a dataset");
            Assert.True(await MayAsync(role, $"has_table_privilege(@, '{table}', 'SELECT')"), $"{role} reads a transformation's table");
            Assert.True(await MayAsync(role, $"has_table_privilege(@, '{view}', 'SELECT')"), $"{role} reads an input view");
            Assert.True(await MayAsync(role, "has_schema_privilege(@, 'reference', 'USAGE')"), $"{role} reads references");

            // Nothing that describes the data or the deployment, and not the linked tables behind a source's views.
            foreach (var schema in new[]
            {
                "data_source_registry", "transformation_registry", "validation_registry", "reference_registry", "semantic_registry",
                "report_registry", "deployment_registry", "access_registry", "agent_registry", _source.LinkedSchema,
            })
            {
                Assert.False(await MayAsync(role, $"has_schema_privilege(@, '{schema}', 'USAGE')"), $"{role} is let into {schema}");
            }

            Assert.False(await MayAsync(role, "has_table_privilege(@, 'access_registry.user_password', 'SELECT')"));
            Assert.False(await MayAsync(role, "has_table_privilege(@, 'deployment_registry.secret', 'SELECT')"));
        }

        // Only an engineer changes the rows of the warehouse, and loads a table.
        Assert.False(await MayAsync("abcdw_consumer", $"has_table_privilege(@, '{table}', 'INSERT, UPDATE, DELETE')"));
        Assert.True(await MayAsync("abcdw_engineer", $"has_table_privilege(@, '{table}', 'INSERT')"));
        Assert.True(await MayAsync("abcdw_engineer", $"has_table_privilege(@, '{table}', 'DELETE')"));
        Assert.False(await MayAsync("abcdw_consumer", $"has_function_privilege(@, 'transform.up_load_{items.Id}()', 'EXECUTE')"));
        Assert.True(await MayAsync("abcdw_engineer", $"has_function_privilege(@, 'transform.up_load_{items.Id}()', 'EXECUTE')"));

        // The routine SQL is run through is the engineer's, and no consumer's and nobody else's.
        const string routine = "'transform.up_run_as_engineer(text, text[])'";
        Assert.Equal("abcdw_engineer", await AskAsync($"SELECT pg_get_userbyid(proowner)::text FROM pg_proc WHERE oid = {routine}::regprocedure"));
        Assert.False(await MayAsync("abcdw_consumer", $"has_function_privilege(@, {routine}, 'EXECUTE')"));
        Assert.False(await MayAsync("public", $"has_function_privilege(@, {routine}, 'EXECUTE')"));
        Assert.True(await MayAsync("abcdw_engineer", $"has_function_privilege(@, {routine}, 'EXECUTE')"));

        // What holds the user's SQL is the engineer's, and the table is loaded as the engineer.
        Assert.Equal("abcdw_engineer", await AskAsync($"SELECT pg_get_userbyid(relowner)::text FROM pg_class WHERE oid = '{view}'::regclass"));
        Assert.Equal(
            "abcdw_engineer true",
            await AskAsync($"SELECT pg_get_userbyid(proowner) || ' ' || prosecdef FROM pg_proc WHERE oid = 'transform.up_load_{items.Id}()'::regprocedure"));
        Assert.Empty(await Transformations.GetProblemsAsync(items.Id));
    }

    [Fact]
    public async Task ADatasetSaysWhenSqlThatUsersWriteWouldBeRefusedItWithoutGoingToTheOtherServer()
    {
        var sources = new DataSourceController(Controller);
        var items = (await sources.GetDatasetAsync(_source.Id, "items"))!;

        // The view is given to the consumers as the dataset is registered, and what it reads is asked of its owner.
        Assert.Null(await sources.GetReadRefusalAsync(items));

        await ExecuteAsync($"REVOKE SELECT ON {_source.Schema}.items FROM abcdw_consumer");

        Assert.Equal(
            $"Role abcdw_engineer has not been given {_source.Schema}.items to read.", await sources.GetReadRefusalAsync(items));
        Assert.Empty(await sources.GetProblemsAsync(items));
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Transformations.PreviewRowsAsync($"SELECT id FROM {_source.Schema}.items", 10));
        Assert.Contains("permission denied for view items", refused.Message);

        await ExecuteAsync($"REVOKE USAGE ON SCHEMA {_source.Schema} FROM abcdw_consumer");

        Assert.Equal(
            $"Role abcdw_engineer has not been let into schema {_source.Schema}.", await sources.GetReadRefusalAsync(items));
    }

    // SQL that a user wrote

    [Fact]
    public async Task APreviewReturnsItsRowsAsTheyAreAndReadsNeitherALinksPasswordNorATableOfAbcDwsOwn()
    {
        // What is asked of the SQL holds: the password is there for the login AbcDw connects with to read.
        Assert.Contains(_reader.Password, await AskAsync($"SELECT {LinkPasswords}") ?? "");

        var plain = await Transformations.PreviewRowsAsync($"SELECT id, label, id * 1.5 AS half FROM {_source.Schema}.items ORDER BY id", 10);
        Assert.Equal(2L, plain.TotalRowCount);
        Assert.Equal(new object?[][] { [1, "one", 1.5m], [2, "two", 3.0m] }, plain.Rows.Select(row => row.ToArray()));

        // Run as the engineer's role, a function that runs SQL of its own has that role's rights and no others.
        var asked = await Transformations.PreviewRowsAsync($"SELECT id, {LinkPasswords} AS note FROM {_source.Schema}.items", 10);
        Assert.Equal(2L, asked.TotalRowCount);
        Assert.All(asked.Rows, row => Assert.DoesNotContain(_reader.Password, (string)row[1]!));
        Assert.All(asked.Rows, row => Assert.Contains("xsi:nil", (string)row[1]!));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Transformations.PreviewRowsAsync($"SELECT id, {PasswordHashes} AS note FROM {_source.Schema}.items", 10));
        Assert.Contains("permission denied for schema access_registry", refused.Message);

        // Nor can the SQL make itself anyone else first.
        var noOther = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Transformations.PreviewRowsAsync(
                $"SELECT id, set_config('role', 'none', true) AS was, {LinkPasswords} AS note FROM {_source.Schema}.items", 10));
        Assert.Contains("cannot set parameter \"role\" within security-definer function", noOther.Message);
    }

    [Fact]
    public async Task ARefreshLoadsATableAsTheEngineerSoWhatItsInputCallsReadsNothingMoreThanAPreviewDoes()
    {
        var asking = Items(LinkPasswords);
        await Transformations.RegisterAsync(asking);

        var loaded = await Refreshes.RefreshAsync(asking.Id);

        Assert.Equal(DataRefreshStatus.Succeeded, loaded.Status);
        var notes = await NotesAsync(asking.Id);
        Assert.Equal(2, notes.Length);
        Assert.All(notes, note => Assert.DoesNotContain(_reader.Password, note!));
        Assert.All(notes, note => Assert.Contains("xsi:nil", note!));

        // What it may not read at all fails the load, with the reason, and leaves the table empty.
        var naming = Items(PasswordHashes);
        await Transformations.RegisterAsync(naming);

        var failed = await Refreshes.RefreshAsync(naming.Id);

        Assert.Equal(DataRefreshStatus.Failed, failed.Status);
        Assert.Contains("permission denied for schema access_registry", failed.Executions[0].Reason);
        Assert.Empty(await NotesAsync(naming.Id));
    }

    [Fact]
    public async Task AValidationIsCheckedAndItsRowsReadAsTheEngineer()
    {
        var items = Items();
        await Transformations.RegisterAsync(items);
        await Refreshes.RefreshAsync(items.Id);
        var subject = DataValidationSubject.Transformation(items.Id);

        // Every row fails it, if the password can be read from where the validation runs.
        var asking = await Validations.AddAsync(new DataValidation
        {
            Subject = subject,
            Name = "Reads a password",
            Sql = $"SELECT * FROM warehouse.{items.Id} WHERE {LinkPasswords} LIKE '%password=%'",
        });
        var plain = await Validations.AddAsync(new DataValidation
        {
            Subject = subject,
            Name = "No second row",
            Sql = $"SELECT * FROM warehouse.{items.Id} WHERE id = 2",
        });

        Assert.Equal((DataValidationOutcome.Passed, 0L), await OutcomeAsync(asking.Number));
        Assert.Equal((DataValidationOutcome.Failed, 1L), await OutcomeAsync(plain.Number));
        var failing = await Validations.GetRowsAsync(
            subject, plain.Number, 10, filters: [new SqlFilter(new("label"), SqlFilterOperator.Contains, "TW")]);
        Assert.Equal(new object?[][] { [2, "two", "two"] }, failing.Rows.Select(row => row.ToArray()));
        Assert.Equal("abcdw_engineer", await AskAsync(
            $"SELECT pg_get_userbyid(relowner)::text FROM pg_class WHERE oid = 'validation.{DataValidationView.Of(plain).Name.Name}'::regclass"));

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
        var asking = Items(LinkPasswords);
        await Transformations.RegisterAsync(asking);
        var view = $"transform.v_input_{asking.Id}";
        var load = $"transform.up_load_{asking.Id}()";

        // As it was before: what holds the user's SQL belongs to the login, the load runs as whoever calls it,
        // and nothing was given to any role here.
        await ExecuteAsync(
            $"""
            ALTER VIEW {view} OWNER TO CURRENT_USER;
            ALTER PROCEDURE {load} SECURITY INVOKER;
            ALTER PROCEDURE {load} RESET ALL;
            ALTER PROCEDURE {load} OWNER TO CURRENT_USER;
            DROP FUNCTION transform.up_run_as_engineer(text, text[]);
            """);
        try
        {
            var database = new AbcDwDatabase(Controller);
            Assert.Equal(AbcDwRoles.All.Select(role => role.Name), (await database.GetStateAsync()).MissingRoles);
            Assert.False((await database.GetStateAsync()).IsSetUp);

            // Until it is set up again nothing a user wrote is run, by a preview or by a refresh.
            var preview = await Assert.ThrowsAsync<DatabaseNotSetUpException>(
                () => Transformations.PreviewRowsAsync($"SELECT id FROM {_source.Schema}.items", 10));
            Assert.Contains("role 'abcdw_engineer'", preview.Message);
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => Refreshes.RefreshAsync(asking.Id));

            var steps = (await database.PlanSetUpAsync()).Commands.Select(SqlCommandDescriptions.Describe).ToArray();
            Assert.Contains($"Let role abcdw_consumer read what schema {_source.Schema} holds", steps);
            Assert.Contains($"Create or replace view {view}", steps);
            Assert.Contains($"Create or replace procedure transform.up_load_{asking.Id}", steps);
            await database.SetUpAsync();

            Assert.True((await database.GetStateAsync()).IsSetUp);
            Assert.Empty((await database.PlanSetUpAsync()).Commands);
            Assert.Empty(await Transformations.GetProblemsAsync(asking.Id));
            Assert.Equal("abcdw_engineer", await AskAsync($"SELECT pg_get_userbyid(relowner)::text FROM pg_class WHERE oid = '{view}'::regclass"));

            // And what it had registered is loaded as the engineer from then on.
            Assert.Equal(DataRefreshStatus.Succeeded, (await Refreshes.RefreshAsync(asking.Id)).Status);
            Assert.All(await NotesAsync(asking.Id), note => Assert.DoesNotContain(_reader.Password, note!));
        }
        finally
        {
            // The other tests of the class share the database.
            await new AbcDwDatabase(Controller).SetUpAsync();
        }
    }
}
