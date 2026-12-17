using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.WebUtilities;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// Signing in with a sign-in method through the API, as a browser goes through it: sent to
/// the provider, sent back with a code, and let in when the provider's proof stands and is of
/// a user who signs in with the method. The provider is one of this process, which a test
/// has sign people in and answer as a provider that is not to be believed would.
/// </summary>
public sealed class ProviderSignInApiTests(ApiFixture api) : ApiTests(api)
{
    private const string Password = "a password of some length";

    /// <summary>The secret the provider gave the deployment, in the tests where it gave one.</summary>
    private const string Secret = "what-the-provider-gave-the-deployment";

    /// <summary>
    /// A deployment of its own, whose client is an administrator, with a provider and the
    /// sign-in method <c>contoso</c> that asks it.
    /// </summary>
    private async Task<(TestApi Api, FakeProvider Provider)> StartDeploymentAsync(
        TimeProvider? clock = null, bool withSecret = false, string? nameClaim = null)
    {
        var provider = new FakeProvider { Clock = clock ?? TimeProvider.System };
        var own = await Api.StartApiAsync(
            await Api.CreateDatabaseAsync(), new SecretStoreSettings { Key = SecretKey.Create() }, clock, provider: provider);
        await new AbcDwDatabase(own.Sql).SetUpAsync();
        if (withSecret)
        {
            provider.ClientSecret = Secret;
            await ReadAsync(
                await own.Client.PutAsJsonAsync("/api/administration/secrets/contoso_sign_in", new { value = Secret }), HttpStatusCode.OK);
        }

        await AddMethodAsync(own, "contoso", "Contoso", withSecret ? "contoso_sign_in" : null, nameClaim);
        return (own, provider);
    }

    private static async Task AddMethodAsync(TestApi own, string id, string name, string? secret = null, string? nameClaim = null) =>
        await ReadAsync(
            await own.Client.PostAsJsonAsync(
                "/api/administration/sign-in-methods",
                new { id, name, secret, openIdConnect = new { authority = FakeProvider.Authority, clientId = FakeProvider.ClientId, nameClaim } }),
            HttpStatusCode.Created);

    /// <summary>An administrator adds a user who signs in with a method.</summary>
    private static async Task<JsonNode> AddUserAsync(
        TestApi own, string name, string role = "Engineer", string method = "contoso", string? nameAtProvider = null) =>
        await ReadAsync(
            await own.Client.PostAsJsonAsync("/api/administration/users", new { name, role, signInMethod = method, nameAtProvider }),
            HttpStatusCode.Created);

    private static async Task<JsonNode> FindUserAsync(TestApi own, string name) =>
        (await ReadAsync(await own.Client.GetAsync("/api/administration/users"), HttpStatusCode.OK))
        .AsArray().Single(user => Text(user!["name"]) == name)!;

