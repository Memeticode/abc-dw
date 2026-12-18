using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// Signing in with a sign-in method of the kind Active Directory, against a directory that is
/// one: a domain in a container, whose controller is asked as a Windows one is. Someone types
/// the name and the password they have there, and is let in when the directory takes them and
/// the method lets them in.
/// </summary>
[Collection(DirectoryTests.Name)]
public sealed class DirectorySignInTests(ApiFixture api, DirectoryFixture directory) : ApiTests(api)
{
    private const string Methods = "/api/administration/sign-in-methods";
    private const string Users = "/api/administration/users";

    /// <summary>The groups of the domain that give a role, each by its name there.</summary>
    private static readonly object[] ThreeGroups =
    [
        new { group = "AbcDw Administrators", role = "Administrator" },
        new { group = "AbcDw Engineers", role = "Engineer" },
        new { group = "AbcDw Consumers", role = "Consumer" },
    ];

    /// <summary>A deployment of its own, whose client is an administrator who signs in with no method.</summary>
    private async Task<TestApi> StartDeploymentAsync()
    {
        var own = await Api.StartApiAsync(await Api.CreateDatabaseAsync(), new SecretStoreSettings { Key = SecretKey.Create() });
        await new AbcDwDatabase(own.Sql).SetUpAsync();
        return own;
    }

    /// <summary>The request for the method <c>contoso</c>, which asks the domain of the tests.</summary>
    /// <param name="whoGetsIn">Who the method lets in.</param>
    /// <param name="groupRoles">The groups that give a role.</param>
    /// <param name="trusted">The certificates that vouch for the controller, or null for what the host trusts.</param>
    /// <param name="startTls">True to begin in the clear and encrypt then, on the port for that.</param>
    private object Request(string whoGetsIn = "ThoseAdded", object[]? groupRoles = null, string? trusted = "", bool startTls = false) => new
    {
        id = "contoso",
        name = "Contoso",
        kind = "ActiveDirectory",
        activeDirectory = new
        {
            server = directory.Server,
            port = startTls ? directory.StartTlsPort : directory.LdapsPort,
            encryption = startTls ? "StartTls" : "Ldaps",
            trustedCertificates = trusted == "" ? directory.AuthorityCertificate : trusted,
        },
        whoGetsIn,
        groupRoles,
    };

    private static async Task<JsonNode> AddMethodAsync(TestApi own, object request) =>
        await ReadAsync(await own.Client.PostAsJsonAsync(Methods, request), HttpStatusCode.Created);

    private static Task<HttpResponseMessage> SignInAsync(TestApi own, string name, string password) =>
        own.Anonymous().PostAsJsonAsync("/api/session/methods/contoso", new { name, password });

    /// <summary>Checks that someone was let in, and answers with who they are signed in as, and a client that holds their session.</summary>
    private static async Task<(JsonNode User, HttpClient Client)> AssertLetInAsync(TestApi own, HttpResponseMessage answer)
    {
        var signedIn = await ReadAsync(answer, HttpStatusCode.OK);
        var client = own.Holding(answer);
        var asked = await ReadAsync(await client.GetAsync("/api/session"), HttpStatusCode.OK);
        Assert.Equal(Text(signedIn["user"]!["name"]), Text(asked["user"]!["name"]));
        return (asked["user"]!, client);
    }

    /// <summary>Checks that nobody was let in, and answers with what the page that signs in is told of why.</summary>
    private static async Task<JsonNode> AssertNotLetInAsync(HttpResponseMessage answer, HttpStatusCode status, string code)
    {
        var problem = await ReadAsync(answer, status);
        Assert.Equal(code, Text(problem["code"]));
        Assert.False(answer.Headers.Contains("Set-Cookie"), "An answer that lets nobody in gave a cookie.");
        return problem;
    }

    private static string? Text(JsonNode? node) => node?.GetValue<string>();

