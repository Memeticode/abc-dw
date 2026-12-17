using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.WebUtilities;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// Who a sign-in method lets in, through the API as a browser goes through it: only those an
/// administrator added, everyone its provider signs in, or whoever the provider's groups give
/// a role. And for how long they stay signed in, and whom a password is taken from. The
/// provider is one of this process.
/// </summary>
public sealed class WhoGetsInApiTests(ApiFixture api) : ApiTests(api)
{
    private const string Password = "a password of some length";
    private const string Methods = "/api/administration/sign-in-methods";
    private const string Users = "/api/administration/users";
    private const string PasswordRule = "/api/administration/password-sign-in";

    /// <summary>The groups a method that goes by roles gives a role for.</summary>
    private static readonly object[] ThreeGroups =
    [
        new { group = "abcdw-admins", role = "Administrator" },
        new { group = "abcdw-engineers", role = "Engineer" },
        new { group = "abcdw-readers", role = "Consumer" },
    ];

    /// <summary>A deployment of its own, whose client is an administrator who signs in with no method, with a provider to ask.</summary>
    private async Task<(TestApi Api, FakeProvider Provider)> StartDeploymentAsync(FakeProvider? provider = null, TimeProvider? clock = null)
    {
        provider ??= new FakeProvider { Clock = clock ?? TimeProvider.System };
        var own = await Api.StartApiAsync(
            await Api.CreateDatabaseAsync(), new SecretStoreSettings { Key = SecretKey.Create() }, clock, provider: provider);
        await new AbcDwDatabase(own.Sql).SetUpAsync();
        return (own, provider);
    }

    /// <summary>The request for the method <c>contoso</c>, which asks the provider of the tests.</summary>
    private static object Request(
        string whoGetsIn,
        object[]? groupRoles = null,
        int? sessionHours = null,
        string? groupClaim = null,
        string? scopes = null,
        bool? isEnabled = null) => new
        {
            id = "contoso",
            name = "Contoso",
            isEnabled,
            openIdConnect = new { authority = FakeProvider.Authority, clientId = FakeProvider.ClientId, groupClaim, scopes },
            whoGetsIn,
            groupRoles,
            sessionHours,
        };

    private static async Task<JsonNode> AddMethodAsync(TestApi own, object request) =>
        await ReadAsync(await own.Client.PostAsJsonAsync(Methods, request), HttpStatusCode.Created);

    private static async Task<JsonNode?> FindUserAsync(TestApi own, string name) =>
        (await ReadAsync(await own.Client.GetAsync(Users), HttpStatusCode.OK)).AsArray().SingleOrDefault(user => Text(user!["name"]) == name);

