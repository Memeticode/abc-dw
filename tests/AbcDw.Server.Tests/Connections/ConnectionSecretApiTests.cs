using System.Net;
using System.Net.Http.Json;
using Npgsql;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// That nothing the API answers gives a connection's password away, or what the database
/// keeps of its own logins: not the answers about the connection, not a preview, not an
/// error, and not the catalog of the database, which a source cannot be pointed at.
/// </summary>
/// <remarks>
/// The database keeps a link's password where the login that made the link can read it back,
/// so a way to read the catalog through the API would be a way to read every password.
/// </remarks>
public sealed class ConnectionSecretApiTests(ApiFixture api) : ApiTests(api), IAsyncLifetime
{
    private string _login = "";
    private string _password = "";
    private string _connection = "";
    private string _source = "";

    public async ValueTask InitializeAsync()
    {
        (_login, _password, _) = await Api.CreateServerToConnectToAsync();
        await ReadAsync(
            await Client.PostAsync("/api/administration/database/connection-kinds/Postgres/enable", null),
            HttpStatusCode.OK);
        _connection = Unique("pg");
        await ReadAsync(await Client.PostAsJsonAsync("/api/connections", Settings(_connection)), HttpStatusCode.Created);

        // A source that reads this database, whose catalog is where the password is kept.
        _source = Unique("src");
        await ReadAsync(await Client.PostAsJsonAsync("/api/data-sources", new { id = _source }), HttpStatusCode.Created);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private object Settings(string? id = null, string? password = null) => new
    {
        id,
        kind = "Postgres",
        server = Api.ServerAddress,
        port = 5432,
        database = "postgres",
        login = _login,
        password = password ?? _password,
    };

    /// <summary>Checks that an answer does not hold the password, whatever else it says.</summary>
    private async Task<string> AssertKeepsTheSecretAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(_password, body);
        return body;
    }

    [Fact]
    public async Task ThePasswordIsInTheDatabaseWhichIsWhyTheCatalogMustNotBeReadable()
    {
        // What makes the rest of these tests matter: the login can read its own password back.
        await using var database = new NpgsqlConnection(Api.ConnectionString);
        await database.OpenAsync();
        await using var read = new NpgsqlCommand(
            "SELECT umoptions::text FROM pg_user_mappings WHERE srvname = @link", database);
        read.Parameters.AddWithValue("link", DataConnection.LinkOf(_connection));

        Assert.Contains(_password, (string?)await read.ExecuteScalarAsync());
    }

    [Fact]
    public async Task NoAnswerAboutAConnectionHoldsItsPassword()
    {
        await AssertKeepsTheSecretAsync(await Client.GetAsync($"/api/connections/{_connection}"));
        await AssertKeepsTheSecretAsync(await Client.GetAsync("/api/connections"));
        await AssertKeepsTheSecretAsync(await Client.GetAsync($"/api/connections/{_connection}/state"));

        // Nor what answers a request that carried it: made, previewed, changed, or tried.
        await AssertKeepsTheSecretAsync(await Client.PostAsJsonAsync("/api/connections", Settings(Unique("pg"))));
        await AssertKeepsTheSecretAsync(await Client.PostAsJsonAsync("/api/connections?preview=true", Settings(Unique("pg"))));
        await AssertKeepsTheSecretAsync(await Client.PutAsJsonAsync($"/api/connections/{_connection}", Settings()));
        await AssertKeepsTheSecretAsync(await Client.PutAsJsonAsync($"/api/connections/{_connection}?preview=true", Settings()));
        await AssertKeepsTheSecretAsync(await Client.PostAsJsonAsync("/api/connections?test=true", Settings()));

        // Nor a refusal: one that is already there, and one whose password is not right.
        var taken = await Client.PostAsJsonAsync("/api/connections", Settings(_connection));
        Assert.Equal(HttpStatusCode.Conflict, taken.StatusCode);
        await AssertKeepsTheSecretAsync(taken);
        var wrong = _password + "-not-it";
        var tried = await (await Client.PostAsJsonAsync("/api/connections?test=true", Settings(password: wrong))).Content.ReadAsStringAsync();
        Assert.DoesNotContain(wrong, tried);
    }

    [Theory]
    [InlineData("pg_catalog", "pg_user_mappings")]
    [InlineData("pg_catalog", "pg_user_mapping")]
    [InlineData("information_schema", "user_mapping_options")]
    [InlineData("pg_catalog", "pg_shadow")]
    [InlineData("pg_catalog", "pg_authid")]
    [InlineData("pg_catalog", "pg_stat_activity")]
    [InlineData("pg_catalog", "pg_settings")]
    [InlineData("pg_toast", "pg_toast_1255")]
    public async Task ASourceCannotBePointedAtTheCatalogOfTheDatabase(string schema, string name)
    {
        foreach (var part in new[] { "columns", "constraints", "indexes", "rows" })
        {
            var response = await Client.GetAsync($"/api/data-sources/{_source}/relations/{schema}/{name}/{part}");

            await AssertProblemAsync(
                response, HttpStatusCode.BadRequest, $"{schema}.{name} is in a schema the database keeps for itself");
        }

        var registered = await Client.PostAsJsonAsync(
            $"/api/data-sources/{_source}/datasets",
            new { id = "kept", backingRelation = new { schema, name }, columns = Array.Empty<string>() });
        await AssertProblemAsync(registered, HttpStatusCode.BadRequest, "is in a schema the database keeps for itself");
        var previewed = await Client.PostAsJsonAsync(
            $"/api/data-sources/{_source}/datasets?preview=true",
            new { id = "kept", backingRelation = new { schema, name }, columns = Array.Empty<string>() });
        await AssertProblemAsync(previewed, HttpStatusCode.BadRequest, "is in a schema the database keeps for itself");
    }