    [Fact]
    public async Task SomeoneTheDirectoryPutsInAGroupSignsInWithTheNameAndThePasswordTheyHaveThere()
    {
        var own = await StartDeploymentAsync();
        await using var disposing = own;
        var added = await AddMethodAsync(own, Request("ThoseWithARole", ThreeGroups));
        Assert.Equal(("contoso", "ActiveDirectory", "ThoseWithARole"), (Text(added["id"]), Text(added["kind"]), Text(added["whoGetsIn"])));
        Assert.Null(added["openIdConnect"]);
        Assert.Null(added["callbackUrl"]);
        Assert.Equal(
            (directory.Server, directory.LdapsPort, "Ldaps"),
            (Text(added["activeDirectory"]!["server"]), added["activeDirectory"]!["port"]!.GetValue<int>(), Text(added["activeDirectory"]!["encryption"])));
        Assert.Equal("CN=AbcDw development directory authority", Text(Assert.Single(added["activeDirectory"]!["trusted"]!.AsArray())!["subject"]));

        // Someone who is about to sign in is told that the method takes a name and a password here.
        var offered = Assert.Single((await ReadAsync(await own.Anonymous().GetAsync("/api/session"), HttpStatusCode.OK))["methods"]!.AsArray());
        Assert.Equal(("contoso", "Contoso", true), (Text(offered!["id"]), Text(offered["name"]), offered["takesPassword"]!.GetValue<bool>()));

        // Ana is in the group of the engineers. Nobody added her here: she is let in as one, and is a user from then on.
        var (ana, anas) = await AssertLetInAsync(own, await SignInAsync(own, "ana", "ana_dev_only"));
        Assert.Equal(("ana", "Engineer", "Contoso", false), (Text(ana["name"]), Text(ana["role"]), Text(ana["signInMethod"]), ana["mustChangePassword"]!.GetValue<bool>()));
        await ReadAsync(await anas.PostAsJsonAsync("/api/references", Countries(Unique())), HttpStatusCode.Created);
        var listed = (await ReadAsync(await own.Client.GetAsync(Users), HttpStatusCode.OK)).AsArray().Single(user => Text(user!["name"]) == "ana")!;
        Assert.Equal(("contoso", "ana", "sign-in method contoso"), (Text(listed["signInMethod"]), Text(listed["nameAtProvider"]), Text(listed["createdBy"])));
        Assert.True(listed["roleIsFromProvider"]!.GetValue<bool>());
        Assert.False(listed["hasPassword"]!.GetValue<bool>());

        // However she writes her name, she is the one user.
        foreach (var written in new[] { "ANA", @"ABCDW\ana", "ana@abcdw.test", "  ana  " })
        {
            var (again, _) = await AssertLetInAsync(own, await SignInAsync(own, written, "ana_dev_only"));
            Assert.Equal("ana", Text(again["name"]));
        }

        Assert.Single((await ReadAsync(await own.Client.GetAsync(Users), HttpStatusCode.OK)).AsArray(), user => Text(user!["name"]) == "ana");

        // The directory takes her by where her entry is, too. Such a name can be written in ways without number,
        // so it is not shown to the directory here, and her password with it lets nobody in.
        await directory.RunAsync(
            "sh", "-c", "LDAPTLS_REQCERT=never ldapwhoami -H ldaps://localhost -x -D 'CN=ana,CN=Users,DC=abcdw,DC=test' -w ana_dev_only");
        await AssertNotLetInAsync(
            await SignInAsync(own, "CN=ana,CN=Users,DC=abcdw,DC=test", "ana_dev_only"), HttpStatusCode.Unauthorized, "not-taken");

        // Carla is in two of the groups, and has the higher role. Dee is in a group that is in a group, which counts.
        var (carla, _) = await AssertLetInAsync(own, await SignInAsync(own, "carla", "carla_dev_only"));
        Assert.Equal(("carla", "Administrator"), (Text(carla["name"]), Text(carla["role"])));
        var (dee, _) = await AssertLetInAsync(own, await SignInAsync(own, "dee", "dee_dev_only"));
        Assert.Equal(("dee", "Engineer"), (Text(dee["name"]), Text(dee["role"])));

        // Ben is in none of them: he is not let in, is told why, and is made no user.
        var none = await AssertNotLetInAsync(await SignInAsync(own, "ben", "ben_dev_only"), HttpStatusCode.Forbidden, "no-role");
        Assert.Equal(("Contoso", "ben"), (Text(none["method"]), Text(none["name"])));
        Assert.DoesNotContain((await ReadAsync(await own.Client.GetAsync(Users), HttpStatusCode.OK)).AsArray(), user => Text(user!["name"]) == "ben");

        // A wrong password and a name nobody has are answered alike, and say no more than that they were not taken.
        var wrong = await AssertNotLetInAsync(await SignInAsync(own, "ana", "not her password"), HttpStatusCode.Unauthorized, "not-taken");
        var nobody = await AssertNotLetInAsync(await SignInAsync(own, "nobody", "ana_dev_only"), HttpStatusCode.Unauthorized, "not-taken");
        Assert.Equal(Text(wrong["detail"]), Text(nobody["detail"]));

        // Someone whose password is right and has to be changed, and someone the directory keeps out, are told so.
        await AssertNotLetInAsync(await SignInAsync(own, "finn", "finn_dev_only"), HttpStatusCode.Forbidden, "password-must-change");
        await AssertNotLetInAsync(await SignInAsync(own, "eve", "eve_dev_only"), HttpStatusCode.Forbidden, "not-allowed-at-provider");
        await AssertNotLetInAsync(await SignInAsync(own, "eve", "not her password"), HttpStatusCode.Unauthorized, "not-taken");

        // No password is written to the log, whoever's it is and whether it was right.
        Assert.DoesNotContain(own.Log.Messages, message => message.Contains("_dev_only") || message.Contains("not her password"));
    }