    /// <summary>Someone goes to sign in with the method, signs in at the provider, and comes back.</summary>
    private static async Task<HttpResponseMessage> SignInAsync(
        TestApi own, FakeProvider provider, string subject, string name, string[]? groups = null)
    {
        var browser = own.Anonymous();
        var sent = await browser.GetAsync("/api/session/methods/contoso/start");
        Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);
        var back = new HttpRequestMessage(HttpMethod.Get, provider.SignIn(sent.Headers.Location!, subject, name, groups).PathAndQuery);
        back.Headers.Add("Cookie", CookieOf(sent, TestApi.SignInAttemptCookie)!.Split(';')[0]);
        return await browser.SendAsync(back);
    }

    private static string? CookieOf(HttpResponseMessage answer, string name) =>
        answer.Headers.TryGetValues("Set-Cookie", out var cookies)
            ? cookies.SingleOrDefault(cookie => cookie.StartsWith($"{name}=", StringComparison.Ordinal))
            : null;

    /// <summary>Checks that someone was let in, and answers with who they are signed in as, and a client that holds their session.</summary>
    private static async Task<(JsonNode User, HttpClient Client)> AssertLetInAsync(TestApi own, HttpResponseMessage answer)
    {
        Assert.Equal(HttpStatusCode.Redirect, answer.StatusCode);
        Assert.Null(CookieOf(answer, TestApi.SignInProblemCookie));
        var client = own.Holding(answer);
        return ((await ReadAsync(await client.GetAsync("/api/session"), HttpStatusCode.OK))["user"]!, client);
    }

    /// <summary>Checks that nobody was let in, and answers with what the page that signs in is told of why.</summary>
    private static JsonNode AssertNotLetIn(HttpResponseMessage answer, string code)
    {
        Assert.Equal(HttpStatusCode.Redirect, answer.StatusCode);
        Assert.Null(CookieOf(answer, TestApi.SessionCookie));
        var cookie = CookieOf(answer, TestApi.SignInProblemCookie);
        Assert.NotNull(cookie);
        var problem = JsonNode.Parse(Uri.UnescapeDataString(cookie.Split(';')[0][(TestApi.SignInProblemCookie.Length + 1)..]))!;
        Assert.Equal(code, Text(problem["code"]));
        return problem;
    }

    private static string? Text(JsonNode? node) => node?.GetValue<string>();

    // Everyone

    [Fact]
    public async Task ThroughAMethodThatLetsInEveryoneSomeoneIsMadeAUserAsAConsumerWhenTheyFirstCome()
    {
        var (own, provider) = await StartDeploymentAsync();
        await using var disposing = own;
        var added = await AddMethodAsync(own, Request("Everyone"));
        Assert.Equal(("Everyone", 10), (Text(added["whoGetsIn"]), added["sessionHours"]!.GetValue<int>()));
        Assert.Empty(added["groupRoles"]!.AsArray());
        Assert.Null(added["openIdConnect"]!["groupClaim"]);

        // Nobody added Dee. She is let in, and is a user from then on: a consumer, made by the method.
        var (dee, _) = await AssertLetInAsync(own, await SignInAsync(own, provider, "sub-of-dee", "Dee@Contoso.com"));
        Assert.Equal(("dee@contoso.com", "Consumer", "Contoso"), (Text(dee["name"]), Text(dee["role"]), Text(dee["signInMethod"])));
        var listed = (await FindUserAsync(own, "dee@contoso.com"))!;
        Assert.Equal(
            ("contoso", "dee@contoso.com", "sign-in method contoso"),
            (Text(listed["signInMethod"]), Text(listed["nameAtProvider"]), Text(listed["createdBy"])));
        Assert.NotNull(listed["linkedAt"]);
        Assert.False(listed["roleIsFromProvider"]!.GetValue<bool>());
        Assert.False(listed["hasPassword"]!.GetValue<bool>());
        Assert.Equal(1, (await ReadAsync(await own.Client.GetAsync(Methods), HttpStatusCode.OK))["methods"]![0]!["userCount"]!.GetValue<int>());

        // An administrator gives her another role, which she has when she comes again.
        await ReadAsync(await own.Client.PutAsJsonAsync($"{Users}/dee@contoso.com", new { role = "Engineer", isEnabled = true }), HttpStatusCode.OK);
        var (again, _) = await AssertLetInAsync(own, await SignInAsync(own, provider, "sub-of-dee", "dee@contoso.com", ["abcdw-admins"]));
        Assert.Equal("Engineer", Text(again["role"]));

        // A provider takes over nobody who is a user here already, and makes nobody a user under a name no user can have.
        await ReadAsync(await own.Client.PostAsJsonAsync(Users, new { name = "ben", role = "Engineer", password = Password }), HttpStatusCode.Created);
        var taken = AssertNotLetIn(await SignInAsync(own, provider, "sub-of-another-ben", "Ben"), "name-taken");
        Assert.Equal(("Contoso", "ben"), (Text(taken["method"]), Text(taken["name"])));
        Assert.True((await FindUserAsync(own, "ben"))!["hasPassword"]!.GetValue<bool>());
        var unusable = AssertNotLetIn(await SignInAsync(own, provider, "sub-of-eve", "Eve Adams"), "name-unusable");
        Assert.Equal("eve adams", Text(unusable["name"]));
        Assert.Contains(own.Log.Messages, message => message.Contains("was not let in: name-unusable"));

        // Kept from signing in by an administrator, she is not let in.
        await ReadAsync(await own.Client.PutAsJsonAsync($"{Users}/dee@contoso.com", new { role = "Engineer", isEnabled = false }), HttpStatusCode.OK);
        AssertNotLetIn(await SignInAsync(own, provider, "sub-of-dee", "dee@contoso.com"), "may-not-sign-in");
    }

    // Those with a role

    [Fact]
    public async Task ThroughAMethodThatGoesByRolesTheProvidersGroupsSayWhoMayDoWhat()
    {
        var (own, provider) = await StartDeploymentAsync();
        await using var disposing = own;
        var added = await AddMethodAsync(own, Request("ThoseWithARole", ThreeGroups, scopes: "groups"));
        Assert.Equal("ThoseWithARole", Text(added["whoGetsIn"]));
        Assert.Equal(
            ["abcdw-admins=Administrator", "abcdw-engineers=Engineer", "abcdw-readers=Consumer"],
            added["groupRoles"]!.AsArray().Select(each => $"{Text(each!["group"])}={Text(each["role"])}"));
        Assert.Equal(("groups", "groups"), (Text(added["openIdConnect"]!["groupClaim"]), Text(added["openIdConnect"]!["scopes"])));

        // The provider is asked for the other scopes the method names, beside the ones it is always asked for.
        var sent = await own.Anonymous().GetAsync("/api/session/methods/contoso/start");
        Assert.Equal("openid profile email groups", QueryHelpers.ParseQuery(sent.Headers.Location!.Query)["scope"]);

        // In none of the groups, or with nothing said of groups: not let in, no user is made, and the log says what the provider named.
        var none = AssertNotLetIn(await SignInAsync(own, provider, "sub-of-ben", "ben", ["everyone", "staff"]), "no-role");
        Assert.Equal(("Contoso", "ben"), (Text(none["method"]), Text(none["name"])));
        Assert.Contains(
            own.Log.Messages,
            message => message.Contains("none of the groups the method gives a role for is among those the provider named in the claim 'groups': everyone, staff."));
        AssertNotLetIn(await SignInAsync(own, provider, "sub-of-ben", "ben"), "no-role");
        Assert.Contains(own.Log.Messages, message => message.Contains("in the claim 'groups': it said nothing under that name."));
        Assert.Null(await FindUserAsync(own, "ben"));

        // In a group that gives a role, he is made a user with it, and his role is the provider's to say.
        var (ben, bens) = await AssertLetInAsync(own, await SignInAsync(own, provider, "sub-of-ben", "ben", ["staff", "abcdw-engineers"]));
        Assert.Equal(("ben", "Engineer", "Contoso"), (Text(ben["name"]), Text(ben["role"]), Text(ben["signInMethod"])));
        var listed = (await FindUserAsync(own, "ben"))!;
        Assert.True(listed["roleIsFromProvider"]!.GetValue<bool>());
        Assert.Equal("sign-in method contoso", Text(listed["createdBy"]));
        await ReadAsync(await bens.PostAsJsonAsync("/api/references", Countries(Unique())), HttpStatusCode.Created);

        // So an administrator does not give him another here, and can still keep him from signing in.
        await AssertProblemAsync(
            await own.Client.PutAsJsonAsync($"{Users}/ben", new { role = "Administrator", isEnabled = true }),
            HttpStatusCode.Conflict,
            "The role of 'ben' is what Contoso says of their groups each time they sign in");
        await ReadAsync(await own.Client.PutAsJsonAsync($"{Users}/ben", new { role = "Engineer", isEnabled = false }), HttpStatusCode.OK);
        AssertNotLetIn(await SignInAsync(own, provider, "sub-of-ben", "ben", ["abcdw-admins"]), "may-not-sign-in");
        await ReadAsync(await own.Client.PutAsJsonAsync($"{Users}/ben", new { role = "Engineer", isEnabled = true }), HttpStatusCode.OK);

        // In other groups later, he has the highest role they give from the moment he signs in, and the session he had is over.
        (_, bens) = await AssertLetInAsync(own, await SignInAsync(own, provider, "sub-of-ben", "ben", ["abcdw-engineers"]));
        var (raised, asAdministrator) = await AssertLetInAsync(
            own, await SignInAsync(own, provider, "sub-of-ben", "ben", ["abcdw-readers", "ABCDW-Admins"]));
        Assert.Equal("Administrator", Text(raised["role"]));
        await AssertProblemAsync(await bens.GetAsync("/api/references"), HttpStatusCode.Unauthorized);
        await ReadAsync(await asAdministrator.GetAsync(Methods), HttpStatusCode.OK);
        Assert.Equal("sign-in method contoso", Text((await FindUserAsync(own, "ben"))!["changedBy"]));

        // In none any more, he is not let in and is signed out. He stays listed as the user he was.
        AssertNotLetIn(await SignInAsync(own, provider, "sub-of-ben", "ben", ["staff"]), "no-role");
        await AssertProblemAsync(await asAdministrator.GetAsync(Methods), HttpStatusCode.Unauthorized);
        Assert.Equal("Administrator", Text((await FindUserAsync(own, "ben"))!["role"]));

        // In a group again, he has the role it gives.
        var (back, _) = await AssertLetInAsync(own, await SignInAsync(own, provider, "sub-of-ben", "ben", ["abcdw-readers"]));
        Assert.Equal("Consumer", Text(back["role"]));
    }

    [Fact]
    public async Task AnAdministratorWhoSignsInWithAMethodDoesNotStopItFromBeingOfferedThemselves()
    {
        var (own, provider) = await StartDeploymentAsync();
        await using var disposing = own;
        await AddMethodAsync(own, Request("ThoseWithARole", ThreeGroups));
        var (_, ana) = await AssertLetInAsync(own, await SignInAsync(own, provider, "sub-of-ana", "ana", ["abcdw-admins"]));
        var (_, ben) = await AssertLetInAsync(own, await SignInAsync(own, provider, "sub-of-ben", "ben", ["abcdw-engineers"]));

        // She would be signed out with no way back in. Someone who signs in another way can.
        await AssertProblemAsync(
            await ana.PutAsJsonAsync($"{Methods}/contoso", Request("ThoseWithARole", ThreeGroups, isEnabled: false)),
            HttpStatusCode.Conflict,
            "You sign in with sign-in method 'contoso' yourself");

        // Saying that other groups give roles signs out whoever came in through it, but for her, who said so.
        await ReadAsync(
            await ana.PutAsJsonAsync($"{Methods}/contoso", Request("ThoseWithARole", [new { group = "abcdw-admins", role = "Administrator" }])),
            HttpStatusCode.OK);
        await AssertProblemAsync(await ben.GetAsync("/api/references"), HttpStatusCode.Unauthorized);
        await ReadAsync(await ana.GetAsync(Methods), HttpStatusCode.OK);

        await ReadAsync(
            await own.Client.PutAsJsonAsync($"{Methods}/contoso", Request("ThoseWithARole", ThreeGroups, isEnabled: false)), HttpStatusCode.OK);
        await AssertProblemAsync(await ana.GetAsync(Methods), HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task AMethodThatGoesByRolesSaysWhichGroupGivesWhichRole()
    {
        var (own, _) = await StartDeploymentAsync();
        await using var disposing = own;

        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync(Methods, Request("ThoseWithARole")), HttpStatusCode.BadRequest, "Until one does, nobody would get in");
        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync(Methods, Request("ThoseWithARole", [new { group = "abcdw-admins" }])),
            HttpStatusCode.BadRequest,
            "The group 'abcdw-admins' is given no role");
        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync(
                Methods,
                Request("ThoseWithARole", [new { group = "Admins", role = "Administrator" }, new { group = "admins", role = "Engineer" }])),
            HttpStatusCode.BadRequest,
            "is given a role more than once");
        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync(Methods, Request("Everyone", sessionHours: 0)), HttpStatusCode.BadRequest, "stays signed in for 1 to 168 hours");
        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync(Methods, Request("Everyone", scopes: "gr\"oups")), HttpStatusCode.BadRequest, "The other scopes");
        await AssertProblemAsync(await own.Client.PostAsJsonAsync(Methods, Request("Whoever")), HttpStatusCode.BadRequest);
        Assert.Empty((await ReadAsync(await own.Client.GetAsync(Methods), HttpStatusCode.OK))["methods"]!.AsArray());

        // Said nothing of who gets in, a method lets in those an administrator added, for ten hours.
        var plain = await AddMethodAsync(
            own, new { id = "contoso", name = "Contoso", openIdConnect = new { authority = FakeProvider.Authority, clientId = FakeProvider.ClientId } });
        Assert.Equal(("ThoseAdded", 10), (Text(plain["whoGetsIn"]), plain["sessionHours"]!.GetValue<int>()));

        // Changed to go by roles, in a claim of another name, and back: nothing of the groups is kept then.
        var byRole = await ReadAsync(
            await own.Client.PutAsJsonAsync($"{Methods}/contoso", Request("ThoseWithARole", ThreeGroups, sessionHours: 8, groupClaim: "roles")),
            HttpStatusCode.OK);
        Assert.Equal(("ThoseWithARole", 8, "roles"), (Text(byRole["whoGetsIn"]), byRole["sessionHours"]!.GetValue<int>(), Text(byRole["openIdConnect"]!["groupClaim"])));
        Assert.Equal(3, byRole["groupRoles"]!.AsArray().Count);
        var back = await ReadAsync(await own.Client.PutAsJsonAsync($"{Methods}/contoso", Request("ThoseAdded", ThreeGroups)), HttpStatusCode.OK);
        Assert.Empty(back["groupRoles"]!.AsArray());
        Assert.Null(back["openIdConnect"]!["groupClaim"]);
    }

    // A provider whose proof is thin

    [Fact]
    public async Task AProviderWhoseProofSaysLittleIsAskedForMoreAndWhatItSaysOfSomeoneElseIsNotTaken()
    {
        var (own, provider) = await StartDeploymentAsync(new FakeProvider { KeepsItsProofThin = true, GroupClaim = "roles" });
        await using var disposing = own;
        await AddMethodAsync(own, Request("ThoseWithARole", ThreeGroups, groupClaim: "roles"));

        // What it calls her, and her groups, are had where it says more of whoever signed in.
        var (cy, _) = await AssertLetInAsync(own, await SignInAsync(own, provider, "sub-of-cy", "Cy@Contoso.com", ["abcdw-engineers"]));
        Assert.Equal(("cy@contoso.com", "Engineer"), (Text(cy["name"]), Text(cy["role"])));
        Assert.Equal(1, provider.AskedForMore);

        // What it says there of someone else than its proof names is not taken, and the log says so.
        provider.Fault = Fault.SaysMoreOfSomeoneElse;
        var refused = AssertNotLetIn(await SignInAsync(own, provider, "sub-of-cy", "cy@contoso.com", ["abcdw-admins"]), "provider-refused");
        Assert.Null(refused["name"]);
        Assert.Contains(own.Log.Messages, message => message.Contains("is of someone else than the proof names"));
        Assert.Equal("Engineer", Text((await FindUserAsync(own, "cy@contoso.com"))!["role"]));

        // When it does not answer there, nothing says what it calls her, so she is not let in.
        provider.Fault = Fault.SaysNoMore;
        AssertNotLetIn(await SignInAsync(own, provider, "sub-of-cy", "cy@contoso.com", ["abcdw-admins"]), "provider-refused");
        Assert.Contains(own.Log.Messages, message => message.Contains("does not say what it calls whoever signed in"));

        // And it is taken again once it is hers.
        var (raised, _) = await AssertLetInAsync(own, await SignInAsync(own, provider, "sub-of-cy", "cy@contoso.com", ["abcdw-admins"]));
        Assert.Equal("Administrator", Text(raised["role"]));
    }

    [Fact]
    public async Task AProviderThatSaysEverythingInItsProofIsNotAskedForMore()
    {
        var (own, provider) = await StartDeploymentAsync();
        await using var disposing = own;
        await AddMethodAsync(own, Request("ThoseWithARole", ThreeGroups));
        var before = provider.RequestCount;

        await AssertLetInAsync(own, await SignInAsync(own, provider, "sub-of-cy", "cy", ["abcdw-readers"]));

        // What it says of itself, its keys, and its proof: three questions, and none where it would say more.
        Assert.Equal(0, provider.AskedForMore);
        Assert.InRange(provider.RequestCount - before, 1, 3);
    }

    // For how long

    [Fact]
    public async Task SomeoneWhoCameInThroughAMethodIsSentToTheProviderAgainOnceItsHoursAreUp()
    {
        var clock = new MovableClock();
        var (own, provider) = await StartDeploymentAsync(clock: clock);
        await using var disposing = own;
        await AddMethodAsync(own, Request("Everyone", sessionHours: 2));

        // Ben signs in with a password of his own choosing.
        await new UserController(own.Sql).AddAsync("ben", UserRole.Engineer);
        await new PasswordSignIn(own.Sql).SetAsync("ben", new SqlSecret(Password), mustChange: false);
        var ben = own.Holding(await own.Anonymous().PostAsJsonAsync("/api/session", new { name = "ben", password = Password }));
        var (_, dee) = await AssertLetInAsync(own, await SignInAsync(own, provider, "sub-of-dee", "dee"));

        // Used all along, she is signed in for the two hours the method says.
        for (var minutes = 20; minutes <= 100; minutes += 20)
        {
            clock.Advance(TimeSpan.FromMinutes(20));
            await ReadAsync(await dee.GetAsync("/api/references"), HttpStatusCode.OK);
            await ReadAsync(await ben.GetAsync("/api/references"), HttpStatusCode.OK);
        }

        // Then she is not, and is told to sign in. He signed in with a password, and still is.
        clock.Advance(TimeSpan.FromMinutes(25));
        var over = await ReadAsync(await dee.GetAsync("/api/references"), HttpStatusCode.Unauthorized);
        Assert.Equal("not-signed-in", Text(over["code"]));
        await ReadAsync(await ben.GetAsync("/api/references"), HttpStatusCode.OK);
        Assert.Null((await ReadAsync(await dee.GetAsync("/api/session"), HttpStatusCode.OK))["user"]);

        // She comes through the provider again, for another two hours.
        (_, dee) = await AssertLetInAsync(own, await SignInAsync(own, provider, "sub-of-dee", "dee"));
        clock.Advance(TimeSpan.FromMinutes(90));
        await ReadAsync(await dee.GetAsync("/api/references"), HttpStatusCode.OK);
    }

    // Whom a password is taken from

    [Fact]
    public async Task PasswordsCanBeKeptForAdministratorsAlone()
    {
        var (own, provider) = await StartDeploymentAsync();
        await using var disposing = own;
        await AddMethodAsync(own, Request("Everyone"));
        await ReadAsync(await own.Client.PostAsJsonAsync(Users, new { name = "ana", role = "Administrator", password = Password }), HttpStatusCode.Created);
        await ReadAsync(await own.Client.PostAsJsonAsync(Users, new { name = "ben", role = "Engineer", password = Password }), HttpStatusCode.Created);
        var ben = own.Holding(await own.Anonymous().PostAsJsonAsync("/api/session", new { name = "ben", password = Password }));
        var (_, dee) = await AssertLetInAsync(own, await SignInAsync(own, provider, "sub-of-dee", "dee"));
        await ReadAsync(await ben.GetAsync("/api/session"), HttpStatusCode.OK);

        // Until an administrator says otherwise a password is taken from everyone, and it is said who would be kept out.
        var before = await ReadAsync(await own.Client.GetAsync(PasswordRule), HttpStatusCode.OK);
        Assert.False(before["administratorsOnly"]!.GetValue<bool>());
        Assert.Equal(["ben"], before["usersKeptOut"]!.AsArray().Select(Text));
        Assert.False((await ReadAsync(await own.Anonymous().GetAsync("/api/session"), HttpStatusCode.OK))["passwordsAreForAdministrators"]!.GetValue<bool>());
        Assert.False((await FindUserAsync(own, "ben"))!["passwordIsNotTaken"]!.GetValue<bool>());
        await AssertProblemAsync(await own.Client.PutAsJsonAsync(PasswordRule, new { }), HttpStatusCode.BadRequest, "was not said");

        // For administrators alone: he is signed out, and his password is not taken, with no word of why.
        var limited = await ReadAsync(await own.Client.PutAsJsonAsync(PasswordRule, new { administratorsOnly = true }), HttpStatusCode.OK);
        Assert.True(limited["administratorsOnly"]!.GetValue<bool>());
        Assert.Equal(["ben"], limited["usersKeptOut"]!.AsArray().Select(Text));
        await AssertProblemAsync(await ben.GetAsync("/api/references"), HttpStatusCode.Unauthorized);
        await AssertProblemAsync(
            await own.Anonymous().PostAsJsonAsync("/api/session", new { name = "ben", password = Password }),
            HttpStatusCode.Unauthorized,
            "The name or the password is not right");

        // An administrator's is, and whoever came in through a method is still signed in.
        await ReadAsync(await own.Anonymous().PostAsJsonAsync("/api/session", new { name = "ana", password = Password }), HttpStatusCode.OK);
        await ReadAsync(await dee.GetAsync("/api/references"), HttpStatusCode.OK);

        // Someone who is about to sign in is told, and the list of users says whose password is not taken.
        Assert.True((await ReadAsync(await own.Anonymous().GetAsync("/api/session"), HttpStatusCode.OK))["passwordsAreForAdministrators"]!.GetValue<bool>());
        Assert.True((await FindUserAsync(own, "ben"))!["passwordIsNotTaken"]!.GetValue<bool>());
        Assert.False((await FindUserAsync(own, "ana"))!["passwordIsNotTaken"]!.GetValue<bool>());
        Assert.False((await FindUserAsync(own, "dee"))!["passwordIsNotTaken"]!.GetValue<bool>());

        // Nobody else is given a password that would not be taken. An administrator is.
        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync(Users, new { name = "cy", role = "Consumer", password = Password }),
            HttpStatusCode.Conflict,
            "Passwords are for administrators alone in this deployment, so one would not be taken from 'cy'");
        await AssertProblemAsync(
            await own.Client.PutAsJsonAsync($"{Users}/ben/password", new { password = Password }), HttpStatusCode.Conflict, "would not be taken from 'ben'");
        await AssertProblemAsync(
            await own.Client.PutAsJsonAsync($"{Users}/dee/password", new { password = Password }), HttpStatusCode.Conflict, "would not be taken from 'dee'");
        await ReadAsync(await own.Client.PostAsJsonAsync(Users, new { name = "root", role = "Administrator", password = Password }), HttpStatusCode.Created);
        await ReadAsync(await own.Client.PostAsJsonAsync(Users, new { name = "cy", role = "Consumer", signInMethod = "contoso" }), HttpStatusCode.Created);

        // For everyone again, his is taken as it was.
        var open = await ReadAsync(await own.Client.PutAsJsonAsync(PasswordRule, new { administratorsOnly = false }), HttpStatusCode.OK);
        Assert.False(open["administratorsOnly"]!.GetValue<bool>());
        await ReadAsync(await own.Anonymous().PostAsJsonAsync("/api/session", new { name = "ben", password = Password }), HttpStatusCode.OK);
    }

    [Fact]
    public async Task ADatabaseThatWasSetUpBeforeThatCouldBeSaidTakesAPasswordFromEveryoneAndSaysWhatIsMissing()
    {
        var own = await Api.StartApiAsync(await Api.CreateDatabaseAsync(), new SecretStoreSettings { Key = SecretKey.Create() }, signedIn: false);
        await using var disposing = own;
        await new AbcDwDatabase(
            own.Sql, AbcDwDatabase.OwnSchemas, AbcDwDatabase.OwnTables.Where(table => table.Name.Name != "sign_in_rule").ToArray())
            .SetUpAsync();
        await new UserController(own.Sql).AddAsync("ana", UserRole.Administrator);
        await new UserController(own.Sql).AddAsync("ben", UserRole.Engineer);
        await new PasswordSignIn(own.Sql).SetAsync("ana", new SqlSecret(Password), mustChange: false);
        await new PasswordSignIn(own.Sql).SetAsync("ben", new SqlSecret(Password), mustChange: false);

        // Everyone signs in with their password as before, and the list of users and of methods is read.
        Assert.False((await ReadAsync(await own.Client.GetAsync("/api/session"), HttpStatusCode.OK))["passwordsAreForAdministrators"]!.GetValue<bool>());
        await ReadAsync(await own.Anonymous().PostAsJsonAsync("/api/session", new { name = "ben", password = Password }), HttpStatusCode.OK);
        var ana = own.Holding(await own.Anonymous().PostAsJsonAsync("/api/session", new { name = "ana", password = Password }));
        Assert.All(
            (await ReadAsync(await ana.GetAsync(Users), HttpStatusCode.OK)).AsArray(), user => Assert.False(user!["passwordIsNotTaken"]!.GetValue<bool>()));
        await ReadAsync(await ana.GetAsync(Methods), HttpStatusCode.OK);
        Assert.False((await ReadAsync(await ana.GetAsync(PasswordRule), HttpStatusCode.OK))["administratorsOnly"]!.GetValue<bool>());

        // Saying otherwise takes the table, which setting the database up adds.
        var missing = await ReadAsync(await ana.PutAsJsonAsync(PasswordRule, new { administratorsOnly = true }), HttpStatusCode.Conflict);
        Assert.Equal("database-not-set-up", Text(missing["code"]));
        Assert.Contains("access_registry.sign_in_rule", Text(missing["detail"]));
        await ReadAsync(await ana.PostAsJsonAsync("/api/administration/database/setup", new { }), HttpStatusCode.OK);
        await ReadAsync(await ana.PutAsJsonAsync(PasswordRule, new { administratorsOnly = true }), HttpStatusCode.OK);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await own.Anonymous().PostAsJsonAsync("/api/session", new { name = "ben", password = Password })).StatusCode);
    }
}
