using AbcDw.Engine.ContractTests;
using Xunit;

namespace AbcDw.Engine.Postgres.Tests;

/// <summary>
/// Links to another PostgreSQL server: enabling them, making, trying, changing, and dropping
/// one, and where its password does and does not end up.
/// </summary>
/// <remarks>
/// The "other server" is the container's own server, reached at its address in the
/// container's network. A connection that arrives there is asked for a password, as it would
/// be on another machine.
/// </remarks>
public sealed class PostgresLinkTests(PostgresFixture postgres) : IAsyncLifetime
{
    private (string Name, string Password) _reader;
    private string _remote = "";

    private ISqlDbController Controller => postgres.Controller;

    /// <summary>A login and a database on the "other server" that every test may link to.</summary>
    public async ValueTask InitializeAsync()
    {
        _reader = await postgres.CreateLoginAsync();
        _remote = await postgres.CreateDatabaseWithItemsAsync(_reader.Name);
        await Controller.ExecuteAsync(new EnableLinkKindCommand(SqlLinkKind.Postgres));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private SqlLink LinkTo(string? database = null, int? port = null, string? user = null) => new()
    {
        Name = SqlEngineFixture.Unique("link"),
        Kind = SqlLinkKind.Postgres,
        Server = postgres.ServerAddress,
        Port = port ?? PostgresFixture.ServerPort,
        Database = database ?? _remote,
        User = user ?? _reader.Name,
    };

    private SqlSecret Password => new(_reader.Password);

    private async Task<SqlLink> CreateLinkAsync()
    {
        var link = LinkTo();
        await Controller.ExecuteAsync(new CreateLinkCommand(link, Password));
        return link;
    }

    private static async Task<SqlLinkKindState> KindAsync(ISqlDbController controller) =>
        Assert.Single(await controller.QueryAsync(new GetLinkKindsQuery()), kind => kind.Kind == SqlLinkKind.Postgres);

    // Whether links can be made

    [Fact]
    public async Task ADatabaseWithoutTheExtensionIsGivenItByALoginThatMayInstallIt()
    {
        var empty = await postgres.CreateEmptyDatabaseAsync();
        await using var disposal = empty as IAsyncDisposable;

        var before = await KindAsync(empty);
        Assert.Equal(SqlLinkKind.Postgres, before.Kind);
        Assert.Equal(SqlLinkAvailability.CanBeEnabled, before.Availability);
        Assert.Equal("The extension postgres_fdw is not installed in this database.", before.Reason);
        Assert.Equal(SqlLinkAvailability.CanBeEnabled, before.Definitions);
        Assert.Equal("The extension dblink is not installed in this database.", before.DefinitionsReason);

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => empty.ExecuteAsync(new CreateLinkCommand(LinkTo(), Password)));
        Assert.Equal(
            "A link to a PostgreSQL server cannot be made here. The extension postgres_fdw is not installed in " +
            "this database.",
            refusal.Message);

        var preview = await empty.QueryAsync(new PreviewBatchQuery([new EnableLinkKindCommand(SqlLinkKind.Postgres)]));
        Assert.True(preview.WouldSucceed);
        Assert.Equal("Install what a link to a PostgreSQL server needs", Assert.Single(preview.Steps).Description);
        // What rows are read with, and what the other database is asked with, are installed together.
        Assert.Equal(
            ["CREATE EXTENSION IF NOT EXISTS postgres_fdw", "CREATE EXTENSION IF NOT EXISTS dblink"],
            preview.Steps[0].Statements);
        Assert.Equal(SqlLinkAvailability.CanBeEnabled, (await KindAsync(empty)).Availability);

        await empty.ExecuteAsync(new EnableLinkKindCommand(SqlLinkKind.Postgres));

        var after = await KindAsync(empty);
        Assert.Equal(SqlLinkAvailability.Available, after.Availability);
        Assert.Null(after.Reason);
        Assert.Equal(SqlLinkAvailability.Available, after.Definitions);
        Assert.Null(after.DefinitionsReason);

        // Enabling what is enabled changes nothing.
        var again = await empty.QueryAsync(new PreviewBatchQuery([new EnableLinkKindCommand(SqlLinkKind.Postgres)]));
        Assert.True(again.WouldSucceed);
        Assert.Empty(Assert.Single(again.Steps).Statements);
        await empty.ExecuteAsync(new EnableLinkKindCommand(SqlLinkKind.Postgres));
    }

