using System.Data.Common;
using AbcDw.Engine.ContractTests;
using Xunit;

namespace AbcDw.Engine.Postgres.Tests;

/// <summary>
/// What is particular to PostgreSQL about transformations: an input that reads a dataset of
/// another server, what PostgreSQL records a view as reading, how it says that SQL holds more
/// than one statement, and refreshing a transformation whose input is slow or cannot be read.
/// </summary>
/// <remarks>
/// <para>
/// The "other server" is the container's own server, reached at its address in the
/// container's network, where a connection is asked for a password.
/// </para>
/// <para>
/// One refresh runs at a time in a database, and nothing is registered while it runs. So
/// these tests have a database of their own, where they stand in the way of no other class.
/// </para>
/// </remarks>
public sealed class PostgresTransformationTests(PostgresFixture postgres) : IAsyncLifetime
{
    private (string Name, string Password) _reader;
    private string _remote = "";
    private DataSource _source = null!;
    private ISqlDbController? _database;

    private ISqlDbController Controller =>
        _database ?? throw new InvalidOperationException("The test has not been initialized.");

    private DataTransformationController Transformations => new(Controller);

    private DataRefreshController Refreshes => new(Controller);

    /// <summary>
    /// A linked source whose dataset <c>items</c> is the table <c>public.items</c>, of two
    /// rows, in a database of its own on the "other server".
    /// </summary>
    public async ValueTask InitializeAsync()
    {
        _database = await postgres.GetOwnDatabaseAsync(nameof(PostgresTransformationTests));
        _reader = await postgres.CreateLoginAsync();
        _remote = await postgres.CreateDatabaseWithItemsAsync(_reader.Name);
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

        _source = new DataSource { Id = SqlEngineFixture.Unique("src"), ConnectionId = connection.Id, Database = _remote };
        var sources = new DataSourceController(Controller);
        await sources.CreateAsync(_source);
        await sources.RegisterAsync(
            _source.Id,
            "items",
            new SqlObjectName("public", "items"),
            [new(new("item_id"), new("id")), new(new("label"), new("label"))]);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private Task RemoteAsync(string sql) => postgres.ExecuteAsync(sql, _remote);

    /// <summary>Runs SQL directly in the database these tests have for themselves.</summary>
    private Task ExecuteAsync(string sql) => postgres.ExecuteAsync(sql, Controller.Connection.Database);

    private DataTransformation Items(string? sql = null) => new()
    {
        Id = SqlEngineFixture.Unique("items"),
        InputSql = sql ?? $"SELECT item_id, label FROM {_source.Schema}.items",
        Columns =
        [
            new SqlColumn { Name = new("item_id"), DataKind = SqlDataKind.Int32 },
            new SqlColumn { Name = new("label"), DataKind = SqlDataKind.String },
        ],
        IdColumns = [new("item_id")],
    };

    private async Task<object?[][]> LoadedAsync(string id)
    {
        var rows = await Controller.QueryAsync(
            new GetRowsQuery(DataTransformationInternalDefinition.OutputTableOf(id), 100) { Sorts = [new SqlSort(new("item_id"))] });
        return rows.Rows.Select(row => row.ToArray()).ToArray();
    }

    private Task LoadAsync(string id) =>
        Controller.ExecuteAsync(new ExecuteProcedureCommand(DataTransformationInternalDefinition.LoadProcedureOf(id)));

    // A dataset of another server

    [Fact]
    public async Task ATransformationOverADatasetOfAnotherServerIsRegisteredAndItsTableIsLoadedFromThere()
    {
        var items = Items();

        await Transformations.RegisterAsync(items);
        await LoadAsync(items.Id);

        Assert.Equal(new object?[][] { [1, "one"], [2, "two"] }, await LoadedAsync(items.Id));
        var read = Assert.Single(await Transformations.GetDependenciesAsync(items.Id));
        Assert.Equal(DataTransformationDependencyKind.SourceDataset, read.Kind);
        Assert.Equal((_source.Id, "items"), (read.SourceId, read.Id));
        Assert.Empty(await Transformations.GetProblemsAsync(items.Id));

        // What changes on the other server arrives with the next load.
        await RemoteAsync("UPDATE public.items SET label = 'uno' WHERE id = 1; INSERT INTO public.items VALUES (3, 'three')");
        await LoadAsync(items.Id);

        Assert.Equal(new object?[][] { [1, "uno"], [2, "two"], [3, "three"] }, await LoadedAsync(items.Id));
    }

    [Fact]
    public async Task ALoadThatCannotReadTheOtherServerFailsAndLeavesTheTableAsItWas()
    {
        var items = Items();
        await Transformations.RegisterAsync(items);
        await LoadAsync(items.Id);
        await RemoteAsync($"INSERT INTO public.items VALUES (4, 'four'); REVOKE SELECT ON public.items FROM \"{_reader.Name}\"");

        try
        {
            var failure = await Assert.ThrowsAnyAsync<DbException>(() => LoadAsync(items.Id));

            Assert.IsNotType<SqlLoadException>(failure);
            Assert.Contains("permission denied", failure.Message);
            Assert.Equal(new object?[][] { [1, "one"], [2, "two"] }, await LoadedAsync(items.Id));
        }
        finally
        {
            await RemoteAsync($"GRANT SELECT ON public.items TO \"{_reader.Name}\"");
        }

        // Once the other server can be read again, so can the rows that were added meanwhile.
        await LoadAsync(items.Id);
        Assert.Equal(3, (await LoadedAsync(items.Id)).Length);
    }

    [Fact]
    public async Task TheLinkedTableBehindADatasetCannotBeReadByAnInput()
    {
        var linked = $"{_source.LinkedSchema}.items";

        var refusal = await Assert.ThrowsAnyAsync<InvalidOperationException>(
            () => Transformations.InspectAsync($"SELECT id, label FROM {linked}"));

        Assert.Equal(
            $"The input reads {linked}, which is not a registered dataset, a reference, or the table of a " +
            $"transformation. An input can read nothing else. A table in a schema like {_source.LinkedSchema} is what " +
            $"stands behind a dataset: read the dataset itself, in {_source.Schema}.",
            refusal.Message);
    }

    // Refreshing

    /// <summary>
    /// A transformation over the items whose input takes a few seconds to answer. PostgreSQL
    /// waits where it is told to, which a view can tell it.
    /// </summary>
    private async Task<DataTransformation> RegisterSlowItemsAsync(int seconds)
    {
        var slow = Items($"SELECT i.item_id, i.label FROM {_source.Schema}.items i, pg_sleep({seconds})");
        await Transformations.RegisterAsync(slow);
        return slow;
    }

    [Fact]
    public async Task ARefreshOverADatasetOfAnotherServerPublishesWhatIsThereAndFailsWhenItCannotBeRead()
    {
        var items = Items();
        await Transformations.RegisterAsync(items);
        var first = await Refreshes.RefreshAsync(items.Id);
        var published = await Refreshes.GetStateAsync(items.Id);
        await RemoteAsync($"INSERT INTO public.items VALUES (4, 'four'); REVOKE SELECT ON public.items FROM \"{_reader.Name}\"");

        DataRefreshRun failed;
        DataTransformationState whileUnreadable;
        object?[][] rowsWhileUnreadable;
        try
        {
            failed = await Refreshes.RefreshAsync(items.Id);
            whileUnreadable = await Refreshes.GetStateAsync(items.Id);
            rowsWhileUnreadable = await LoadedAsync(items.Id);
        }
        finally
        {
            await RemoteAsync($"GRANT SELECT ON public.items TO \"{_reader.Name}\"");
        }

        var recovered = await Refreshes.RefreshAsync(items.Id);

        Assert.Equal(DataRefreshStatus.Succeeded, first.Status);
        Assert.Equal((2L, 2L, 0L), (first.Executions[0].RowsRead, first.Executions[0].RowsAdded, first.Executions[0].RowsChanged));

        // What was published stayed while the other server could not be read.
        Assert.Equal(DataRefreshStatus.Failed, failed.Status);
        Assert.Contains("permission denied", failed.Executions[0].Reason);
        Assert.Equal(published.Publication, whileUnreadable.Publication);
        Assert.Equal(failed.Executions[0], whileUnreadable.LatestExecution);
        Assert.Equal(new object?[][] { [1, "one"], [2, "two"] }, rowsWhileUnreadable);

        Assert.Equal(DataRefreshStatus.Succeeded, recovered.Status);
        Assert.Equal((3L, 1L, 0L), (recovered.Executions[0].RowsRead, recovered.Executions[0].RowsAdded, recovered.Executions[0].RowsChanged));
        Assert.Equal(new object?[][] { [1, "one"], [2, "two"], [4, "four"] }, await LoadedAsync(items.Id));
        var state = await Refreshes.GetStateAsync(items.Id);
        Assert.Equal((recovered.Executions[0].Id, 3L), (state.Publication!.ExecutionId, state.Publication.RowCount));
    }

    [Fact]
    public async Task ARefreshWhoseLoadTakesLongerThanItIsGivenFailsAndLeavesTheTable()
    {
        var slow = await RegisterSlowItemsAsync(3);
        var first = await Refreshes.RefreshAsync(slow.Id);
        var published = await Refreshes.GetStateAsync(slow.Id);
        await RemoteAsync("INSERT INTO public.items VALUES (3, 'three')");

        var late = await Refreshes.RefreshAsync(slow.Id, statementTimeout: TimeSpan.FromSeconds(1));

        // Given the time a refresh is given when nothing is said, the same load succeeds.
        Assert.Equal(DataRefreshStatus.Succeeded, first.Status);
        Assert.Equal(DataRefreshStatus.Failed, late.Status);
        Assert.Equal("A statement ran longer than the 1 second it was given.", late.Executions[0].Reason);
        Assert.Equal(2, (await LoadedAsync(slow.Id)).Length);
        var state = await Refreshes.GetStateAsync(slow.Id);
        Assert.Equal(published.Publication, state.Publication);
        Assert.Equal(late.Executions[0], state.LatestExecution);
    }

    [Fact]
    public async Task ARefreshThatIsCancelledWhileItLoadsIsRecordedAsCancelledAndLeavesTheTable()
    {
        var slow = await RegisterSlowItemsAsync(20);
        using var cancel = new CancellationTokenSource();

        var started = DateTime.UtcNow;
        var refresh = Refreshes.RefreshAsync(slow.Id, cancellationToken: cancel.Token);
        cancel.CancelAfter(TimeSpan.FromSeconds(2));
        var run = await refresh;

        Assert.InRange(DateTime.UtcNow - started, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(15));
        Assert.Equal(DataRefreshStatus.Cancelled, run.Status);
        Assert.NotNull(run.CompletedAt);
        var execution = Assert.Single(run.Executions);
        Assert.Equal(DataRefreshStatus.Cancelled, execution.Status);
        Assert.Equal("It was cancelled before its rows were published.", execution.Reason);
        Assert.Empty(await LoadedAsync(slow.Id));
        var state = await Refreshes.GetStateAsync(slow.Id);
        Assert.Null(state.Publication);
        Assert.Equal(execution, state.LatestExecution);
    }

    // What PostgreSQL records a view as reading

    [Fact]
    public async Task AnInputThatCallsAFunctionOfSomeonesOwnIsRefused()
    {
        var schema = SqlEngineFixture.Unique("util");
        await ExecuteAsync(
            $"""
            CREATE SCHEMA "{schema}";
            CREATE FUNCTION "{schema}".shout(value text) RETURNS text LANGUAGE sql AS 'SELECT upper(value)';
            """);

        var refusal = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Transformations.InspectAsync(
            $"SELECT item_id, \"{schema}\".shout(label) AS label FROM {_source.Schema}.items"));

        Assert.StartsWith($"The input reads {schema}.shout, which is not a registered dataset", refusal.Message);
    }

