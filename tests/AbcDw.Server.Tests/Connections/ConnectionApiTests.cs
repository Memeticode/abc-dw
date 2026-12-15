using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>Making, trying, changing, and dropping connections to another server through the API.</summary>
/// <remarks>
/// The "other server" is the container's own server, reached at its address in the
/// container's network, where a connection is asked for a password.
/// </remarks>
public sealed class ConnectionApiTests(ApiFixture api) : ApiTests(api), IAsyncLifetime
{
    private string _login = "";
    private string _password = "";
    private string _database = "";

    public async ValueTask InitializeAsync()
    {
        (_login, _password, _database) = await Api.CreateServerToConnectToAsync();
        await ReadAsync(
            await Client.PostAsync("/api/administration/database/connection-kinds/Postgres/enable", null),
            HttpStatusCode.OK);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static string[] Texts(JsonNode? array, string property) =>
        array!.AsArray().Select(item => item![property]!.GetValue<string>()).ToArray();

    private object Request(string? id = null, string? password = null, string? database = null) => new
    {
        id,
        kind = "Postgres",
        server = Api.ServerAddress,
        port = 5432,
        database = database ?? _database,
        login = _login,
        password = password ?? _password,
    };

    private async Task<string> CreateConnectionAsync()
    {
        var id = Unique("pg");
        await ReadAsync(await Client.PostAsJsonAsync("/api/connections", Request(id)), HttpStatusCode.Created);
        return id;
    }

    [Fact]
    public async Task CreatedConnectionIsReturnedReadBackAndListedWithoutItsPassword()
    {
        var id = Unique("pg");

        var response = await Client.PostAsJsonAsync("/api/connections", Request(id));

        var created = await ReadAsync(response, HttpStatusCode.Created);
        Assert.Equal($"/api/connections/{id}", response.Headers.Location?.OriginalString);
        Assert.Equal(id, created["id"]!.GetValue<string>());
        Assert.Equal("Postgres", created["kind"]!.GetValue<string>());
        Assert.Equal(Api.ServerAddress, created["server"]!.GetValue<string>());
        Assert.Equal(5432, created["port"]!.GetValue<int>());
        Assert.Equal(_database, created["database"]!.GetValue<string>());
        Assert.Equal(_login, created["login"]!.GetValue<string>());
        Assert.Equal(
            ["id", "kind", "server", "port", "database", "login", "encryption", "passwordSecret"],
            created.AsObject().Select(property => property.Key));

        var read = await GetAsync($"/api/connections/{id}");
        Assert.Equal(created.ToJsonString(), read.ToJsonString());

        var listed = (await GetAsync("/api/connections")).AsArray();
        Assert.Contains(id, Texts(listed, "id"));
        Assert.Equal(Texts(listed, "id").Order(StringComparer.Ordinal), Texts(listed, "id"));

        // The link is there and is the connection's own.
        var link = await Api.Sql.QueryAsync(new GetLinkQuery($"connection_{id}"));
        Assert.Equal(_database, link!.Database);
    }

    [Fact]
    public async Task APortThatIsLeftOutIsTheUsualOneOfTheKind()
    {
        var id = Unique("pg");

        var created = await ReadAsync(
            await Client.PostAsJsonAsync(
                "/api/connections",
                new { id, kind = "Postgres", server = Api.ServerAddress, database = _database, login = _login, password = _password }),
            HttpStatusCode.Created);

        Assert.Equal(5432, created["port"]!.GetValue<int>());
    }

    [Fact]
    public async Task StateSaysTheServerAnswersWhichDatabasesItHasAndThatNothingDisagrees()
    {
        var id = await CreateConnectionAsync();

        var state = await GetAsync($"/api/connections/{id}/state");

        Assert.True(state["reached"]!.GetValue<bool>());
        Assert.Null(state["error"]);
        Assert.Matches(@"^\d+\.\d+", state["version"]!.GetValue<string>());
        Assert.Contains(_database, state["databases"]!.AsArray().Select(name => name!.GetValue<string>()));
        Assert.Empty(state["problems"]!.AsArray());
    }

    [Fact]
    public async Task StateOfAConnectionThatDoesNotReachSaysWhyAndIsNotAnError()
    {
        var id = Unique("pg");
        await ReadAsync(
            await Client.PostAsJsonAsync("/api/connections", Request(id, password: "not-the-password")),
            HttpStatusCode.Created);

        var state = await GetAsync($"/api/connections/{id}/state");

        Assert.False(state["reached"]!.GetValue<bool>());
        Assert.Null(state["version"]);
        Assert.Empty(state["databases"]!.AsArray());
        Assert.Contains("password authentication failed", state["error"]!.GetValue<string>());
        Assert.DoesNotContain("not-the-password", state.ToJsonString());
    }

    [Fact]
    public async Task HowAConnectionIsEncryptedIsSaidWhenItIsMadeAndChangedAndKeptWhenItIsNot()
    {
        var id = Unique("pg");
        var settings = new { server = Api.ServerAddress, port = 5432, database = _database, login = _login };

        // A request that says nothing gets what a connection was before this could be said.
        var made = await ReadAsync(
            await Client.PostAsJsonAsync("/api/connections", Request(id)), HttpStatusCode.Created);
        Assert.Equal("Prefer", made["encryption"]!.GetValue<string>());

        // The server the tests reach offers no encryption, so one that requires it is kept and not reached.
        var required = await ReadAsync(
            await Client.PutAsJsonAsync($"/api/connections/{id}", new { settings.server, settings.port, settings.database, settings.login, encryption = "Require" }),
            HttpStatusCode.OK);
        Assert.Equal("Require", required["encryption"]!.GetValue<string>());
        var state = await ReadAsync(await Client.GetAsync($"/api/connections/{id}/state"), HttpStatusCode.OK);
        Assert.False(state["reached"]!.GetValue<bool>());
        Assert.Contains("server does not support SSL, but SSL was required", state["error"]!.GetValue<string>());
        Assert.Empty(state["problems"]!.AsArray());

        // A change that says nothing of it leaves it as it is, and trying says what it would find.
        var kept = await ReadAsync(await Client.PutAsJsonAsync($"/api/connections/{id}", settings), HttpStatusCode.OK);
        Assert.Equal("Require", kept["encryption"]!.GetValue<string>());
        Assert.Equal("Require", (await ReadAsync(await Client.GetAsync($"/api/connections/{id}"), HttpStatusCode.OK))["encryption"]!.GetValue<string>());
        var tried = await ReadAsync(
            await Client.PostAsJsonAsync(
                "/api/connections?test=true",
                new { kind = "Postgres", settings.server, settings.port, settings.database, settings.login, password = _password, encryption = "VerifyFull" }),
            HttpStatusCode.OK);
        Assert.False(tried["reached"]!.GetValue<bool>());

        // What a connection can only have by other means is not taken.
        await AssertProblemAsync(
            await Client.PutAsJsonAsync($"/api/connections/{id}", new { settings.server, settings.port, settings.database, settings.login, encryption = "Other" }),
            HttpStatusCode.BadRequest,
            "A link is encrypted in one of three ways");
        await AssertProblemAsync(
            await Client.PostAsync(
                "/api/connections",
                new StringContent($$"""{ "id": "{{Unique("pg")}}", "kind": "Postgres", "server": "x", "database": "d", "login": "l", "password": "p", "encryption": "Sometimes" }""", System.Text.Encoding.UTF8, "application/json")),
            HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task PreviewOfCreatingShowsTheRecordAndTheLinkAndMakesNothing()
    {
        var id = Unique("pg");

        var preview = await ReadAsync(
            await Client.PostAsJsonAsync("/api/connections?preview=true", Request(id)), HttpStatusCode.OK);

        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(
            [
                "Insert 1 row into table data_source_registry.connection",
                $"Create link connection_{id} to a PostgreSQL server at {Api.ServerAddress}:5432, database " +
                $"{_database}, as {_login}, encrypted when the server offers it",
            ],
            Texts(preview["steps"], "description"));
        Assert.All(preview["steps"]!.AsArray(), step => Assert.NotEmpty(step!["statements"]!.AsArray()));
        Assert.DoesNotContain(_password, preview.ToJsonString());
        await AssertProblemAsync(await Client.GetAsync($"/api/connections/{id}"), HttpStatusCode.NotFound);
        Assert.Null(await Api.Sql.QueryAsync(new GetLinkQuery($"connection_{id}")));
    }

    [Fact]
    public async Task WhereAConnectionWouldGoCanBeTriedBeforeItHasAnIdAndNothingIsMade()
    {
        var right = await ReadAsync(
            await Client.PostAsJsonAsync("/api/connections?test=true", Request()), HttpStatusCode.OK);
        var wrong = await ReadAsync(
            await Client.PostAsJsonAsync("/api/connections?test=true", Request(password: "not-the-password")),
            HttpStatusCode.OK);

        Assert.True(right["reached"]!.GetValue<bool>());
        Assert.Matches(@"^\d+\.\d+", right["version"]!.GetValue<string>());
        Assert.Contains(_database, right["databases"]!.AsArray().Select(name => name!.GetValue<string>()));
        Assert.Null(right["error"]);
        Assert.False(wrong["reached"]!.GetValue<bool>());
        Assert.Contains("password authentication failed", wrong["error"]!.GetValue<string>());
        Assert.DoesNotContain("not-the-password", wrong.ToJsonString());

        // Not even the link it was tried with is left.
        var relations = await Api.Sql.QueryAsync(new GetRowsQuery(new SqlObjectName("data_source_registry", "connection"), 1)
        {
            Filters = [new SqlFilter(new("login"), SqlFilterOperator.Equal, _login)],
        });
        Assert.Equal(0, relations.TotalRowCount);
    }

    [Theory]
    [InlineData("""{ "id": "ID", "server": "db01", "database": "postgres", "login": "reader", "password": "p" }""", "kind of connection was not given")]
    [InlineData("""{ "id": "PG01", "kind": "Postgres", "server": "db01", "database": "postgres", "login": "reader", "password": "p" }""", "lower-case")]
    [InlineData("""{ "kind": "Postgres", "server": "db01", "database": "postgres", "login": "reader", "password": "p" }""", "lower-case")]
    [InlineData("""{ "id": "ID", "kind": "Postgres", "server": "not a host", "database": "postgres", "login": "reader", "password": "p" }""", "is not a host name or an address")]
    [InlineData("""{ "id": "ID", "kind": "Postgres", "database": "postgres", "login": "reader", "password": "p" }""", "is not a host name or an address")]
    [InlineData("""{ "id": "ID", "kind": "Postgres", "server": "db01", "port": 0, "database": "postgres", "login": "reader", "password": "p" }""", "is not between 1 and 65535")]
    [InlineData("""{ "id": "ID", "kind": "Postgres", "server": "db01", "login": "reader", "password": "p" }""", "The database name ''")]
    [InlineData("""{ "id": "ID", "kind": "Postgres", "server": "db01", "database": "postgres", "password": "p" }""", "The login ''")]
    [InlineData("""{ "id": "ID", "kind": "Postgres", "server": "db01", "database": "postgres", "login": "reader" }""", "The password must be 1 to 1000 characters")]
    [InlineData("""{ "id": "ID", "kind": "Postgres", "server": "db01", "database": "postgres", "login": "reader", "password": "" }""", "The password must be 1 to 1000 characters")]
    [InlineData("""{ "id": "ID", "kind": "Oracle", "server": "db01", "database": "postgres", "login": "reader", "password": "p" }""", null)]
    [InlineData("""{ "id": "ID", "kind": 0, "server": "db01", "database": "postgres", "login": "reader", "password": "p" }""", null)]
    public async Task AConnectionThatBreaksARuleIsABadRequestAndIsNotMade(string body, string? detailContains)
    {
        var id = Unique("pg");
        var json = body.Replace("\"ID\"", $"\"{id}\"");

        foreach (var path in new[] { "/api/connections?preview=true", "/api/connections" })
        {
            var response = await Client.PostAsync(path, new StringContent(json, Encoding.UTF8, "application/json"));

            await AssertProblemAsync(response, HttpStatusCode.BadRequest, detailContains);
        }

        await AssertProblemAsync(await Client.GetAsync($"/api/connections/{id}"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task CreatingAConnectionThatExistsIsAConflict()
    {
        var id = await CreateConnectionAsync();

        await AssertProblemAsync(
            await Client.PostAsJsonAsync("/api/connections", Request(id)), HttpStatusCode.Conflict, "already exists");
    }

    [Fact]
    public async Task AConnectionThatDoesNotExistIsNotFound()
    {
        var id = Unique("missing");
        var change = new { server = "db01", database = "postgres", login = "reader" };

        await AssertProblemAsync(await Client.GetAsync($"/api/connections/{id}"), HttpStatusCode.NotFound, id);
        await AssertProblemAsync(await Client.GetAsync($"/api/connections/{id}/state"), HttpStatusCode.NotFound);
        await AssertProblemAsync(await Client.PutAsJsonAsync($"/api/connections/{id}", change), HttpStatusCode.NotFound);
        await AssertProblemAsync(
            await Client.PutAsJsonAsync($"/api/connections/{id}?preview=true", change), HttpStatusCode.NotFound);
        await AssertProblemAsync(await Client.DeleteAsync($"/api/connections/{id}"), HttpStatusCode.NotFound);
        await AssertProblemAsync(await Client.DeleteAsync($"/api/connections/{id}?preview=true"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AConnectionIsRepointedAndKeepsItsPasswordUnlessGivenANewOne()
    {
        var (_, _, other) = await CreateOtherDatabaseAsync();
        var id = await CreateConnectionAsync();
        var repointed = new { server = Api.ServerAddress, port = 5432, database = other, login = _login };

        var preview = await ReadAsync(
            await Client.PutAsJsonAsync($"/api/connections/{id}?preview=true", repointed), HttpStatusCode.OK);
        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.EndsWith("keeping its password", preview["steps"]![1]!["description"]!.GetValue<string>());
        Assert.Equal(_database, (await GetAsync($"/api/connections/{id}"))["database"]!.GetValue<string>());

        var changed = await ReadAsync(await Client.PutAsJsonAsync($"/api/connections/{id}", repointed), HttpStatusCode.OK);
        Assert.Equal(other, changed["database"]!.GetValue<string>());
        Assert.Equal(changed.ToJsonString(), (await GetAsync($"/api/connections/{id}")).ToJsonString());
        Assert.True((await GetAsync($"/api/connections/{id}/state"))["reached"]!.GetValue<bool>());

        await ReadAsync(
            await Client.PutAsJsonAsync(
                $"/api/connections/{id}",
                new { server = Api.ServerAddress, port = 5432, database = other, login = _login, password = "not-the-password" }),
            HttpStatusCode.OK);
        var state = await GetAsync($"/api/connections/{id}/state");
        Assert.False(state["reached"]!.GetValue<bool>());
        Assert.Empty(state["problems"]!.AsArray());
    }

    [Fact]
    public async Task AChangeThatBreaksARuleIsABadRequestAndChangesNothing()
    {
        var id = await CreateConnectionAsync();

        await AssertProblemAsync(
            await Client.PutAsJsonAsync(
                $"/api/connections/{id}", new { server = "not a host", database = _database, login = _login }),
            HttpStatusCode.BadRequest,
            "is not a host name or an address");
        await AssertProblemAsync(
            await Client.PutAsJsonAsync(
                $"/api/connections/{id}",
                new { server = Api.ServerAddress, database = _database, login = _login, password = "" }),
            HttpStatusCode.BadRequest,
            "The password must be");

        Assert.Equal(Api.ServerAddress, (await GetAsync($"/api/connections/{id}"))["server"]!.GetValue<string>());
        Assert.True((await GetAsync($"/api/connections/{id}/state"))["reached"]!.GetValue<bool>());
    }

    [Fact]
    public async Task DroppingAConnectionCanBePreviewedAndThenRemovesItWithItsLink()
    {
        var id = await CreateConnectionAsync();

        var preview = await ReadAsync(await Client.DeleteAsync($"/api/connections/{id}?preview=true"), HttpStatusCode.OK);
        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(
            [$"Drop link connection_{id} if it exists", "Delete the rows filtered on id of table data_source_registry.connection"],
            Texts(preview["steps"], "description"));
        await GetAsync($"/api/connections/{id}");

        Assert.Equal(HttpStatusCode.NoContent, (await Client.DeleteAsync($"/api/connections/{id}")).StatusCode);

        await AssertProblemAsync(await Client.GetAsync($"/api/connections/{id}"), HttpStatusCode.NotFound);
        Assert.Null(await Api.Sql.QueryAsync(new GetLinkQuery($"connection_{id}")));
    }

    [Fact]
    public async Task AConnectionThatSomethingStillReadsThroughIsNotDropped()
    {
        var id = await CreateConnectionAsync();
        var schema = Unique("through");
        await Api.Sql.ExecuteAsync(new CreateSchemaCommand(schema));
        await Api.ExecuteAsync(
            $"""
            CREATE FOREIGN TABLE "{schema}".items (id integer, label text)
            SERVER "connection_{id}" OPTIONS (schema_name 'public', table_name 'items')
            """);

        var preview = await ReadAsync(await Client.DeleteAsync($"/api/connections/{id}?preview=true"), HttpStatusCode.OK);
        Assert.False(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(
            $"Link connection_{id} cannot be dropped because something still reads through it.",
            preview["failureReason"]!.GetValue<string>());

        await AssertProblemAsync(
            await Client.DeleteAsync($"/api/connections/{id}"), HttpStatusCode.Conflict, "something still reads through it");
        Assert.True((await GetAsync($"/api/connections/{id}/state"))["reached"]!.GetValue<bool>());
    }

    [Fact]
    public async Task NoAnswerAndNoLogHoldsThePassword()
    {
        var secret = $"secret-{Guid.NewGuid():N}";
        var id = Unique("pg");
        var bodies = new List<string>();
        async Task SendAsync(Task<HttpResponseMessage> request) =>
            bodies.Add(await (await request).Content.ReadAsStringAsync());

        // Making, trying, previewing, reading, changing, and failing, each with the password in the request.
        await SendAsync(Client.PostAsJsonAsync("/api/connections?test=true", Request(id, secret)));
        await SendAsync(Client.PostAsJsonAsync("/api/connections?preview=true", Request(id, secret)));
        await SendAsync(Client.PostAsJsonAsync("/api/connections", Request(id, secret)));
        await SendAsync(Client.PostAsJsonAsync("/api/connections", Request(id, secret)));
        await SendAsync(Client.PostAsJsonAsync("/api/connections", Request("NOT_AN_ID", secret)));
        await SendAsync(Client.GetAsync($"/api/connections/{id}"));
        await SendAsync(Client.GetAsync($"/api/connections/{id}/state"));
        await SendAsync(Client.GetAsync("/api/connections"));
        var change = new { server = Api.ServerAddress, port = 5432, database = _database, login = _login, password = secret };
        await SendAsync(Client.PutAsJsonAsync($"/api/connections/{id}?preview=true", change));
        await SendAsync(Client.PutAsJsonAsync($"/api/connections/{id}", change));
        await SendAsync(Client.PutAsJsonAsync($"/api/connections/{Unique("missing")}", change));
        await SendAsync(Client.PostAsync(
            "/api/connections",
            new StringContent($$"""{ "id": "{{id}}", "kind": "Postgres", "password": "{{secret}}", "port": "not a number" }""", Encoding.UTF8, "application/json")));
        await SendAsync(Client.DeleteAsync($"/api/connections/{id}?preview=true"));
        await SendAsync(Client.DeleteAsync($"/api/connections/{id}"));

        Assert.Equal(14, bodies.Count);
        Assert.All(bodies, body => Assert.DoesNotContain(secret, body));
        Assert.DoesNotContain(secret, await Api.ReadServerLogAsync());
    }

    [Fact]
    public async Task EveryEndpointSaysTheDatabaseIsNotSetUpUntilItIs()
    {
        await using var own = await Api.StartApiAsync(await Api.CreateDatabaseAsync());

        foreach (var response in new[]
        {
            await own.Client.GetAsync("/api/connections"),
            await own.Client.PostAsJsonAsync("/api/connections", Request("pg01")),
            await own.Client.PostAsJsonAsync("/api/connections?preview=true", Request("pg01")),
            await own.Client.GetAsync("/api/connections/pg01"),
            await own.Client.GetAsync("/api/connections/pg01/state"),
            await own.Client.DeleteAsync("/api/connections/pg01"),
        })
        {
            var problem = await ReadAsync(response, HttpStatusCode.Conflict);
            Assert.Equal("database-not-set-up", problem["code"]!.GetValue<string>());
            Assert.Equal(
                "The database is not set up for this yet: table 'data_source_registry.connection' is missing. " +
                "It is created when the database is set up. That is done on the Administration page.",
                problem["detail"]!.GetValue<string>());
        }
    }

    [Fact]
    public async Task AConnectionOfAKindThatIsNotEnabledIsRefusedAndSaysWhy()
    {
        await using var own = await Api.StartApiAsync(await Api.CreateDatabaseAsync());
        await ReadAsync(await own.Client.PostAsync("/api/administration/database/setup", null), HttpStatusCode.OK);
        const string reason =
            "A link to a PostgreSQL server cannot be made here. The extension postgres_fdw is not installed in " +
            "this database.";

        foreach (var path in new[] { "/api/connections", "/api/connections?test=true" })
        {
            var problem = await ReadAsync(await own.Client.PostAsJsonAsync(path, Request("pg01")), HttpStatusCode.Conflict);
            Assert.Equal(reason, problem["detail"]!.GetValue<string>());
        }

        var preview = await ReadAsync(
            await own.Client.PostAsJsonAsync("/api/connections?preview=true", Request("pg01")), HttpStatusCode.OK);
        Assert.False(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(reason, preview["failureReason"]!.GetValue<string>());
        Assert.Empty((await ReadAsync(await own.Client.GetAsync("/api/connections"), HttpStatusCode.OK)).AsArray());
    }

    private Task<(string Login, string LoginPassword, string Database)> CreateOtherDatabaseAsync() =>
        CreateDatabaseForAsync(_login);

    /// <summary>Another database on the server that the test's login may read.</summary>
    private async Task<(string Login, string LoginPassword, string Database)> CreateDatabaseForAsync(string login)
    {
        var database = Unique("remote");
        await Api.ExecuteAsync($"CREATE DATABASE \"{database}\"");
        return (login, _password, database);
    }
}
