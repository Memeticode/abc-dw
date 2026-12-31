using AbcDw.Engine.ContractTests;
using Xunit;

namespace AbcDw.Engine.Postgres.Tests;

/// <summary>
/// Linked sources: a data source that reads one database on another PostgreSQL server
/// through a connection, and its datasets, each a view over a linked table.
/// </summary>
/// <remarks>
/// The "other server" is the container's own server, reached at its address in the
/// container's network, where a connection is asked for a password.
/// </remarks>
public sealed class PostgresLinkedSourceTests(PostgresFixture postgres) : IAsyncLifetime
{
    private (string Name, string Password) _reader;
    private string _remote = "";
    private DataConnection _connection = null!;

    private ISqlDbController Controller => postgres.Controller;

    private DataConnectionController Connections => new(Controller);

    private DataSourceController Sources => new(Controller);

    private DatabaseSourceController Databases => new(Controller);

    private static readonly SqlObjectName Items = new("public", "items");

    /// <summary>
    /// A login, a database on the "other server" with a table it may read, and a connection
    /// that goes to another database of that server, as a connection usually does.
    /// </summary>
    public async ValueTask InitializeAsync()
    {
        _reader = await postgres.CreateLoginAsync();
        _remote = await postgres.CreateDatabaseWithItemsAsync(_reader.Name);
        await Controller.ExecuteAsync(new EnableLinkKindCommand(SqlLinkKind.Postgres));
        _connection = new DataConnection
        {
            Id = SqlEngineFixture.Unique("pg"),
            Server = postgres.ServerAddress,
            Port = PostgresFixture.ServerPort,
            Database = postgres.DatabaseName,
            Login = _reader.Name,
        };
        await Connections.CreateAsync(_connection, new SqlSecret(_reader.Password));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private DataSource SourceOn(string? database = null) => new()
    {
        Id = SqlEngineFixture.Unique("src"),
        ConnectionId = _connection.Id,
        Database = database ?? _remote,
    };

    private async Task<DataSource> CreateSourceAsync(string? database = null)
    {
        var source = SourceOn(database);
        await Databases.CreateAsync(source);
        return source;
    }

    /// <summary>A linked source with the remote table <c>public.items</c> registered as the dataset <c>items</c>.</summary>
    private async Task<DataSource> RegisterItemsAsync()
    {
        var source = await CreateSourceAsync();
        await Databases.RegisterAsync(source.Id, "items", Items, [new("id"), new("label")]);
        return source;
    }

    private Task RemoteAsync(string sql) => postgres.ExecuteAsync(sql, _remote);

    // Sources

    [Fact]
    public async Task ALinkedSourceIsRecordedAndGetsALinkToItsDatabaseWithTheLoginOfItsConnection()
    {
        var source = SourceOn();

        await Databases.CreateAsync(source, new SqlContext { User = "ada" });

        var read = await Sources.GetAsync(source.Id);
        Assert.Equal(_connection.Id, read!.ConnectionId);
        Assert.Equal(_remote, read.Database);
        Assert.Equal(DataSourceType.LinkedDatabase, read.Type);
        Assert.Equal($"remote_{source.Id}", read.LinkedSchema);
        Assert.Contains(
            (await Sources.ListAsync()).Select(each => $"{each.Id}|{each.ConnectionId}|{each.Database}"),
            each => each == $"{source.Id}|{_connection.Id}|{_remote}");
        Assert.Equal("LinkedDatabase", await postgres.ScalarAsync(
            $"SELECT type FROM data_source_registry.data_source WHERE id = '{source.Id}'"));

        // The link is the connection's, to the source's own database.
        Assert.Equal(
            _connection.ToLink() with { Name = $"source_{source.Id}", Database = _remote },
            await Controller.QueryAsync(new GetLinkQuery($"source_{source.Id}")));

        // Nothing but the record and the link is made until there is a dataset.
        Assert.False(await Controller.QueryAsync(new SchemaExistsQuery(source.Schema)));
        Assert.False(await Controller.QueryAsync(new SchemaExistsQuery(source.LinkedSchema)));

        var state = await Databases.GetStateAsync(source.Id);
        Assert.True(state.Reached, state.Error);
        Assert.Empty(state.Problems);
    }

    [Fact]
    public async Task CreatingALinkedSourceCanBePreviewedShowsNoPasswordAndMakesNothing()
    {
        var source = SourceOn();

        var preview = await Controller.QueryAsync(
            new PreviewBatchQuery((await Databases.PlanCreateAsync(source)).Commands));

        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        Assert.Equal(
            [
                "Insert 1 row into table data_source_registry.data_source",
                "Insert 1 row into table data_source_registry.data_source_database",
                $"Make link source_{source.Id} go to database {_remote} on the server of link " +
                $"connection_{_connection.Id}, with the same login and password",
            ],
            preview.Steps.Select(step => step.Description));
        Assert.All(
            preview.Steps.SelectMany(step => step.Statements),
            statement => Assert.DoesNotContain(_reader.Password, statement));
        Assert.Null(await Sources.GetAsync(source.Id));
        Assert.Null(await Controller.QueryAsync(new GetLinkQuery(source.Link)));
    }

    [Fact]
    public async Task ALinkedSourceIsNotMadeWithoutItsConnectionOrOverWhatIsThere()
    {
        var unknown = SqlEngineFixture.Unique("pg");
        var noConnection = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Databases.CreateAsync(new DataSource { Id = SqlEngineFixture.Unique("src"), ConnectionId = unknown, Database = _remote }));
        Assert.Equal($"Connection '{unknown}' does not exist.", noConnection.Message);

        // A link of the name the source's link would have is someone else's.
        var taken = SourceOn();
        await Controller.ExecuteAsync(new CopyLinkCommand(_connection.Link, taken.Link, _remote));
        var linkTaken = await Assert.ThrowsAsync<InvalidOperationException>(() => Databases.CreateAsync(taken));
        Assert.Equal(
            $"Data source '{taken.Id}' cannot be created because the database already has a link named source_{taken.Id}.",
            linkTaken.Message);

        // So is a schema of the name its second schema would have.
        var schemaTaken = SourceOn();
        await Controller.ExecuteAsync(new CreateSchemaCommand(schemaTaken.LinkedSchema));
        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Databases.CreateAsync(schemaTaken));
        Assert.Equal(
            $"Data source '{schemaTaken.Id}' cannot be created because schema remote_{schemaTaken.Id}, which would " +
            "be its own, already exists.",
            refusal.Message);

