using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// Signing in and out through the API, making a deployment's first administrator, and what
/// ends a session.
/// </summary>
public sealed class SessionApiTests(ApiFixture api) : ApiTests(api)
{
    private const string Password = "four quiet words here";

    /// <summary>An API over an empty database of its own, as a new deployment has it, with nobody signed in.</summary>
    private async Task<(TestApi Api, string ConnectionString)> StartNewDeploymentAsync(TimeProvider? clock = null)
    {
        var connectionString = await Api.CreateDatabaseAsync();
        return (await Api.StartApiAsync(connectionString, clock: clock, signedIn: false), connectionString);
    }

    /// <summary>Makes the first administrator of a new deployment and answers with a client that is signed in as them.</summary>
    private static async Task<HttpClient> SetUpAsync(TestApi own, string name = "ana")
    {
        await ReadAsync(await own.Client.GetAsync("/api/session"), HttpStatusCode.OK);
        var made = await own.Client.PostAsJsonAsync("/api/setup", new { code = own.SetupCode, name, password = Password });
        await ReadAsync(made, HttpStatusCode.OK);
        return own.Holding(made);
    }

    private static Task<HttpResponseMessage> SignInAsync(HttpClient client, string name, string password) =>
        client.PostAsJsonAsync("/api/session", new { name, password });