    [Fact]
    public async Task AGroupIsNamedByItsNameOrByWhereItIsAndOneTheDirectoryDoesNotHaveIsSaidInTheLog()
    {
        var own = await StartDeploymentAsync();
        await using var disposing = own;
        await AddMethodAsync(
            own,
            Request(
                "ThoseWithARole",
                [
                    new { group = "CN=AbcDw Consumers,CN=Users,DC=abcdw,DC=test", role = "Consumer" },
                    new { group = @"ABCDW\Data Team", role = "Engineer" },
                    new { group = "AbcDw Enginers", role = "Administrator" },
                    new { group = "CN=Nothing,CN=Users,DC=abcdw,DC=test", role = "Administrator" },
                    new { group = "Domain Users", role = "Consumer" },
                ]));

        // Carla is in the group that is named by where it is, and dee in the one that is named with its domain.
        var (carla, _) = await AssertLetInAsync(own, await SignInAsync(own, "carla", "carla_dev_only"));
        Assert.Equal("Consumer", Text(carla["role"]));
        var (dee, _) = await AssertLetInAsync(own, await SignInAsync(own, "dee", "dee_dev_only"));
        Assert.Equal("Engineer", Text(dee["role"]));

        // The group every account of the domain has from the start counts too.
        var (ben, _) = await AssertLetInAsync(own, await SignInAsync(own, "ben", "ben_dev_only"));
        Assert.Equal("Consumer", Text(ben["role"]));

        // A group that is written otherwise than the directory names it gives nobody a role, which the log says.
        Assert.Contains(
            own.Log.Messages,
            message => message.Contains("The directory of the method 'contoso' has no group named")
                && message.Contains("'AbcDw Enginers'")
                && message.Contains("'CN=Nothing,CN=Users,DC=abcdw,DC=test'")
                && !message.Contains("Data Team")
                && !message.Contains("Domain Users"));
    }

    [Fact]
    public async Task AMethodLetsInThoseWhoWereAddedOrEveryoneTheDirectoryTakes()
    {
        var own = await StartDeploymentAsync();
        await using var disposing = own;
        await AddMethodAsync(own, Request());

        // Only those an administrator added, under what the directory calls them, with the role they were given.
        await ReadAsync(
            await own.Client.PostAsJsonAsync(Users, new { name = "ana.silva", role = "Administrator", signInMethod = "contoso", nameAtProvider = "ANA" }),
            HttpStatusCode.Created);
        var (ana, _) = await AssertLetInAsync(own, await SignInAsync(own, @"abcdw\ana", "ana_dev_only"));
        Assert.Equal(("ana.silva", "Administrator"), (Text(ana["name"]), Text(ana["role"])));
        var notAdded = await AssertNotLetInAsync(await SignInAsync(own, "ben", "ben_dev_only"), HttpStatusCode.Forbidden, "not-added");
        Assert.Equal("ben", Text(notAdded["name"]));

        // Everyone the directory takes: ben is made a user, as a consumer.
        await ReadAsync(await own.Client.PutAsJsonAsync($"{Methods}/contoso", Request("Everyone")), HttpStatusCode.OK);
        var (ben, _) = await AssertLetInAsync(own, await SignInAsync(own, "ben", "ben_dev_only"));
        Assert.Equal(("ben", "Consumer"), (Text(ben["name"]), Text(ben["role"])));

        // A method that is not offered, or is of another kind, takes no name and password.
        await ReadAsync(
            await own.Client.PutAsJsonAsync(
                $"{Methods}/contoso",
                new
                {
                    name = "Contoso",
                    isEnabled = false,
                    kind = "ActiveDirectory",
                    activeDirectory = new { server = directory.Server, port = directory.LdapsPort, trustedCertificates = directory.AuthorityCertificate },
                }),
            HttpStatusCode.OK);
        await AssertNotLetInAsync(await SignInAsync(own, "ben", "ben_dev_only"), HttpStatusCode.NotFound, "method-unavailable");
        await AssertNotLetInAsync(
            await own.Anonymous().PostAsJsonAsync("/api/session/methods/nowhere", new { name = "ben", password = "ben_dev_only" }),
            HttpStatusCode.NotFound,
            "method-unavailable");
    }

