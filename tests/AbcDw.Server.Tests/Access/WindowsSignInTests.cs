using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// Signing in with the Windows sign-in of a PC, against a domain that is one: a browser on a
/// PC of the domain sends the ticket the domain gave it for the deployment, the host reads it
/// with the password of an account of the domain, and whoever the ticket is for is signed in
/// with nothing typed. The tickets are real ones of the domain in the container, made by its
/// own Kerberos client as a browser's are.
/// </summary>
[Collection(DirectoryTests.Name)]
public sealed class WindowsSignInTests(ApiFixture api, DirectoryFixture directory) : ApiTests(api)
{
    private const string Methods = "/api/administration/sign-in-methods";
    private const string Users = "/api/administration/users";
    private const string Windows = "/api/session/methods/contoso/windows";
    private const string Secret = "directory_service";

    /// <summary>The groups of the domain that give a role, each by its name there.</summary>
    private static readonly object[] ThreeGroups =
    [
        new { group = "AbcDw Administrators", role = "Administrator" },
        new { group = "AbcDw Engineers", role = "Engineer" },
        new { group = "AbcDw Consumers", role = "Consumer" },
    ];

    /// <summary>
    /// A deployment of its own, whose client is an administrator who signs in with no method,
    /// and which has the password of the account that reads tickets as a secret.
    /// </summary>
    private async Task<TestApi> StartDeploymentAsync(TimeProvider? clock = null, string password = DirectoryFixture.ServicePassword)
    {
        var own = await Api.StartApiAsync(await Api.CreateDatabaseAsync(), new SecretStoreSettings { Key = SecretKey.Create() }, clock);
        await new AbcDwDatabase(own.Sql).SetUpAsync();
        await ReadAsync(await own.Client.PutAsJsonAsync($"/api/administration/secrets/{Secret}", new { value = password }), HttpStatusCode.OK);
        return own;
    }

    /// <summary>The request for a method that asks the domain of the tests.</summary>
    private object Request(
        string whoGetsIn = "Everyone",
        object[]? groupRoles = null,
        bool takesPassword = true,
        string? serviceAccount = DirectoryFixture.ServiceAccount,
        string? secret = Secret,
        string id = "contoso",
        bool trusted = true) => new
        {
            id,
            name = "Contoso",
            kind = "ActiveDirectory",
            secret,
            activeDirectory = new
            {
                server = directory.Server,
                port = directory.LdapsPort,
                trustedCertificates = trusted ? directory.AuthorityCertificate : null,
                takesPassword,
                serviceAccount,
            },
            whoGetsIn,
            groupRoles,
        };

    private static async Task<JsonNode> AddMethodAsync(TestApi own, object request) =>
        await ReadAsync(await own.Client.PostAsJsonAsync(Methods, request), HttpStatusCode.Created);

    /// <summary>Asks to be signed in as a browser does that answers with a ticket, or with whatever else it sends in a ticket's place.</summary>
    private static async Task<HttpResponseMessage> ShowAsync(TestApi own, string? ticket, string path = Windows, string way = "Negotiate")
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (ticket is not null)
        {
            request.Headers.TryAddWithoutValidation("Authorization", $"{way} {ticket}");
        }

