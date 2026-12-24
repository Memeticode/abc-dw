using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// The deployment's secrets through the API: kept encrypted and never answered, named by
/// connections in place of a typed password, and handed on when they are given another value.
/// A deployment has one store of secrets, so each test runs an API over a database of its own.
/// </summary>
public sealed class SecretApiTests(ApiFixture api) : ApiTests(api), IDisposable
{
    private const string Path = "/api/administration/secrets";

    private readonly string _folder = Directory.CreateTempSubdirectory("abcdw-secrets-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>An API over a database of its own that has been set up, with what it is given for its secrets.</summary>
    private async Task<(TestApi Api, string ConnectionString)> StartAsync(SecretStoreSettings? secrets)
    {
        var connectionString = await Api.CreateDatabaseAsync();
        var own = await Api.StartApiAsync(connectionString, secrets);
        await ReadAsync(await own.Client.PostAsync("/api/administration/database/setup", null), HttpStatusCode.OK);
        return (own, connectionString);
    }

    private SecretStoreSettings WithKey(SecretKey? key = null) =>
        new() { Key = key ?? SecretKey.Create(), Provided = new ProvidedSecrets(_folder) };

    private static string[] Names(JsonNode listing) =>
        listing["secrets"]!.AsArray().Select(secret => secret!["name"]!.GetValue<string>()).ToArray();

    /// <summary>Everything the database holds in a table of AbcDw's, as text, for what must not be in it.</summary>
    private static async Task<string> DumpAsync(string connectionString, string table)
    {
        await using var database = new NpgsqlConnection(connectionString);
        await database.OpenAsync();
        await using var read = new NpgsqlCommand(
            $"SELECT COALESCE(string_agg(row_to_json(t)::text || encode(convert_to(row_to_json(t)::text, 'UTF8'), 'escape'), E'\\n'), '') FROM {table} t",
            database);
        return (string)(await read.ExecuteScalarAsync())!;
    }

    [Fact]
    public async Task ASecretIsKeptEncryptedListedWithoutItsValueAndNoAnswerHoldsIt()
    {
        var key = SecretKey.Create();
        var (own, connectionString) = await StartAsync(WithKey(key));
        await using var disposal = own;
        const string value = "S3cret-pässword!";

        var empty = await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK);
        Assert.True(empty["canKeep"]!.GetValue<bool>());
        Assert.Equal(key.Id, empty["keyId"]!.GetValue<string>());
        Assert.Equal(_folder, empty["providedDirectory"]!.GetValue<string>());
        Assert.Empty(empty["secrets"]!.AsArray());

        var previewed = await own.Client.PutAsJsonAsync($"{Path}/erp_reader?preview=true", new { value });
        var kept = await own.Client.PutAsJsonAsync(
            $"{Path}/erp_reader", new { value, description = "The login the ERP is read with.", comment = "First set" });
        var listed = await own.Client.GetAsync(Path);

        var secret = await ReadAsync(kept, HttpStatusCode.OK);
        Assert.Equal(
            ["name", "origin", "description", "changedAt", "changedBy", "isUnderCurrentKey", "usedBy", "usedBySignInMethods", "usedByAgent"],
            secret.AsObject().Select(property => property.Key));
        Assert.Equal("erp_reader", secret["name"]!.GetValue<string>());
        Assert.Equal("Kept", secret["origin"]!.GetValue<string>());
        Assert.Equal("The login the ERP is read with.", secret["description"]!.GetValue<string>());
        Assert.True(secret["isUnderCurrentKey"]!.GetValue<bool>());
        Assert.Empty(secret["usedBy"]!.AsArray());
        Assert.False(secret["usedByAgent"]!.GetValue<bool>());
        Assert.Equal(["erp_reader"], Names(await ReadAsync(listed, HttpStatusCode.OK)));

        // No answer holds the value: not the preview, the answer to keeping it, the list, or a refusal.
        var preview = await ReadAsync(previewed, HttpStatusCode.OK);
        Assert.Equal(
            ["Insert or update 1 row in table deployment_registry.secret, matched on its key"],
            preview["steps"]!.AsArray().Select(step => step!["description"]!.GetValue<string>()));
        var refused = await own.Client.PutAsJsonAsync($"{Path}/Not%20A%20Name", new { value });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        foreach (var response in new[] { previewed, kept, listed, refused })
        {
            Assert.DoesNotContain(value, await response.Content.ReadAsStringAsync());
            Assert.DoesNotContain("S3cret", await response.Content.ReadAsStringAsync());
        }

        // Nor does the database: what it holds is what the key made of it.
        var held = await DumpAsync(connectionString, "deployment_registry.secret");
        Assert.Contains("erp_reader", held);
        Assert.DoesNotContain(value, held);
        Assert.DoesNotContain("S3cret", held);
        Assert.Equal(value, (await new SecretStore(own.Sql, WithKey(key)).GetAsync("erp_reader")).Reveal());

        // Stopped being kept, it is gone.
        var deleting = await ReadAsync(await own.Client.DeleteAsync($"{Path}/erp_reader?preview=true"), HttpStatusCode.OK);
        Assert.True(deleting["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(HttpStatusCode.NoContent, (await own.Client.DeleteAsync($"{Path}/erp_reader")).StatusCode);
        Assert.Empty(Names(await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK)));
        await AssertProblemAsync(await own.Client.DeleteAsync($"{Path}/erp_reader"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ADeploymentWithoutAKeyKeepsNoSecretAndStoresNothingOfOneThatIsSent()
    {
        var (own, connectionString) = await StartAsync(null);
        await using var disposal = own;

        var listing = await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK);
        Assert.False(listing["canKeep"]!.GetValue<bool>());
        Assert.Null(listing["keyId"]);
        Assert.Null(listing["providedDirectory"]);

        foreach (var path in new[] { $"{Path}/erp_reader", $"{Path}/erp_reader?preview=true" })
        {
            var refused = await own.Client.PutAsJsonAsync(path, new { value = "never-to-be-stored" });

            await AssertProblemAsync(
                refused, HttpStatusCode.Conflict, "This deployment has no key to encrypt secrets with, so it keeps none.");
            Assert.DoesNotContain("never-to-be-stored", await refused.Content.ReadAsStringAsync());
        }

        Assert.Equal("", await DumpAsync(connectionString, "deployment_registry.secret"));
        await AssertProblemAsync(await own.Client.PostAsync($"{Path}/seal-again", null), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task AConnectionSignsInWithASecretThatIsNamedAndFollowsItWhenItIsGivenAnotherValue()
    {
        var (login, password, database) = await Api.CreateServerToConnectToAsync();
        var (own, connectionString) = await StartAsync(WithKey());
        await using var disposal = own;
        await ReadAsync(
            await own.Client.PostAsync("/api/administration/database/connection-kinds/Postgres/enable", null), HttpStatusCode.OK);
        await ReadAsync(await own.Client.PutAsJsonAsync($"{Path}/erp_reader", new { value = password }), HttpStatusCode.OK);
        object Settings(string? id, object? extra = null) => new
        {
            id, kind = "Postgres", server = Api.ServerAddress, port = 5432, database = "postgres", login, passwordSecret = "erp_reader",
        };

        // Trying and previewing read the secret too, and make nothing.
        var tried = await ReadAsync(await own.Client.PostAsJsonAsync("/api/connections?test=true", Settings(null)), HttpStatusCode.OK);
        Assert.True(tried["reached"]!.GetValue<bool>(), tried["error"]?.ToString());
        var made = await own.Client.PostAsJsonAsync("/api/connections", Settings("erp"));
        var connection = await ReadAsync(made, HttpStatusCode.Created);
        Assert.Equal("erp_reader", connection["passwordSecret"]!.GetValue<string>());
        Assert.DoesNotContain(password, await made.Content.ReadAsStringAsync());
        Assert.True((await ReadAsync(await own.Client.GetAsync("/api/connections/erp/state"), HttpStatusCode.OK))["reached"]!.GetValue<bool>());
        await ReadAsync(
            await own.Client.PostAsJsonAsync("/api/data-sources", new { id = "erp_db", connectionId = "erp", database }), HttpStatusCode.Created);

        // The secret says which connections sign in with it, and is not taken away while one does.
        var listing = await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK);
        Assert.Equal(["erp"], listing["secrets"]![0]!["usedBy"]!.AsArray().Select(id => id!.GetValue<string>()));
        await AssertProblemAsync(
            await own.Client.DeleteAsync($"{Path}/erp_reader"),
            HttpStatusCode.Conflict,
            "Secret 'erp_reader' is what connection 'erp' signs in with. Give it another password first.");

        // Neither the record of the connection nor that of the secret holds the password.
        Assert.DoesNotContain(password, await DumpAsync(connectionString, "data_source_registry.connection"));
        Assert.DoesNotContain(password, await DumpAsync(connectionString, "deployment_registry.secret"));

        // The login gets another password where it lives. The secret is given it, and the
        // connection and its source's link get in again, all in the one change.
        var rotated = $"rotated-{password}";
        await Api.ExecuteAsync($"ALTER ROLE \"{login}\" PASSWORD '{rotated}'");
        Assert.False((await ReadAsync(await own.Client.GetAsync("/api/connections/erp/state"), HttpStatusCode.OK))["reached"]!.GetValue<bool>());
        var preview = await ReadAsync(
            await own.Client.PutAsJsonAsync($"{Path}/erp_reader?preview=true", new { value = rotated }), HttpStatusCode.OK);
        Assert.Equal(3, preview["steps"]!.AsArray().Count);
        Assert.DoesNotContain(rotated, preview.ToJsonString());
        await ReadAsync(await own.Client.PutAsJsonAsync($"{Path}/erp_reader", new { value = rotated }), HttpStatusCode.OK);
        Assert.True((await ReadAsync(await own.Client.GetAsync("/api/connections/erp/state"), HttpStatusCode.OK))["reached"]!.GetValue<bool>());
        Assert.True((await ReadAsync(await own.Client.GetAsync("/api/data-sources/erp_db/state"), HttpStatusCode.OK))["reached"]!.GetValue<bool>());

        // A typed password in its place frees the secret, which can then be taken away.
        var typed = await ReadAsync(
            await own.Client.PutAsJsonAsync(
                "/api/connections/erp", new { server = Api.ServerAddress, port = 5432, database = "postgres", login, password = rotated }),
            HttpStatusCode.OK);
        Assert.Null(typed["passwordSecret"]);
        Assert.Equal(HttpStatusCode.NoContent, (await own.Client.DeleteAsync($"{Path}/erp_reader")).StatusCode);
        Assert.DoesNotContain(rotated, await Api.ReadServerLogAsync());
    }

    [Fact]
    public async Task ASecretTheDeploymentIsGivenAsAFileIsNamedTheSameWayAndTakenAgainWhenAsked()
    {
        var (login, password, _) = await Api.CreateServerToConnectToAsync();
        File.WriteAllText(System.IO.Path.Combine(_folder, "warehouse_reader"), password + "\n");
        var (own, connectionString) = await StartAsync(new SecretStoreSettings { Provided = new ProvidedSecrets(_folder) });
        await using var disposal = own;
        await ReadAsync(
            await own.Client.PostAsync("/api/administration/database/connection-kinds/Postgres/enable", null), HttpStatusCode.OK);

        // It is listed as given, on a deployment that keeps none itself, and cannot be changed here.
        var listing = await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK);
        Assert.False(listing["canKeep"]!.GetValue<bool>());
        Assert.Equal("Provided", listing["secrets"]![0]!["origin"]!.GetValue<string>());
        Assert.Null(listing["secrets"]![0]!["isUnderCurrentKey"]);
        await AssertProblemAsync(await own.Client.DeleteAsync($"{Path}/warehouse_reader"), HttpStatusCode.Conflict, "from outside");

        await ReadAsync(
            await own.Client.PostAsJsonAsync("/api/connections", new
            {
                id = "wh", kind = "Postgres", server = Api.ServerAddress, port = 5432, database = "postgres", login, passwordSecret = "warehouse_reader",
            }),
            HttpStatusCode.Created);
        Assert.True((await ReadAsync(await own.Client.GetAsync("/api/connections/wh/state"), HttpStatusCode.OK))["reached"]!.GetValue<bool>());
        Assert.DoesNotContain(password, await DumpAsync(connectionString, "data_source_registry.connection"));

        // Whoever runs the deployment gives the login another password and writes it to the
        // file. AbcDw does not see that happen: the connection takes the secret again when told to.
        var rotated = $"rotated-{password}";
        await Api.ExecuteAsync($"ALTER ROLE \"{login}\" PASSWORD '{rotated}'");
        File.WriteAllText(System.IO.Path.Combine(_folder, "warehouse_reader"), rotated);
        Assert.False((await ReadAsync(await own.Client.GetAsync("/api/connections/wh/state"), HttpStatusCode.OK))["reached"]!.GetValue<bool>());
        var applied = await own.Client.PostAsync("/api/connections/wh/apply-secret", null);
        await ReadAsync(applied, HttpStatusCode.OK);
        Assert.DoesNotContain(rotated, await applied.Content.ReadAsStringAsync());
        Assert.True((await ReadAsync(await own.Client.GetAsync("/api/connections/wh/state"), HttpStatusCode.OK))["reached"]!.GetValue<bool>());
    }

    [Fact]
    public async Task AConnectionIsNotMadeWithASecretThatIsNotThereNorWithBothASecretAndATypedPassword()
    {
        var (own, _) = await StartAsync(WithKey());
        await using var disposal = own;
        await ReadAsync(
            await own.Client.PostAsync("/api/administration/database/connection-kinds/Postgres/enable", null), HttpStatusCode.OK);
        await ReadAsync(await own.Client.PutAsJsonAsync($"{Path}/erp_reader", new { value = "s3cret" }), HttpStatusCode.OK);
        object Settings(string? secret, string? typed) => new
        {
            id = "erp", kind = "Postgres", server = Api.ServerAddress, port = 5432, database = "postgres", login = "reader",
            passwordSecret = secret, password = typed,
        };

        foreach (var path in new[] { "/api/connections", "/api/connections?preview=true", "/api/connections?test=true" })
        {
            await AssertProblemAsync(
                await own.Client.PostAsJsonAsync(path, Settings("no_such_secret", null)),
                HttpStatusCode.Conflict,
                "There is no secret named 'no_such_secret'.");
            await AssertProblemAsync(
                await own.Client.PostAsJsonAsync(path, Settings("erp_reader", "typed-as-well")),
                HttpStatusCode.BadRequest,
                "A connection signs in with a password that is typed, or with a secret that is named, and not with both.");
        }

        await AssertProblemAsync(await own.Client.GetAsync("/api/connections/erp"), HttpStatusCode.NotFound);
        await AssertProblemAsync(
            await own.Client.PostAsync("/api/connections/erp/apply-secret", null), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task TheSecretTheAgentNamesSaysSoAndIsNotTakenAwayWhileItDoes()
    {
        const string agent = "/api/administration/agent";
        var connectionString = await Api.CreateDatabaseAsync();
        await using var own = await Api.StartApiAsync(
            connectionString, WithKey(), agent: new ScriptedAgentProvider(AgentProviderKind.Claude));
        await ReadAsync(await own.Client.PostAsync("/api/administration/database/setup", null), HttpStatusCode.OK);
        foreach (var name in new[] { "claude_key", "other_key" })
        {
            await ReadAsync(await own.Client.PutAsJsonAsync($"{Path}/{name}", new { value = "sk-ant-s3cret" }), HttpStatusCode.OK);
        }

        object Naming(string secret) =>
            new { providers = new[] { new { kind = "Claude", secret, models = new[] { "claude-opus-5-5" } } } };
        bool[] UsedByAgent(JsonNode listing) =>
            listing["secrets"]!.AsArray().Select(secret => secret!["usedByAgent"]!.GetValue<bool>()).ToArray();

        // Named by the agent's settings, offered or not, the secret says so and stays.
        await ReadAsync(await own.Client.PutAsJsonAsync(agent, Naming("claude_key")), HttpStatusCode.OK);
        Assert.Equal(new[] { true, false }, UsedByAgent(await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK)));
        foreach (var path in new[] { $"{Path}/claude_key?preview=true", $"{Path}/claude_key" })
        {
            await AssertProblemAsync(
                await own.Client.DeleteAsync(path),
                HttpStatusCode.Conflict,
                "Secret 'claude_key' holds the key a provider of the agent lets the deployment in with. Give that " +
                "provider another secret first, under Agents.");
        }

        // Given another value, it is the key of the next request: nothing else holds a copy.
        var changed = await ReadAsync(
            await own.Client.PutAsJsonAsync($"{Path}/claude_key", new { value = "sk-ant-another" }), HttpStatusCode.OK);
        Assert.True(changed["usedByAgent"]!.GetValue<bool>());

        // The agent names another, and the first can go.
        await ReadAsync(await own.Client.PutAsJsonAsync(agent, Naming("other_key")), HttpStatusCode.OK);
        Assert.Equal(new[] { false, true }, UsedByAgent(await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK)));
        Assert.Equal(HttpStatusCode.NoContent, (await own.Client.DeleteAsync($"{Path}/claude_key")).StatusCode);

        // A database that was set up before the agent's settings were kept lists its secrets as it did, and lets them go.
        await Api.ExecuteAsync(
            "DROP SCHEMA agent_registry CASCADE", new NpgsqlConnectionStringBuilder(connectionString).Database);
        Assert.Equal(new[] { false }, UsedByAgent(await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK)));
        Assert.Equal(HttpStatusCode.NoContent, (await own.Client.DeleteAsync($"{Path}/other_key")).StatusCode);
    }

    [Fact]
    public async Task SecretsThatAnEarlierKeyEncryptedAreEncryptedAgainWithTheCurrentOneWhenAsked()
    {
        var old = SecretKey.Create();
        var current = SecretKey.Create();
        var connectionString = await Api.CreateDatabaseAsync();
        await using (var first = await Api.StartApiAsync(connectionString, new SecretStoreSettings { Key = old }))
        {
            await ReadAsync(await first.Client.PostAsync("/api/administration/database/setup", null), HttpStatusCode.OK);
            await ReadAsync(await first.Client.PutAsJsonAsync($"{Path}/erp_reader", new { value = "s3cret" }), HttpStatusCode.OK);
        }

        // The host is started again with a new key, and the old one beside it.
        await using var own = await Api.StartApiAsync(
            connectionString, new SecretStoreSettings { Key = current, PreviousKeys = [old] });
        var before = await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK);
        Assert.Equal(current.Id, before["keyId"]!.GetValue<string>());
        Assert.False(before["secrets"]![0]!["isUnderCurrentKey"]!.GetValue<bool>());

        var sealedAgain = await ReadAsync(await own.Client.PostAsync($"{Path}/seal-again", null), HttpStatusCode.OK);

        Assert.Equal(1, sealedAgain["sealedAgain"]!.GetValue<int>());
        var after = await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK);
        Assert.True(after["secrets"]![0]!["isUnderCurrentKey"]!.GetValue<bool>());
        Assert.Equal("s3cret", (await new SecretStore(own.Sql, new SecretStoreSettings { Key = current }).GetAsync("erp_reader")).Reveal());
    }

    [Fact]
    public async Task ADatabaseThatIsNotSetUpSaysSoWhenItsSecretsAreAskedFor()
    {
        await using var own = await Api.StartApiAsync(await Api.CreateDatabaseAsync(), WithKey());

        foreach (var response in new[]
                 {
                     await own.Client.GetAsync(Path),
                     await own.Client.PutAsJsonAsync($"{Path}/erp_reader", new { value = "s3cret" }),
                 })
        {
            var problem = await ReadAsync(response, HttpStatusCode.Conflict);
            Assert.Equal("database-not-set-up", problem["code"]!.GetValue<string>());
        }
    }
}