    [Fact]
    public async Task ALoginThatMayNotInstallOrUseTheExtensionIsToldWhatAnAdministratorCanDo()
    {
        var empty = await postgres.CreateEmptyDatabaseAsync();
        await using var disposal = empty as IAsyncDisposable;
        var database = empty.Connection.Database!;
        var login = await postgres.CreateLoginAsync();
        await using var asLogin = postgres.ControllerFor(login, database);

        var missing = await KindAsync(asLogin);
        Assert.Equal(SqlLinkAvailability.NotAvailable, missing.Availability);
        Assert.Equal(
            $"The extension postgres_fdw is not installed in this database, and the login {login.Name} may not " +
            "install it. An administrator of the database can, with: CREATE EXTENSION postgres_fdw; " +
            $"GRANT USAGE ON FOREIGN DATA WRAPPER postgres_fdw TO {login.Name}",
            missing.Reason);

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => asLogin.ExecuteAsync(new EnableLinkKindCommand(SqlLinkKind.Postgres)));
        Assert.Equal($"Links to a PostgreSQL server cannot be enabled here. {missing.Reason}", refusal.Message);

        await postgres.ExecuteAsync("CREATE EXTENSION postgres_fdw", database);
        var installed = await KindAsync(asLogin);
        Assert.Equal(SqlLinkAvailability.NotAvailable, installed.Availability);
        Assert.Equal(
            $"The extension postgres_fdw is installed in this database, and the login {login.Name} may not use " +
            $"it. An administrator of the database can allow it with: GRANT USAGE ON FOREIGN DATA WRAPPER " +
            $"postgres_fdw TO {login.Name}",
            installed.Reason);
        var unused = await Assert.ThrowsAsync<InvalidOperationException>(
            () => asLogin.ExecuteAsync(new CreateLinkCommand(LinkTo(), Password)));
        Assert.Equal($"A link to a PostgreSQL server cannot be made here. {installed.Reason}", unused.Message);

        await postgres.ExecuteAsync($"GRANT USAGE ON FOREIGN DATA WRAPPER postgres_fdw TO \"{login.Name}\"", database);
        Assert.Equal(SqlLinkAvailability.Available, (await KindAsync(asLogin)).Availability);

