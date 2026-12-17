using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>The deployment's sign-in methods through the API: the ways of signing in besides a password.</summary>
public sealed class SignInMethodApiTests(ApiFixture api) : ApiTests(api)
{
    private const string Methods = "/api/administration/sign-in-methods";

    /// <summary>A deployment of its own, whose client is an administrator, with a provider to ask.</summary>
    private async Task<(TestApi Api, FakeProvider Provider)> StartDeploymentAsync(HttpsSettings? https = null)
    {
        var provider = new FakeProvider();
        var own = await Api.StartApiAsync(
            await Api.CreateDatabaseAsync(), new SecretStoreSettings { Key = SecretKey.Create() }, https: https, provider: provider);
        await new AbcDwDatabase(own.Sql).SetUpAsync();
        return (own, provider);
    }

    /// <summary>The request for a method that asks the provider of the tests.</summary>
    private static object Request(
        string? id = "contoso",
        string name = "Contoso",
        string? secret = null,
        string authority = FakeProvider.Authority,
        string clientId = FakeProvider.ClientId,
        string? nameClaim = null,
        bool? isEnabled = null) =>
        new { id, name, isEnabled, secret, openIdConnect = new { authority, clientId, nameClaim } };

    private static string? Text(JsonNode? node) => node?.GetValue<string>();

