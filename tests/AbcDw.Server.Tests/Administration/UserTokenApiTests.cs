using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// The tokens a system signs in with, through the API: a user that stands for a system is
/// added with one, the system is that user to every endpoint, and a token that is not taken
/// lets nobody in.
/// </summary>
public sealed class UserTokenApiTests(ApiFixture api) : ApiTests(api)
{
    private const string Users = "/api/administration/users";

    /// <summary>A name no other test uses, so tests can share one database.</summary>
    private static string NewName() => $"system.{Guid.NewGuid():N}"[..20];

    private static string Text(JsonNode? node) => node!.GetValue<string>();

    /// <summary>A client of an API that sends a token with each request, and neither a cookie nor the header a browser's request carries.</summary>
    private static HttpClient Carrying(TestApi api, string token)
    {
        var client = api.Anonymous();
        client.DefaultRequestHeaders.Remove(TestApi.RequestHeader);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private async Task<JsonNode> AddSystemAsync(string name, string role = "Engineer", string label = "Airflow production") =>
        await ReadAsync(
            await Client.PostAsJsonAsync(Users, new { name, role, token = new { label } }), HttpStatusCode.Created);

    private static async Task<JsonNode> FindAsync(HttpClient client, string name) =>
        (await ReadAsync(await client.GetAsync(Users), HttpStatusCode.OK)).AsArray().Single(user => Text(user!["name"]) == name)!;

    private static async Task AssertNotTakenAsync(HttpResponseMessage answer)
    {
        var problem = await ReadAsync(answer, HttpStatusCode.Unauthorized);
        Assert.Equal("token-not-taken", Text(problem["code"]));
        Assert.Equal("Bearer", answer.Headers.WwwAuthenticate.ToString());
    }

    [Fact]
    public async Task ASystemIsAddedAsAUserWithATokenAndIsThatUserToTheApi()
    {
        var name = NewName();

        var added = await AddSystemAsync(name);

        // The token is in the answer to the request that made it, and what is kept of it says what it is for and until when.
        var token = Text(added["issuedToken"]);
        Assert.StartsWith("abcdw_", token);
        Assert.Equal((name, "Engineer"), (Text(added["name"]), Text(added["role"])));
        Assert.False(added["hasPassword"]!.GetValue<bool>());
        Assert.Null(added["signInMethod"]);
        var kept = Assert.Single(added["tokens"]!.AsArray())!;
        Assert.Equal(("Airflow production", ApiFixture.UserName), (Text(kept["label"]), Text(kept["createdBy"])));
        Assert.Equal((false, false), (kept["isExpired"]!.GetValue<bool>(), kept["expiresSoon"]!.GetValue<bool>()));
        Assert.Null(kept["lastUsedAt"]);
        Assert.InRange(
            kept["expiresAt"]!.GetValue<DateTimeOffset>(), DateTimeOffset.UtcNow.AddDays(89), DateTimeOffset.UtcNow.AddDays(91));

        // It is in no other answer, and nowhere in the host's log.
        var listed = await ReadAsync(await Client.GetAsync(Users), HttpStatusCode.OK);
        Assert.DoesNotContain(token, listed.ToJsonString());
        Assert.Null((await FindAsync(Client, name))["issuedToken"]);

        // The system sends it with each request and is the user: to read, and to change, with no header of a browser's client.
        var system = Carrying(Api.Shared, token);
        var session = await ReadAsync(await system.GetAsync("/api/session"), HttpStatusCode.OK);
        Assert.Equal((name, "Engineer"), (Text(session["user"]!["name"]), Text(session["user"]!["role"])));
        var reference = Unique();
        await ReadAsync(await system.PostAsJsonAsync("/api/references", Countries(reference)), HttpStatusCode.Created);
        var changes = await ReadAsync(await system.GetAsync($"/api/references/{reference}/definition-changes"), HttpStatusCode.OK);
        Assert.Equal(name, Text(changes.AsArray()[0]!["changedBy"]));

        // It is held to its role: an engineer reads how the deployment is set up, and changes none of it.
        var users = await ReadAsync(await system.GetAsync(Users), HttpStatusCode.OK);
        Assert.DoesNotContain(token, users.ToJsonString());
        Assert.NotNull((await FindAsync(system, name))["tokens"]![0]!["lastUsedAt"]);
        await AssertProblemAsync(
            await system.PostAsJsonAsync(Users, new { name = NewName(), role = "Consumer", token = new { label = "Another" } }),
            HttpStatusCode.Forbidden,
            "takes the role Administrator");
        await AssertProblemAsync(
            await system.PostAsJsonAsync($"{Users}/{name}/tokens", new { label = "One for itself" }), HttpStatusCode.Forbidden);

        // Another token for the same user, so that one can take the place of the other.
        var second = await ReadAsync(
            await Client.PostAsJsonAsync($"{Users}/{name}/tokens", new { label = "Airflow test", expiresInDays = 30 }), HttpStatusCode.Created);
        var other = Carrying(Api.Shared, Text(second["token"]));
        Assert.Equal("Airflow test", Text(second["kept"]!["label"]));
        Assert.InRange(
            second["kept"]!["expiresAt"]!.GetValue<DateTimeOffset>(), DateTimeOffset.UtcNow.AddDays(29), DateTimeOffset.UtcNow.AddDays(31));
        Assert.Equal(["Airflow production", "Airflow test"], (await FindAsync(Client, name))["tokens"]!.AsArray().Select(each => Text(each!["label"])));
        await ReadAsync(await other.GetAsync("/api/references"), HttpStatusCode.OK);

        // The first is taken away: it lets nobody in, and the answer does not say why. The other is as it was.
        Assert.Equal(HttpStatusCode.NoContent, (await Client.DeleteAsync($"{Users}/{name}/tokens/{Text(kept["id"])}")).StatusCode);
        await AssertNotTakenAsync(await system.GetAsync("/api/references"));
        await AssertNotTakenAsync(await system.PostAsJsonAsync("/api/references", Countries(Unique())));
        await ReadAsync(await other.GetAsync("/api/references"), HttpStatusCode.OK);
        await AssertProblemAsync(await Client.DeleteAsync($"{Users}/{name}/tokens/{Text(kept["id"])}"), HttpStatusCode.NotFound);

        // A request that carries a token is told by it alone: one that is not taken is not let in by a session that came with it.
        var both = new HttpRequestMessage(HttpMethod.Get, "/api/references");
        both.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        await AssertNotTakenAsync(await Client.SendAsync(both));
        await AssertNotTakenAsync(await Carrying(Api.Shared, "abcdw_" + new string('x', 43)).GetAsync("/api/references"));
        await AssertNotTakenAsync(await Carrying(Api.Shared, "not a token at all").GetAsync("/api/references"));

        // Kept from signing in, the user's tokens let nobody in, and taken away, the user takes them along.
        await ReadAsync(await Client.PutAsJsonAsync($"{Users}/{name}", new { role = "Engineer", isEnabled = false }), HttpStatusCode.OK);
        await AssertNotTakenAsync(await other.GetAsync("/api/references"));
        await ReadAsync(await Client.PutAsJsonAsync($"{Users}/{name}", new { role = "Consumer", isEnabled = true }), HttpStatusCode.OK);
        Assert.Equal("Consumer", Text((await ReadAsync(await other.GetAsync("/api/session"), HttpStatusCode.OK))["user"]!["role"]));
        Assert.Equal(HttpStatusCode.NoContent, (await Client.DeleteAsync($"{Users}/{name}")).StatusCode);
        await AssertNotTakenAsync(await other.GetAsync("/api/references"));
        Assert.DoesNotContain(Api.Shared.Log.Messages, message => message.Contains(token) || message.Contains(Text(second["token"])));
    }

    [Fact]
    public async Task AUserSignsInOneWayAndNoTokenIsForAnAdministrator()
    {
        var system = NewName();
        var person = NewName();
        await AddSystemAsync(system, "Consumer");
        await ReadAsync(
            await Client.PostAsJsonAsync(Users, new { name = person, role = "Engineer", password = "a password of some length" }),
            HttpStatusCode.Created);

        // Added with one way of signing in, and as no administrator.
        await AssertProblemAsync(
            await Client.PostAsJsonAsync(
                Users, new { name = NewName(), role = "Engineer", password = "a password of some length", token = new { label = "Both" } }),
            HttpStatusCode.BadRequest,
            "A user signs in one way");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync(Users, new { name = NewName(), role = "Administrator", token = new { label = "Too much" } }),
            HttpStatusCode.Conflict,
            "No token is made for an administrator");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync(Users, new { name = NewName(), role = "Engineer", token = new { label = "  " } }),
            HttpStatusCode.BadRequest,
            "The label of a token says what it is for");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync(Users, new { name = NewName(), role = "Engineer", token = new { label = "A week", expiresInDays = 7 } }),
            HttpStatusCode.BadRequest,
            "A token lasts 30, 90 or 365 days");

        // Someone who signs in with a password is given no token, and a system no password and no place among the administrators.
        await AssertProblemAsync(
            await Client.PostAsJsonAsync($"{Users}/{person}/tokens", new { label = "For a script" }),
            HttpStatusCode.Conflict,
            $"User '{person}' signs in with a password, and a user signs in one way.");
        await AssertProblemAsync(
            await Client.PutAsJsonAsync($"{Users}/{system}/password", new { password = "a password of some length" }),
            HttpStatusCode.Conflict,
            "cannot be given a password. Take its tokens away first.");
        await AssertProblemAsync(
            await Client.PutAsJsonAsync($"{Users}/{system}", new { role = "Administrator", isEnabled = true }),
            HttpStatusCode.Conflict,
            "cannot be made an administrator. Take its tokens away first.");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync($"{Users}/{system}/tokens", new { label = "Airflow production" }),
            HttpStatusCode.Conflict,
            "has a token 'Airflow production' already");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync($"{Users}/nobody.of.this.name/tokens", new { label = "For nobody" }), HttpStatusCode.NotFound);
        Assert.Empty((await FindAsync(Client, person))["tokens"]!.AsArray());

        // And an API user keeps at least one token: its only one gives way to another, or goes with the user.
        var only = Assert.Single((await FindAsync(Client, system))["tokens"]!.AsArray())!;
        await AssertProblemAsync(
            await Client.DeleteAsync($"{Users}/{system}/tokens/{Text(only["id"])}"),
            HttpStatusCode.Conflict,
            "is the only token of");
        Assert.Single((await FindAsync(Client, system))["tokens"]!.AsArray());
    }

    [Fact]
    public async Task ATokenIsTakenUntilItExpiresAndSaysSoBeforehand()
    {
        var clock = new MovableClock();
        await using var own = await Api.StartApiAsync(await Api.CreateSetUpDatabaseAsync(), clock: clock);
        var added = await ReadAsync(
            await own.Client.PostAsJsonAsync(Users, new { name = "loader", role = "Engineer", token = new { label = "For a month", expiresInDays = 30 } }),
            HttpStatusCode.Created);
        var year = await ReadAsync(
            await own.Client.PostAsJsonAsync($"{Users}/loader/tokens", new { label = "For a year", expiresInDays = 365 }), HttpStatusCode.Created);
        var forAMonth = Carrying(own, Text(added["issuedToken"]));
        var forAYear = Carrying(own, Text(year["token"]));

        // Within two weeks of its end it says that it expires soon.
        clock.Advance(TimeSpan.FromDays(20));
        var soon = (await FindAsync(forAMonth, "loader"))["tokens"]!.AsArray();
        Assert.Equal(
            [("For a month", false, true), ("For a year", false, false)],
            soon.Select(each => (Text(each!["label"]), each["isExpired"]!.GetValue<bool>(), each["expiresSoon"]!.GetValue<bool>())));

        // Expired, it lets nobody in, and is listed as that until it is taken away.
        clock.Advance(TimeSpan.FromDays(10));
        await AssertNotTakenAsync(await forAMonth.GetAsync("/api/references"));
        var after = await FindAsync(forAYear, "loader");
        Assert.Equal(
            [("For a month", true, false), ("For a year", false, false)],
            after["tokens"]!.AsArray().Select(each => (Text(each!["label"]), each["isExpired"]!.GetValue<bool>(), each["expiresSoon"]!.GetValue<bool>())));
    }
}
