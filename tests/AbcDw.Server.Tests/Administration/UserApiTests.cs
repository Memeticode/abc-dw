using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>The deployment's users through the API: who may sign in, and what each may do.</summary>
public sealed class UserApiTests(ApiFixture api) : ApiTests(api)
{
    private const string Password = "a password of some length";

    /// <summary>A name no other test uses, so tests can share one database.</summary>
    private static string NewName(string prefix = "user") => $"{prefix}.{Guid.NewGuid():N}"[..20];

    private async Task<JsonNode> AddAsync(string name, string role = "Consumer", string password = Password) =>
        await ReadAsync(
            await Client.PostAsJsonAsync("/api/administration/users", new { name, role, password }), HttpStatusCode.Created);

    private async Task<JsonNode?> FindAsync(string name) =>
        (await GetAsync("/api/administration/users")).AsArray().SingleOrDefault(user => Text(user!["name"]) == name);

    private Task<HttpResponseMessage> SignInAsync(string name, string password) =>
        Api.Shared.Anonymous().PostAsJsonAsync("/api/session", new { name, password });

    /// <summary>Signs a user in who was given a password by someone else, has them choose their own, and answers with their client.</summary>
    private async Task<HttpClient> SignInWithAPasswordOfTheirOwnAsync(string name, string given, string own)
    {
        var first = Api.Shared.Holding(await SignInAsync(name, given));
        var changed = await first.PutAsJsonAsync("/api/session/password", new { current = given, replacement = own });
        await ReadAsync(changed, HttpStatusCode.OK);
        return Api.Shared.Holding(changed);
    }

    private static string? Text(JsonNode? node) => node?.GetValue<string>();