    [Fact]
    public async Task ADirectoryIsAskedOnlyOverAConnectionWhoseCertificateSomethingVouchesFor()
    {
        var own = await StartDeploymentAsync();
        await using var disposing = own;

        // With nothing said of what vouches for the controller, the host's own authorities do, and they know nothing of this one.
        await AddMethodAsync(own, Request("Everyone", trusted: null));
        var refused = await AssertNotLetInAsync(await SignInAsync(own, "ana", "ana_dev_only"), HttpStatusCode.ServiceUnavailable, "provider-unreachable");
        Assert.Equal("Contoso", Text(refused["method"]));
        Assert.Contains(own.Log.Messages, message => message.Contains("The certificate of the directory is not trusted"));

        // Trying the method says so, with the certificate the controller presented, for whoever sets it up to look at.
        var tried = (await ReadAsync(await own.Client.PostAsJsonAsync($"{Methods}/contoso/try", new { }), HttpStatusCode.OK))["directory"]!;
        Assert.Equal((DirectoryFixture.Domain, "dc.abcdw.test", false), (Text(tried["domain"]), Text(tried["domainController"]), tried["isTrusted"]!.GetValue<bool>()));
        Assert.Contains("no authority this host trusts vouches for it", Text(tried["whyNotTrusted"]));
        Assert.Equal(("CN=dc.abcdw.test", "CN=AbcDw development directory authority"), (Text(tried["certificateSubject"]), Text(tried["certificateIssuer"])));
        Assert.Equal(64, Text(tried["certificateSha256"])!.Length);

        // Told to trust the certificate the controller presented, the method is let in, whatever name the certificate is good for.
        var presented = Text(tried["certificatePem"]);
        Assert.StartsWith("-----BEGIN CERTIFICATE-----", presented);
        await ReadAsync(await own.Client.PutAsJsonAsync($"{Methods}/contoso", Request("Everyone", trusted: presented)), HttpStatusCode.OK);
        await AssertLetInAsync(own, await SignInAsync(own, "ana", "ana_dev_only"));
        tried = (await ReadAsync(await own.Client.PostAsJsonAsync($"{Methods}/contoso/try", new { }), HttpStatusCode.OK))["directory"]!;
        Assert.True(tried["isTrusted"]!.GetValue<bool>());
        Assert.Null(tried["whyNotTrusted"]);

        // Told to trust the authority that issued it, likewise, since the certificate is good for the address that is asked.
        await ReadAsync(await own.Client.PutAsJsonAsync($"{Methods}/contoso", Request("Everyone")), HttpStatusCode.OK);
        await AssertLetInAsync(own, await SignInAsync(own, "ben", "ben_dev_only"));

        // And over a connection that is begun in the clear and encrypted before anything is said on it.
        await ReadAsync(await own.Client.PutAsJsonAsync($"{Methods}/contoso", Request("Everyone", startTls: true)), HttpStatusCode.OK);
        var (carla, _) = await AssertLetInAsync(own, await SignInAsync(own, "carla", "carla_dev_only"));
        Assert.Equal("carla", Text(carla["name"]));

        // A certificate of another authority vouches for nothing here.
        await ReadAsync(await own.Client.PutAsJsonAsync($"{Methods}/contoso", Request("Everyone", trusted: TestCertificates.Other.AuthorityPem)), HttpStatusCode.OK);
        await AssertNotLetInAsync(await SignInAsync(own, "ana", "ana_dev_only"), HttpStatusCode.ServiceUnavailable, "provider-unreachable");
        Assert.Contains(own.Log.Messages, message => message.Contains("none of the certificates this method trusts issued it"));
    }
}