        return await own.Anonymous().SendAsync(request);
    }

    private static string? SetCookieOf(HttpResponseMessage answer, string name) =>
        answer.Headers.TryGetValues("Set-Cookie", out var cookies)
            ? cookies.SingleOrDefault(cookie => cookie.StartsWith($"{name}=", StringComparison.Ordinal))
            : null;

    /// <summary>Checks that someone was let in and sent on, and answers with who they are signed in as, and a client that holds their session.</summary>
    private static async Task<(JsonNode User, HttpClient Client)> AssertLetInAsync(TestApi own, HttpResponseMessage answer, string sentTo = "/")
    {
        Assert.True(answer.StatusCode == HttpStatusCode.Redirect, $"Expected to be sent on, and got {answer.StatusCode}: {await answer.Content.ReadAsStringAsync()}");
        Assert.Equal(sentTo, answer.Headers.Location?.OriginalString);
        Assert.Null(ProblemOf(answer));
        var client = own.Holding(answer);
        var asked = await ReadAsync(await client.GetAsync("/api/session"), HttpStatusCode.OK);
        return (asked["user"]!, client);
    }

    /// <summary>Checks that nobody was let in, and that the browser was sent back to where people sign in with why.</summary>
    private static JsonNode AssertNotLetIn(HttpResponseMessage answer, string code)
    {
        Assert.Equal(HttpStatusCode.Redirect, answer.StatusCode);
        Assert.Equal("/", answer.Headers.Location?.OriginalString);
        Assert.Null(SetCookieOf(answer, TestApi.SessionCookie));
        var problem = ProblemOf(answer);
        Assert.NotNull(problem);
        Assert.Equal(code, Text(problem["code"]));
        return problem;
    }

    /// <summary>Why nobody was signed in, as the page that signs in is told, or null when the answer says nothing of it.</summary>
    private static JsonNode? ProblemOf(HttpResponseMessage answer) =>
        SetCookieOf(answer, TestApi.SignInProblemCookie)?.Split(';')[0][(TestApi.SignInProblemCookie.Length + 1)..] is { Length: > 0 } said
            ? JsonNode.Parse(Uri.UnescapeDataString(said))
            : null;

    private static string? Text(JsonNode? node) => node?.GetValue<string>();

    [Fact]
    public async Task SomeoneWhoIsSignedInToWindowsIsSignedInWithTheTicketOfTheirBrowserAndNothingTyped()
    {
        var own = await StartDeploymentAsync();
        await using var disposing = own;
        var added = await AddMethodAsync(own, Request("ThoseWithARole", ThreeGroups));
        Assert.Equal(
            (true, DirectoryFixture.ServiceAccount, Secret),
            (added["activeDirectory"]!["takesPassword"]!.GetValue<bool>(), Text(added["activeDirectory"]!["serviceAccount"]), Text(added["secret"])));

        // Where people sign in, the method is said to take both ways.
        var offered = Assert.Single((await ReadAsync(await own.Anonymous().GetAsync("/api/session"), HttpStatusCode.OK))["methods"]!.AsArray());
        Assert.Equal((true, true), (offered!["takesPassword"]!.GetValue<bool>(), offered["takesWindowsSignIn"]!.GetValue<bool>()));

        // A browser is asked for its ticket by being refused once. One that has none shows the answer, which leads
        // back to where people sign in, where why is said.
        var asked = await ShowAsync(own, ticket: null, $"{Windows}?returnTo=/references");
        Assert.Equal(HttpStatusCode.Unauthorized, asked.StatusCode);
        Assert.Equal(["Negotiate"], asked.Headers.WwwAuthenticate.Select(each => each.ToString()));
        Assert.Equal("windows-not-signed-in", Text(ProblemOf(asked)!["code"]));
        Assert.Equal("Contoso", Text(ProblemOf(asked)!["method"]));
        var page = await asked.Content.ReadAsStringAsync();
        Assert.Contains("<meta http-equiv=\"refresh\" content=\"0;url=/references\">", page);
        Assert.Equal("text/html", asked.Content.Headers.ContentType?.MediaType);
        Assert.True(asked.Headers.CacheControl?.NoStore);
        Assert.Null(SetCookieOf(asked, TestApi.SessionCookie));

        // Ana is signed in to Windows, and in the group of the engineers. Her browser answers with her ticket: she
        // is let in as an engineer and is a user from then on, and the host proves to the browser that it read the ticket.
        var hers = await ShowAsync(own, await directory.TicketAsync("ana"), $"{Windows}?returnTo=/references");
        var (ana, anas) = await AssertLetInAsync(own, hers, "/references");
        Assert.Equal(("ana", "Engineer", "Contoso"), (Text(ana["name"]), Text(ana["role"]), Text(ana["signInMethod"])));
        Assert.StartsWith("Negotiate ", Assert.Single(hers.Headers.WwwAuthenticate).ToString());
        Assert.Contains("expires=Thu, 01 Jan 1970", SetCookieOf(hers, TestApi.SignInProblemCookie));
        await ReadAsync(await anas.PostAsJsonAsync("/api/references", Countries(Unique())), HttpStatusCode.Created);
        var listed = (await ReadAsync(await own.Client.GetAsync(Users), HttpStatusCode.OK)).AsArray().Single(user => Text(user!["name"]) == "ana")!;
        Assert.Equal(("contoso", "ana", "sign-in method contoso"), (Text(listed["signInMethod"]), Text(listed["nameAtProvider"]), Text(listed["createdBy"])));

        // She is the one user whichever way she comes: typing her name and her password finds the user her ticket made.
        var typed = await own.Anonymous().PostAsJsonAsync("/api/session/methods/contoso", new { name = "ana", password = "ana_dev_only" });
        Assert.Equal("ana", Text((await ReadAsync(typed, HttpStatusCode.OK))["user"]!["name"]));
        Assert.Single((await ReadAsync(await own.Client.GetAsync(Users), HttpStatusCode.OK)).AsArray(), user => Text(user!["name"]) == "ana");

        // Carla is in two of the groups, and has the higher role. Dee is in a group that is in a group, which counts.
        var (carla, _) = await AssertLetInAsync(own, await ShowAsync(own, await directory.TicketAsync("carla")));
        Assert.Equal(("carla", "Administrator"), (Text(carla["name"]), Text(carla["role"])));
        var (dee, _) = await AssertLetInAsync(own, await ShowAsync(own, await directory.TicketAsync("dee")));
        Assert.Equal(("dee", "Engineer"), (Text(dee["name"]), Text(dee["role"])));

        // Ben is in none of them: he is not let in, is told why, and is made no user.
        var none = AssertNotLetIn(await ShowAsync(own, await directory.TicketAsync("ben")), "no-role");
        Assert.Equal(("Contoso", "ben"), (Text(none["method"]), Text(none["name"])));
        Assert.DoesNotContain((await ReadAsync(await own.Client.GetAsync(Users), HttpStatusCode.OK)).AsArray(), user => Text(user!["name"]) == "ben");

        // A page elsewhere is never where the browser is sent on to.
        var (_, _) = await AssertLetInAsync(own, await ShowAsync(own, await directory.TicketAsync("ana"), $"{Windows}?returnTo=https://elsewhere.example/"));

        // Nothing of a ticket or of the account's password is written to the log.
        Assert.DoesNotContain(own.Log.Messages, message => message.Contains(DirectoryFixture.ServicePassword) || message.Contains("YII"));
    }

    [Fact]
    public async Task ATicketIsTakenOnceAndWhileTheClocksAgree()
    {
        var clock = new MovableClock();
        var own = await StartDeploymentAsync(clock);
        await using var disposing = own;
        await AddMethodAsync(own, Request());

        // Shown a second time, it is someone else showing it.
        var ticket = await directory.TicketAsync("ana");
        await AssertLetInAsync(own, await ShowAsync(own, ticket));
        AssertNotLetIn(await ShowAsync(own, ticket), "provider-refused");
        Assert.Contains(own.Log.Messages, message => message.Contains("The ticket was shown before, and a ticket is taken once."));

        // A ticket says when it was shown, by the clock of the PC. Six minutes from the clock of the host is too far.
        clock.Advance(TimeSpan.FromMinutes(6));
        AssertNotLetIn(await ShowAsync(own, await directory.TicketAsync("ana")), "provider-refused");
        Assert.Contains(own.Log.Messages, message => message.Contains("The ticket is not good now") && message.Contains("within 5 minutes"));

        // Neither was a wrong password of anyone's: with her name and her password she comes in as before.
        var typed = await own.Anonymous().PostAsJsonAsync("/api/session/methods/contoso", new { name = "ana", password = "ana_dev_only" });
        await ReadAsync(typed, HttpStatusCode.OK);
    }

    [Fact]
    public async Task WhatIsNoTicketOfTheDomainForThisServiceIsNotTaken()
    {
        var own = await StartDeploymentAsync();
        await using var disposing = own;
        await AddMethodAsync(own, Request());

        // The older way Windows has of saying who someone is, which a browser falls back on where it gets no ticket:
        // said to whoever sits at the browser as having no ticket, and to the log for what it is.
        var older = Convert.ToBase64String([.. "NTLMSSP\0"u8, 1, 0, 0, 0, 0x97, 0x82, 0x08, 0xe2, .. new byte[24]]);
        AssertNotLetIn(await ShowAsync(own, older), "windows-not-signed-in");
        Assert.Contains(own.Log.Messages, message => message.Contains("(NTLM), which is not taken"));

        // What is no ticket at all, and what is no text a ticket is sent as.
        AssertNotLetIn(await ShowAsync(own, Convert.ToBase64String([1, 2, 3, 4, 5, 6, 7, 8])), "provider-refused");
        AssertNotLetIn(await ShowAsync(own, "not/base64!"), "provider-refused");
        AssertNotLetIn(await ShowAsync(own, ""), "provider-refused");

        // A name and a password in the way browsers send those are no answer to what was asked: the browser is asked again.
        Assert.Equal(HttpStatusCode.Unauthorized, (await ShowAsync(own, "YW5hOmFuYV9kZXZfb25seQ==", way: "Basic")).StatusCode);

        // A real ticket with a byte of it changed.
        var changed = Convert.FromBase64String(await directory.TicketAsync("ana"));
        changed[^20] ^= 0x40;
        AssertNotLetIn(await ShowAsync(own, Convert.ToBase64String(changed)), "provider-refused");

        // A ticket the domain made out for another service, of another account: this account's password does not open it.
        // The other account's tickets are encrypted the older way, which is said before any password is tried.
        AssertNotLetIn(await ShowAsync(own, await directory.TicketAsync("ana", service: DirectoryFixture.OldService)), "provider-refused");
        Assert.Contains(own.Log.Messages, message => message.Contains("only AES is taken"));

        // A method whose account gets its tickets the older way reads none of them, though it has the right password.
        await ReadAsync(
            await own.Client.PutAsJsonAsync("/api/administration/secrets/old_service", new { value = DirectoryFixture.OldServicePassword }),
            HttpStatusCode.OK);
        await AddMethodAsync(own, Request(serviceAccount: DirectoryFixture.OldServiceAccount, secret: "old_service", id: "old"));
        var refused = await ShowAsync(
            own, await directory.TicketAsync("ana", service: DirectoryFixture.OldService), "/api/session/methods/old/windows");
        AssertNotLetIn(refused, "provider-refused");
        Assert.Contains(own.Log.Messages, message => message.Contains("Set the account 'svc-old' to take tickets encrypted with AES"));

        // And a ticket for this service is not opened by the password of another account.
        await directory.RunAsync("samba-tool", "user", "create", "svc-other", "svc-other_dev_only");
        try
        {
            await directory.RunAsync("samba-tool", "spn", "add", "HTTP/other.abcdw.test", "svc-other");
            await ChangeAsync("svc-other", "replace: msDS-SupportedEncryptionTypes\nmsDS-SupportedEncryptionTypes: 24");
            AssertNotLetIn(await ShowAsync(own, await directory.TicketAsync("ana", service: "HTTP@other.abcdw.test")), "provider-refused");
            Assert.Contains(own.Log.Messages, message => message.Contains("The password of the account 'svc-abcdw' does not open the ticket"));
        }
        finally
        {
            await directory.RunAsync("samba-tool", "user", "delete", "svc-other");
        }

        // After all that, a ticket that is one is taken.
        await AssertLetInAsync(own, await ShowAsync(own, await directory.TicketAsync("ana")));
    }

    [Fact]
    public async Task WhoeverATicketIsForIsLetInOnlyWhileTheDirectoryLetsThemSignIn()
    {
        var own = await StartDeploymentAsync();
        await using var disposing = own;
        await AddMethodAsync(own, Request());

        // A ticket is good for hours. Ben has his, and is then kept from signing in at the domain: the ticket still
        // reads, and the directory says he may not sign in.
        var bens = await directory.TicketAsync("ben");
        await directory.RunAsync("samba-tool", "user", "disable", "ben");
        try
        {
            AssertNotLetIn(await ShowAsync(own, bens), "not-allowed-at-provider");
        }
        finally
        {
            await directory.RunAsync("samba-tool", "user", "enable", "ben");
        }

        var (ben, _) = await AssertLetInAsync(own, await ShowAsync(own, await directory.TicketAsync("ben")));
        Assert.Equal(("ben", "Consumer"), (Text(ben["name"]), Text(ben["role"])));

        // The same of an account that has run out since: the directory says until when an account is good.
        bens = await directory.TicketAsync("ben");
        await ChangeAsync("ben", "replace: accountExpires\naccountExpires: 131000000000000000");
        try
        {
            AssertNotLetIn(await ShowAsync(own, bens), "not-allowed-at-provider");
        }
        finally
        {
            await directory.RunAsync("samba-tool", "user", "setexpiry", "ben", "--noexpiry");
        }

        await AssertLetInAsync(own, await ShowAsync(own, await directory.TicketAsync("ben")));

        // The account that reads tickets is a person of the directory too, and nobody an administrator added:
        // under a method that lets in only those, its own ticket lets nobody in.
        await ReadAsync(await own.Client.PutAsJsonAsync($"{Methods}/contoso", Request("ThoseAdded")), HttpStatusCode.OK);
        AssertNotLetIn(await ShowAsync(own, await directory.TicketAsync("carla")), "not-added");

        // The secret holds a password the account does not have: the directory does not take the account, and nobody
        // is signed in, whoever's ticket it is.
        await ReadAsync(await own.Client.PutAsJsonAsync($"/api/administration/secrets/{Secret}", new { value = "not its password" }), HttpStatusCode.OK);
        AssertNotLetIn(await ShowAsync(own, await directory.TicketAsync("ben")), "provider-refused");
        Assert.Contains(own.Log.Messages, message => message.Contains("does not take the account 'svc-abcdw' that reads tickets"));

        // A method that is not offered, or does not take the Windows sign-in, is none to come in through.
        await ReadAsync(await own.Client.PutAsJsonAsync($"/api/administration/secrets/{Secret}", new { value = DirectoryFixture.ServicePassword }), HttpStatusCode.OK);
        await ReadAsync(await own.Client.PutAsJsonAsync($"{Methods}/contoso", Request(serviceAccount: null, secret: null)), HttpStatusCode.OK);
        AssertNotLetIn(await ShowAsync(own, await directory.TicketAsync("ben")), "method-unavailable");
        AssertNotLetIn(await ShowAsync(own, ticket: null), "method-unavailable");
        AssertNotLetIn(await ShowAsync(own, ticket: null, "/api/session/methods/nothing/windows"), "method-unavailable");
    }

    /// <summary>Changes the entry of an account in the directory, as whoever runs the domain would.</summary>
    private Task ChangeAsync(string account, string change) => directory.RunAsync(
        "sh",
        "-c",
        $"printf 'dn: CN={account},CN=Users,DC=abcdw,DC=test\\nchangetype: modify\\n{change}\\n' | ldbmodify -H /var/lib/samba/private/sam.ldb");

    [Fact]
    public async Task ATicketIsReadWithTheNameTheDomainMadeItsKeyOfWhichIsNotAlwaysTheAccountName()
    {
        var own = await StartDeploymentAsync();
        await using var disposing = own;

        // A domain makes the key of an account's tickets of its password and of the name the account signs in with,
        // up to its @. That is the account name for most accounts. It is another for one that was given a name of
        // its own to sign in with, and for one that was given the name of its service, as the tool of Windows that
        // prepares such accounts does. Each has its password set after its name, as a domain needs to make the key.
        string[] accounts = ["svc-two", "svc-three"];
        try
        {
            foreach (var (account, signsInAs, service, person) in new[]
            {
                ("svc-two", "Tickets.Reader@abcdw.test", "two.abcdw.test", "ana"),
                ("svc-three", "HTTP/three.abcdw.test@ABCDW.TEST", "three.abcdw.test", "carla"),
            })
            {
                await directory.RunAsync("samba-tool", "user", "create", account, "a_first_password_1");
                await directory.RunAsync("samba-tool", "spn", "add", $"HTTP/{service}", account);
                await ChangeAsync(
                    account,
                    $"replace: userPrincipalName\nuserPrincipalName: {signsInAs}\n-\nreplace: msDS-SupportedEncryptionTypes\nmsDS-SupportedEncryptionTypes: 24");
                await directory.RunAsync("samba-tool", "user", "setpassword", account, $"--newpassword={account}_dev_only");
                await ReadAsync(
                    await own.Client.PutAsJsonAsync($"/api/administration/secrets/{account.Replace('-', '_')}", new { value = $"{account}_dev_only" }),
                    HttpStatusCode.OK);

                // The method names the account by its account name, and the host finds the other name in the directory.
                var id = account.Replace("-", "");
                await AddMethodAsync(own, Request(serviceAccount: account, secret: account.Replace('-', '_'), id: id));
                var shown = await ShowAsync(own, await directory.TicketAsync(person, service: $"HTTP@{service}"), $"/api/session/methods/{id}/windows");
                var (signedIn, _) = await AssertLetInAsync(own, shown);
                Assert.Equal(person, Text(signedIn["name"]));

                // Trying the method names the account as the directory does.
                var tried = (await ReadAsync(await own.Client.PostAsJsonAsync($"{Methods}/{id}/try", new { }), HttpStatusCode.OK))["directory"]!["serviceAccount"]!;
                Assert.Equal((account, true, true), (Text(tried["account"]), tried["isTaken"]!.GetValue<bool>(), tried["takesAes"]!.GetValue<bool>()));
            }
        }
        finally
        {
            foreach (var account in accounts)
            {
                await directory.RunAsync("sh", "-c", $"samba-tool user delete {account} || true");
            }
        }
    }

    [Fact]
    public async Task AMethodSaysWhichWaysItTakesAndNamesTheSecretOfTheAccountThatReadsTickets()
    {
        var own = await StartDeploymentAsync();
        await using var disposing = own;

        // Neither way: nobody could sign in with it.
        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync(Methods, Request(takesPassword: false, serviceAccount: null, secret: null)),
            HttpStatusCode.BadRequest,
            "This one takes neither");

        // The Windows sign-in takes an account, and the secret that holds its password.
        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync(Methods, Request(secret: null)), HttpStatusCode.BadRequest, "names the secret that holds the password");
        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync(Methods, Request(serviceAccount: "CN=svc-abcdw,CN=Users,DC=abcdw,DC=test")),
            HttpStatusCode.BadRequest,
            "The account that reads tickets is");

        // A method that only takes the Windows sign-in is offered as that, and takes no name and password.
        var only = await AddMethodAsync(own, Request(takesPassword: false));
        Assert.False(only["activeDirectory"]!["takesPassword"]!.GetValue<bool>());
        var offered = Assert.Single((await ReadAsync(await own.Anonymous().GetAsync("/api/session"), HttpStatusCode.OK))["methods"]!.AsArray());
        Assert.Equal((false, true), (offered!["takesPassword"]!.GetValue<bool>(), offered["takesWindowsSignIn"]!.GetValue<bool>()));
        var typed = await own.Anonymous().PostAsJsonAsync("/api/session/methods/contoso", new { name = "ana", password = "ana_dev_only" });
        Assert.Equal("method-unavailable", Text((await ReadAsync(typed, HttpStatusCode.NotFound))["code"]));
        await AssertLetInAsync(own, await ShowAsync(own, await directory.TicketAsync("ana")));

        // One that takes what is typed alone names no secret, whatever it was given, and no account.
        var plain = await ReadAsync(
            await own.Client.PutAsJsonAsync($"{Methods}/contoso", Request(serviceAccount: "  ", secret: Secret)), HttpStatusCode.OK);
        Assert.Null(plain["secret"]);
        Assert.Null(plain["activeDirectory"]!["serviceAccount"]);
        Assert.True(plain["activeDirectory"]!["takesPassword"]!.GetValue<bool>());

        // The secret a method names is not taken away from under it.
        await ReadAsync(await own.Client.PutAsJsonAsync($"{Methods}/contoso", Request()), HttpStatusCode.OK);
        await AssertProblemAsync(await own.Client.DeleteAsync($"/api/administration/secrets/{Secret}"), HttpStatusCode.Conflict);

        // The list says which service the domain is to have the deployment registered as.
        var list = await ReadAsync(await own.Client.GetAsync(Methods), HttpStatusCode.OK);
        Assert.Equal("HTTP/localhost", Text(list["serviceName"]));
    }

    [Fact]
    public async Task TryingAMethodSaysWhatTheDirectoryHasOfTheAccountThatReadsTickets()
    {
        var own = await StartDeploymentAsync();
        await using var disposing = own;
        await AddMethodAsync(own, Request());

        // The directory takes the account, has this address registered as a service of it, and the account takes AES.
        var tried = (await ReadAsync(await own.Client.PostAsJsonAsync($"{Methods}/contoso/try", new { }), HttpStatusCode.OK))["directory"]!;
        var account = tried["serviceAccount"]!;
        Assert.Equal(
            ("svc-abcdw", true, "HTTP/localhost", true, true),
            (Text(account["account"]), account["isTaken"]!.GetValue<bool>(), Text(account["serviceName"]), account["isRegistered"]!.GetValue<bool>(), account["takesAes"]!.GetValue<bool>()));
        Assert.Equal(["HTTP/abcdw.abcdw.test", "HTTP/localhost"], account["services"]!.AsArray().Select(Text));

        // An account that is registered for another service, and says nothing of AES.
        await ReadAsync(
            await own.Client.PutAsJsonAsync("/api/administration/secrets/old_service", new { value = DirectoryFixture.OldServicePassword }),
            HttpStatusCode.OK);
        await ReadAsync(
            await own.Client.PutAsJsonAsync($"{Methods}/contoso", Request(serviceAccount: @"ABCDW\SVC-OLD", secret: "old_service")), HttpStatusCode.OK);
        account = (await ReadAsync(await own.Client.PostAsJsonAsync($"{Methods}/contoso/try", new { }), HttpStatusCode.OK))["directory"]!["serviceAccount"]!;
        Assert.Equal(
            ("svc-old", true, false, false),
            (Text(account["account"]), account["isTaken"]!.GetValue<bool>(), account["isRegistered"]!.GetValue<bool>(), account["takesAes"]!.GetValue<bool>()));
        Assert.Equal(["HTTP/old.abcdw.test"], account["services"]!.AsArray().Select(Text));

        // A secret that holds another password than the account has.
        await ReadAsync(await own.Client.PutAsJsonAsync("/api/administration/secrets/old_service", new { value = "not its password" }), HttpStatusCode.OK);
        account = (await ReadAsync(await own.Client.PostAsJsonAsync($"{Methods}/contoso/try", new { }), HttpStatusCode.OK))["directory"]!["serviceAccount"]!;
        Assert.False(account["isTaken"]!.GetValue<bool>());
        Assert.Empty(account["services"]!.AsArray());

        // A secret the deployment does not have: said, and no account is asked about.
        await ReadAsync(await own.Client.PutAsJsonAsync($"{Methods}/contoso", Request(secret: "nothing_of_this_name")), HttpStatusCode.OK);
        var missing = await ReadAsync(await own.Client.PostAsJsonAsync($"{Methods}/contoso/try", new { }), HttpStatusCode.OK);
        Assert.True(missing["secretIsMissing"]!.GetValue<bool>());
        Assert.Null(missing["directory"]!["serviceAccount"]);

        // A directory whose certificate nothing vouches for is shown no password, so nothing is said of the account.
        await ReadAsync(await own.Client.PutAsJsonAsync($"{Methods}/contoso", Request(trusted: false)), HttpStatusCode.OK);
        var untrusted = (await ReadAsync(await own.Client.PostAsJsonAsync($"{Methods}/contoso/try", new { }), HttpStatusCode.OK))["directory"]!;
        Assert.False(untrusted["isTrusted"]!.GetValue<bool>());
        Assert.Null(untrusted["serviceAccount"]);

        // The password of the account is in no answer and not in the log.
        Assert.DoesNotContain(own.Log.Messages, message => message.Contains(DirectoryFixture.ServicePassword) || message.Contains(DirectoryFixture.OldServicePassword));
    }
}