    /// <summary>A browser goes to sign in with a method: answers with where it was sent, and the cookie it was given to hold.</summary>
    private static async Task<(Uri SentTo, string Attempt)> GoAsync(HttpClient browser, string method = "contoso", string? returnTo = null)
    {
        var sent = await browser.GetAsync(
            $"/api/session/methods/{method}/start{(returnTo is null ? "" : $"?returnTo={Uri.EscapeDataString(returnTo)}")}");
        Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);
        return (sent.Headers.Location!, SetCookieOf(sent, TestApi.SignInAttemptCookie)!.Split(';')[0]);
    }

    /// <summary>The browser comes back from the provider to where it was sent, with the cookie it holds.</summary>
    private static Task<HttpResponseMessage> ComeBackAsync(HttpClient browser, Uri back, string? attempt)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, back.PathAndQuery);
        if (attempt is not null)
        {
            request.Headers.Add("Cookie", attempt);
        }

        return browser.SendAsync(request);
    }

    /// <summary>Someone goes to sign in with a method, signs in at the provider, and comes back.</summary>
    private static async Task<HttpResponseMessage> SignInAsync(
        TestApi own, FakeProvider provider, string subject, string name, string method = "contoso", string? returnTo = null)
    {
        var browser = own.Anonymous();
        var (sentTo, attempt) = await GoAsync(browser, method, returnTo);
        return await ComeBackAsync(browser, provider.SignIn(sentTo, subject, name), attempt);
    }

    /// <summary>What an answer says of a cookie, with everything it says of how the browser is to keep it, or null when it says nothing of it.</summary>
    private static string? SetCookieOf(HttpResponseMessage answer, string name) =>
        answer.Headers.TryGetValues("Set-Cookie", out var cookies)
            ? cookies.SingleOrDefault(cookie => cookie.StartsWith($"{name}=", StringComparison.Ordinal))
            : null;

    /// <summary>Checks that nobody was let in, and answers with what the page that signs in is told of why.</summary>
    private static JsonNode AssertNotLetIn(HttpResponseMessage answer, string code, string returnPath = "/")
    {
        Assert.Equal(HttpStatusCode.Redirect, answer.StatusCode);
        Assert.Equal(returnPath, answer.Headers.Location!.OriginalString);
        Assert.Null(SetCookieOf(answer, TestApi.SessionCookie));
        var cookie = SetCookieOf(answer, TestApi.SignInProblemCookie);
        Assert.NotNull(cookie);
        var problem = JsonNode.Parse(Uri.UnescapeDataString(cookie.Split(';')[0][(TestApi.SignInProblemCookie.Length + 1)..]))!;
        Assert.Equal(code, Text(problem["code"]));
        return problem;
    }

    private static string? Text(JsonNode? node) => node?.GetValue<string>();

    [Fact]
    public async Task SomeoneAnAdministratorAddedSignsInThroughTheProviderAndIsThatUserFromThenOn()
    {
        var (own, provider) = await StartDeploymentAsync(withSecret: true);
        await using var disposing = own;

        // Added with the method they sign in with, in place of a password.
        var added = await AddUserAsync(own, "ana@contoso.com");
        Assert.Equal(("contoso", "Contoso", "ana@contoso.com"), (Text(added["signInMethod"]), Text(added["signInMethodName"]), Text(added["nameAtProvider"])));
        Assert.Null(added["linkedAt"]);
        Assert.False(added["hasPassword"]!.GetValue<bool>());

        // Someone who is not signed in is offered the method by its name.
        var browser = own.Anonymous();
        var before = await ReadAsync(await browser.GetAsync("/api/session"), HttpStatusCode.OK);
        Assert.Null(before["user"]);
        var offered = Assert.Single(before["methods"]!.AsArray());
        Assert.Equal(("contoso", "Contoso"), (Text(offered!["id"]), Text(offered["name"])));

        // The browser is sent to the provider, with what ties the answer to this attempt, and holds the attempt in a cookie.
        var sent = await browser.GetAsync("/api/session/methods/contoso/start?returnTo=%2Fdata-sources%2Ferp%3Ftab%3Drows");
        Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);
        var asked = QueryHelpers.ParseQuery(sent.Headers.Location!.Query);
        Assert.Equal(FakeProvider.ClientId, asked["client_id"]);
        Assert.Equal("http://localhost/api/session/methods/contoso/callback", asked["redirect_uri"]);
        Assert.Equal("openid profile email", asked["scope"]);
        Assert.All(new[] { "state", "nonce", "code_challenge" }, name => Assert.Equal(43, asked[name].ToString().Length));
        var held = SetCookieOf(sent, TestApi.SignInAttemptCookie)!.ToLowerInvariant();
        Assert.Contains("httponly", held);
        Assert.Contains("samesite=lax", held);
        Assert.Contains("path=/api/session", held);
        Assert.Contains("max-age=600", held);
        Assert.DoesNotContain(asked["state"].ToString(), SetCookieOf(sent, TestApi.SignInAttemptCookie));

        // Back from the provider, in whatever capitals it calls her, she is let in and sent on to where she was going.
        var done = await ComeBackAsync(
            browser,
            provider.SignIn(sent.Headers.Location, "sub-of-ana", "Ana@Contoso.com"),
            SetCookieOf(sent, TestApi.SignInAttemptCookie)!.Split(';')[0]);
        Assert.Equal(HttpStatusCode.Redirect, done.StatusCode);
        Assert.Equal("/data-sources/erp?tab=rows", done.Headers.Location!.OriginalString);
        Assert.Null(SetCookieOf(done, TestApi.SignInProblemCookie));
        var session = TestApi.SessionCookieOf(done).ToLowerInvariant();
        Assert.Contains("httponly", session);
        Assert.Contains("samesite=strict", session);
        Assert.StartsWith("abcdw_sign_in=;", SetCookieOf(done, TestApi.SignInAttemptCookie));

        // The host showed the provider the secret and what the challenge was made from, and nobody else did.
        var redeemed = Assert.Single(provider.Redeemed);
        Assert.Equal((Secret, FakeProvider.ClientId), (redeemed["client_secret"], redeemed["client_id"]));
        Assert.Equal(43, redeemed["code_verifier"].Length);

        // She is signed in as the user she was added as, with the role she was given and no password to change.
        var ana = own.Holding(done);
        var signedIn = await ReadAsync(await ana.GetAsync("/api/session"), HttpStatusCode.OK);
        Assert.Equal(
            ("ana@contoso.com", "Engineer", "Contoso", false),
            (Text(signedIn["user"]!["name"]), Text(signedIn["user"]!["role"]), Text(signedIn["user"]!["signInMethod"]), signedIn["user"]!["mustChangePassword"]!.GetValue<bool>()));
        Assert.Empty(signedIn["methods"]!.AsArray());
        await ReadAsync(await ana.PostAsJsonAsync("/api/references", Countries(Unique())), HttpStatusCode.Created);
        await AssertProblemAsync(
            await ana.PutAsJsonAsync("/api/session/password", new { current = Password, replacement = "another password of some length" }),
            HttpStatusCode.Conflict,
            "You sign in with Contoso");
        Assert.NotNull((await FindUserAsync(own, "ana@contoso.com"))["linkedAt"]);

        // What lets the host into the provider is not written to the log: the secret, and what the challenge was
        // made from. The code is in the address the browser came back to, which a log of requests holds: it is
        // good once, and only together with those two.
        Assert.DoesNotContain(own.Log.Messages, message => message.Contains(Secret) || message.Contains(redeemed["code_verifier"]));

        // Called otherwise at the provider later, she is the user she was, and what she is called now is kept.
        var again = await SignInAsync(own, provider, "sub-of-ana", "ana.silva@contoso.com");
        Assert.Equal(HttpStatusCode.Redirect, again.StatusCode);
        Assert.Equal("/", again.Headers.Location!.OriginalString);
        var later = await ReadAsync(await own.Holding(again).GetAsync("/api/session"), HttpStatusCode.OK);
        Assert.Equal("ana@contoso.com", Text(later["user"]!["name"]));
        Assert.Equal("ana.silva@contoso.com", Text((await FindUserAsync(own, "ana@contoso.com"))["nameAtProvider"]));
    }

    [Fact]
    public async Task SomeoneNobodyAddedIsNotLetInAndThePageThatSignsInIsToldWhy()
    {
        var (own, provider) = await StartDeploymentAsync();
        await using var disposing = own;

        var answer = await SignInAsync(own, provider, "sub-of-eve", "Eve@Contoso.com", returnTo: "/reference-data");
        var problem = AssertNotLetIn(answer, "not-added", "/reference-data");
        Assert.Equal(("Contoso", "eve@contoso.com"), (Text(problem["method"]), Text(problem["name"])));

        // The page reads why, so the cookie is one that scripts can read, for two minutes.
        var cookie = SetCookieOf(answer, TestApi.SignInProblemCookie)!.ToLowerInvariant();
        Assert.DoesNotContain("httponly", cookie);
        Assert.Contains("max-age=120", cookie);
        Assert.Contains("path=/", cookie);

        // A provider makes nobody a user who is one under the same name already, as one who signs in with a password.
        await ReadAsync(
            await own.Client.PostAsJsonAsync(
                "/api/administration/users", new { name = "eve@contoso.com", role = "Administrator", password = Password }),
            HttpStatusCode.Created);
        AssertNotLetIn(await SignInAsync(own, provider, "sub-of-eve", "eve@contoso.com"), "not-added");
        var eve = await FindUserAsync(own, "eve@contoso.com");
        Assert.True(eve["hasPassword"]!.GetValue<bool>());
        Assert.Null(eve["signInMethod"]);
    }

    [Fact]
    public async Task AUserWhoMayNotSignInAndSomeoneElseUnderTheirNameAreNotLetIn()
    {
        var (own, provider) = await StartDeploymentAsync();
        await using var disposing = own;
        await AddUserAsync(own, "ben", nameAtProvider: "Ben.Silva@Contoso.com");
        Assert.Equal("ben.silva@contoso.com", Text((await FindUserAsync(own, "ben"))["nameAtProvider"]));

        // Kept out by an administrator: the provider vouching for him changes nothing.
        await ReadAsync(
            await own.Client.PutAsJsonAsync("/api/administration/users/ben", new { role = "Engineer", isEnabled = false }), HttpStatusCode.OK);
        var keptOut = AssertNotLetIn(await SignInAsync(own, provider, "sub-of-ben", "ben.silva@contoso.com"), "may-not-sign-in");
        Assert.Equal("ben.silva@contoso.com", Text(keptOut["name"]));
        Assert.Null((await FindUserAsync(own, "ben"))["linkedAt"]);

        // Let in again, he comes under his own name here, whatever the provider calls him.
        await ReadAsync(
            await own.Client.PutAsJsonAsync("/api/administration/users/ben", new { role = "Engineer", isEnabled = true }), HttpStatusCode.OK);
        var ben = own.Holding(await SignInAsync(own, provider, "sub-of-ben", "ben.silva@contoso.com"));
        Assert.Equal("ben", Text((await ReadAsync(await ben.GetAsync("/api/session"), HttpStatusCode.OK))["user"]!["name"]));

        // Someone else the provider gives his name to is not him.
        AssertNotLetIn(await SignInAsync(own, provider, "sub-of-someone-else", "ben.silva@contoso.com"), "another-person");

        // Until an administrator says again how he signs in, as when the provider was set up anew.
        await ReadAsync(
            await own.Client.PutAsJsonAsync(
                "/api/administration/users/ben/sign-in-method", new { method = "contoso", nameAtProvider = "ben.silva@contoso.com" }),
            HttpStatusCode.OK);
        await AssertProblemAsync(await ben.GetAsync("/api/references"), HttpStatusCode.Unauthorized);
        Assert.Null((await FindUserAsync(own, "ben"))["linkedAt"]);
        Assert.Equal(HttpStatusCode.Redirect, (await SignInAsync(own, provider, "sub-of-someone-else", "ben.silva@contoso.com")).StatusCode);
        Assert.NotNull((await FindUserAsync(own, "ben"))["linkedAt"]);
    }

    [Fact]
    public async Task AnAnswerNobodyAskedForInThisBrowserIsNotTaken()
    {
        var clock = new MovableClock();
        var (own, provider) = await StartDeploymentAsync(clock);
        await using var disposing = own;
        await AddMethodAsync(own, "fabrikam", "Fabrikam");
        await AddUserAsync(own, "ana");
        var browser = own.Anonymous();

        // Without the cookie the attempt was begun with, as in another browser, and with one that was made up.
        var (sentTo, attempt) = await GoAsync(browser);
        var back = provider.SignIn(sentTo, "sub-of-ana", "ana");
        AssertNotLetIn(await ComeBackAsync(browser, back, null), "attempt-over");
        AssertNotLetIn(await ComeBackAsync(browser, back, $"{TestApi.SignInAttemptCookie}=AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"), "attempt-over");

        // With another state than the one the browser was sent with.
        var forged = new Uri(QueryHelpers.AddQueryString(
            back.GetLeftPart(UriPartial.Path),
            new Dictionary<string, string?> { ["code"] = QueryHelpers.ParseQuery(back.Query)["code"], ["state"] = new string('s', 43) }));
        AssertNotLetIn(await ComeBackAsync(browser, forged, attempt), "attempt-over");

        // At another method than the one the attempt was begun through.
        var elsewhere = new Uri(back.AbsoluteUri.Replace("/methods/contoso/", "/methods/fabrikam/", StringComparison.Ordinal));
        AssertNotLetIn(await ComeBackAsync(browser, elsewhere, attempt), "attempt-over");

        // None of that was an answer to ask the provider's proof for, and the real one still is.
        Assert.Empty(provider.Redeemed);
        Assert.Equal(HttpStatusCode.Redirect, (await ComeBackAsync(browser, back, attempt)).StatusCode);
        Assert.Single(provider.Redeemed);

        // An answer is taken once: the provider gives no proof for a code a second time.
        AssertNotLetIn(await ComeBackAsync(browser, back, attempt), "provider-refused");

        // And an attempt lasts ten minutes.
        var (slowTo, slow) = await GoAsync(browser);
        var late = provider.SignIn(slowTo, "sub-of-ana", "ana");
        clock.Advance(TimeSpan.FromMinutes(9));
        var (inTimeTo, inTime) = await GoAsync(browser);
        clock.Advance(TimeSpan.FromMinutes(2));
        AssertNotLetIn(await ComeBackAsync(browser, late, slow), "attempt-over");
        Assert.Equal(HttpStatusCode.Redirect, (await ComeBackAsync(browser, provider.SignIn(inTimeTo, "sub-of-ana", "ana"), inTime)).StatusCode);
    }

    [Theory]
    [InlineData(Fault.SignedByAnother)]
    [InlineData(Fault.IssuedByAnother)]
    [InlineData(Fault.MadeForAnotherClient)]
    [InlineData(Fault.MadeForAnotherAttempt)]
    [InlineData(Fault.RunOut)]
    [InlineData(Fault.SaysNoId)]
    [InlineData(Fault.SaysNoName)]
    public async Task AProofThatDoesNotStandLetsNobodyIn(Fault fault)
    {
        var (own, provider) = await StartDeploymentAsync();
        await using var disposing = own;
        await AddUserAsync(own, "ana");

        provider.Fault = fault;
        var problem = AssertNotLetIn(await SignInAsync(own, provider, "sub-of-ana", "ana", returnTo: "/data-sources"), "provider-refused", "/data-sources");

        // Whoever tried is told that it did not work, and the log of the host says why.
        Assert.Equal("Contoso", Text(problem["method"]));
        Assert.Null(problem["name"]);
        Assert.Contains(own.Log.Messages, message => message.Contains("Signing in with the method 'contoso' did not work"));
        Assert.Null((await FindUserAsync(own, "ana"))["linkedAt"]);

        // A proof that stands is taken as before.
        Assert.Equal(HttpStatusCode.Redirect, (await SignInAsync(own, provider, "sub-of-ana", "ana")).StatusCode);
        Assert.NotNull((await FindUserAsync(own, "ana"))["linkedAt"]);
    }

    [Fact]
    public async Task WhereTheProviderCallsSomeoneByTheirAddressAnAddressThatWasNeverVerifiedIsNotTaken()
    {
        var (own, provider) = await StartDeploymentAsync(nameClaim: "email");
        await using var disposing = own;
        await AddUserAsync(own, "ana@contoso.com");

        provider.Fault = Fault.AddressNotVerified;
        AssertNotLetIn(await SignInAsync(own, provider, "sub-of-ana", "ana@contoso.com"), "provider-refused");
        Assert.Contains(own.Log.Messages, message => message.Contains("is not verified"));
        Assert.Equal(HttpStatusCode.Redirect, (await SignInAsync(own, provider, "sub-of-ana", "ana@contoso.com")).StatusCode);
    }

    [Fact]
    public async Task AProviderThatSignsNobodyInOrDoesNotAnswerIsSaidSoAndTheLogSaysWhy()
    {
        var (own, provider) = await StartDeploymentAsync(withSecret: true);
        await using var disposing = own;
        await AddUserAsync(own, "ana");
        var browser = own.Anonymous();

        // Someone gives up at the provider.
        var (sentTo, attempt) = await GoAsync(browser, returnTo: "/data-sources");
        AssertNotLetIn(await ComeBackAsync(browser, FakeProvider.GiveUp(sentTo), attempt), "provider-refused", "/data-sources");
        Assert.Contains(own.Log.Messages, message => message.Contains("access_denied") && message.Contains("The person closed the window"));
        Assert.Empty(provider.Redeemed);

        // The secret the method names is not the one the provider gave: the provider says so, and the log says what it said.
        provider.ClientSecret = "another secret than the deployment has";
        AssertNotLetIn(await SignInAsync(own, provider, "sub-of-ana", "ana"), "provider-refused");
        Assert.Contains(own.Log.Messages, message => message.Contains("invalid_client"));
        Assert.DoesNotContain(own.Log.Messages, message => message.Contains(Secret) || message.Contains("another secret than"));
        provider.ClientSecret = Secret;

        // The provider stops answering between sending the browser back and being asked for its proof.
        (sentTo, attempt) = await GoAsync(browser);
        var back = provider.SignIn(sentTo, "sub-of-ana", "ana");
        provider.IsDown = true;
        AssertNotLetIn(await ComeBackAsync(browser, back, attempt), "provider-unreachable");
        Assert.Contains(own.Log.Messages, message => message.Contains("actively refused"));
        Assert.Null((await FindUserAsync(own, "ana"))["linkedAt"]);
    }

    [Fact]
    public async Task AProviderThatCannotBeReachedSendsNoBrowserAnywhereButBack()
    {
        var (own, provider) = await StartDeploymentAsync();
        await using var disposing = own;
        provider.IsDown = true;

        var answer = await own.Anonymous().GetAsync("/api/session/methods/contoso/start?returnTo=%2Fdata-sources");
        var problem = AssertNotLetIn(answer, "provider-unreachable", "/data-sources");
        Assert.Equal("Contoso", Text(problem["method"]));
        Assert.Null(SetCookieOf(answer, TestApi.SignInAttemptCookie));
        Assert.Contains(own.Log.Messages, message => message.Contains("Nobody can sign in with the method 'contoso' right now"));
    }

    [Fact]
    public async Task AMethodThatIsNotOfferedSignsNobodyIn()
    {
        var (own, provider) = await StartDeploymentAsync();
        await using var disposing = own;
        await AddUserAsync(own, "ana");
        var browser = own.Anonymous();
        var (sentTo, attempt) = await GoAsync(browser);
        var ana = own.Holding(await SignInAsync(own, provider, "sub-of-ana", "ana"));
        await ReadAsync(await ana.GetAsync("/api/session"), HttpStatusCode.OK);

        // No longer offered, it is not shown, starts nothing, takes no answer, and signs out those who came in through it.
        await ReadAsync(
            await own.Client.PutAsJsonAsync(
                "/api/administration/sign-in-methods/contoso",
                new { name = "Contoso", isEnabled = false, openIdConnect = new { authority = FakeProvider.Authority, clientId = FakeProvider.ClientId } }),
            HttpStatusCode.OK);
        Assert.Empty((await ReadAsync(await browser.GetAsync("/api/session"), HttpStatusCode.OK))["methods"]!.AsArray());
        AssertNotLetIn(await browser.GetAsync("/api/session/methods/contoso/start"), "method-unavailable");
        AssertNotLetIn(await ComeBackAsync(browser, provider.SignIn(sentTo, "sub-of-ana", "ana"), attempt), "method-unavailable");
        Assert.Null((await ReadAsync(await ana.GetAsync("/api/session"), HttpStatusCode.OK))["user"]);

        // Nor does a method that is not there.
        var none = AssertNotLetIn(await browser.GetAsync("/api/session/methods/nowhere/start?returnTo=%2Fdata-sources"), "method-unavailable", "/data-sources");
        Assert.Null(none["method"]);
        AssertNotLetIn(await browser.GetAsync("/api/session/methods/No%20Such%20Method/callback?code=x&state=y"), "method-unavailable");
    }

    [Theory]
    [InlineData("/data-sources/erp?tab=rows", "/data-sources/erp?tab=rows")]
    [InlineData("/", "/")]
    [InlineData(null, "/")]
    [InlineData("", "/")]
    [InlineData("https://elsewhere.example/", "/")]
    [InlineData("//elsewhere.example/", "/")]
    [InlineData("/\\elsewhere.example/", "/")]
    [InlineData("data-sources", "/")]
    [InlineData("/api/administration/users", "/")]
    [InlineData("/API", "/")]
    public async Task TheBrowserIsSentOnOnlyToAPageOfThisApplication(string? returnTo, string sentOnTo)
    {
        var (own, provider) = await StartDeploymentAsync();
        await using var disposing = own;
        await AddUserAsync(own, "ana");

        var done = await SignInAsync(own, provider, "sub-of-ana", "ana", returnTo: returnTo);

        Assert.Equal(HttpStatusCode.Redirect, done.StatusCode);
        Assert.Equal(sentOnTo, done.Headers.Location!.OriginalString);
        Assert.NotNull(SetCookieOf(done, TestApi.SessionCookie));
    }

    [Fact]
    public async Task AUserSignsInOneWayWithAPasswordOrWithAMethod()
    {
        var (own, provider) = await StartDeploymentAsync();
        await using var disposing = own;

        // One or the other is given when a user is added.
        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync(
                "/api/administration/users", new { name = "cy", role = "Consumer", password = Password, signInMethod = "contoso" }),
            HttpStatusCode.BadRequest,
            "A user signs in one way");
        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync("/api/administration/users", new { name = "cy", role = "Consumer", signInMethod = "nowhere" }),
            HttpStatusCode.Conflict,
            "There is no sign-in method 'nowhere'");
        Assert.DoesNotContain(
            (await ReadAsync(await own.Client.GetAsync("/api/administration/users"), HttpStatusCode.OK)).AsArray(), user => Text(user!["name"]) == "cy");

        // A user with a password, who is signed in, is said to sign in with the method from now on.
        await ReadAsync(
            await own.Client.PostAsJsonAsync("/api/administration/users", new { name = "ben", role = "Engineer", password = Password }),
            HttpStatusCode.Created);
        var withPassword = await own.Anonymous().PostAsJsonAsync("/api/session", new { name = "ben", password = Password });
        var ben = own.Holding(withPassword);
        var switched = await ReadAsync(
            await own.Client.PutAsJsonAsync("/api/administration/users/ben/sign-in-method", new { method = "contoso", nameAtProvider = "ben@contoso.com" }),
            HttpStatusCode.OK);
        Assert.Equal(("contoso", "ben@contoso.com", false), (Text(switched["signInMethod"]), Text(switched["nameAtProvider"]), switched["hasPassword"]!.GetValue<bool>()));

        // His password is gone and his session is over, and he comes in through the provider.
        await AssertProblemAsync(await ben.GetAsync("/api/references"), HttpStatusCode.Unauthorized);
        Assert.Equal(HttpStatusCode.Unauthorized, (await own.Anonymous().PostAsJsonAsync("/api/session", new { name = "ben", password = Password })).StatusCode);
        ben = own.Holding(await SignInAsync(own, provider, "sub-of-ben", "ben@contoso.com"));
        await ReadAsync(await ben.GetAsync("/api/references"), HttpStatusCode.OK);

        // Given a password again, he signs in with that and with no method.
        var given = await ReadAsync(
            await own.Client.PutAsJsonAsync("/api/administration/users/ben/password", new { password = Password }), HttpStatusCode.OK);
        Assert.Null(given["signInMethod"]);
        Assert.True(given["hasPassword"]!.GetValue<bool>());
        await AssertProblemAsync(await ben.GetAsync("/api/references"), HttpStatusCode.Unauthorized);
        AssertNotLetIn(await SignInAsync(own, provider, "sub-of-ben", "ben@contoso.com"), "not-added");
        await ReadAsync(await own.Anonymous().PostAsJsonAsync("/api/session", new { name = "ben", password = Password }), HttpStatusCode.OK);

        // Nobody changes how they themselves sign in, and a user and a method that are not there are said so.
        await AssertProblemAsync(
            await own.Client.PutAsJsonAsync($"/api/administration/users/{ApiFixture.UserName}/sign-in-method", new { method = "contoso" }),
            HttpStatusCode.Conflict,
            "You cannot change how you yourself sign in");
        await AssertProblemAsync(
            await own.Client.PutAsJsonAsync("/api/administration/users/nobody/sign-in-method", new { method = "contoso" }), HttpStatusCode.NotFound);
        await AssertProblemAsync(
            await own.Client.PutAsJsonAsync("/api/administration/users/ben/sign-in-method", new { method = "nowhere" }),
            HttpStatusCode.Conflict,
            "There is no sign-in method 'nowhere'");
        await AssertProblemAsync(
            await own.Client.PutAsJsonAsync("/api/administration/users/ben/sign-in-method", new { }), HttpStatusCode.BadRequest, "was not given");

        // Taken away, a user who signed in with the method leaves nothing of it behind.
        await ReadAsync(
            await own.Client.PutAsJsonAsync("/api/administration/users/ben/sign-in-method", new { method = "contoso" }), HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.NoContent, (await own.Client.DeleteAsync("/api/administration/users/ben")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await own.Client.DeleteAsync("/api/administration/sign-in-methods/contoso")).StatusCode);
    }

    [Fact]
    public async Task TheFirstAdministratorOfADeploymentThatLostItsLastOneSignsInWithThePasswordTheyGive()
    {
        var (own, provider) = await StartDeploymentAsync();
        await using var disposing = own;

        // Every administrator signed in through the provider, and none may sign in any more.
        await AddUserAsync(own, "ana@contoso.com", role: "Administrator");
        await own.Sql.ExecuteAsync(new UpdateRowsCommand(
            new SqlObjectName("access_registry", "user_account"), [new SqlColumnValue(new SqlColumnName("is_enabled"), false)])
        {
            AllRows = true,
        });
        var browser = own.Anonymous();
        Assert.True((await ReadAsync(await browser.GetAsync("/api/session"), HttpStatusCode.OK))["needsSetup"]!.GetValue<bool>());

        // With the setup code she takes her name again, and signs in with the password from now on.
        var made = await browser.PostAsJsonAsync("/api/setup", new { code = own.SetupCode, name = "ana@contoso.com", password = Password });
        await ReadAsync(made, HttpStatusCode.OK);
        var ana = own.Holding(made);
        var user = (await ReadAsync(await ana.GetAsync("/api/administration/users"), HttpStatusCode.OK))
            .AsArray().Single(each => Text(each!["name"]) == "ana@contoso.com")!;
        Assert.Null(user["signInMethod"]);
        Assert.True(user["hasPassword"]!.GetValue<bool>());
        AssertNotLetIn(await SignInAsync(own, provider, "sub-of-ana", "ana@contoso.com"), "not-added");
    }
}