    [Fact]
    public async Task ASourceOnAnotherServerCannotBePointedAtThatServersCatalogEither()
    {
        var linked = Unique("src");
        await ReadAsync(
            await Client.PostAsJsonAsync(
                "/api/data-sources", new { id = linked, connectionId = _connection, database = "postgres" }),
            HttpStatusCode.Created);

        foreach (var part in new[] { "columns", "constraints", "indexes", "rows" })
        {
            await AssertProblemAsync(
                await Client.GetAsync($"/api/data-sources/{linked}/relations/pg_catalog/pg_roles/{part}"),
                HttpStatusCode.BadRequest,
                "pg_catalog.pg_roles is in a schema the database keeps for itself");
        }

        await AssertProblemAsync(
            await Client.PostAsJsonAsync(
                $"/api/data-sources/{linked}/datasets",
                new { id = "roles", backingRelation = new { schema = "pg_catalog", name = "pg_roles" }, columns = new[] { "rolname" } }),
            HttpStatusCode.BadRequest,
            "is in a schema the database keeps for itself");
    }

    [Theory]
    [InlineData("SELECT srvname::text AS server, umoptions::text AS options FROM pg_user_mappings")]
    [InlineData("SELECT option_name::text AS name, option_value::text AS value FROM information_schema.user_mapping_options")]
    [InlineData("SELECT (SELECT string_agg(umoptions::text, ';') FROM pg_catalog.pg_user_mappings) AS options")]
    [InlineData("SELECT usename::text AS login, passwd AS hash FROM pg_shadow")]
    public async Task SqlThatReadsTheCatalogIsRefusedBeforeItIsRun(string sql)
    {
        foreach (var path in new[] { "/api/transformations/inspect", "/api/transformations/inspect/rows" })
        {
            var response = await Client.PostAsJsonAsync(path, new { sql });

            var body = await AssertKeepsTheSecretAsync(response);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Contains("which is not a registered dataset, a reference, or the table of", body);
            Assert.DoesNotContain("SCRAM-SHA-256", body);
        }
    }

    // SQL that names nothing it may not read can still call a function that runs SQL of its
    // own. It is run as the engineer's role, so what such a function reads is what that role
    // may read: neither the password the database keeps for a link, nor a table of AbcDw's own.
    [Theory]
    [InlineData("SELECT query_to_xml($q$SELECT umoptions::text AS o FROM pg_user_mappings$q$, true, false, $e$$e$)::text AS leaked", false)]
    [InlineData("SELECT query_to_xml($q$SELECT option_value AS o FROM information_schema.user_mapping_options$q$, true, false, $e$$e$)::text AS leaked", false)]
    [InlineData("SELECT query_to_xml($q$SELECT password_hash FROM access_registry.user_password$q$, true, false, $e$$e$)::text AS leaked", true)]
    [InlineData("SELECT query_to_xml($q$SELECT login FROM data_source_registry.connection$q$, true, false, $e$$e$)::text AS leaked", true)]
    [InlineData("SELECT query_to_xml($q$SELECT sealed_value FROM deployment_registry.secret$q$, true, false, $e$$e$)::text AS leaked", true)]
    [InlineData("SELECT set_config('role', 'none', true) AS was, query_to_xml($q$SELECT umoptions::text AS o FROM pg_user_mappings$q$, true, false, $e$$e$)::text AS leaked", true)]
    [InlineData("SELECT table_to_xml('access_registry.user_password'::regclass, true, false, '')::text AS leaked", true)]
    [InlineData("SELECT pg_read_file('/etc/passwd') AS leaked", true)]
    public async Task SqlThatCallsAFunctionWhichRunsSqlOfItsOwnReadsNothingTheEngineersRoleMayNot(string sql, bool isRefused)
    {
        // The login the API connects with can read all of it, which is what the SQL is after.
        Assert.Contains(_password, await Api.ScalarAsync(
            "SELECT query_to_xml($q$SELECT umoptions::text AS o FROM pg_user_mappings$q$, true, false, $e$$e$)::text") ?? "");

        var response = await Client.PostAsJsonAsync("/api/transformations/inspect/rows", new { sql });

        var body = await AssertKeepsTheSecretAsync(response);
        Assert.DoesNotContain(_login, body);
        Assert.DoesNotContain("pbkdf2", body);
        if (isRefused)
        {
            // By the database, as the role, or by AbcDw before that, for what the SQL names outright.
            Assert.True(response.StatusCode == HttpStatusCode.Conflict, body);
            Assert.Matches("permission denied|cannot set parameter|which is not a registered dataset", body);
        }
        else
        {
            // What it may ask of the catalog it is answered, without what only the login is told.
            Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        }
    }
}