    /// <summary>Everything a table holds, as text, for looking for what must not be in it.</summary>
    private static async Task<string> DumpAsync(string connectionString, string table)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"SELECT coalesce(string_agg(t::text, E'\\n'), '') FROM {table} t", connection);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    [Fact]
    public async Task ANewDeploymentHasNoAdministratorUntilOneIsMadeWithTheSetupCodeFromTheHostsLog()
    {
        var (own, connectionString) = await StartNewDeploymentAsync();
        await using var disposing = own;

        // Nobody is signed in, and there is nobody to sign in as: the host says so in its log, with the code.
        var before = await ReadAsync(await own.Client.GetAsync("/api/session"), HttpStatusCode.OK);
        Assert.Null(before["user"]);
        Assert.True(before["needsSetup"]!.GetValue<bool>());
        Assert.Matches(@"^[A-Z2-9]{4}(-[A-Z2-9]{4}){3}$", own.SetupCode);
        Assert.DoesNotContain(own.SetupCode, before.ToJsonString());

        // Without the code nothing is made, and nothing is said of why but that the code is not right.
        foreach (var code in new[] { "", "AAAA-AAAA-AAAA-AAAA", own.SetupCode[..^1] })
        {
            await AssertProblemAsync(
                await own.Client.PostAsJsonAsync("/api/setup", new { code, name = "ana", password = Password }),
                HttpStatusCode.Forbidden,
                "setup code is not");
        }

        // With it, a name or a password that breaks a rule is refused before anything is made.
        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync("/api/setup", new { code = own.SetupCode, name = "ana", password = "too short" }),
            HttpStatusCode.BadRequest,
            "12 to 200 characters");
        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync("/api/setup", new { code = own.SetupCode, name = "an a", password = Password }),
            HttpStatusCode.BadRequest,
            "user name");
        var untouched = await ReadAsync(await own.Client.GetAsync("/api/session"), HttpStatusCode.OK);
        Assert.True(untouched["needsSetup"]!.GetValue<bool>());

        // The code is taken however it is typed, and the name in lower case, as every name is.
        var made = await own.Client.PostAsJsonAsync(
            "/api/setup", new { code = own.SetupCode.ToLowerInvariant().Replace("-", " "), name = " Ana ", password = Password });
        var session = await ReadAsync(made, HttpStatusCode.OK);
        Assert.Equal("ana", session["user"]!["name"]!.GetValue<string>());
        Assert.Equal("Administrator", session["user"]!["role"]!.GetValue<string>());
        Assert.False(session["user"]!["mustChangePassword"]!.GetValue<bool>());
        Assert.False(session["needsSetup"]!.GetValue<bool>());

        // They are signed in, the database is set up, and what was done first is under their name.
        var ana = own.Holding(made);
        var state = await ReadAsync(await ana.GetAsync("/api/administration/database/state"), HttpStatusCode.OK);
        Assert.Empty(state["missingSchemas"]!.AsArray());
        Assert.Empty(state["missingTables"]!.AsArray());
        var users = (await ReadAsync(await ana.GetAsync("/api/administration/users"), HttpStatusCode.OK)).AsArray();
        var only = Assert.Single(users);
        Assert.Equal(("ana", "Administrator", "ana"), (Text(only!["name"]), Text(only["role"]), Text(only["createdBy"])));
        Assert.True(only["isYou"]!.GetValue<bool>());

        // The code has done what it is for: nobody makes an administrator with it again.
        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync("/api/setup", new { code = own.SetupCode, name = "eve", password = Password }),
            HttpStatusCode.Conflict,
            "has an administrator already");
        var after = await ReadAsync(await own.Client.GetAsync("/api/session"), HttpStatusCode.OK);
        Assert.Null(after["user"]);
        Assert.False(after["needsSetup"]!.GetValue<bool>());

        // The password is nowhere as it was typed: not in the log, not in an answer, not in the database.
        Assert.DoesNotContain(own.Log.Messages, message => message.Contains(Password));
        Assert.DoesNotContain(Password, users.ToJsonString());
        var kept = await DumpAsync(connectionString, "access_registry.user_password");
        Assert.DoesNotContain(Password, kept);
        Assert.Contains("pbkdf2-sha256$600000$", kept);
    }

    [Fact]
    public async Task AnOnlyAdministratorWhoForgotTheirPasswordIsLetInAgainByWhoeverRunsTheDatabaseAndTheHost()
    {
        var (own, connectionString) = await StartNewDeploymentAsync();
        await using var disposing = own;
        var before = await SetUpAsync(own);
        await ReadAsync(await before.GetAsync("/api/references"), HttpStatusCode.OK);
        var database = new NpgsqlConnectionStringBuilder(connectionString).Database;

        // While there is an administrator who may sign in, the code makes nobody anything.
        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync("/api/setup", new { code = own.SetupCode, name = "ana", password = "another password altogether" }),
            HttpStatusCode.Conflict);

        // Whoever runs the database says that she may not sign in, which leaves the deployment without one.
        await Api.ExecuteAsync("UPDATE access_registry.user_account SET is_enabled = false WHERE name = 'ana'", database);
        var session = await ReadAsync(await own.Client.GetAsync("/api/session"), HttpStatusCode.OK);
        Assert.True(session["needsSetup"]!.GetValue<bool>());

        // With the code from the host's log she takes her name again, with another password.
        var again = await own.Client.PostAsJsonAsync(
            "/api/setup", new { code = own.SetupCode, name = "ana", password = "another password altogether" });
        Assert.Equal("Administrator", (await ReadAsync(again, HttpStatusCode.OK))["user"]!["role"]!.GetValue<string>());
        var ana = own.Holding(again);
        var only = Assert.Single((await ReadAsync(await ana.GetAsync("/api/administration/users"), HttpStatusCode.OK)).AsArray());
        Assert.Equal(("ana", "Administrator", true), (Text(only!["name"]), Text(only["role"]), only["isEnabled"]!.GetValue<bool>()));

        // The session she had before is over, and so is the password she forgot.
        await AssertProblemAsync(await before.GetAsync("/api/references"), HttpStatusCode.Unauthorized);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignInAsync(own.Client, "ana", Password)).StatusCode);
        await ReadAsync(await SignInAsync(own.Client, "ana", "another password altogether"), HttpStatusCode.OK);
    }

    [Fact]
    public async Task TheCookieOfASessionIsOneThatScriptsCannotReadAndThatGoesToNoOtherSite()
    {
        var (own, connectionString) = await StartNewDeploymentAsync();
        await using var disposing = own;
        await ReadAsync(await own.Client.GetAsync("/api/session"), HttpStatusCode.OK);

        var made = await own.Client.PostAsJsonAsync("/api/setup", new { code = own.SetupCode, name = "ana", password = Password });
        var cookie = TestApi.SessionCookieOf(made).ToLowerInvariant();

        Assert.Contains("httponly", cookie);
        Assert.Contains("samesite=strict", cookie);
        Assert.Contains("path=/", cookie);
        Assert.DoesNotContain("expires", cookie);
        Assert.DoesNotContain("max-age", cookie);

        // The token is 32 random bytes, and the database keeps its hash, never the token.
        var token = TestApi.SessionTokenOf(made);
        Assert.Equal(43, token.Length);
        var kept = await DumpAsync(connectionString, "access_registry.user_session");
        Assert.DoesNotContain(token, kept);
        Assert.DoesNotContain(own.Log.Messages, message => message.Contains(token));
    }

    [Fact]
    public async Task AUserSignsInWithTheirNameAndPasswordAndOutAgain()
    {
        var (own, _) = await StartNewDeploymentAsync();
        await using var disposing = own;
        await SetUpAsync(own);

        // A wrong password and a name nobody has are answered alike, so neither tells which names there are.
        var wrong = await SignInAsync(own.Client, "ana", "not the password at all");
        var unknown = await SignInAsync(own.Client, "nobody.here", Password);
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        Assert.Equal(await SaidAsync(wrong), await SaidAsync(unknown));
        Assert.False(wrong.Headers.Contains("Set-Cookie"));

        // The name is taken in any capitals and with blanks around it.
        var signedIn = await SignInAsync(own.Client, " ANA ", Password);
        var session = await ReadAsync(signedIn, HttpStatusCode.OK);
        Assert.Equal("ana", session["user"]!["name"]!.GetValue<string>());
        var ana = own.Holding(signedIn);
        Assert.Equal("ana", (await ReadAsync(await ana.GetAsync("/api/session"), HttpStatusCode.OK))["user"]!["name"]!.GetValue<string>());
        await ReadAsync(await ana.GetAsync("/api/references"), HttpStatusCode.OK);

        // Signing out ends the session for good, and takes the cookie from the browser.
        var signedOut = await ana.DeleteAsync("/api/session");
        Assert.Equal(HttpStatusCode.NoContent, signedOut.StatusCode);
        Assert.StartsWith($"{TestApi.SessionCookie}=;", TestApi.SessionCookieOf(signedOut));
        await AssertProblemAsync(await ana.GetAsync("/api/references"), HttpStatusCode.Unauthorized, "not signed in");
        Assert.Null((await ReadAsync(await ana.GetAsync("/api/session"), HttpStatusCode.OK))["user"]);
    }

    [Fact]
    public async Task APasswordSomeoneElseChoseIsChangedBeforeAnythingElseAndChangingItEndsEverySession()
    {
        var (own, _) = await StartNewDeploymentAsync();
        await using var disposing = own;
        var ana = await SetUpAsync(own);
        await ReadAsync(
            await ana.PostAsJsonAsync("/api/administration/users", new { name = "ben", role = "Engineer", password = "a password ana chose" }),
            HttpStatusCode.Created);

        // Ben signs in with what Ana chose, and may do nothing until he has chosen another.
        var first = await SignInAsync(own.Client, "ben", "a password ana chose");
        Assert.True((await ReadAsync(first, HttpStatusCode.OK))["user"]!["mustChangePassword"]!.GetValue<bool>());
        var ben = own.Holding(first);
        var refused = await ben.GetAsync("/api/references");
        await AssertProblemAsync(refused, HttpStatusCode.Forbidden, "another before you do anything else");
        Assert.Contains("password-change-required", await refused.Content.ReadAsStringAsync());

        // The password he has is asked for, and the one he chooses is held to the rules.
        Task<HttpResponseMessage> ChangeAsync(HttpClient client, string current, string replacement) =>
            client.PutAsJsonAsync("/api/session/password", new { current, replacement });
        await AssertProblemAsync(await ChangeAsync(ben, "not what ana chose", Password), HttpStatusCode.BadRequest, "not what you typed");
        await AssertProblemAsync(await ChangeAsync(ben, "a password ana chose", "short"), HttpStatusCode.BadRequest, "12 to 200");
        await AssertProblemAsync(await ChangeAsync(ben, "a password ana chose", "a password ana chose"), HttpStatusCode.BadRequest, "the one you have");
        await AssertProblemAsync(await ChangeAsync(ben, "a password ana chose", "ben"), HttpStatusCode.BadRequest);
        await AssertProblemAsync(await ChangeAsync(own.Client, "a password ana chose", Password), HttpStatusCode.Unauthorized);

        // Meanwhile he had signed in elsewhere too. Changing the password ends both sessions and begins one here.
        var elsewhere = own.Holding(await SignInAsync(own.Client, "ben", "a password ana chose"));
        var changed = await ChangeAsync(ben, "a password ana chose", Password);
        Assert.False((await ReadAsync(changed, HttpStatusCode.OK))["user"]!["mustChangePassword"]!.GetValue<bool>());
        await AssertProblemAsync(await ben.GetAsync("/api/references"), HttpStatusCode.Unauthorized);
        await AssertProblemAsync(await elsewhere.GetAsync("/api/references"), HttpStatusCode.Unauthorized);
        var benNow = own.Holding(changed);
        await ReadAsync(await benNow.GetAsync("/api/references"), HttpStatusCode.OK);

        // The password Ana chose is no password of his any more.
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignInAsync(own.Client, "ben", "a password ana chose")).StatusCode);
        await ReadAsync(await SignInAsync(own.Client, "ben", Password), HttpStatusCode.OK);
    }

    [Fact]
    public async Task FiveWrongPasswordsInARowHoldAUserBackForAQuarterOfAnHour()
    {
        var clock = new MovableClock();
        var (own, _) = await StartNewDeploymentAsync(clock);
        await using var disposing = own;
        var ana = await SetUpAsync(own);
        await ReadAsync(
            await ana.PostAsJsonAsync("/api/administration/users", new { name = "ben", role = "Consumer", password = Password }),
            HttpStatusCode.Created);

        async Task<JsonNode> BenAsync() =>
            (await ReadAsync(await ana.GetAsync("/api/administration/users"), HttpStatusCode.OK))
                .AsArray().Single(user => Text(user!["name"]) == "ben")!;

        // Four wrong ones and then the right one: he is let in, and the count starts over.
        for (var attempt = 0; attempt < 4; attempt++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await SignInAsync(own.Client, "ben", $"a wrong guess, number {attempt}")).StatusCode);
        }

        await ReadAsync(await SignInAsync(own.Client, "ben", Password), HttpStatusCode.OK);
        Assert.Null((await BenAsync())["lockedUntil"]);

        // Five wrong ones in a row: now not even the right one is taken, and the answer is the same as ever.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await SignInAsync(own.Client, "ben", $"a wrong guess, number {attempt}")).StatusCode);
        }

        var held = await SignInAsync(own.Client, "ben", Password);
        var wrong = await SignInAsync(own.Client, "nobody.here", Password);
        Assert.Equal(HttpStatusCode.Unauthorized, held.StatusCode);
        Assert.Equal(await SaidAsync(wrong), await SaidAsync(held));
        Assert.Equal(clock.GetUtcNow() + TimeSpan.FromMinutes(15), (await BenAsync())["lockedUntil"]!.GetValue<DateTimeOffset>());

        // Just before the quarter of an hour is up he is still held back, and just after he is not.
        clock.Advance(TimeSpan.FromMinutes(14));
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignInAsync(own.Client, "ben", Password)).StatusCode);
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Null((await BenAsync())["lockedUntil"]);
        await ReadAsync(await SignInAsync(own.Client, "ben", Password), HttpStatusCode.OK);

        // An administrator who gives him another password lets him try again at once.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await SignInAsync(own.Client, "ben", $"a wrong guess, number {attempt}");
        }

        Assert.NotNull((await BenAsync())["lockedUntil"]);
        await ReadAsync(
            await ana.PutAsJsonAsync("/api/administration/users/ben/password", new { password = "one that ana chose" }),
            HttpStatusCode.OK);
        Assert.Null((await BenAsync())["lockedUntil"]);
        await ReadAsync(await SignInAsync(own.Client, "ben", "one that ana chose"), HttpStatusCode.OK);
    }

    [Fact]
    public async Task ASessionEndsWhenItIsLeftUnusedForEightHoursAndAfterSevenDaysHoweverMuchItIsUsed()
    {
        var clock = new MovableClock();
        var (own, _) = await StartNewDeploymentAsync(clock);
        await using var disposing = own;
        var ana = await SetUpAsync(own);

        // Used every seven hours it goes on, since each use is counted from.
        for (var use = 0; use < 3; use++)
        {
            clock.Advance(TimeSpan.FromHours(7));
            await ReadAsync(await ana.GetAsync("/api/references"), HttpStatusCode.OK);
        }

        // Left for more than eight it has ended, and does not come back.
        clock.Advance(TimeSpan.FromHours(8) + TimeSpan.FromMinutes(1));
        await AssertProblemAsync(await ana.GetAsync("/api/references"), HttpStatusCode.Unauthorized);
        await AssertProblemAsync(await ana.GetAsync("/api/references"), HttpStatusCode.Unauthorized);

        // One that is used all the time still ends seven days after it began.
        var again = own.Holding(await SignInAsync(own.Client, "ana", Password));
        for (var use = 0; use < 23; use++)
        {
            clock.Advance(TimeSpan.FromHours(7));
            await ReadAsync(await again.GetAsync("/api/references"), HttpStatusCode.OK);
        }

        clock.Advance(TimeSpan.FromHours(7));
        await AssertProblemAsync(await again.GetAsync("/api/references"), HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ARequestThatIsNotAGetCarriesTheHeaderThatAnotherSiteCannotSend()
    {
        // As a browser would send what a page of another site made it send: the session, and not the header.
        var forged = Api.Shared.Anonymous();
        forged.DefaultRequestHeaders.Remove(TestApi.RequestHeader);
        forged.DefaultRequestHeaders.Add("Cookie", Client.DefaultRequestHeaders.GetValues("Cookie").Single());
        var id = Unique();

        await AssertProblemAsync(
            await forged.PostAsJsonAsync("/api/references", Countries(id)), HttpStatusCode.BadRequest, TestApi.RequestHeader);
        await AssertProblemAsync(
            await forged.PostAsJsonAsync("/api/session", new { name = "ana", password = Password }), HttpStatusCode.BadRequest);
        await AssertProblemAsync(await forged.DeleteAsync("/api/session"), HttpStatusCode.BadRequest);
        await AssertProblemAsync(await Client.GetAsync($"/api/references/{id}"), HttpStatusCode.NotFound);

        // Reading needs none, since it changes nothing.
        await ReadAsync(await forged.GetAsync("/api/references"), HttpStatusCode.OK);
    }

    private static string? Text(JsonNode? node) => node?.GetValue<string>();

    /// <summary>What an answer that refuses says, without what tells one request from another.</summary>
    private static async Task<(int Status, string? Title, string? Detail)> SaidAsync(HttpResponseMessage answer)
    {
        var problem = JsonNode.Parse(await answer.Content.ReadAsStringAsync())!;
        return ((int)answer.StatusCode, Text(problem["title"]), Text(problem["detail"]));
    }
}