    [Fact]
    public async Task AMethodIsAddedListedChangedAndTakenAway()
    {
        var (own, _) = await StartDeploymentAsync();
        await using var disposing = own;
        // A deployment with no method says what address a provider would be given for one.
        var none = await ReadAsync(await own.Client.GetAsync(Methods), HttpStatusCode.OK);
        Assert.Empty(none["methods"]!.AsArray());
        Assert.Equal("http://localhost/api/session/methods/{id}/callback", Text(none["callbackUrl"]));

        var made = await own.Client.PostAsJsonAsync(
            Methods, Request(name: "  Contoso ", authority: $" {FakeProvider.Authority}/ ", secret: "contoso_sign_in"));
        var added = await ReadAsync(made, HttpStatusCode.Created);
        Assert.Equal("/api/administration/sign-in-methods/contoso", made.Headers.Location!.OriginalString);
        Assert.Equal(
            ("contoso", "Contoso", "OpenIdConnect", "contoso_sign_in", ApiFixture.UserName),
            (Text(added["id"]), Text(added["name"]), Text(added["kind"]), Text(added["secret"]), Text(added["createdBy"])));
        Assert.True(added["isEnabled"]!.GetValue<bool>());
        Assert.Equal(
            (FakeProvider.Authority, FakeProvider.ClientId, "preferred_username"),
            (Text(added["openIdConnect"]!["authority"]), Text(added["openIdConnect"]!["clientId"]), Text(added["openIdConnect"]!["nameClaim"])));

        // The address to give the provider is where this deployment was asked, when the host was told no other.
        Assert.Equal("http://localhost/api/session/methods/contoso/callback", Text(added["callbackUrl"]));
        Assert.Equal(0, added["userCount"]!.GetValue<int>());

        // Listed by ID, with how many users sign in with each.
        await ReadAsync(await own.Client.PostAsJsonAsync(Methods, Request(id: "another", name: "Another")), HttpStatusCode.Created);
        await ReadAsync(
            await own.Client.PostAsJsonAsync("/api/administration/users", new { name = "ana", role = "Engineer", signInMethod = "contoso" }),
            HttpStatusCode.Created);
        var listed = (await ReadAsync(await own.Client.GetAsync(Methods), HttpStatusCode.OK))["methods"]!.AsArray();
        Assert.Equal(["another", "contoso"], listed.Select(method => Text(method!["id"])));
        Assert.Equal([0, 1], listed.Select(method => method!["userCount"]!.GetValue<int>()));

        // Everything but the ID changes, as it is given.
        var changed = await ReadAsync(
            await own.Client.PutAsJsonAsync(
                $"{Methods}/contoso", Request(id: "ignored", name: "Contoso Ltd", clientId: "warehouse", nameClaim: "email", isEnabled: false)),
            HttpStatusCode.OK);
        Assert.Equal(("contoso", "Contoso Ltd", false), (Text(changed["id"]), Text(changed["name"]), changed["isEnabled"]!.GetValue<bool>()));
        Assert.Null(changed["secret"]);
        Assert.Equal(("warehouse", "email"), (Text(changed["openIdConnect"]!["clientId"]), Text(changed["openIdConnect"]!["nameClaim"])));
        Assert.Equal(1, changed["userCount"]!.GetValue<int>());

        // It stays while someone signs in with it, and goes once nobody does.
        await AssertProblemAsync(await own.Client.DeleteAsync($"{Methods}/contoso"), HttpStatusCode.Conflict, "would be left with no way in");
        Assert.Equal(HttpStatusCode.NoContent, (await own.Client.DeleteAsync("/api/administration/users/ana")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await own.Client.DeleteAsync($"{Methods}/contoso")).StatusCode);
        Assert.Equal(["another"], (await ReadAsync(await own.Client.GetAsync(Methods), HttpStatusCode.OK))["methods"]!.AsArray().Select(method => Text(method!["id"])));
        await AssertProblemAsync(await own.Client.DeleteAsync($"{Methods}/contoso"), HttpStatusCode.NotFound);
        await AssertProblemAsync(await own.Client.PutAsJsonAsync($"{Methods}/contoso", Request()), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AMethodThatBreaksARuleIsRefusedInWords()
    {
        var (own, _) = await StartDeploymentAsync();
        await using var disposing = own;

        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync(Methods, Request(id: "Contoso")), HttpStatusCode.BadRequest, "must be 1 to 40 characters");
        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync(Methods, Request(id: null)), HttpStatusCode.BadRequest, "must be 1 to 40 characters");
        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync(Methods, Request(name: " ")), HttpStatusCode.BadRequest, "The name of a sign-in method");
        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync(Methods, Request(authority: "http://sso.example.com/realms/main")),
            HttpStatusCode.BadRequest,
            "Only a provider on the host's own machine is asked over http");
        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync(Methods, Request(clientId: "")), HttpStatusCode.BadRequest, "The client ID");
        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync(Methods, Request(secret: "Not A Name")), HttpStatusCode.BadRequest, "The secret name");
        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync(Methods, new { id = "contoso", name = "Contoso" }),
            HttpStatusCode.BadRequest,
            "says where its provider is");
        Assert.Empty((await ReadAsync(await own.Client.GetAsync(Methods), HttpStatusCode.OK))["methods"]!.AsArray());

        await ReadAsync(await own.Client.PostAsJsonAsync(Methods, Request()), HttpStatusCode.Created);
        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync(Methods, Request()), HttpStatusCode.Conflict, "There is a sign-in method 'contoso' already");
        await AssertProblemAsync(
            await own.Client.PutAsJsonAsync($"{Methods}/contoso", Request(authority: "sso.example.com")), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task TheAddressToGiveTheProviderIsAtThePublicAddressWhenTheHostWasToldOne()
    {
        var (own, provider) = await StartDeploymentAsync(new HttpsSettings { PublicUrl = new Uri("https://abcdw.example.com:8443/") });
        await using var disposing = own;

        var added = await ReadAsync(await own.Client.PostAsJsonAsync(Methods, Request()), HttpStatusCode.Created);
        Assert.Equal("https://abcdw.example.com:8443/api/session/methods/contoso/callback", Text(added["callbackUrl"]));

        // And it is where a provider is told to send a browser back to.
        var sent = await own.Anonymous().GetAsync("/api/session/methods/contoso/start");
        Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);
        Assert.Contains(
            Uri.EscapeDataString("https://abcdw.example.com:8443/api/session/methods/contoso/callback"), sent.Headers.Location!.Query);
        Assert.True(provider.RequestCount > 0);
    }

    [Fact]
    public async Task TryingAMethodAsksItsProviderAndSaysWhenItDoesNotAnswerOrTheSecretIsMissing()
    {
        var (own, provider) = await StartDeploymentAsync();
        await using var disposing = own;
        await ReadAsync(await own.Client.PostAsJsonAsync(Methods, Request(secret: "contoso_sign_in")), HttpStatusCode.Created);

        // The provider answers, and the secret the method names is not there yet.
        var tried = await ReadAsync(await own.Client.PostAsJsonAsync($"{Methods}/contoso/try", new { }), HttpStatusCode.OK);
        Assert.Equal(
            (FakeProvider.Authority, $"{FakeProvider.Authority}/authorize", $"{FakeProvider.Authority}/token"),
            (Text(tried["issuer"]), Text(tried["authorizationEndpoint"]), Text(tried["tokenEndpoint"])));
        Assert.True(tried["secretIsMissing"]!.GetValue<bool>());

        // Kept, it is there, the list of secrets says which method it lets in, and it is not taken away while it does.
        await ReadAsync(
            await own.Client.PutAsJsonAsync("/api/administration/secrets/contoso_sign_in", new { value = "what the provider gave" }),
            HttpStatusCode.OK);
        tried = await ReadAsync(await own.Client.PostAsJsonAsync($"{Methods}/contoso/try", new { }), HttpStatusCode.OK);
        Assert.False(tried["secretIsMissing"]!.GetValue<bool>());
        var secret = Assert.Single((await ReadAsync(await own.Client.GetAsync("/api/administration/secrets"), HttpStatusCode.OK))["secrets"]!.AsArray());
        Assert.Equal(["contoso"], secret!["usedBySignInMethods"]!.AsArray().Select(Text));
        await AssertProblemAsync(
            await own.Client.DeleteAsync("/api/administration/secrets/contoso_sign_in"),
            HttpStatusCode.Conflict,
            "is what sign-in method 'contoso' is let into its provider with");
        await ReadAsync(await own.Client.PutAsJsonAsync($"{Methods}/contoso", Request()), HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.NoContent, (await own.Client.DeleteAsync("/api/administration/secrets/contoso_sign_in")).StatusCode);

        // A provider that does not answer is said so, with why, to whoever sets the method up.
        provider.IsDown = true;
        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync($"{Methods}/contoso/try", new { }), HttpStatusCode.Conflict, "did not answer as one");
        await AssertProblemAsync(await own.Client.PostAsJsonAsync($"{Methods}/nowhere/try", new { }), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ADatabaseThatWasSetUpBeforeMethodsWereKeptSaysSoAndGoesOnLettingItsUsersIn()
    {
        const string password = "a password of some length";
        var own = await Api.StartApiAsync(await Api.CreateDatabaseAsync(), new SecretStoreSettings { Key = SecretKey.Create() }, signedIn: false);
        await using var disposing = own;
        await new AbcDwDatabase(
            own.Sql,
            AbcDwDatabase.OwnSchemas,
            AbcDwDatabase.OwnTables.Where(table => table.Name.Name is not ("sign_in_method" or "user_identity")).ToArray())
            .SetUpAsync();
        await new UserController(own.Sql).AddAsync("ana", UserRole.Administrator);
        await new PasswordSignIn(own.Sql).SetAsync("ana", new SqlSecret(password), mustChange: false);

        // Nobody is offered a method, and a password signs in as before.
        var before = await ReadAsync(await own.Client.GetAsync("/api/session"), HttpStatusCode.OK);
        Assert.Empty(before["methods"]!.AsArray());
        Assert.False(before["needsSetup"]!.GetValue<bool>());
        var ana = own.Holding(await own.Client.PostAsJsonAsync("/api/session", new { name = "ana", password }));
        var session = await ReadAsync(await ana.GetAsync("/api/session"), HttpStatusCode.OK);
        Assert.Equal("ana", Text(session["user"]!["name"]));
        Assert.Null(session["user"]!["signInMethod"]);

        // Users and secrets are managed as before.
        await ReadAsync(
            await ana.PostAsJsonAsync("/api/administration/users", new { name = "ben", role = "Engineer", password }), HttpStatusCode.Created);
        var users = (await ReadAsync(await ana.GetAsync("/api/administration/users"), HttpStatusCode.OK)).AsArray();
        Assert.All(users, user => Assert.Null(user!["signInMethod"]));
        await ReadAsync(await ana.PutAsJsonAsync("/api/administration/users/ben/password", new { password }), HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.NoContent, (await ana.DeleteAsync("/api/administration/users/ben")).StatusCode);
        await ReadAsync(await ana.GetAsync("/api/administration/secrets"), HttpStatusCode.OK);

        // What needs the tables says that the database is to be set up, which is done where it says.
        var missing = await ReadAsync(await ana.GetAsync(Methods), HttpStatusCode.Conflict);
        Assert.Equal("database-not-set-up", Text(missing["code"]));
        Assert.Contains("access_registry.sign_in_method", Text(missing["detail"]));
        await AssertProblemAsync(await ana.PostAsJsonAsync(Methods, Request()), HttpStatusCode.Conflict, "access_registry.sign_in_method");
        var browser = own.Anonymous();
        var sent = await browser.GetAsync("/api/session/methods/contoso/start");
        Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);
        Assert.Equal("/", sent.Headers.Location!.OriginalString);

        await ReadAsync(await ana.PostAsJsonAsync("/api/administration/database/setup", new { }), HttpStatusCode.OK);
        Assert.Empty((await ReadAsync(await ana.GetAsync(Methods), HttpStatusCode.OK))["methods"]!.AsArray());
    }
}
