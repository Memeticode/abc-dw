using AbcDw.Engine.ContractTests;
using Xunit;

namespace AbcDw.Engine.Postgres.Tests;

/// <summary>
/// Connections to another PostgreSQL server: a record in the registry and a link in the
/// database, made, changed, and dropped as one.
/// </summary>
/// <remarks>
/// The "other server" is the container's own server, reached at its address in the
/// container's network, where a connection is asked for a password.
/// </remarks>
public sealed class PostgresDataConnectionTests(PostgresFixture postgres) : IAsyncLifetime
{
    private (string Name, string Password) _reader;
    private string _remote = "";

    private ISqlDbController Controller => postgres.Controller;

    private DataConnectionController Connections => new(Controller);

    private SqlSecret Password => new(_reader.Password);

    public async ValueTask InitializeAsync()
    {
        _reader = await postgres.CreateLoginAsync();
        _remote = await postgres.CreateDatabaseWithItemsAsync(_reader.Name);
        await Controller.ExecuteAsync(new EnableLinkKindCommand(SqlLinkKind.Postgres));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private DataConnection ConnectionTo(string? id = null, string? database = null) => new()
    {
        Id = id ?? SqlEngineFixture.Unique("pg"),
        Server = postgres.ServerAddress,
        Port = PostgresFixture.ServerPort,
        Database = database ?? _remote,
        Login = _reader.Name,
    };

    private async Task<DataConnection> CreateAsync()
    {
        var connection = ConnectionTo();
        await Connections.CreateAsync(connection, Password);
        return connection;
    }

    private static string Describe(DataConnection connection) =>
        $"{connection.Id}|{connection.Kind}|{connection.Server}|{connection.Port}|{connection.Database}|{connection.Login}";

    private Task<string?> CountAsync(string table, string id) =>
        postgres.ScalarAsync($"SELECT count(*) FROM {table} WHERE {(table == "pg_foreign_server" ? "srvname" : "id")} = '{id}'");

    // Signing in with a secret that is named

    [Fact]
    public async Task AConnectionRecordsTheNameOfTheSecretItSignsInWithAndNeverThePassword()
    {
        var named = new DataConnection
        {
            Id = SqlEngineFixture.Unique("pg"),
            Server = postgres.ServerAddress,
            Port = PostgresFixture.ServerPort,
            Database = _remote,
            Login = _reader.Name,
            PasswordSecret = "erp_reader",
        };
        var typed = await CreateAsync();

        await Connections.CreateAsync(named, Password);

        Assert.Equal("erp_reader", (await Connections.GetAsync(named.Id))!.PasswordSecret);
        Assert.Null((await Connections.GetAsync(typed.Id))!.PasswordSecret);
        Assert.Equal(
            "erp_reader",
            await postgres.ScalarAsync($"SELECT password_secret FROM data_source_registry.connection WHERE id = '{named.Id}'"));
        Assert.DoesNotContain(
            _reader.Password,
            await postgres.ScalarAsync($"SELECT row_to_json(c)::text FROM data_source_registry.connection c WHERE id = '{named.Id}'"));

        // A change says how the connection signs in from then on: with a typed password it names no secret any more.
        await Connections.ChangeAsync(
            new DataConnection
            {
                Id = named.Id, Server = named.Server, Port = named.Port, Database = named.Database, Login = named.Login,
            },
            Password);
        Assert.Null((await Connections.GetAsync(named.Id))!.PasswordSecret);

        var refusal = await Assert.ThrowsAsync<ArgumentException>(() => Connections.CreateAsync(
            new DataConnection
            {
                Id = SqlEngineFixture.Unique("pg"), Server = named.Server, Port = named.Port, Database = named.Database,
                Login = named.Login, PasswordSecret = "Not A Name",
            },
            Password));
        Assert.Contains("The secret name 'Not A Name' must be", refusal.Message);
    }

    [Fact]
    public async Task ASecretsNewValueReachesEveryConnectionThatNamesItAndItsSourcesAndNoOther()
    {
        // Two logins on the other server: one that the secret is the password of, and another.
        var rotated = await postgres.CreateLoginAsync();
        var remote = await postgres.CreateDatabaseWithItemsAsync(rotated.Name);
        DataConnection Named(string secret) => new()
        {
            Id = SqlEngineFixture.Unique("pg"),
            Server = postgres.ServerAddress,
            Port = PostgresFixture.ServerPort,
            Database = remote,
            Login = rotated.Name,
            PasswordSecret = secret,
        };
        var one = Named("erp_reader");
        var two = Named("erp_reader");
        var other = await CreateAsync();
        await Connections.CreateAsync(one, new SqlSecret(rotated.Password));
        await Connections.CreateAsync(two, new SqlSecret(rotated.Password));
        var databases = new DatabaseSourceController(Controller);
        var source = new DataSource { Id = SqlEngineFixture.Unique("src"), ConnectionId = one.Id, Database = remote };
        await databases.CreateAsync(source);
        Assert.True((await databases.GetStateAsync(source.Id)).Reached);

        // The login is given another password where it lives, and nothing gets in with the old one.
        await postgres.ExecuteAsync($"ALTER ROLE \"{rotated.Name}\" PASSWORD 'rotated-{rotated.Password}'");
        Assert.False((await Connections.GetStateAsync(one.Id)).Reached);
        Assert.False((await databases.GetStateAsync(source.Id)).Reached);

        var plan = await Connections.PlanApplySecretAsync("erp_reader", new SqlSecret($"rotated-{rotated.Password}"));
        // One change of the link for each connection that names the secret, and one copy for the source.
        Assert.Equal(2, plan.Commands.Count(command => command is AlterLinkCommand));
        Assert.Equal(1, plan.Commands.Count(command => command is CopyLinkCommand));
        Assert.Equal(3, plan.Commands.Count);
        await Connections.ApplySecretAsync("erp_reader", new SqlSecret($"rotated-{rotated.Password}"));

        Assert.True((await Connections.GetStateAsync(one.Id)).Reached);
        Assert.True((await Connections.GetStateAsync(two.Id)).Reached);
        Assert.True((await databases.GetStateAsync(source.Id)).Reached);

        // A connection that names no secret, or another one, is left as it was.
        Assert.True((await Connections.GetStateAsync(other.Id)).Reached);
        Assert.Empty((await Connections.PlanApplySecretAsync("crm_reader", new SqlSecret("anything"))).Commands);
        Assert.DoesNotContain($"rotated-{rotated.Password}", await postgres.ReadServerLogAsync());
    }

    // Making

    [Fact]
    public async Task ACreatedConnectionIsRecordedMadeAsALinkAndReaches()
    {
        var connection = ConnectionTo();

        await Connections.CreateAsync(connection, Password, new SqlContext { User = "ada" });

        var read = await Connections.GetAsync(connection.Id);
        Assert.Equal(Describe(connection), Describe(read!));
        Assert.Equal(SqlLinkKind.Postgres, read!.Kind);
        Assert.Contains(connection.Id, (await Connections.ListAsync()).Select(each => each.Id));
        Assert.Equal(connection.ToLink(), await Controller.QueryAsync(new GetLinkQuery($"connection_{connection.Id}")));
        Assert.Equal("ada", await postgres.ScalarAsync(
            $"SELECT created_by FROM data_source_registry.connection WHERE id = '{connection.Id}'"));

        var state = await Connections.GetStateAsync(connection.Id);
        Assert.True(state.Reached, state.Error);
        Assert.Matches(@"^\d+\.\d+", state.Version);
        Assert.Contains(_remote, state.Databases);
        Assert.Empty(state.Problems);
    }

    [Fact]
    public async Task CreatingCanBePreviewedAsOneChangeThatMakesNothingAndShowsNoPassword()
    {
        var connection = ConnectionTo();

        var preview = await Controller.QueryAsync(
            new PreviewBatchQuery((await Connections.PlanCreateAsync(connection, Password)).Commands));

        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        Assert.Equal(
            [
                "Insert 1 row into table data_source_registry.connection",
                $"Create link connection_{connection.Id} to a PostgreSQL server at {connection.Server}:5432, " +
                $"database {connection.Database}, as {connection.Login}, encrypted when the server offers it",
            ],
            preview.Steps.Select(step => step.Description));
        Assert.All(preview.Steps, step => Assert.NotEmpty(step.Statements));
        Assert.All(
            preview.Steps.SelectMany(step => step.Statements),
            statement => Assert.DoesNotContain(_reader.Password, statement));
        Assert.Null(await Connections.GetAsync(connection.Id));
        Assert.Null(await Controller.QueryAsync(new GetLinkQuery(connection.Link)));
    }

    [Fact]
    public async Task AConnectionThatExistsIsNotMadeAgain()
    {
        var connection = await CreateAsync();

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Connections.CreateAsync(ConnectionTo(connection.Id, "other"), Password));

        Assert.Equal($"Connection '{connection.Id}' already exists.", refusal.Message);
        Assert.Equal(_remote, (await Connections.GetAsync(connection.Id))!.Database);
    }