    [Fact]
    public async Task AnInputCanUseWhatPostgreSqlItselfProvides()
    {
        var inspection = await Transformations.InspectAsync(
            $"""
            WITH numbered AS (SELECT item_id, upper(label) AS label, now() AS seen FROM {_source.Schema}.items)
            SELECT n.item_id, n.label, n.seen, g.n AS copy
            FROM numbered n CROSS JOIN generate_series(1, 2) AS g (n)
            """);

        Assert.Equal(["item_id", "label", "seen", "copy"], inspection.Columns.Select(column => column.Name.Name));
        Assert.Equal(
            [SqlDataKind.Int32, SqlDataKind.String, SqlDataKind.DateTimeOffset, SqlDataKind.Int32],
            inspection.Columns.Select(column => column.DataKind));
        Assert.Equal([$"{_source.Schema}.items"], inspection.Dependencies.Select(read => $"{read.Relation.Schema}.{read.Relation.Name}"));
    }

    // How PostgreSQL says that SQL holds more than one statement

    [Fact]
    public async Task AViewDefinitionOfMoreThanOneStatementIsRefusedInSoManyWords()
    {
        var victim = new SqlObjectName("warehouse", SqlEngineFixture.Unique("victim"));
        await ExecuteAsync($"CREATE TABLE warehouse.\"{victim.Name}\" (id int)");
        var view = new SqlView
        {
            Name = new SqlObjectName("transform", SqlEngineFixture.Unique("v_two")),
            Definition = $"SELECT 1 AS a; DROP TABLE warehouse.\"{victim.Name}\"",
        };

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new CreateOrReplaceViewCommand(view)));
        var inspection = await Assert.ThrowsAsync<SqlStatementException>(
            () => Transformations.InspectAsync(view.Definition));

        Assert.Equal(
            "A view is defined by one SELECT statement, and this definition holds more than one statement.",
            refusal.Message);
        Assert.Equal("The query is not valid: syntax error at or near \";\"", inspection.Message);
        Assert.True(await Controller.QueryAsync(new ObjectExistsQuery(victim, SqlObjectKind.Table)));
    }

    // A semicolon that the server reads as part of a text is no end of a statement to it,
    // whatever the driver makes of it.
    [Fact]
    public async Task TextThatOnlyLooksLikeASecondStatementIsPartOfTheView()
    {
        var view = new SqlObjectName("transform", SqlEngineFixture.Unique("v_text"));

        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = view,
            Definition = "SELECT $q$one; DROP TABLE x$q$ AS dollar, E'it''s; fine' AS escaped, 'a' /* ; /* ; */ ; */ AS nested",
        }));

        var rows = await Controller.QueryAsync(new GetRowsQuery(view, 1));
        Assert.Equal(new object?[] { "one; DROP TABLE x", "it's; fine", "a" }, rows.Rows[0]);
    }
}