        Assert.Null(await Sources.GetAsync(taken.Id));
        Assert.Null(await Sources.GetAsync(schemaTaken.Id));
        Assert.Null(await Controller.QueryAsync(new GetLinkQuery(schemaTaken.Link)));
    }

    private DataConnection ConnectionTo(string id, string server, string? login = null) => new()
    {
        Id = id,
        Server = server,
        Port = PostgresFixture.ServerPort,
        Database = postgres.DatabaseName,
        Login = login ?? _reader.Name,
    };

    [Fact]
    public async Task ADatabaseIsASourceOnceWhicheverConnectionReachesItUntilThatSourceIsDropped()
    {
        var source = await CreateSourceAsync();
        var message =
            $"Database {_remote} on {postgres.ServerAddress}:5432 is already registered as data source '{source.Id}'.";

        var again = SourceOn();
        var same = await Assert.ThrowsAsync<InvalidOperationException>(() => Databases.CreateAsync(again));
        Assert.Equal(message, same.Message);

        // Another login on the same server reaches the same database.
        var other = await postgres.CreateLoginAsync();
        var connection = ConnectionTo(SqlEngineFixture.Unique("pg"), postgres.ServerAddress, other.Name);
        await Connections.CreateAsync(connection, new SqlSecret(other.Password));
        var through = new DataSource { Id = SqlEngineFixture.Unique("src"), ConnectionId = connection.Id, Database = _remote };
        var elsewhere = await Assert.ThrowsAsync<InvalidOperationException>(() => Databases.PlanCreateAsync(through));
        Assert.Equal(message, elsewhere.Message);
        Assert.Null(await Sources.GetAsync(again.Id));

        // The other databases of the server are sources of their own, and a dropped source lets go of its database.
        await CreateSourceAsync(SqlEngineFixture.Unique("other"));
        await Databases.DropAsync(source.Id);
        await Databases.CreateAsync(through);
        Assert.Equal(_remote, (await Sources.GetAsync(through.Id))!.Database);
    }

    [Fact]
    public async Task AConnectionDoesNotGoWhereTwoSourcesWouldReadOneDatabase()
    {
        var here = await CreateSourceAsync();
        var id = SqlEngineFixture.Unique("pg");
        var password = new SqlSecret(_reader.Password);
        await Connections.CreateAsync(ConnectionTo(id, "elsewhere.invalid"), password);
        var there = new DataSource { Id = SqlEngineFixture.Unique("src"), ConnectionId = id, Database = _remote };
        await Databases.CreateAsync(there);

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Connections.ChangeAsync(ConnectionTo(id, postgres.ServerAddress)));

        var ids = new[] { here.Id, there.Id }.Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(
            $"Connection '{id}' cannot go to {postgres.ServerAddress}:5432, because data sources '{ids[0]}' and " +
            $"'{ids[1]}' would then both read database {_remote} there.",
            refusal.Message);
        Assert.Equal("elsewhere.invalid", (await Connections.GetAsync(id))!.Server);

        // Going to a third server is no clash, and with the first source gone neither is this one.
        await Connections.ChangeAsync(ConnectionTo(id, "another.invalid"));
        await Databases.DropAsync(here.Id);
        await Connections.ChangeAsync(ConnectionTo(id, postgres.ServerAddress));
        Assert.True((await Databases.GetStateAsync(there.Id)).Reached);
    }

    [Fact]
    public async Task SourcesThatReadOneDatabaseSinceBeforeThatWasRefusedKeepWorkingAndTheirConnectionCanBeChanged()
    {
        var source = await CreateSourceAsync();
        var twin = await CreateSourceAsync(SqlEngineFixture.Unique("other"));
        await postgres.ExecuteAsync(
            $"UPDATE data_source_registry.data_source_database SET database_name = '{_remote}' WHERE source_id = '{twin.Id}'");

        await Connections.ChangeAsync(_connection, new SqlSecret(_reader.Password));

        Assert.True((await Databases.GetStateAsync(source.Id)).Reached);
        Assert.True((await Databases.GetStateAsync(twin.Id)).Reached);
    }

    [Fact]
    public async Task ATableOfALinkedSourceIsADatasetOnceAndOneOfTheSameNameElsewhereIsAnother()
    {
        var source = await RegisterItemsAsync();

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Databases.RegisterAsync(source.Id, "labels", Items, [new("label")]));

        Assert.Equal(
            $"public.items in database {_remote} is already registered as dataset 'items' of data source '{source.Id}'.",
            refusal.Message);
        var other = await CreateSourceAsync(await postgres.CreateDatabaseWithItemsAsync(_reader.Name));
        await Databases.RegisterAsync(other.Id, "items", Items, [new("id")]);
        Assert.NotNull(await Sources.GetDatasetAsync(other.Id, "items"));
    }

    [Fact]
    public async Task ASourceWhoseDatabaseDoesNotAnswerIsMadeAllTheSameAndSaysWhy()
    {
        var nowhere = SqlEngineFixture.Unique("nowhere");

        var source = await CreateSourceAsync(nowhere);

        var state = await Databases.GetStateAsync(source.Id);
        Assert.False(state.Reached);
        Assert.Contains($"database \"{nowhere}\" does not exist", state.Error);
        Assert.Empty(state.Problems);

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Databases.GetRegistrableRelationsAsync(source));
        Assert.StartsWith($"Database {nowhere} on {postgres.ServerAddress} could not be read.", refusal.Message);
    }

    [Fact]
    public async Task ASourceThatReadsThisDatabaseHasNothingToReachAndIsListedBesideLinkedOnes()
    {
        var linked = await CreateSourceAsync();
        var local = new DataSource { Id = SqlEngineFixture.Unique("src") };
        await Databases.CreateAsync(local);

        var state = await Databases.GetStateAsync(local.Id);
        Assert.True(state.Reached);
        Assert.Empty(state.Problems);

        var listed = (await Sources.ListAsync()).ToDictionary(source => source.Id);
        Assert.Null(listed[local.Id].ConnectionId);
        Assert.Null(listed[local.Id].Database);
        Assert.Equal(DataSourceType.ExistingRelations, listed[local.Id].Type);
        Assert.Equal(_connection.Id, listed[linked.Id].ConnectionId);
        Assert.Null(await Controller.QueryAsync(new GetLinkQuery(local.Link)));
    }

    [Fact]
    public async Task ASourceStateSaysWhenItsLinkIsMissingOrGoesElsewhere()
    {
        var source = await CreateSourceAsync();

        // Someone repoints the link behind AbcDw's back.
        await postgres.ExecuteAsync($"ALTER SERVER \"{source.Link}\" OPTIONS (SET dbname '{postgres.DatabaseName}')");
        var repointed = await Databases.GetStateAsync(source.Id);
        Assert.True(repointed.Reached, repointed.Error);
        var target = $"{postgres.ServerAddress}:5432, database";
        Assert.Equal(
            [
                $"Its link goes to {target} {postgres.DatabaseName}, as {_reader.Name}, encrypted when the server " +
                $"offers it. Its connection, '{_connection.Id}', says {target} {_remote}, as {_reader.Name}, " +
                "encrypted when the server offers it.",
            ],
            repointed.Problems);

        await postgres.ExecuteAsync($"DROP SERVER \"{source.Link}\" CASCADE");
        var missing = await Databases.GetStateAsync(source.Id);
        Assert.False(missing.Reached);
        Assert.Equal("The database could not be tried, because the source's link is missing.", missing.Error);
        Assert.Equal([$"Its link, source_{source.Id}, is missing from the database."], missing.Problems);
    }

    [Fact]
    public async Task DroppingALinkedSourceDropsItsSchemasAndItsLinkAndLeavesTheConnection()
    {
        var source = await RegisterItemsAsync();

        var withDataset = await Assert.ThrowsAsync<InvalidOperationException>(() => Databases.DropAsync(source.Id));
        Assert.Equal($"Data source '{source.Id}' still has 1 dataset. Remove them first.", withDataset.Message);

        await Databases.RemoveAsync(source.Id, "items");
        var preview = await Controller.QueryAsync(new PreviewBatchQuery((await Databases.PlanDropAsync(source.Id)).Commands));
        Assert.Equal(
            [
                $"Drop schema source_{source.Id} if it exists",
                $"Drop schema remote_{source.Id} if it exists",
                $"Drop link source_{source.Id} if it exists",
                "Delete the rows filtered on source_id of table data_source_registry.data_source_description",
                "Delete the rows filtered on source_id of table data_source_registry.data_source_database",
                "Delete the rows filtered on id of table data_source_registry.data_source",
            ],
            preview.Steps.Select(step => step.Description));

        await Databases.DropAsync(source.Id);

        Assert.Null(await Sources.GetAsync(source.Id));
        Assert.False(await Controller.QueryAsync(new SchemaExistsQuery(source.Schema)));
        Assert.False(await Controller.QueryAsync(new SchemaExistsQuery(source.LinkedSchema)));
        Assert.Null(await Controller.QueryAsync(new GetLinkQuery(source.Link)));
        Assert.NotNull(await Controller.QueryAsync(new GetLinkQuery(_connection.Link)));
        Assert.Equal("0", await postgres.ScalarAsync(
            $"SELECT count(*) FROM data_source_registry.data_source_database WHERE source_id = '{source.Id}'"));
    }

    // The connection of a source

    [Fact]
    public async Task ChangingAConnectionTakesTheLinkOfEverySourceOnItAlong()
    {
        var source = await RegisterItemsAsync();
        var other = await postgres.CreateLoginAsync();
        await RemoteAsync($"GRANT SELECT ON public.items TO \"{other.Name}\"");
        var changed = new DataConnection
        {
            Id = _connection.Id,
            Server = _connection.Server,
            Port = _connection.Port,
            Database = _connection.Database,
            Login = other.Name,
        };

        var preview = await Controller.QueryAsync(new PreviewBatchQuery(
            (await Connections.PlanChangeAsync(changed, new SqlSecret(other.Password))).Commands));
        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        Assert.Equal(
            $"Make link source_{source.Id} go to database {_remote} on the server of link " +
            $"connection_{_connection.Id}, with the same login and password",
            preview.Steps[^1].Description);
        Assert.All(
            preview.Steps.SelectMany(step => step.Statements),
            statement => Assert.DoesNotContain(other.Password, statement));

        await Connections.ChangeAsync(changed, new SqlSecret(other.Password));

        // The source's link signs in as the new login, to its own database still.
        var link = await Controller.QueryAsync(new GetLinkQuery(source.Link));
        Assert.Equal(other.Name, link!.User);
        Assert.Equal(_remote, link.Database);
        Assert.Empty((await Databases.GetStateAsync(source.Id)).Problems);

        // The first login is taken away, so the dataset reads only with the new password.
        await postgres.ExecuteAsync($"ALTER ROLE \"{_reader.Name}\" NOLOGIN");
        var state = await Databases.GetStateAsync(source.Id);
        Assert.True(state.Reached, state.Error);
        Assert.Empty(await Sources.GetProblemsAsync((await Sources.GetDatasetAsync(source.Id, "items"))!));
    }

    [Fact]
    public async Task AConnectionIsNotDroppedWhileASourceIsReadThroughIt()
    {
        var first = await CreateSourceAsync();

        var one = await Assert.ThrowsAsync<InvalidOperationException>(() => Connections.DropAsync(_connection.Id));
        Assert.Equal(
            $"Connection '{_connection.Id}' is still used by data source '{first.Id}'. Drop it first.", one.Message);

        var second = await CreateSourceAsync(postgres.DatabaseName);
        var two = await Assert.ThrowsAsync<InvalidOperationException>(() => Connections.DropAsync(_connection.Id));
        var names = string.Join(", ", new[] { first.Id, second.Id }.Order(StringComparer.Ordinal).Select(id => $"'{id}'"));
        Assert.Equal(
            $"Connection '{_connection.Id}' is still used by data sources {names}. Drop them first.", two.Message);

        await Databases.DropAsync(first.Id);
        await Databases.DropAsync(second.Id);
        await Connections.DropAsync(_connection.Id);
        Assert.Null(await Connections.GetAsync(_connection.Id));
    }

    // What can be registered

    [Fact]
    public async Task WhatALinkedSourceCanRegisterIsWhatItsDatabaseHolds()
    {
        await RemoteAsync("CREATE VIEW public.item_labels AS SELECT label FROM public.items");
        var here = SqlEngineFixture.Unique("landed");
        await postgres.ExecuteAsync($"CREATE SCHEMA \"{here}\"; CREATE TABLE \"{here}\".orders (id integer)");
        var source = await CreateSourceAsync();

        var relations = await Databases.GetRegistrableRelationsAsync(source);

        Assert.Equal(
            ["public.item_labels:View", "public.items:Table"],
            relations.Select(relation => $"{relation.Name.Schema}.{relation.Name.Name}:{relation.Kind}"));

        var columns = await Databases.GetRelationColumnsAsync(source, Items);
        Assert.Equal(["id:Int32:False", "label:String:True"],
            columns!.Select(column => $"{column.Name}:{column.Column!.DataKind}:{column.Column.IsNullable}"));
        Assert.Null(await Databases.GetRelationColumnsAsync(source, new SqlObjectName("public", "nothing")));

        // A name that is one of AbcDw's own schemas here is just a schema there.
        await RemoteAsync("CREATE SCHEMA warehouse; CREATE TABLE warehouse.stock (id integer)");
        Assert.NotNull(await Databases.GetRelationColumnsAsync(source, new SqlObjectName("warehouse", "stock")));
    }

    // Datasets

    [Fact]
    public async Task ARegisteredDatasetIsAViewOverALinkedTableThatReadsTheRowsThere()
    {
        var source = await CreateSourceAsync();

        await Databases.RegisterAsync(source.Id, "items", Items, [new("id"), new("label")], context: new SqlContext { User = "ada" });

        var dataset = await Sources.GetDatasetAsync(source.Id, "items");
        Assert.Equal(Items, dataset!.BackingRelation);
        Assert.Equal(new SqlObjectName($"source_{source.Id}", "items"), dataset.Relation);
        Assert.Equal(
            ["id:Int32:False", "label:String:True"],
            dataset.Columns.Select(column => $"{column.Name.Name}:{column.DataKind}:{column.IsNullable}"));

        // The view has the names the columns have there, and reads the linked table, which reads the other database.
        Assert.Equal("1:one,2:two", await postgres.ScalarAsync(
            $"SELECT string_agg(id || ':' || label, ',' ORDER BY id) FROM source_{source.Id}.items"));
        Assert.Equal(
            [new SqlObjectName($"remote_{source.Id}", "items")],
            await Controller.QueryAsync(new GetViewDependenciesQuery(dataset.Relation)));
        Assert.Equal($"source_{source.Id}", await postgres.ScalarAsync(
            $"""
            SELECT s.srvname FROM pg_foreign_table t JOIN pg_foreign_server s ON s.oid = t.ftserver
            WHERE t.ftrelid = 'remote_{source.Id}.items'::regclass
            """));

        await RemoteAsync("INSERT INTO public.items VALUES (3, 'three')");
        Assert.Equal("3", await postgres.ScalarAsync($"SELECT count(*) FROM source_{source.Id}.items"));
        Assert.Empty(await Sources.GetProblemsAsync(dataset));
    }

    [Fact]
    public async Task RegisteringCanBePreviewedAsOneChangeThatMakesNothing()
    {
        var source = await CreateSourceAsync();

        var plan = await Databases.PlanRegisterAsync(source.Id, "items", Items, [new("label"), new("id")]);
        var preview = await Controller.QueryAsync(new PreviewBatchQuery(plan.Commands));

        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        Assert.Equal(
            [
                "Insert 1 row into table data_source_registry.dataset",
                "Insert 2 rows into table data_source_registry.dataset_column",
                $"Create schema source_{source.Id} if it does not exist",

                // A consumer reads the views of the source, and not the linked tables behind them.
                $"Let role abcdw_consumer read what schema source_{source.Id} holds",
                $"Create schema remote_{source.Id} if it does not exist",

                // The linked table has the columns the dataset has, in its order.
                $"Create linked table remote_{source.Id}.items, which reads public.items through link " +
                $"source_{source.Id}, with columns label, id",
                $"Create or replace view source_{source.Id}.items",
            ],
            preview.Steps.Select(step => step.Description));
        Assert.Null(await Sources.GetDatasetAsync(source.Id, "items"));
        Assert.False(await Controller.QueryAsync(new SchemaExistsQuery(source.LinkedSchema)));
    }

    [Fact]
    public async Task ADatasetOfARelationTheLoginMayNotReadIsNotRegisteredAndNothingIsLeft()
    {
        await RemoteAsync("CREATE TABLE public.salaries (id integer)");
        var source = await CreateSourceAsync();

        var failure = await Assert.ThrowsAsync<SqlBatchException>(
            () => Databases.RegisterAsync(source.Id, "salaries", new SqlObjectName("public", "salaries"), [new("id")]));

        Assert.Equal(
            $"public.salaries in database {_remote} on {postgres.ServerAddress} cannot be read as {_reader.Name}. " +
            "Permission denied for table salaries.",
            failure.Failure.Reason);
        Assert.Null(await Sources.GetDatasetAsync(source.Id, "salaries"));
        Assert.False(await Controller.QueryAsync(new SchemaExistsQuery(source.Schema)));
        Assert.False(await Controller.QueryAsync(new SchemaExistsQuery(source.LinkedSchema)));
    }

    [Fact]
    public async Task ADatasetIsNotRegisteredFromWhatIsNotThereOrCannotBeUsed()
    {
        await RemoteAsync("ALTER TABLE public.items ADD COLUMN place xml");
        var source = await CreateSourceAsync();

        var noRelation = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Databases.RegisterAsync(source.Id, "nothing", new SqlObjectName("public", "nothing"), [new("id")]));
        var noColumn = await Assert.ThrowsAsync<ArgumentException>(
            () => Databases.RegisterAsync(source.Id, "items", Items, [new("colour")]));
        var unusable = await Assert.ThrowsAsync<ArgumentException>(
            () => Databases.RegisterAsync(source.Id, "items", Items, [new("place")]));

        Assert.Equal($"There is no table or view public.nothing in database {_remote} to register.", noRelation.Message);
        Assert.Equal($"public.items in database {_remote} has no column named 'colour'.", noColumn.Message);
        Assert.Equal(
            $"Column 'place' of public.items in database {_remote} cannot be part of a dataset. No data kind " +
            "represents its type, xml.",
            unusable.Message);
    }

    [Fact]
    public async Task ADatasetIsNotRegisteredOverALinkedTableThatIsNotItsOwn()
    {
        var source = await CreateSourceAsync();
        await postgres.ExecuteAsync(
            $"CREATE SCHEMA remote_{source.Id}; CREATE TABLE remote_{source.Id}.items (id integer)");

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Databases.RegisterAsync(source.Id, "items", Items, [new("id")]));

        Assert.Equal(
            $"Dataset 'items' of data source '{source.Id}' cannot be registered because remote_{source.Id}.items " +
            "already exists and is not a dataset's linked table.",
            refusal.Message);
    }

    [Fact]
    public async Task RemovingADatasetDropsItsViewAndItsLinkedTableAndLeavesTheRelationThere()
    {
        var source = await RegisterItemsAsync();

        var preview = await Controller.QueryAsync(
            new PreviewBatchQuery((await Databases.PlanRemoveAsync(source.Id, "items")).Commands));
        Assert.Equal(
            [
                $"Drop view source_{source.Id}.items if it exists",
                $"Drop linked table remote_{source.Id}.items if it exists",
            ],
            preview.Steps.Take(2).Select(step => step.Description));

        await Databases.RemoveAsync(source.Id, "items");

        Assert.Null(await Sources.GetDatasetAsync(source.Id, "items"));
        Assert.Null(await Controller.QueryAsync(new GetRelationColumnsQuery(new SqlObjectName(source.Schema, "items"))));
        Assert.Null(await Controller.QueryAsync(new GetRelationColumnsQuery(source.LinkedTableOf("items"))));
        Assert.Equal("2", await postgres.ScalarAsync("SELECT count(*) FROM public.items", _remote));

        // The same relation can be registered again.
        await Databases.RegisterAsync(source.Id, "items", Items, [new("id")]);
        Assert.Equal("2", await postgres.ScalarAsync($"SELECT count(*) FROM source_{source.Id}.items"));
    }

    // Constraints and indexes

    [Fact]
    public async Task WhatIsBehindADatasetOfALinkedSourceIsReadOnTheOtherServerAndNothingHereHasIt()
    {
        await RemoteAsync(
            """
            ALTER TABLE public.items ADD CONSTRAINT items_label_check CHECK (label <> '');
            CREATE INDEX ix_items_label ON public.items (label DESC);
            """);
        var source = await RegisterItemsAsync();
        var dataset = (await Sources.GetDatasetAsync(source.Id, "items"))!;

        var constraints = await Databases.GetRelationConstraintsAsync(source, dataset.BackingRelation);
        var indexes = await Databases.GetRelationIndexesAsync(source, dataset.BackingRelation);

        // They are told with the names the columns have there, as the other database writes them.
        Assert.Equal(
            [
                "items_label_check | Check | label | - | CHECK (label <> ''::text) | validated",
                "items_pkey | PrimaryKey | id | - | PRIMARY KEY (id) | validated",
            ],
            constraints!.Select(RelationText.Of));
        Assert.Equal(
            [
                "items_pkey | btree | unique | id | - | - | items_pkey",
                "ix_items_label | btree | not unique | label DESC | - | - | -",
            ],
            indexes!.Select(RelationText.Of));

        // The dataset's view and its linked table are there, and have none of it.
        Assert.Empty((await Controller.QueryAsync(new GetRelationConstraintsQuery(dataset.Relation)))!);
        Assert.Empty((await Controller.QueryAsync(new GetRelationIndexesQuery(dataset.Relation)))!);
        Assert.Empty((await Controller.QueryAsync(new GetRelationConstraintsQuery(source.LinkedTableOf("items"))))!);
        Assert.Empty((await Controller.QueryAsync(new GetRelationIndexesQuery(source.LinkedTableOf("items"))))!);
    }

    // Comments

    [Fact]
    public async Task TheCommentsOfColumnsThereAreReadOnTheOtherServerForATableAViewAndAColumnThatCannotBeUsed()
    {
        await RemoteAsync(
            $"""
            ALTER TABLE public.items ADD COLUMN place xml;
            COMMENT ON COLUMN public.items.label IS 'What the item is called on the shelf.';
            COMMENT ON COLUMN public.items.place IS 'Where it is kept.';
            CREATE VIEW public.item_labels AS SELECT id, label FROM public.items;
            COMMENT ON COLUMN public.item_labels.id IS 'The item''s number.';
            COMMENT ON COLUMN public.item_labels.label IS '   ';
            GRANT SELECT ON public.item_labels TO "{_reader.Name}";
            """);
        var source = await RegisterItemsAsync();
        var dataset = (await Sources.GetDatasetAsync(source.Id, "items"))!;

        var behind = (await Databases.GetRelationColumnsAsync(source, dataset.BackingRelation))!;
        var view = await Databases.GetRelationColumnsAsync(source, new SqlObjectName("public", "item_labels"));

        Assert.Equal(["id", "label", "place"], behind.Select(column => column.Name));
        Assert.Equal([null, "What the item is called on the shelf.", "Where it is kept."], behind.Select(column => column.Comment));
        Assert.Null(behind[2].Column);
        Assert.All(behind.Where(column => column.Column is not null), column => Assert.Null(column.Column!.Comment));

        // A comment that says nothing is none.
        Assert.Equal(["The item's number.", null], view!.Select(column => column.Comment));

        // Nothing here has them: not the dataset's view, nor its linked table.
        Assert.All((await Controller.QueryAsync(new GetRelationColumnsQuery(dataset.Relation)))!, column => Assert.Null(column.Comment));
        Assert.All(
            (await Controller.QueryAsync(new GetRelationColumnsQuery(source.LinkedTableOf("items"))))!,
            column => Assert.Null(column.Comment));
    }

    [Fact]
    public async Task TheCommentOfATableOrAViewThereIsReadOnTheOtherServer()
    {
        await RemoteAsync(
            $"""
            COMMENT ON TABLE public.items IS 'What is on the shelves.
            One row each.';
            CREATE VIEW public.item_labels AS SELECT id, label FROM public.items;
            COMMENT ON VIEW public.item_labels IS '   ';
            CREATE VIEW public.item_ids AS SELECT id FROM public.items;
            COMMENT ON VIEW public.item_ids IS 'The numbers of the items.';
            GRANT SELECT ON public.item_labels, public.item_ids TO "{_reader.Name}";
            """);
        var source = await RegisterItemsAsync();
        await Sources.SetDatasetDescriptionAsync(source.Id, "items", "Our own words.");

        Assert.Equal("What is on the shelves.\nOne row each.", await Databases.GetRelationCommentAsync(source, Items));
        Assert.Equal("The numbers of the items.", await Databases.GetRelationCommentAsync(source, new SqlObjectName("public", "item_ids")));

        // A comment that says nothing is none, and so is that of what is not there.
        Assert.Null(await Databases.GetRelationCommentAsync(source, new SqlObjectName("public", "item_labels")));
        Assert.Null(await Databases.GetRelationCommentAsync(source, new SqlObjectName("public", "nothing")));

        // Nothing here has it: not the dataset's view, nor its linked table.
        Assert.Null(await Controller.QueryAsync(new GetRelationCommentQuery(SourceDataset.RelationOf(source.Id, "items"))));
        Assert.Null(await Controller.QueryAsync(new GetRelationCommentQuery(source.LinkedTableOf("items"))));
    }

    [Fact]
    public async Task TheCommentOfARelationThereIsNotReadWhenTheOtherServerCannotBeReached()
    {
        var nowhere = SqlEngineFixture.Unique("nowhere");
        var source = await CreateSourceAsync(nowhere);

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Databases.GetRelationCommentAsync(source, Items));

        Assert.StartsWith($"Database {nowhere} on {postgres.ServerAddress} could not be read.", refusal.Message);
    }

    [Fact]
    public async Task ConstraintsAndIndexesOfWhatIsNotThereOrCannotBeReachedAreNotRead()
    {
        var source = await CreateSourceAsync();
        var nowhere = await CreateSourceAsync(SqlEngineFixture.Unique("nowhere"));
        var missing = new SqlObjectName("public", "nothing");

        Assert.Null(await Databases.GetRelationConstraintsAsync(source, missing));
        Assert.Null(await Databases.GetRelationIndexesAsync(source, missing));

        var constraints = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Databases.GetRelationConstraintsAsync(nowhere, Items));
        var indexes = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Databases.GetRelationIndexesAsync(nowhere, Items));
        Assert.StartsWith(
            $"Database {nowhere.Database} on {postgres.ServerAddress} could not be read. Connection to server at",
            constraints.Message);
        Assert.Equal(constraints.Message, indexes.Message);
    }

    // Drift

    [Fact]
    public async Task ADatasetSaysWhatChangedOnTheOtherServer()
    {
        var source = await RegisterItemsAsync();
        var dataset = (await Sources.GetDatasetAsync(source.Id, "items"))!;
        var backing = $"public.items in database {_remote}";

        await RemoteAsync("ALTER TABLE public.items ALTER COLUMN id TYPE bigint; ALTER TABLE public.items DROP COLUMN label");
        Assert.Equal(
            [
                $"Column 'id' of {backing} now holds Int64 values. It was registered as Int32.",
                $"{backing} no longer has the column 'label'.",
            ],
            await Sources.GetProblemsAsync(dataset));

        await RemoteAsync("DROP TABLE public.items");
        Assert.Equal([$"{backing}, which it reads, no longer exists."], await Sources.GetProblemsAsync(dataset));
    }

    [Fact]
    public async Task ADatasetSaysWhenItsLinkedTableOrItsViewIsGoneOrItsDatabaseCannotBeRead()
    {
        var source = await RegisterItemsAsync();
        var dataset = (await Sources.GetDatasetAsync(source.Id, "items"))!;

        await postgres.ExecuteAsync($"DROP FOREIGN TABLE remote_{source.Id}.items CASCADE");
        Assert.Equal(
            [
                $"Its linked table, remote_{source.Id}.items, is missing.",
                $"Its view, source_{source.Id}.items, is missing.",
            ],
            await Sources.GetProblemsAsync(dataset));

        // A database that does not answer is the one thing said.
        await postgres.ExecuteAsync($"ALTER SERVER \"{source.Link}\" OPTIONS (SET dbname 'gone_{source.Id}')");
        var problems = await Sources.GetProblemsAsync(dataset);
        Assert.StartsWith(
            $"Database gone_{source.Id} on {postgres.ServerAddress} could not be read.", Assert.Single(problems));
    }
    // Looking at a relation before it is registered

    [Fact]
    public async Task TheRowsOfARelationThereCanBeLookedAtAndNothingIsLeftBehind()
    {
        await RemoteAsync("ALTER TABLE public.items ADD COLUMN place xml");
        var source = await CreateSourceAsync();

        var rows = await Databases.GetRelationRowsAsync(source, Items, 10);

        // The column that has no data kind is left out, and the rest is read in the order of the first.
        Assert.Equal(["id", "label"], rows!.Columns.Select(column => column.Name.Name));
        Assert.Equal(["1:one", "2:two"], rows.Rows.Select(row => $"{row[0]}:{row[1]}"));
        Assert.Equal(2, rows.TotalRowCount);

        var page = await Databases.GetRelationRowsAsync(
            source, Items, 1, 0, [new SqlSort(new SqlColumnName("label"), Descending: true)]);
        Assert.Equal("2:two", $"{Assert.Single(page!.Rows)[0]}:{page.Rows[0][1]}");
        Assert.Equal(2, page.TotalRowCount);

        // Other tests make linked tables in this database meanwhile, so the ones counted are
        // those of this source's own link.
        Assert.Equal("0", await postgres.ScalarAsync(
            "SELECT count(*) FROM pg_foreign_table t JOIN pg_foreign_server s ON s.oid = t.ftserver " +
            $"WHERE s.srvname = '{source.Link}'"));
        Assert.Empty(await Sources.ListDatasetsAsync(source.Id));
        Assert.False(await Controller.QueryAsync(new SchemaExistsQuery(source.LinkedSchema)));
    }

    [Fact]
    public async Task ARelationThereThatCannotBeLookedAtSaysWhy()
    {
        await RemoteAsync("CREATE TABLE public.salaries (id integer); CREATE TABLE public.shapes (outline xml)");
        await RemoteAsync($"GRANT SELECT ON public.shapes TO \"{_reader.Name}\"");
        var source = await CreateSourceAsync();
        var there = $"in database {_remote} on {postgres.ServerAddress}";

        Assert.Null(await Databases.GetRelationRowsAsync(source, new SqlObjectName("public", "nothing"), 10));

        var denied = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Databases.GetRelationRowsAsync(source, new SqlObjectName("public", "salaries"), 10));
        Assert.Equal(
            $"Database {_remote} on {postgres.ServerAddress} could not be read. Permission denied for table salaries.",
            denied.Message);

        var unusable = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Databases.GetRelationRowsAsync(source, new SqlObjectName("public", "shapes"), 10));
        Assert.Equal($"public.shapes {there} has no column that can be read here.", unusable.Message);

        var unknown = await Assert.ThrowsAsync<ArgumentException>(
            () => Databases.GetRelationRowsAsync(source, Items, 10, 0, [new SqlSort(new SqlColumnName("colour"))]));
        Assert.Equal($"public.items {there} has no column named 'colour' that can be read here.", unknown.Message);
    }

    // Registering several at once

    [Fact]
    public async Task SeveralRelationsThereAreRegisteredAtOnceOrNoneIs()
    {
        await RemoteAsync(
            $"""
            CREATE TABLE public."Readings" (id bigint, place xml, note text);
            INSERT INTO public."Readings" VALUES (1, '<at x="1" y="2" />', 'first');
            GRANT SELECT ON public."Readings" TO "{_reader.Name}";
            CREATE TABLE public.salaries (id integer);
            """);
        var source = await CreateSourceAsync();
        var readings = new SqlObjectName("public", "Readings");

        // One the login may not read undoes the others.
        var failure = await Assert.ThrowsAsync<SqlBatchException>(
            () => Databases.RegisterManyAsync(source.Id, [Items, new SqlObjectName("public", "salaries")]));
        Assert.Contains("Permission denied for table salaries.", failure.Failure.Reason);
        Assert.Empty(await Sources.ListDatasetsAsync(source.Id));
        Assert.False(await Controller.QueryAsync(new SchemaExistsQuery(source.LinkedSchema)));

        await Databases.RegisterManyAsync(source.Id, [Items, readings]);

        var datasets = await Sources.ListDatasetsAsync(source.Id);
        Assert.Equal(["items", "readings"], datasets.Select(dataset => dataset.Id));
        Assert.Equal(["id", "note"], datasets[1].Columns.Select(column => column.Name.Name));
        Assert.Equal("first", await postgres.ScalarAsync($"SELECT note FROM source_{source.Id}.readings"));
        Assert.Equal("2", await postgres.ScalarAsync($"SELECT count(*) FROM source_{source.Id}.items"));
    }
}
