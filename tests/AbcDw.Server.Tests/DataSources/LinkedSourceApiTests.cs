using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// The whole way from a connection to a dataset of another server through the API: a source
/// on the connection, what its database holds, a dataset of one of its tables, and its view.
/// </summary>
/// <remarks>
/// The "other server" is the container's own server, reached at its address in the
/// container's network, where a connection is asked for a password.
/// </remarks>
public sealed class LinkedSourceApiTests(ApiFixture api) : ApiTests(api), IAsyncLifetime
{
    private string _login = "";
    private string _password = "";
    private string _database = "";
    private string _connection = "";

    public async ValueTask InitializeAsync()
    {
        (_login, _password, _database) = await Api.CreateServerToConnectToAsync();
        await ReadAsync(
            await Client.PostAsync("/api/administration/database/connection-kinds/Postgres/enable", null),
            HttpStatusCode.OK);

        // The connection goes to another database of the server than the one a source reads.
        _connection = Unique("pg");
        await ReadAsync(
            await Client.PostAsJsonAsync("/api/connections", new
            {
                id = _connection,
                kind = "Postgres",
                server = Api.ServerAddress,
                port = 5432,
                database = "postgres",
                login = _login,
                password = _password,
            }),
            HttpStatusCode.Created);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static string[] Texts(JsonNode? array, string property) =>
        array!.AsArray().Select(item => item![property]!.GetValue<string>()).ToArray();

    private async Task<string> CreateSourceAsync(string? database = null)
    {
        var id = Unique("src");
        await ReadAsync(
            await Client.PostAsJsonAsync(
                "/api/data-sources", new { id, connectionId = _connection, database = database ?? _database }),
            HttpStatusCode.Created);
        return id;
    }

    private static object Items(string id = "items") => new
    {
        id,
        backingRelation = new { schema = "public", name = "items" },
        columns = new[] { "id", "label" },
    };

    [Fact]
    public async Task ASourceOnAConnectionIsReturnedReadBackAndListedWithItsConnectionAndDatabase()
    {
        var id = Unique("src");

        var response = await Client.PostAsJsonAsync(
            "/api/data-sources", new { id, connectionId = _connection, database = _database });

        var created = await ReadAsync(response, HttpStatusCode.Created);
        Assert.Equal($"/api/data-sources/{id}", response.Headers.Location?.OriginalString);
        Assert.Equal(
            ["id", "type", "schema", "connectionId", "database", "directory", "description", "datasets"],
            created.AsObject().Select(property => property.Key));
        Assert.Null(created["directory"]);
        Assert.Equal("LinkedDatabase", created["type"]!.GetValue<string>());
        Assert.Equal($"source_{id}", created["schema"]!.GetValue<string>());
        Assert.Equal(_connection, created["connectionId"]!.GetValue<string>());
        Assert.Equal(_database, created["database"]!.GetValue<string>());

        var read = await GetAsync($"/api/data-sources/{id}");
        Assert.Equal(created.ToJsonString(), read.ToJsonString());

        var entry = (await GetAsync("/api/data-sources")).AsArray().Single(source => source!["id"]!.GetValue<string>() == id)!;
        Assert.Equal(_connection, entry["connectionId"]!.GetValue<string>());
        Assert.Equal(_database, entry["database"]!.GetValue<string>());
        Assert.Equal(0, entry["datasetCount"]!.GetValue<int>());

        var state = await GetAsync($"/api/data-sources/{id}/state");
        Assert.Equal("""{"reached":true,"error":null,"problems":[]}""", state.ToJsonString());

        // The source has a link of its own, to its own database, with the connection's login.
        var link = await Api.Sql.QueryAsync(new GetLinkQuery($"source_{id}"));
        Assert.Equal(_database, link!.Database);
        Assert.Equal(_login, link.User);
    }

    [Fact]
    public async Task ASourceThatReadsThisDatabaseSaysSoAndHasNothingToReach()
    {
        var id = Unique("src");

        var created = await ReadAsync(await Client.PostAsJsonAsync("/api/data-sources", new { id }), HttpStatusCode.Created);

        Assert.Equal("ExistingRelations", created["type"]!.GetValue<string>());
        Assert.Null(created["connectionId"]);
        Assert.Null(created["database"]);
        Assert.Equal(
            """{"reached":true,"error":null,"problems":[]}""",
            (await GetAsync($"/api/data-sources/{id}/state")).ToJsonString());
    }

    [Fact]
    public async Task CreatingASourceCanBePreviewedShowsNoPasswordAndCreatesNothing()
    {
        var id = Unique("src");

        var preview = await ReadAsync(
            await Client.PostAsJsonAsync(
                "/api/data-sources?preview=true", new { id, connectionId = _connection, database = _database }),
            HttpStatusCode.OK);

        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(
            [
                "Insert 1 row into table data_source_registry.data_source",
                "Insert 1 row into table data_source_registry.data_source_database",
                $"Make link source_{id} go to database {_database} on the server of link connection_{_connection}, " +
                "with the same login and password",
            ],
            Texts(preview["steps"], "description"));
        Assert.DoesNotContain(_password, preview.ToJsonString());
        await AssertProblemAsync(await Client.GetAsync($"/api/data-sources/{id}"), HttpStatusCode.NotFound);
        Assert.Null(await Api.Sql.QueryAsync(new GetLinkQuery($"source_{id}")));
    }

    [Fact]
    public async Task ADatabaseThatIsASourceAlreadyIsAConflictInThePreviewToo()
    {
        var registered = await CreateSourceAsync();
        var id = Unique("src");

        foreach (var query in new[] { "?preview=true", "" })
        {
            await AssertProblemAsync(
                await Client.PostAsJsonAsync(
                    $"/api/data-sources{query}", new { id, connectionId = _connection, database = _database }),
                HttpStatusCode.Conflict,
                $"Database {_database} on {Api.ServerAddress}:5432 is already registered as data source '{registered}'.");
        }

        await AssertProblemAsync(await Client.GetAsync($"/api/data-sources/{id}"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ASourceIsRefusedWithoutItsConnectionOrItsDatabase()
    {
        var id = Unique("src");
        var unknown = Unique("pg");

        await AssertProblemAsync(
            await Client.PostAsJsonAsync("/api/data-sources", new { id, connectionId = unknown, database = _database }),
            HttpStatusCode.Conflict,
            $"Connection '{unknown}' does not exist.");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync("/api/data-sources", new { id, connectionId = _connection }),
            HttpStatusCode.BadRequest,
            $"Data source '{id}' does not say which database on connection '{_connection}' it reads.");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync("/api/data-sources", new { id, database = _database }),
            HttpStatusCode.BadRequest,
            $"Data source '{id}' names the database '{_database}' and no connection to reach it through.");
        await AssertProblemAsync(await Client.GetAsync($"/api/data-sources/{id}"), HttpStatusCode.NotFound);
        await AssertProblemAsync(await Client.GetAsync($"/api/data-sources/{id}/state"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task WhatASourceCanRegisterIsWhatItsDatabaseHolds()
    {
        await Api.ExecuteAsync("CREATE VIEW public.item_labels AS SELECT label FROM public.items", _database);
        var id = await CreateSourceAsync();

        var relations = await GetAsync($"/api/data-sources/{id}/relations");

        Assert.Equal(
            """[{"schema":"public","name":"item_labels","kind":"View"},{"schema":"public","name":"items","kind":"Table"}]""",
            relations.ToJsonString());

        var columns = await GetAsync($"/api/data-sources/{id}/relations/public/items/columns");
        Assert.Equal(["id", "label"], Texts(columns, "name"));
        Assert.Equal(["Int32", "String"], Texts(columns, "dataKind"));
        await AssertProblemAsync(
            await Client.GetAsync($"/api/data-sources/{id}/relations/public/nothing/columns"),
            HttpStatusCode.NotFound,
            "There is no table or view public.nothing.");
    }

    [Fact]
    public async Task ADatabaseThatDoesNotAnswerIsSaidWithTheReason()
    {
        var nowhere = Unique("nowhere");
        var id = await CreateSourceAsync(nowhere);

        var state = await GetAsync($"/api/data-sources/{id}/state");
        Assert.False(state["reached"]!.GetValue<bool>());
        Assert.Contains($"database \"{nowhere}\" does not exist", state["error"]!.GetValue<string>());

        await AssertProblemAsync(
            await Client.GetAsync($"/api/data-sources/{id}/relations"),
            HttpStatusCode.Conflict,
            $"Database {nowhere} on {Api.ServerAddress} could not be read.");
        await AssertProblemAsync(
            await Client.GetAsync($"/api/data-sources/{id}/relations/public/items/constraints"),
            HttpStatusCode.Conflict,
            $"Database {nowhere} on {Api.ServerAddress} could not be read. Connection to server at");
        await AssertProblemAsync(
            await Client.GetAsync($"/api/data-sources/{id}/relations/public/items/indexes"),
            HttpStatusCode.Conflict,
            $"Database {nowhere} on {Api.ServerAddress} could not be read. Connection to server at");
    }

    // Constraints and indexes

    [Fact]
    public async Task TheConstraintsAndIndexesOfATableOnTheOtherServerAreReadThere()
    {
        await Api.ExecuteAsync(
            """
            ALTER TABLE public.items ADD CONSTRAINT items_label_check CHECK (label <> '');
            CREATE INDEX ix_items_label ON public.items (label DESC) WHERE label IS NOT NULL;
            CREATE VIEW public.item_labels AS SELECT label FROM public.items;
            """,
            _database);
        var id = await CreateSourceAsync();
        await ReadAsync(
            await Client.PostAsJsonAsync($"/api/data-sources/{id}/datasets", Items()), HttpStatusCode.Created);

        // The dataset says which table supplies its rows, and that table is asked on its server.
        var backing = (await GetAsync($"/api/data-sources/{id}/datasets/items"))["backingRelation"]!;
        var of = $"/api/data-sources/{id}/relations/{backing["schema"]!.GetValue<string>()}/{backing["name"]!.GetValue<string>()}";
        var constraints = (await GetAsync($"{of}/constraints")).AsArray();
        var indexes = (await GetAsync($"{of}/indexes")).AsArray();

        // The condition of a check is in the other server's words, which only it can write.
        Assert.Equal(["items_label_check", "items_pkey"], Texts(constraints, "name"));
        Assert.Equal(["Check", "PrimaryKey"], Texts(constraints, "kind"));
        Assert.Equal(["CHECK (label <> ''::text)", "PRIMARY KEY (id)"], Texts(constraints, "definition"));
        Assert.Equal("label", Assert.Single(constraints[0]!["columns"]!.AsArray())!.GetValue<string>());

        Assert.Equal(["items_pkey", "ix_items_label"], Texts(indexes, "name"));
        Assert.Equal("items_pkey", indexes[0]!["constraint"]!.GetValue<string>());
        Assert.Equal(["label"], Texts(indexes[1]!["keyColumns"], "expression"));
        Assert.True(indexes[1]!["keyColumns"]![0]!["isDescending"]!.GetValue<bool>());
        Assert.Equal("label IS NOT NULL", indexes[1]!["filter"]!.GetValue<string>());

        // A view there has none, and a table that is not there has nothing to read.
        Assert.Empty((await GetAsync($"/api/data-sources/{id}/relations/public/item_labels/constraints")).AsArray());
        Assert.Empty((await GetAsync($"/api/data-sources/{id}/relations/public/item_labels/indexes")).AsArray());
        await AssertProblemAsync(
            await Client.GetAsync($"/api/data-sources/{id}/relations/public/nothing/constraints"),
            HttpStatusCode.NotFound,
            "There is no table or view public.nothing.");
        await AssertProblemAsync(
            await Client.GetAsync($"/api/data-sources/{id}/relations/public/nothing/indexes"),
            HttpStatusCode.NotFound,
            "There is no table or view public.nothing.");
    }

    [Fact]
    public async Task TheDiagramOfASourceOnTheOtherServerHasTheKeysOfItsTablesThere()
    {
        await Api.ExecuteAsync(
            "CREATE TABLE public.item_notes (" +
            "note_id integer CONSTRAINT item_notes_pkey PRIMARY KEY, " +
            "item_id integer CONSTRAINT item_notes_item_fkey REFERENCES public.items, note text); " +
            $"GRANT SELECT ON public.item_notes TO \"{_login}\"",
            _database);
        var id = await CreateSourceAsync();
        await ReadAsync(
            await Client.PostAsJsonAsync($"/api/data-sources/{id}/datasets", new
            {
                id = "item_notes",
                backingRelation = new { schema = "public", name = "item_notes" },
                columns = new[] { "note_id", "item_id", "note" },
            }),
            HttpStatusCode.Created);

        var diagram = await GetAsync($"/api/data-sources/{id}/diagram");

        // The table its foreign key refers to is read on the other server, with its columns and its key.
        Assert.Null(diagram["keysError"]);
        Assert.Equal(["item_notes"], Texts(diagram["datasets"], "id"));
        var other = Assert.Single(diagram["otherRelations"]!.AsArray())!;
        Assert.Equal("items", other["relation"]!["name"]!.GetValue<string>());
        Assert.Equal(["id", "label"], Texts(other["columns"], "name"));
        var keys = diagram["keys"]!.AsArray();
        Assert.Equal(["item_notes", "items"], keys.Select(relation => relation!["relation"]!["name"]!.GetValue<string>()));
        Assert.Equal(["item_notes_item_fkey", "item_notes_pkey"], Texts(keys[0]!["keys"], "name"));
        Assert.Equal(["items_pkey"], Texts(keys[1]!["keys"], "name"));
    }

    [Fact]
    public async Task ADatabaseThatLacksWhatAskingNeedsKeepsItsSourcesAndSaysWhatIsMissingUntilItIsEnabled()
    {
        // A database as one was before dblink was asked for: set up, with what connections are made with.
        await using var own = await Api.StartApiAsync(await Api.CreateDatabaseAsync());
        await ReadAsync(await own.Client.PostAsync("/api/administration/database/setup", null), HttpStatusCode.OK);
        await Api.ExecuteAsync("CREATE EXTENSION postgres_fdw", own.Sql.Connection.Database);
        const string kinds = "/api/administration/database/connection-kinds";

        var before = (await ReadAsync(await own.Client.GetAsync(kinds), HttpStatusCode.OK))[0]!;
        Assert.Equal("Available", before["availability"]!.GetValue<string>());
        Assert.Null(before["reason"]);
        Assert.Equal("CanBeEnabled", before["definitions"]!.GetValue<string>());
        Assert.Equal(
            "The extension dblink is not installed in this database.", before["definitionsReason"]!.GetValue<string>());

        // A connection, a source on it, and a dataset are made, and its rows read, as before.
        await ReadAsync(
            await own.Client.PostAsJsonAsync("/api/connections", new
            {
                id = "pg",
                kind = "Postgres",
                server = Api.ServerAddress,
                port = 5432,
                database = "postgres",
                login = _login,
                password = _password,
            }),
            HttpStatusCode.Created);
        await ReadAsync(
            await own.Client.PostAsJsonAsync("/api/data-sources", new { id = "erp", connectionId = "pg", database = _database }),
            HttpStatusCode.Created);
        await ReadAsync(
            await own.Client.PostAsJsonAsync("/api/data-sources/erp/datasets", Items()), HttpStatusCode.Created);
        var rows = await ReadAsync(await own.Client.GetAsync("/api/data-sources/erp/datasets/items/rows"), HttpStatusCode.OK);
        Assert.Equal(2, rows["totalRowCount"]!.GetValue<int>());
        var dataset = await ReadAsync(await own.Client.GetAsync("/api/data-sources/erp/datasets/items"), HttpStatusCode.OK);
        Assert.Empty(dataset["problems"]!.AsArray());

        const string missing =
            "The constraints and indexes of what is on a PostgreSQL server cannot be read here. The extension dblink " +
            "is not installed in this database.";
        await AssertProblemAsync(
            await own.Client.GetAsync("/api/data-sources/erp/relations/public/items/constraints"),
            HttpStatusCode.Conflict,
            missing);
        await AssertProblemAsync(
            await own.Client.GetAsync("/api/data-sources/erp/relations/public/items/indexes"),
            HttpStatusCode.Conflict,
            missing);

        // The diagram has the dataset all the same, without keys, and says why.
        var diagram = await ReadAsync(await own.Client.GetAsync("/api/data-sources/erp/diagram"), HttpStatusCode.OK);
        Assert.Equal("items", Assert.Single(diagram["datasets"]!.AsArray())!["id"]!.GetValue<string>());
        Assert.Empty(diagram["keys"]!.AsArray());
        Assert.Equal(missing, diagram["keysError"]!.GetValue<string>());

        // Enabling the kind again installs the one thing that is missing.
        var preview = await ReadAsync(await own.Client.PostAsync($"{kinds}/Postgres/enable?preview=true", null), HttpStatusCode.OK);
        Assert.Equal(
            "CREATE EXTENSION IF NOT EXISTS dblink",
            Assert.Single(preview["steps"]![0]!["statements"]!.AsArray())!.GetValue<string>());
        var enabled = (await ReadAsync(await own.Client.PostAsync($"{kinds}/Postgres/enable", null), HttpStatusCode.OK))[0]!;
        Assert.Equal("Available", enabled["definitions"]!.GetValue<string>());
        Assert.Null(enabled["definitionsReason"]);

        var constraints = await ReadAsync(
            await own.Client.GetAsync("/api/data-sources/erp/relations/public/items/constraints"), HttpStatusCode.OK);
        Assert.Equal(["items_pkey"], Texts(constraints, "name"));
        var indexes = await ReadAsync(
            await own.Client.GetAsync("/api/data-sources/erp/relations/public/items/indexes"), HttpStatusCode.OK);
        Assert.Equal(["items_pkey"], Texts(indexes, "name"));
    }

    [Fact]
    public async Task ARegisteredDatasetIsReadThroughItsViewFromTheOtherDatabase()
    {
        var id = await CreateSourceAsync();

        var preview = await ReadAsync(
            await Client.PostAsJsonAsync($"/api/data-sources/{id}/datasets?preview=true", Items()), HttpStatusCode.OK);
        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(
            [
                "Insert 1 row into table data_source_registry.dataset",
                "Insert 2 rows into table data_source_registry.dataset_column",
                $"Create schema source_{id} if it does not exist",
                $"Let role abcdw_consumer read what schema source_{id} holds",
                $"Create schema remote_{id} if it does not exist",
                $"Create linked table remote_{id}.items, which reads public.items through link source_{id}, with columns id, label",
                $"Create or replace view source_{id}.items",
            ],
            Texts(preview["steps"], "description"));
        await AssertProblemAsync(await Client.GetAsync($"/api/data-sources/{id}/datasets/items"), HttpStatusCode.NotFound);

        var registered = await ReadAsync(
            await Client.PostAsJsonAsync($"/api/data-sources/{id}/datasets", Items()), HttpStatusCode.Created);
        Assert.Equal("""{"schema":"public","name":"items"}""", registered["backingRelation"]!.ToJsonString());
        Assert.Equal($$"""{"schema":"source_{{id}}","name":"items"}""", registered["relation"]!.ToJsonString());

        var dataset = await GetAsync($"/api/data-sources/{id}/datasets/items");
        Assert.Equal(["id", "label"], Texts(dataset["columns"], "name"));
        Assert.Equal(["Int32", "String"], Texts(dataset["columns"], "dataKind"));
        Assert.Empty(dataset["problems"]!.AsArray());

        // The view returns the rows of the other database, under the dataset's column names.
        var view = new SqlObjectName($"source_{id}", "items");
        var rows = await Api.Sql.QueryAsync(new GetRowsQuery(view, 10, 0) { Sorts = [new SqlSort(new SqlColumnName("id"))] });
        Assert.Equal(["id", "label"], rows.Columns.Select(column => column.Name.Name));
        Assert.Equal(["1:one", "2:two"], rows.Rows.Select(row => $"{row[0]}:{row[1]}"));

        // What changes there is told here.
        await Api.ExecuteAsync("ALTER TABLE public.items DROP COLUMN label", _database);
        var drifted = await GetAsync($"/api/data-sources/{id}/datasets/items");
        Assert.Equal(
            [$"public.items in database {_database} no longer has the column 'label'."],
            drifted["problems"]!.AsArray().Select(problem => problem!.GetValue<string>()));
    }

    [Fact]
    public async Task ATableTheLoginMayNotReadIsRefusedInThePreviewAndWhenRegistered()
    {
        await Api.ExecuteAsync("CREATE TABLE public.salaries (id integer)", _database);
        var id = await CreateSourceAsync();
        var request = new
        {
            id = "salaries",
            backingRelation = new { schema = "public", name = "salaries" },
            columns = new[] { "id" },
        };
        var reason =
            $"public.salaries in database {_database} on {Api.ServerAddress} cannot be read as {_login}. " +
            "Permission denied for table salaries.";

        var preview = await ReadAsync(
            await Client.PostAsJsonAsync($"/api/data-sources/{id}/datasets?preview=true", request), HttpStatusCode.OK);
        Assert.False(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(reason, preview["failureReason"]!.GetValue<string>());

        await AssertProblemAsync(
            await Client.PostAsJsonAsync($"/api/data-sources/{id}/datasets", request), HttpStatusCode.Conflict, reason);
        await AssertProblemAsync(await Client.GetAsync($"/api/data-sources/{id}/datasets/salaries"), HttpStatusCode.NotFound);
        Assert.False(await Api.Sql.QueryAsync(new SchemaExistsQuery($"remote_{id}")));
    }

    [Fact]
    public async Task AConnectionIsNotDeletedWhileASourceIsReadThroughItAndEverythingIsTakenAwayInOrder()
    {
        var id = await CreateSourceAsync();
        await ReadAsync(await Client.PostAsJsonAsync($"/api/data-sources/{id}/datasets", Items()), HttpStatusCode.Created);

        await AssertProblemAsync(
            await Client.DeleteAsync($"/api/connections/{_connection}"),
            HttpStatusCode.Conflict,
            $"Connection '{_connection}' is still used by data source '{id}'. Drop it first.");
        await AssertProblemAsync(
            await Client.DeleteAsync($"/api/data-sources/{id}"), HttpStatusCode.Conflict, "still has 1 dataset");

        var removal = await ReadAsync(
            await Client.DeleteAsync($"/api/data-sources/{id}/datasets/items?preview=true"), HttpStatusCode.OK);
        Assert.Equal(
            [$"Drop view source_{id}.items if it exists", $"Drop linked table remote_{id}.items if it exists"],
            Texts(removal["steps"], "description").Take(2));
        Assert.Equal(HttpStatusCode.NoContent, (await Client.DeleteAsync($"/api/data-sources/{id}/datasets/items")).StatusCode);

        var drop = await ReadAsync(await Client.DeleteAsync($"/api/data-sources/{id}?preview=true"), HttpStatusCode.OK);
        Assert.Equal(
            [
                $"Drop schema source_{id} if it exists",
                $"Drop schema remote_{id} if it exists",
                $"Drop link source_{id} if it exists",
            ],
            Texts(drop["steps"], "description").Take(3));
        Assert.Equal(HttpStatusCode.NoContent, (await Client.DeleteAsync($"/api/data-sources/{id}")).StatusCode);
        Assert.Null(await Api.Sql.QueryAsync(new GetLinkQuery($"source_{id}")));
        Assert.False(await Api.Sql.QueryAsync(new SchemaExistsQuery($"remote_{id}")));

        Assert.Equal(HttpStatusCode.NoContent, (await Client.DeleteAsync($"/api/connections/{_connection}")).StatusCode);
    }

    [Fact]
    public async Task ChangingTheConnectionChangesTheLinkOfItsSourceWithoutThePasswordBeingShown()
    {
        var id = await CreateSourceAsync();
        var (otherLogin, otherPassword, _) = await Api.CreateServerToConnectToAsync();
        await Api.ExecuteAsync($"GRANT SELECT ON public.items TO \"{otherLogin}\"", _database);
        var change = new { server = Api.ServerAddress, port = 5432, database = "postgres", login = otherLogin, password = otherPassword };

        var preview = await ReadAsync(
            await Client.PutAsJsonAsync($"/api/connections/{_connection}?preview=true", change), HttpStatusCode.OK);
        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(
            $"Make link source_{id} go to database {_database} on the server of link connection_{_connection}, " +
            "with the same login and password",
            Texts(preview["steps"], "description")[^1]);
        Assert.DoesNotContain(otherPassword, preview.ToJsonString());

        await ReadAsync(await Client.PutAsJsonAsync($"/api/connections/{_connection}", change), HttpStatusCode.OK);

        var link = await Api.Sql.QueryAsync(new GetLinkQuery($"source_{id}"));
        Assert.Equal(otherLogin, link!.User);
        Assert.Equal(_database, link.Database);
        var state = await GetAsync($"/api/data-sources/{id}/state");
        Assert.Equal("""{"reached":true,"error":null,"problems":[]}""", state.ToJsonString());
        Assert.DoesNotContain(otherPassword, await Api.ReadServerLogAsync());
    }
    [Fact]
    public async Task TheRowsOfADatasetAreReadAPageAtATimeInTheOrderAskedFor()
    {
        var id = await CreateSourceAsync();
        await ReadAsync(await Client.PostAsJsonAsync($"/api/data-sources/{id}/datasets", Items()), HttpStatusCode.Created);
        var path = $"/api/data-sources/{id}/datasets/items/rows";

        var rows = await GetAsync(path);
        Assert.Equal(["id", "label"], Texts(rows["columns"], "name"));
        Assert.Equal(["Int32", "String"], Texts(rows["columns"], "dataKind"));
        Assert.Equal("""[[1,"one"],[2,"two"]]""", rows["rows"]!.ToJsonString());
        Assert.Equal(2, rows["totalRowCount"]!.GetValue<long>());

        var descending = await GetAsync($"{path}?sort=-label");
        Assert.Equal("""[[2,"two"],[1,"one"]]""", descending["rows"]!.ToJsonString());

        var second = await GetAsync($"{path}?limit=1&offset=1");
        Assert.Equal("""[[2,"two"]]""", second["rows"]!.ToJsonString());
        Assert.Equal(2, second["totalRowCount"]!.GetValue<long>());

        // Only the rows that meet every filter, with the total of those.
        var filtered = await GetAsync($"{path}?filter=label:StartsWith:t");
        Assert.Equal("""[[2,"two"]]""", filtered["rows"]!.ToJsonString());
        Assert.Equal(1, filtered["totalRowCount"]!.GetValue<long>());
        var both = await GetAsync($"{path}?filter=id:GreaterThan:0&filter=label:Contains:o&sort=-id&limit=1");
        Assert.Equal("""[[2,"two"]]""", both["rows"]!.ToJsonString());
        Assert.Equal(2, both["totalRowCount"]!.GetValue<long>());
        Assert.Equal(0, (await GetAsync($"{path}?filter=label:IsNull"))["totalRowCount"]!.GetValue<long>());

        // The rows are those of the other database at this moment.
        await Api.ExecuteAsync("INSERT INTO public.items VALUES (3, 'three')", _database);
        Assert.Equal(3, (await GetAsync(path))["totalRowCount"]!.GetValue<long>());

        await AssertProblemAsync(
            await Client.GetAsync($"{path}?sort=colour"),
            HttpStatusCode.BadRequest,
            $"Dataset 'items' of data source '{id}' has no column named 'colour'.");

        // A filter that cannot be applied is the request's fault, and is answered as such.
        await AssertProblemAsync(
            await Client.GetAsync($"{path}?filter=colour:Equal:red"),
            HttpStatusCode.BadRequest,
            $"Dataset 'items' of data source '{id}' has no column named 'colour'.");
        await AssertProblemAsync(
            await Client.GetAsync($"{path}?filter=id:Contains:1"),
            HttpStatusCode.BadRequest,
            "The filter operator Contains cannot be used on column 'id', which holds Int32 values.");
        await AssertProblemAsync(await Client.GetAsync($"{path}?filter=id:Equal:many"), HttpStatusCode.BadRequest);
        await AssertProblemAsync(await Client.GetAsync($"{path}?filter=id"), HttpStatusCode.BadRequest);
        await AssertProblemAsync(await Client.GetAsync($"{path}?limit=0"), HttpStatusCode.BadRequest);
        await AssertProblemAsync(await Client.GetAsync($"{path}?limit=many"), HttpStatusCode.BadRequest);
        await AssertProblemAsync(
            await Client.GetAsync($"/api/data-sources/{id}/datasets/nothing/rows"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task RowsThatCannotBeReadFromTheOtherServerSayWhy()
    {
        var id = await CreateSourceAsync();
        await ReadAsync(await Client.PostAsJsonAsync($"/api/data-sources/{id}/datasets", Items()), HttpStatusCode.Created);

        // The table there is taken from the login.
        await Api.ExecuteAsync($"REVOKE SELECT ON public.items FROM \"{_login}\"", _database);

        await AssertProblemAsync(
            await Client.GetAsync($"/api/data-sources/{id}/datasets/items/rows"),
            HttpStatusCode.Conflict,
            $"The rows of dataset 'items' of data source '{id}' could not be read.");
        await AssertProblemAsync(
            await Client.GetAsync($"/api/data-sources/{id}/datasets/items/rows"),
            HttpStatusCode.Conflict,
            "permission denied for table items");
    }
    [Fact]
    public async Task TheRowsOfATableThatIsNotRegisteredCanBeLookedAt()
    {
        var id = await CreateSourceAsync();
        var path = $"/api/data-sources/{id}/relations/public/items/rows";

        var rows = await GetAsync(path);
        Assert.Equal(["id", "label"], Texts(rows["columns"], "name"));
        Assert.Equal("""[[1,"one"],[2,"two"]]""", rows["rows"]!.ToJsonString());
        Assert.Equal(2, rows["totalRowCount"]!.GetValue<long>());
        Assert.Equal("""[[2,"two"]]""", (await GetAsync($"{path}?sort=-id&limit=1"))["rows"]!.ToJsonString());

        // Looking registers nothing.
        Assert.Empty((await GetAsync($"/api/data-sources/{id}"))["datasets"]!.AsArray());
        Assert.False(await Api.Sql.QueryAsync(new SchemaExistsQuery($"remote_{id}")));

        await AssertProblemAsync(
            await Client.GetAsync($"/api/data-sources/{id}/relations/public/nothing/rows"), HttpStatusCode.NotFound);
        await AssertProblemAsync(await Client.GetAsync($"{path}?sort=colour"), HttpStatusCode.BadRequest, "colour");
        await AssertProblemAsync(await Client.GetAsync($"{path}?limit=0"), HttpStatusCode.BadRequest);
        await AssertProblemAsync(
            await Client.GetAsync($"/api/data-sources/{Unique("src")}/relations/public/items/rows"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task SeveralTablesAreRegisteredAtOnce()
    {
        await Api.ExecuteAsync(
            $"CREATE TABLE public.\"Notes\" (id integer, body text); GRANT SELECT ON public.\"Notes\" TO \"{_login}\"",
            _database);
        var id = await CreateSourceAsync();
        var request = new { relations = new[] { new { schema = "public", name = "items" }, new { schema = "public", name = "Notes" } } };

        var preview = await ReadAsync(
            await Client.PostAsJsonAsync($"/api/data-sources/{id}/dataset-batches?preview=true", request), HttpStatusCode.OK);
        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(
            [$"Create or replace view source_{id}.items", $"Create or replace view source_{id}.notes"],
            Texts(preview["steps"], "description").Where(step => step.StartsWith("Create or replace view")));
        Assert.Empty((await GetAsync($"/api/data-sources/{id}"))["datasets"]!.AsArray());

        var registered = await ReadAsync(
            await Client.PostAsJsonAsync($"/api/data-sources/{id}/dataset-batches", request), HttpStatusCode.OK);
        Assert.Equal(["items", "notes"], Texts(registered["datasets"], "id"));
        Assert.Equal(2, (await GetAsync($"/api/data-sources/{id}/datasets/items/rows"))["totalRowCount"]!.GetValue<long>());

        // Registering them again is refused as a whole, and so is asking for none.
        await AssertProblemAsync(
            await Client.PostAsJsonAsync($"/api/data-sources/{id}/dataset-batches", request),
            HttpStatusCode.Conflict,
            "is already registered");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync($"/api/data-sources/{id}/dataset-batches", new { relations = Array.Empty<object>() }),
            HttpStatusCode.BadRequest,
            "No table or view was given to register.");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync($"/api/data-sources/{Unique("src")}/dataset-batches", request),
            HttpStatusCode.NotFound);
    }
}