        // A login that is not a superuser makes a link, reaches through it, and drops it.
        var link = LinkTo();
        await asLogin.ExecuteAsync(new CreateLinkCommand(link, Password));
        var test = await asLogin.QueryAsync(new TestLinkQuery(link.Name));
        Assert.True(test.Reached, test.Error);
        Assert.Contains(_remote, test.Databases);
        await asLogin.ExecuteAsync(new DropLinkCommand(link.Name));
        Assert.Null(await asLogin.QueryAsync(new GetLinkQuery(link.Name)));
    }

    // Whether the constraints and indexes at the other end can be read

    private static readonly SqlObjectName Items = new("public", "items");

    private const string ItemsKey = "items_pkey | PrimaryKey | id | - | PRIMARY KEY (id) | validated";

    [Fact]
    public async Task ADatabaseThatLacksOnlyDblinkStillMakesLinksAndSaysWhatReadingConstraintsNeeds()
    {
        // A database as it was before dblink was asked for: it has what links are made with.
        var empty = await postgres.CreateEmptyDatabaseAsync();
        await using var disposal = empty as IAsyncDisposable;
        await postgres.ExecuteAsync("CREATE EXTENSION postgres_fdw", empty.Connection.Database!);

        var before = await KindAsync(empty);
        Assert.Equal(SqlLinkAvailability.Available, before.Availability);
        Assert.Null(before.Reason);
        Assert.Equal(SqlLinkAvailability.CanBeEnabled, before.Definitions);
        Assert.Equal("The extension dblink is not installed in this database.", before.DefinitionsReason);

        // A link is made, reaches, and reads columns as it always did.
        var link = LinkTo();
        await empty.ExecuteAsync(new CreateLinkCommand(link, Password));
        Assert.True((await empty.QueryAsync(new TestLinkQuery(link.Name))).Reached);
        Assert.Equal(
            ["id", "label"],
            (await empty.QueryAsync(new GetLinkRelationColumnsQuery(link.Name, Items)))!.Select(column => column.Name));

        var constraints = await Assert.ThrowsAsync<InvalidOperationException>(
            () => empty.QueryAsync(new GetLinkRelationConstraintsQuery(link.Name, Items)));
        var indexes = await Assert.ThrowsAsync<InvalidOperationException>(
            () => empty.QueryAsync(new GetLinkRelationIndexesQuery(link.Name, Items)));
        Assert.Equal(
            "The constraints and indexes of what is on a PostgreSQL server cannot be read here. The extension " +
            "dblink is not installed in this database.",
            constraints.Message);
        Assert.Equal(constraints.Message, indexes.Message);

        // Enabling installs the one thing that is missing.
        var preview = await empty.QueryAsync(new PreviewBatchQuery([new EnableLinkKindCommand(SqlLinkKind.Postgres)]));
        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        Assert.Equal(["CREATE EXTENSION IF NOT EXISTS dblink"], Assert.Single(preview.Steps).Statements);
        Assert.Equal(SqlLinkAvailability.CanBeEnabled, (await KindAsync(empty)).Definitions);

        await empty.ExecuteAsync(new EnableLinkKindCommand(SqlLinkKind.Postgres));

        var after = await KindAsync(empty);
        Assert.Equal(SqlLinkAvailability.Available, after.Definitions);
        Assert.Null(after.DefinitionsReason);
        Assert.Equal(
            [ItemsKey],
            (await empty.QueryAsync(new GetLinkRelationConstraintsQuery(link.Name, Items)))!.Select(RelationText.Of));
        Assert.Equal(
            ["items_pkey | btree | unique | id | - | - | items_pkey"],
            (await empty.QueryAsync(new GetLinkRelationIndexesQuery(link.Name, Items)))!.Select(RelationText.Of));
    }

    [Fact]
    public async Task ALoginThatMayNotInstallOrUseDblinkIsToldWhatAnAdministratorCanDoAndStillMakesLinks()
    {
        var empty = await postgres.CreateEmptyDatabaseAsync();
        await using var disposal = empty as IAsyncDisposable;
        var database = empty.Connection.Database!;
        var login = await postgres.CreateLoginAsync();
        await using var asLogin = postgres.ControllerFor(login, database);
        await postgres.ExecuteAsync(
            $"""
            CREATE EXTENSION postgres_fdw;
            GRANT USAGE ON FOREIGN DATA WRAPPER postgres_fdw TO "{login.Name}";
            """,
            database);

        var missing = await KindAsync(asLogin);
        Assert.Equal(SqlLinkAvailability.Available, missing.Availability);
        Assert.Equal(SqlLinkAvailability.NotAvailable, missing.Definitions);
        Assert.Equal(
            $"The extension dblink is not installed in this database, and the login {login.Name} may not install " +
            "it. An administrator of the database can, with: CREATE EXTENSION dblink",
            missing.DefinitionsReason);

        // Enabling is no failure, since links can be made. What is missing stays missing.
        await asLogin.ExecuteAsync(new EnableLinkKindCommand(SqlLinkKind.Postgres));
        Assert.Equal(missing, await KindAsync(asLogin));

        await postgres.ExecuteAsync(
            "CREATE EXTENSION dblink; REVOKE EXECUTE ON FUNCTION dblink(text, text) FROM PUBLIC", database);
        var installed = await KindAsync(asLogin);
        Assert.Equal(SqlLinkAvailability.NotAvailable, installed.Definitions);
        Assert.Equal(
            $"The extension dblink is installed in this database, and the login {login.Name} may not use it. An " +
            $"administrator of the database can allow it with: GRANT USAGE ON SCHEMA public TO {login.Name}; " +
            $"GRANT EXECUTE ON FUNCTION public.dblink(text, text) TO {login.Name}",
            installed.DefinitionsReason);

        var link = LinkTo();
        await asLogin.ExecuteAsync(new CreateLinkCommand(link, Password));
        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => asLogin.QueryAsync(new GetLinkRelationConstraintsQuery(link.Name, Items)));
        Assert.Equal(
            "The constraints and indexes of what is on a PostgreSQL server cannot be read here. " +
            installed.DefinitionsReason,
            refusal.Message);

        await postgres.ExecuteAsync($"GRANT EXECUTE ON FUNCTION dblink(text, text) TO \"{login.Name}\"", database);
        Assert.Equal(SqlLinkAvailability.Available, (await KindAsync(asLogin)).Definitions);

        // A login that is not a superuser asks the other database through a link it made. It
        // signs in there with the password the link keeps, which it is never shown.
        Assert.Equal(
            [ItemsKey],
            (await asLogin.QueryAsync(new GetLinkRelationConstraintsQuery(link.Name, Items)))!.Select(RelationText.Of));
        Assert.DoesNotContain(_reader.Password, await postgres.ReadServerLogAsync());
    }

    // Making and reading

    [Fact]
    public async Task ALinkIsReadBackAsItWasMade()
    {
        var link = await CreateLinkAsync();

        Assert.Equal(link, await Controller.QueryAsync(new GetLinkQuery(link.Name)));
    }

    [Fact]
    public async Task MakingALinkOfANameThatIsTakenIsRefused()
    {
        var link = await CreateLinkAsync();

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new CreateLinkCommand(link with { Database = "other" }, Password)));

        Assert.Equal($"Link {link.Name} already exists.", refusal.Message);
        Assert.Equal(link, await Controller.QueryAsync(new GetLinkQuery(link.Name)));
    }

    // Reaching through

    [Fact]
    public async Task ALinkReachesTheOtherServerAndSeesItsDatabases()
    {
        var link = await CreateLinkAsync();

        var test = await Controller.QueryAsync(new TestLinkQuery(link.Name));

        Assert.True(test.Reached, test.Error);
        Assert.Null(test.Error);
        Assert.Matches(@"^\d+\.\d+", test.Version);
        Assert.Contains(_remote, test.Databases);
        Assert.Contains(postgres.DatabaseName, test.Databases);
        Assert.DoesNotContain("template0", test.Databases);
        Assert.DoesNotContain("template1", test.Databases);
        Assert.Equal(test.Databases.Order(StringComparer.Ordinal), test.Databases);
    }

    [Fact]
    public async Task ALinkThatDoesNotReachIsMadeAllTheSameAndSaysWhy()
    {
        var secret = $"wrong-{Guid.NewGuid():N}";
        var wrongPassword = LinkTo();
        var noSuchDatabase = LinkTo(database: "no_such_database");
        var nothingListening = LinkTo(port: 1);
        await Controller.ExecuteAsync(new CreateLinkCommand(wrongPassword, new SqlSecret(secret)));
        await Controller.ExecuteAsync(new CreateLinkCommand(noSuchDatabase, Password));
        await Controller.ExecuteAsync(new CreateLinkCommand(nothingListening, Password));

        var refused = await Controller.QueryAsync(new TestLinkQuery(wrongPassword.Name));
        var missing = await Controller.QueryAsync(new TestLinkQuery(noSuchDatabase.Name));
        var silent = await Controller.QueryAsync(new TestLinkQuery(nothingListening.Name));

        Assert.All([refused, missing, silent], test =>
        {
            Assert.False(test.Reached);
            Assert.Null(test.Version);
            Assert.Empty(test.Databases);
            Assert.DoesNotContain(secret, test.Error);
            Assert.DoesNotContain(_reader.Password, test.Error);
            Assert.DoesNotContain("\n", test.Error);
        });
        Assert.Equal(
            $"connection to server at \"{postgres.ServerAddress}\", port 5432 failed: FATAL: password " +
            $"authentication failed for user \"{_reader.Name}\"",
            refused.Error);
        Assert.Equal(
            $"connection to server at \"{postgres.ServerAddress}\", port 5432 failed: FATAL: database " +
            "\"no_such_database\" does not exist",
            missing.Error);
        Assert.StartsWith(
            $"connection to server at \"{postgres.ServerAddress}\", port 1 failed: Connection refused", silent.Error);
    }

    [Fact]
    public async Task TryingALinkThatDoesNotExistIsRefused()
    {
        var name = SqlEngineFixture.Unique("link");

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.QueryAsync(new TestLinkQuery(name)));

        Assert.Equal($"Link {name} does not exist.", refusal.Message);
    }

    [Fact]
    public async Task ALinkCanBeTriedInsideABatchBeforeItIsKeptAndTheBatchGoesOn()
    {
        var link = LinkTo();

        await using (var batch = await Controller.BeginBatchAsync())
        {
            await batch.ExecuteAsync(new CreateLinkCommand(link, new SqlSecret("not-the-password")));
            var first = await batch.QueryAsync(new TestLinkQuery(link.Name));
            Assert.False(first.Reached);
            Assert.Contains("password authentication failed", first.Error);

            // A try that did not reach leaves the batch fit to go on.
            await batch.ExecuteAsync(new AlterLinkCommand(link, Password));
            var second = await batch.QueryAsync(new TestLinkQuery(link.Name));
            Assert.True(second.Reached, second.Error);
            Assert.Equal(link, await batch.QueryAsync(new GetLinkQuery(link.Name)));
        }

        // The batch was not committed, so nothing of it is left.
        Assert.Null(await Controller.QueryAsync(new GetLinkQuery(link.Name)));
    }

    // Changing

    [Fact]
    public async Task ALinkIsRepointedAndKeepsItsPasswordUnlessGivenANewOne()
    {
        var other = await postgres.CreateDatabaseWithItemsAsync(_reader.Name);
        var link = await CreateLinkAsync();

        var repointed = link with { Database = other };
        await Controller.ExecuteAsync(new AlterLinkCommand(repointed));

        Assert.Equal(repointed, await Controller.QueryAsync(new GetLinkQuery(link.Name)));
        var kept = await Controller.QueryAsync(new TestLinkQuery(link.Name));
        Assert.True(kept.Reached, kept.Error);

        await Controller.ExecuteAsync(new AlterLinkCommand(repointed, new SqlSecret("not-the-password")));
        var wrong = await Controller.QueryAsync(new TestLinkQuery(link.Name));
        Assert.False(wrong.Reached);
        Assert.Contains("password authentication failed", wrong.Error);

        await Controller.ExecuteAsync(new AlterLinkCommand(repointed, Password));
        var right = await Controller.QueryAsync(new TestLinkQuery(link.Name));
        Assert.True(right.Reached, right.Error);
    }

    [Fact]
    public async Task ChangingALinkThatDoesNotExistIsRefused()
    {
        var link = LinkTo();

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new AlterLinkCommand(link, Password)));

        Assert.Equal($"Link {link.Name} does not exist.", refusal.Message);
    }

    // Dropping

    [Fact]
    public async Task ALinkThatSomethingReadsThroughIsNotDroppedAndStillReaches()
    {
        var link = await CreateLinkAsync();
        var schema = SqlEngineFixture.Unique("through");
        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));
        await postgres.ExecuteAsync(
            $"""
            CREATE FOREIGN TABLE "{schema}".items (id integer, label text)
            SERVER "{link.Name}" OPTIONS (schema_name 'public', table_name 'items')
            """);

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new DropLinkCommand(link.Name)));

        Assert.Equal($"Link {link.Name} cannot be dropped because something still reads through it.", refusal.Message);
        Assert.Equal(link, await Controller.QueryAsync(new GetLinkQuery(link.Name)));

        // Its login was not dropped on the way, so what reads through it still does.
        var rows = await Controller.QueryAsync(new GetRowsQuery(new SqlObjectName(schema, "items"), 10));
        Assert.Equal(2, rows.TotalRowCount);

        // Inside a batch the refusal undoes the batch, and the link is as it was.
        await Assert.ThrowsAsync<SqlBatchException>(() => Controller.ExecuteAsync(new BatchCommand(
        [
            new CreateSchemaCommand(SqlEngineFixture.Unique("never")),
            new DropLinkCommand(link.Name),
        ])));
        Assert.Equal(2, (await Controller.QueryAsync(new GetRowsQuery(new SqlObjectName(schema, "items"), 10))).TotalRowCount);

        await postgres.ExecuteAsync($"DROP FOREIGN TABLE \"{schema}\".items");
        await Controller.ExecuteAsync(new DropLinkCommand(link.Name));

        Assert.Null(await Controller.QueryAsync(new GetLinkQuery(link.Name)));
        await Controller.ExecuteAsync(new DropLinkCommand(link.Name));
    }

    [Fact]
    public async Task DroppingALinkDropsTheLoginsOthersWereGivenOnIt()
    {
        var link = await CreateLinkAsync();
        var other = await postgres.CreateLoginAsync();
        await postgres.ExecuteAsync(
            $"""
            CREATE USER MAPPING FOR PUBLIC SERVER "{link.Name}" OPTIONS (user 'anyone');
            CREATE USER MAPPING FOR "{other.Name}" SERVER "{link.Name}" OPTIONS (user 'someone');
            """);

        await Controller.ExecuteAsync(new DropLinkCommand(link.Name));

        Assert.Null(await Controller.QueryAsync(new GetLinkQuery(link.Name)));
        Assert.Equal("0", await postgres.ScalarAsync(
            $"SELECT count(*) FROM pg_foreign_server WHERE srvname = '{link.Name}'"));
    }

    [Fact]
    public async Task AServerOfAnotherExtensionIsNotALinkAndIsNotDropped()
    {
        var name = SqlEngineFixture.Unique("files");
        await postgres.ExecuteAsync(
            $"""
            CREATE EXTENSION IF NOT EXISTS file_fdw;
            CREATE SERVER "{name}" FOREIGN DATA WRAPPER file_fdw;
            """);

        Assert.Null(await Controller.QueryAsync(new GetLinkQuery(name)));
        await Controller.ExecuteAsync(new DropLinkCommand(name));

        Assert.Equal("1", await postgres.ScalarAsync($"SELECT count(*) FROM pg_foreign_server WHERE srvname = '{name}'"));
    }

    // As one unit

    [Fact]
    public async Task ALinkMadeInABatchThatFailsIsNotLeftBehindAndAPreviewMakesNone()
    {
        var link = LinkTo();

        await Assert.ThrowsAsync<SqlBatchException>(() => Controller.ExecuteAsync(new BatchCommand(
        [
            new CreateLinkCommand(link, Password),
            new CreateOrReplaceViewCommand(new SqlView
            {
                Name = new SqlObjectName("transform", SqlEngineFixture.Unique("v_broken")),
                Definition = "SELECT missing_column FROM missing_table",
            }),
        ])));
        Assert.Null(await Controller.QueryAsync(new GetLinkQuery(link.Name)));

        var preview = await Controller.QueryAsync(new PreviewBatchQuery([new CreateLinkCommand(link, Password)]));

        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        Assert.Equal(
            $"Create link {link.Name} to a PostgreSQL server at {link.Server}:5432, database {link.Database}, " +
            $"as {link.User}, encrypted when the server offers it",
            Assert.Single(preview.Steps).Description);
        Assert.Null(await Controller.QueryAsync(new GetLinkQuery(link.Name)));
    }

    // The password

    [Fact]
    public async Task ThePasswordIsInNoStatementNoDescriptionAndNoMessage()
    {
        var secret = $"secret-{Guid.NewGuid():N}";
        var link = LinkTo();
        var create = new CreateLinkCommand(link, new SqlSecret(secret));
        var change = new AlterLinkCommand(link, new SqlSecret(secret));

        // What a command says about itself, however it is asked.
        Assert.All(
            [create.ToString(), change.ToString(), SqlCommandDescriptions.Describe(create), SqlCommandDescriptions.Describe(change)],
            text => Assert.DoesNotContain(secret, text));

        // What the database is sent as the text of statements.
        var preview = await Controller.QueryAsync(new PreviewBatchQuery([create, change]));
        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        Assert.All(preview.Steps, step => Assert.NotEmpty(step.Statements));
        Assert.All(
            preview.Steps.SelectMany(step => step.Statements), statement => Assert.DoesNotContain(secret, statement));

        // What comes back when the statement that carries the password fails. The link's
        // login is dropped behind its back, so giving that login a new password cannot work.
        await Controller.ExecuteAsync(create);
        await postgres.ExecuteAsync($"DROP USER MAPPING FOR CURRENT_USER SERVER \"{link.Name}\"");
        var failure = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => Controller.ExecuteAsync(change));
        Assert.Contains("does not exist", failure.Message);
        Assert.DoesNotContain(secret, failure.ToString());
        var inBatch = await Assert.ThrowsAsync<SqlBatchException>(
            () => Controller.ExecuteAsync(new BatchCommand([change])));
        Assert.DoesNotContain(secret, inBatch.ToString());
        var failed = await Controller.QueryAsync(new PreviewBatchQuery([change]));
        Assert.False(failed.WouldSucceed);
        Assert.DoesNotContain(secret, failed.Failure!.Reason);
        Assert.All(
            failed.Steps.SelectMany(step => step.Statements), statement => Assert.DoesNotContain(secret, statement));

        // And what the server wrote to its log through all of that, failures included.
        Assert.DoesNotContain(secret, await postgres.ReadServerLogAsync());
    }

    [Fact]
    public async Task ThePasswordIsKeptOutOfTheLogOfAServerThatLogsEveryStatementOrTheLinkIsRefused()
    {
        var secret = $"secret-{Guid.NewGuid():N}";
        var statementMarker = SqlEngineFixture.Unique("logged");
        var valueMarker = SqlEngineFixture.Unique("sent_as_a_value");
        var login = await postgres.CreateLoginAsync();
        await postgres.ExecuteAsync($"GRANT USAGE ON FOREIGN DATA WRAPPER postgres_fdw TO \"{login.Name}\"");
        await using var asLogin = postgres.ControllerFor(login);

        await SetLoggingAsync("all");
        try
        {
            // The server does write statements to its log now, and the values sent with them.
            await Controller.ExecuteAsync(new CreateSchemaCommand(statementMarker));
            Assert.False(await Controller.QueryAsync(new SchemaExistsQuery(valueMarker)));

            // A login that may turn the logging of values off does so for the link's statements.
            var link = LinkTo();
            await Controller.ExecuteAsync(new CreateLinkCommand(link, new SqlSecret(secret)));
            await Controller.ExecuteAsync(new AlterLinkCommand(link, new SqlSecret(secret)));

            // A login that may not is refused before the password is sent, and told what would help.
            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
                () => asLogin.ExecuteAsync(new CreateLinkCommand(LinkTo(), new SqlSecret(secret))));
            Assert.Equal(
                "This database writes the values that are sent with statements to its log, so the password would " +
                "be written there. An administrator of the database can let this login keep it out, with: " +
                $"GRANT SET ON PARAMETER log_parameter_max_length TO {login.Name}",
                refusal.Message);

            await postgres.ExecuteAsync($"GRANT SET ON PARAMETER log_parameter_max_length TO \"{login.Name}\"");
            var allowed = LinkTo();
            await asLogin.ExecuteAsync(new CreateLinkCommand(allowed, new SqlSecret(secret)));
            Assert.NotNull(await asLogin.QueryAsync(new GetLinkQuery(allowed.Name)));
        }
        finally
        {
            await SetLoggingAsync("none");
        }

        var log = await postgres.ReadServerLogAsync();
        Assert.Contains(statementMarker, log);
        Assert.Contains(valueMarker, log);
        Assert.Contains("abcdw.link_password", log);
        Assert.DoesNotContain(secret, log);
    }

    /// <summary>Sets which statements the server logs, and waits until a new session sees the setting.</summary>
    private async Task SetLoggingAsync(string statements)
    {
        await postgres.ExecuteAsync($"ALTER SYSTEM SET log_statement = '{statements}'");
        await postgres.ExecuteAsync("SELECT pg_reload_conf()");
        for (var attempt = 0; attempt < 50; attempt++)
        {
            if (await postgres.ScalarAsync("SELECT current_setting('log_statement')") == statements)
            {
                return;
            }

            await Task.Delay(100);
        }

        throw new InvalidOperationException($"The server did not take the setting log_statement = {statements}.");
    }
}