    [Fact]
    public async Task ALinkThatIsThereAlreadyIsNotTakenOver()
    {
        var connection = ConnectionTo();
        var link = connection.ToLink();
        await Controller.ExecuteAsync(new CreateLinkCommand(link with { Database = "someone_elses" }, Password));

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Connections.CreateAsync(connection, Password));

        Assert.Equal(
            $"Connection '{connection.Id}' cannot be created because the database already has a link named " +
            $"connection_{connection.Id}.",
            refusal.Message);
        Assert.Null(await Connections.GetAsync(connection.Id));
        Assert.Equal("someone_elses", (await Controller.QueryAsync(new GetLinkQuery(link.Name)))!.Database);
    }

    [Fact]
    public async Task WhenTheLinkCannotBeMadeNothingIsRecorded()
    {
        // A server of another extension has the name the link would get. The model does not
        // see it as a link, so making the link is tried, and the database refuses it.
        var connection = ConnectionTo();
        await postgres.ExecuteAsync(
            $"""
            CREATE EXTENSION IF NOT EXISTS file_fdw;
            CREATE SERVER "{connection.Link}" FOREIGN DATA WRAPPER file_fdw;
            """);

        var failure = await Assert.ThrowsAsync<SqlBatchException>(() => Connections.CreateAsync(connection, Password));

        Assert.Equal(1, failure.Failure.CommandIndex);
        Assert.Contains("already exists", failure.Failure.Reason);
        Assert.DoesNotContain(_reader.Password, failure.ToString());
        Assert.Null(await Connections.GetAsync(connection.Id));
    }

    [Fact]
    public async Task ConnectionsAreListedInOrderOfTheirIdsNotAsTheDatabaseSortsThem()
    {
        var prefix = SqlEngineFixture.Unique("c");
        foreach (var id in new[] { $"{prefix}a", $"{prefix}_a", $"{prefix}_1", $"{prefix}1" })
        {
            await Connections.CreateAsync(ConnectionTo(id), Password);
        }

        var listed = (await Connections.ListAsync()).Select(each => each.Id).Where(id => id.StartsWith(prefix));

        // A digit comes before an underscore, and an underscore before a letter.
        Assert.Equal([$"{prefix}1", $"{prefix}_1", $"{prefix}_a", $"{prefix}a"], listed);
    }

    // Trying before making

    [Fact]
    public async Task WhereAConnectionWouldGoCanBeTriedWithoutMakingAnything()
    {
        var connection = ConnectionTo();

        var right = await Connections.TestAsync(connection, Password);
        var wrong = await Connections.TestAsync(connection, new SqlSecret("not-the-password"));

        Assert.True(right.Reached, right.Error);
        Assert.Matches(@"^\d+\.\d+", right.Version);
        Assert.Contains(_remote, right.Databases);
        Assert.False(wrong.Reached);
        Assert.Contains("password authentication failed", wrong.Error);
        Assert.DoesNotContain("not-the-password", wrong.Error);

        // Neither a record nor a link is left, not even the one it was tried with.
        Assert.Null(await Connections.GetAsync(connection.Id));
        Assert.Null(await Controller.QueryAsync(new GetLinkQuery(connection.Link)));
        Assert.Equal("0", await postgres.ScalarAsync(
            "SELECT count(*) FROM pg_foreign_server WHERE srvname LIKE 'abcdw_trial_%'"));
    }

    [Fact]
    public async Task AConnectionCanBeTriedBeforeItHasAnId()
    {
        var unnamed = ConnectionTo(id: "");

        var test = await Connections.TestAsync(unnamed, Password);

        Assert.True(test.Reached, test.Error);
    }

    // Changing

    [Fact]
    public async Task AConnectionIsRepointedInItsRecordAndItsLinkAndKeepsItsPasswordUnlessGivenANewOne()
    {
        var other = await postgres.CreateDatabaseWithItemsAsync(_reader.Name);
        var connection = await CreateAsync();
        var repointed = ConnectionTo(connection.Id, other);

        var plan = await Connections.PlanChangeAsync(repointed);
        var preview = await Controller.QueryAsync(new PreviewBatchQuery(plan.Commands));
        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        Assert.Equal(
            [
                "Update server, port, database_name, login, encryption, password_secret in the rows filtered on id " +
                "of table data_source_registry.connection",
                $"Change link connection_{connection.Id} to go to a PostgreSQL server at {connection.Server}:5432, " +
                $"database {other}, as {connection.Login}, encrypted when the server offers it, keeping its password",
            ],
            preview.Steps.Select(step => step.Description));
        Assert.Equal(_remote, (await Connections.GetAsync(connection.Id))!.Database);

        await Connections.ChangeAsync(repointed);

        Assert.Equal(Describe(repointed), Describe((await Connections.GetAsync(connection.Id))!));
        Assert.Equal(repointed.ToLink(), await Controller.QueryAsync(new GetLinkQuery(connection.Link)));
        var kept = await Connections.GetStateAsync(connection.Id);
        Assert.True(kept.Reached, kept.Error);
        Assert.Empty(kept.Problems);

        await Connections.ChangeAsync(repointed, new SqlSecret("not-the-password"));
        var wrong = await Connections.GetStateAsync(connection.Id);
        Assert.False(wrong.Reached);
        Assert.Contains("password authentication failed", wrong.Error);
        Assert.Empty(wrong.Problems);

        await Connections.ChangeAsync(repointed, Password);
        Assert.True((await Connections.GetStateAsync(connection.Id)).Reached);
    }

    // What no longer agrees

    [Fact]
    public async Task AConnectionWhoseLinkWasChangedOrDroppedBehindItsBackSaysSo()
    {
        var connection = await CreateAsync();
        await postgres.ExecuteAsync($"ALTER SERVER \"{connection.Link}\" OPTIONS (SET dbname '{postgres.DatabaseName}')");

        var changed = await Connections.GetStateAsync(connection.Id);

        Assert.True(changed.Reached, changed.Error);
        Assert.Equal(
            [
                $"Its link goes to {connection.Server}:5432, database {postgres.DatabaseName}, as {connection.Login}, " +
                "encrypted when the server offers it. " +
                $"The connection was recorded as going to {connection.Server}:5432, database {_remote}, as " +
                $"{connection.Login}, encrypted when the server offers it.",
            ],
            changed.Problems);

        await Controller.ExecuteAsync(new DropLinkCommand(connection.Link));
        var dropped = await Connections.GetStateAsync(connection.Id);

        Assert.False(dropped.Reached);
        Assert.Equal("The connection could not be tried, because its link is missing.", dropped.Error);
        Assert.Equal([$"Its link, connection_{connection.Id}, is missing from the database."], dropped.Problems);
        Assert.Empty(dropped.Databases);

        // A connection without its link can still be dropped.
        await Connections.DropAsync(connection.Id);
        Assert.Null(await Connections.GetAsync(connection.Id));
    }

    // Dropping

    [Fact]
    public async Task ADroppedConnectionIsGoneWithItsLink()
    {
        var connection = await CreateAsync();

        var preview = await Controller.QueryAsync(
            new PreviewBatchQuery((await Connections.PlanDropAsync(connection.Id)).Commands));
        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        Assert.Equal(
            [
                $"Drop link connection_{connection.Id} if it exists",
                "Delete the rows filtered on id of table data_source_registry.connection",
            ],
            preview.Steps.Select(step => step.Description));
        Assert.NotNull(await Connections.GetAsync(connection.Id));

        await Connections.DropAsync(connection.Id);

        Assert.Null(await Connections.GetAsync(connection.Id));
        Assert.Null(await Controller.QueryAsync(new GetLinkQuery(connection.Link)));
        Assert.Equal("0", await CountAsync("pg_foreign_server", connection.Link));
        Assert.Equal("0", await CountAsync("data_source_registry.connection", connection.Id));
    }

    [Fact]
    public async Task AConnectionThatSomethingStillReadsThroughIsNotDropped()
    {
        var connection = await CreateAsync();
        var schema = SqlEngineFixture.Unique("through");
        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));
        await postgres.ExecuteAsync(
            $"""
            CREATE FOREIGN TABLE "{schema}".items (id integer, label text)
            SERVER "{connection.Link}" OPTIONS (schema_name 'public', table_name 'items')
            """);

        var failure = await Assert.ThrowsAsync<SqlBatchException>(() => Connections.DropAsync(connection.Id));

        Assert.Equal(
            $"Link connection_{connection.Id} cannot be dropped because something still reads through it.",
            failure.Failure.Reason);
        Assert.NotNull(await Connections.GetAsync(connection.Id));
        Assert.True((await Connections.GetStateAsync(connection.Id)).Reached);
        Assert.Equal(2, (await Controller.QueryAsync(new GetRowsQuery(new SqlObjectName(schema, "items"), 10))).TotalRowCount);
    }
}