    [Fact]
    public async Task AUserIsAddedListedChangedAndTakenAway()
    {
        var name = NewName();

        var added = await AddAsync(name);
        Assert.Equal((name, "Consumer", ApiFixture.UserName), (Text(added["name"]), Text(added["role"]), Text(added["createdBy"])));
        Assert.True(added["isEnabled"]!.GetValue<bool>());
        Assert.False(added["isYou"]!.GetValue<bool>());

        // The password was chosen for them, so it is one to sign in with once.
        Assert.True(added["hasPassword"]!.GetValue<bool>());
        Assert.True(added["mustChangePassword"]!.GetValue<bool>());
        Assert.Null(added["lockedUntil"]);

        // The list has them, and whoever asks, by name. It has no password and nothing that was made of one.
        var list = await GetAsync("/api/administration/users");
        var names = list.AsArray().Select(user => Text(user!["name"])).ToArray();
        Assert.Contains(name, names);
        Assert.Equal(names.Order(StringComparer.Ordinal), names);
        Assert.True((await FindAsync(ApiFixture.UserName))!["isYou"]!.GetValue<bool>());
        Assert.DoesNotContain(Password, list.ToJsonString());
        Assert.DoesNotContain("pbkdf2", list.ToJsonString());

        // Another role, and then not to sign in at all.
        var promoted = await ReadAsync(
            await Client.PutAsJsonAsync($"/api/administration/users/{name}", new { role = "Engineer", isEnabled = true }),
            HttpStatusCode.OK);
        Assert.Equal(("Engineer", ApiFixture.UserName), (Text(promoted["role"]), Text(promoted["changedBy"])));
        var disabled = await ReadAsync(
            await Client.PutAsJsonAsync($"/api/administration/users/{name}", new { role = "Engineer", isEnabled = false }),
            HttpStatusCode.OK);
        Assert.False(disabled["isEnabled"]!.GetValue<bool>());
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignInAsync(name, Password)).StatusCode);

        // Taken away, they are gone, and there is nobody of the name to change.
        Assert.Equal(HttpStatusCode.NoContent, (await Client.DeleteAsync($"/api/administration/users/{name}")).StatusCode);
        Assert.Null(await FindAsync(name));
        await AssertProblemAsync(await Client.DeleteAsync($"/api/administration/users/{name}"), HttpStatusCode.NotFound);
        await AssertProblemAsync(
            await Client.PutAsJsonAsync($"/api/administration/users/{name}", new { role = "Engineer", isEnabled = true }),
            HttpStatusCode.NotFound);
        await AssertProblemAsync(
            await Client.PutAsJsonAsync($"/api/administration/users/{name}/password", new { password = Password }),
            HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AUserWhoBreaksARuleIsNotAdded()
    {
        var name = NewName();
        await AddAsync(name);

        await AssertProblemAsync(
            await Client.PostAsJsonAsync("/api/administration/users", new { name, role = "Consumer", password = Password }),
            HttpStatusCode.Conflict,
            "already");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync("/api/administration/users", new { name = "Has Capitals", role = "Consumer", password = Password }),
            HttpStatusCode.BadRequest,
            "lower-case");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync("/api/administration/users", new { name = NewName(), role = "Consumer", password = "short" }),
            HttpStatusCode.BadRequest,
            "12 to 200 characters");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync("/api/administration/users", new { name = NewName(), password = Password }),
            HttpStatusCode.BadRequest,
            "role");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync("/api/administration/users", new { name = NewName(), role = "Owner", password = Password }),
            HttpStatusCode.BadRequest);
        await AssertProblemAsync(
            await Client.PutAsJsonAsync($"/api/administration/users/{name}", new { role = "Engineer" }),
            HttpStatusCode.BadRequest,
            "both");

        // A user whose password is refused is not left behind without one.
        var refused = NewName();
        await AssertProblemAsync(
            await Client.PostAsJsonAsync("/api/administration/users", new { name = refused, role = "Consumer", password = refused }),
            HttpStatusCode.BadRequest,
            "cannot be the name");
        Assert.Null(await FindAsync(refused));
    }

    [Fact]
    public async Task NobodyChangesThemselvesSoThereIsAlwaysAnAdministratorLeft()
    {
        var me = ApiFixture.UserName;

        await AssertProblemAsync(
            await Client.PutAsJsonAsync($"/api/administration/users/{me}", new { role = "Consumer", isEnabled = true }),
            HttpStatusCode.Conflict,
            "Another administrator can");
        await AssertProblemAsync(
            await Client.PutAsJsonAsync($"/api/administration/users/{me}", new { role = "Administrator", isEnabled = false }),
            HttpStatusCode.Conflict,
            "Another administrator can");
        await AssertProblemAsync(
            await Client.DeleteAsync($"/api/administration/users/{me}"), HttpStatusCode.Conflict, "Another administrator can");
        await AssertProblemAsync(
            await Client.PutAsJsonAsync($"/api/administration/users/{me}/password", new { password = Password }),
            HttpStatusCode.Conflict,
            "under your name");

        var still = (await FindAsync(me))!;
        Assert.Equal("Administrator", Text(still["role"]));
        Assert.True(still["isEnabled"]!.GetValue<bool>());
    }

    [Fact]
    public async Task AChangeToWhatAUserMayDoOrSignsInWithEndsTheSessionsTheyHave()
    {
        var name = NewName();
        const string own = "what the user chose themselves";
        await AddAsync(name);
        var user = await SignInWithAPasswordOfTheirOwnAsync(name, Password, own);
        await ReadAsync(await user.GetAsync("/api/references"), HttpStatusCode.OK);
        await AssertProblemAsync(await user.GetAsync("/api/administration/users"), HttpStatusCode.Forbidden);

        // Another role: the session they had is over, and the one they begin has the role they have now.
        await ReadAsync(
            await Client.PutAsJsonAsync($"/api/administration/users/{name}", new { role = "Engineer", isEnabled = true }),
            HttpStatusCode.OK);
        await AssertProblemAsync(await user.GetAsync("/api/references"), HttpStatusCode.Unauthorized);
        var again = await SignInAsync(name, own);
        Assert.Equal("Engineer", (await ReadAsync(again, HttpStatusCode.OK))["user"]!["role"]!.GetValue<string>());
        user = Api.Shared.Holding(again);
        await ReadAsync(await user.GetAsync("/api/administration/users"), HttpStatusCode.OK);

        // A change that changes nothing ends nothing.
        await ReadAsync(
            await Client.PutAsJsonAsync($"/api/administration/users/{name}", new { role = "Engineer", isEnabled = true }),
            HttpStatusCode.OK);
        await ReadAsync(await user.GetAsync("/api/references"), HttpStatusCode.OK);

        // Another password from an administrator: signed out everywhere, and the one they chose is theirs no longer.
        var reset = await ReadAsync(
            await Client.PutAsJsonAsync($"/api/administration/users/{name}/password", new { password = Password }),
            HttpStatusCode.OK);
        Assert.True(reset["mustChangePassword"]!.GetValue<bool>());
        await AssertProblemAsync(await user.GetAsync("/api/references"), HttpStatusCode.Unauthorized);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignInAsync(name, own)).StatusCode);
        user = await SignInWithAPasswordOfTheirOwnAsync(name, Password, own);
        await ReadAsync(await user.GetAsync("/api/references"), HttpStatusCode.OK);

        // Not to sign in: the session ends at once, and comes back with neither the old cookie nor the password.
        await ReadAsync(
            await Client.PutAsJsonAsync($"/api/administration/users/{name}", new { role = "Engineer", isEnabled = false }),
            HttpStatusCode.OK);
        await AssertProblemAsync(await user.GetAsync("/api/references"), HttpStatusCode.Unauthorized);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignInAsync(name, own)).StatusCode);

        // Let in again, and then taken away while signed in.
        await ReadAsync(
            await Client.PutAsJsonAsync($"/api/administration/users/{name}", new { role = "Engineer", isEnabled = true }),
            HttpStatusCode.OK);
        user = Api.Shared.Holding(await SignInAsync(name, own));
        await ReadAsync(await user.GetAsync("/api/references"), HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.NoContent, (await Client.DeleteAsync($"/api/administration/users/{name}")).StatusCode);
        await AssertProblemAsync(await user.GetAsync("/api/references"), HttpStatusCode.Unauthorized);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignInAsync(name, own)).StatusCode);
    }
}
