using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// What keeps signing in against a directory from being a way round the directory: what is
/// never shown to it, how often it is asked about a name, and which directory is asked at
/// all. The directory is one of this process, which answers as a domain controller does,
/// yes to a name with no password included, and counts what it was asked.
/// </summary>
public sealed class DirectoryGuardTests(ApiFixture api) : ApiTests(api)
{
    private const string Methods = "/api/administration/sign-in-methods";
    private const string Password = "what ana signs in to Windows with";

    /// <summary>Certificates for a directory that is reached at this machine's address.</summary>
    private static readonly Lazy<TestCertificates> Certificates =
        new(() => TestCertificates.Make("The authority of contoso.test", "dc1.contoso.test", "127.0.0.1"));

    /// <summary>
    /// A deployment of its own, whose client is an administrator, with the method
    /// <c>contoso</c> that asks a directory, in which ana is.
    /// </summary>
    private async Task<(TestApi Api, FakeDirectory Directory)> StartDeploymentAsync(
        TimeProvider? clock = null, TestCertificates? certificates = null, string? trusted = null, bool startsInTheClear = false)
    {
        certificates ??= Certificates.Value;
        var directory = new FakeDirectory(certificates.Server, startsInTheClear);
        directory.Add("ana", Password, "Staff");
        var own = await Api.StartApiAsync(await Api.CreateDatabaseAsync(), new SecretStoreSettings { Key = SecretKey.Create() }, clock);
        await new AbcDwDatabase(own.Sql).SetUpAsync();
        await ReadAsync(
            await own.Client.PostAsJsonAsync(Methods, Request(directory, trusted ?? certificates.AuthorityPem, startsInTheClear)),
            HttpStatusCode.Created);
        return (own, directory);
    }

    private static object Request(FakeDirectory directory, string? trusted, bool startsInTheClear = false, string server = "127.0.0.1") => new
    {
        id = "contoso",
        name = "Contoso",
        kind = "ActiveDirectory",
        activeDirectory = new { server, port = directory.Port, encryption = startsInTheClear ? "StartTls" : "Ldaps", trustedCertificates = trusted },
        whoGetsIn = "Everyone",
    };

    private static Task<HttpResponseMessage> SignInAsync(TestApi own, string? name, string? password) =>
        own.Anonymous().PostAsJsonAsync("/api/session/methods/contoso", new { name, password });

    private static async Task<JsonNode> AssertNotLetInAsync(HttpResponseMessage answer, HttpStatusCode status, string code)
    {
        var problem = await ReadAsync(answer, status);
        Assert.Equal(code, problem["code"]?.GetValue<string>());
        Assert.False(answer.Headers.Contains("Set-Cookie"), "An answer that lets nobody in gave a cookie.");
        return problem;
    }

    private static async Task AssertLetInAsync(HttpResponseMessage answer, string name)
    {
        var signedIn = await ReadAsync(answer, HttpStatusCode.OK);
        Assert.Equal(name, signedIn["user"]!["name"]!.GetValue<string>());
    }

    [Fact]
    public async Task ANameWithNoPasswordIsNeverShownToADirectoryWhichWouldSayYesToIt()
    {
        var (own, directory) = await StartDeploymentAsync();
        await using var disposing = own;
        await using var stopping = directory;

        // The directory says yes to a name with no password, as a domain controller does. So it is never asked.
        foreach (var none in new[] { "", null })
        {
            await AssertNotLetInAsync(await SignInAsync(own, "ana", none), HttpStatusCode.Unauthorized, "not-taken");
        }

        // Nor about no name, or more of either than a directory keeps, or what holds what no name or password does.
        await AssertNotLetInAsync(await SignInAsync(own, "", Password), HttpStatusCode.Unauthorized, "not-taken");
        await AssertNotLetInAsync(await SignInAsync(own, "   ", Password), HttpStatusCode.Unauthorized, "not-taken");
        await AssertNotLetInAsync(await SignInAsync(own, null, Password), HttpStatusCode.Unauthorized, "not-taken");
        await AssertNotLetInAsync(await SignInAsync(own, new string('a', 257), Password), HttpStatusCode.Unauthorized, "not-taken");
        await AssertNotLetInAsync(await SignInAsync(own, "ana", new string('p', 257)), HttpStatusCode.Unauthorized, "not-taken");
        await AssertNotLetInAsync(await SignInAsync(own, "ana\nben", Password), HttpStatusCode.Unauthorized, "not-taken");
        await AssertNotLetInAsync(await SignInAsync(own, "ana", "a\0b"), HttpStatusCode.Unauthorized, "not-taken");

        // Nor about a name that is no account name, though a domain controller would take her by it: where her
        // entry is, an ID of it, or her account with a character in it that is nothing to a domain controller,
        // or one of which it is not known what it is to one. Each could be written anew for every guess.
        foreach (var written in new[]
        {
            "CN=ana,CN=Users,DC=contoso,DC=test",
            @"CN=an\61,CN=Users,DC=contoso,DC=test",
            "<GUID=4f0c7b9e-6d1f-4a57-9a50-1f3a2b6c7d8e>",
            "<SID=S-1-5-21-1004336348-1177238915-682003330-1104>",
            "contoso.test/Users/ana",
            @"CONTOSO\x\ana",
            "a\u00ADna",
            "ana\u200B",
            "an\u0251",
            "ana\u1C90",
            "\uD83D\uDE00",
        })
        {
            await AssertNotLetInAsync(await SignInAsync(own, written, Password), HttpStatusCode.Unauthorized, "not-taken");
        }

        Assert.Equal(0, directory.Connections);
        Assert.Equal(0, directory.ShownWithNoPassword);
        Assert.Empty(directory.Shown);

        // With her password she is let in, and the directory was shown her name once.
        await AssertLetInAsync(await SignInAsync(own, "ana", Password), "ana");
        Assert.Equal(["ana@contoso.test"], directory.Shown);
        Assert.Equal(0, directory.ShownWithNoPassword);
    }

    [Fact]
    public async Task WhatIsTypedForANameIsShownAsANameAndAsksTheDirectoryNothingElse()
    {
        var (own, directory) = await StartDeploymentAsync();
        await using var disposing = own;
        await using var stopping = directory;
        directory.Add("ben", "what ben signs in to Windows with");

        // What would be part of a question, were a question made of text, is part of a name nobody has.
        foreach (var typed in new[] { "*", "a*", "ana)(cn", "*)(objectClass", "ana\\2a" })
        {
            await AssertNotLetInAsync(await SignInAsync(own, typed, Password), HttpStatusCode.Unauthorized, "not-taken");
        }

        Assert.Equal(["*@contoso.test", "a*@contoso.test", "ana)(cn@contoso.test", "*)(objectClass@contoso.test", "ana\\2a"], directory.Shown);

        // And with the sign that a question compares with, it is no name a directory is asked about at all.
        foreach (var typed in new[] { "ana)(sAMAccountName=*", "ana)(|(objectClass=*", "*)(objectClass=user" })
        {
            await AssertNotLetInAsync(await SignInAsync(own, typed, Password), HttpStatusCode.Unauthorized, "not-taken");
        }

        Assert.Equal(5, directory.Shown.Count);

        // Who someone is, is what the directory says of whoever it took, not what they typed: ben's password
        // with a name that says its own domain is ben's, and nobody else's.
        await AssertLetInAsync(await SignInAsync(own, @"CONTOSO\ben", "what ben signs in to Windows with"), "ben");
        await AssertNotLetInAsync(await SignInAsync(own, "ana", "what ben signs in to Windows with"), HttpStatusCode.Unauthorized, "not-taken");
    }

    [Fact]
    public async Task FiveWrongPasswordsInARowHoldANameBackHereBeforeTheDirectoryIsAskedAgain()
    {
        var clock = new MovableClock();
        var (own, directory) = await StartDeploymentAsync(clock);
        await using var disposing = own;
        await using var stopping = directory;
        directory.Add("ben", "what ben signs in to Windows with");

        // Four wrong ones, and then the right one, which is taken and makes the count start over.
        for (var attempt = 0; attempt < 4; attempt++)
        {
            await AssertNotLetInAsync(await SignInAsync(own, "ana", "wrong"), HttpStatusCode.Unauthorized, "not-taken");
        }

        await AssertLetInAsync(await SignInAsync(own, "ana", Password), "ana");
        Assert.Equal(5, directory.Shown.Count);

        // The directory takes her name with an accent, or drawn wide, for hers, as a domain controller does.
        await AssertLetInAsync(await SignInAsync(own, "\u00C1na", Password), "ana");
        await AssertLetInAsync(await SignInAsync(own, "\uFF41\uFF4E\uFF41", Password), "ana");
        Assert.Equal(7, directory.Shown.Count);

        // Five wrong ones in a row, however the name is written: the directory was asked about each, and each
        // was counted against the one name.
        foreach (var written in new[] { "ana", "AN\u00C1", @"CONTOSO\ana", "\uFF21\uFF4E\uFF41@contoso.test", " \u00E3n\u00E4 " })
        {
            await AssertNotLetInAsync(await SignInAsync(own, written, "wrong"), HttpStatusCode.Unauthorized, "not-taken");
        }

        Assert.Equal(12, directory.Shown.Count);

        // From then on not even the right one is taken, and the directory is not asked, so its own count stands still.
        var held = await AssertNotLetInAsync(await SignInAsync(own, "ana", Password), HttpStatusCode.Unauthorized, "not-taken");
        await AssertNotLetInAsync(await SignInAsync(own, @"contoso\ANA", Password), HttpStatusCode.Unauthorized, "not-taken");
        await AssertNotLetInAsync(await SignInAsync(own, "\u00E0n\u00E5", Password), HttpStatusCode.Unauthorized, "not-taken");
        Assert.Equal(12, directory.Shown.Count);
        Assert.Contains("The name or the password is not right, or the account is held back", held["detail"]!.GetValue<string>());

        // Someone else is asked about as before.
        await AssertLetInAsync(await SignInAsync(own, "ben", "what ben signs in to Windows with"), "ben");

        // After fifteen minutes the name is asked about again.
        clock.Advance(TimeSpan.FromMinutes(14));
        await AssertNotLetInAsync(await SignInAsync(own, "ana", Password), HttpStatusCode.Unauthorized, "not-taken");
        Assert.Equal(13, directory.Shown.Count);
        clock.Advance(TimeSpan.FromMinutes(2));
        await AssertLetInAsync(await SignInAsync(own, "ana", Password), "ana");
        Assert.Equal(14, directory.Shown.Count);
    }

    [Fact]
    public async Task WhatTheDirectorySaysOfARightPasswordIsToldAndOfAnAccountItHoldsBackIsNot()
    {
        var (own, directory) = await StartDeploymentAsync();
        await using var disposing = own;
        await using var stopping = directory;
        var ben = directory.Add("ben", "what ben signs in to Windows with");

        // Held back by the directory: said as a wrong password is, since it is said whatever the password.
        ben.IsLockedOut = true;
        await AssertNotLetInAsync(await SignInAsync(own, "ben", "what ben signs in to Windows with"), HttpStatusCode.Unauthorized, "not-taken");
        ben.IsLockedOut = false;

        // A password that has to be changed, and an account that may not sign in: said of the right password alone.
        ben.MustChangePassword = true;
        var mustChange = await AssertNotLetInAsync(await SignInAsync(own, "ben", "what ben signs in to Windows with"), HttpStatusCode.Forbidden, "password-must-change");
        Assert.Equal("Contoso", mustChange["method"]!.GetValue<string>());
        await AssertNotLetInAsync(await SignInAsync(own, "ben", "wrong"), HttpStatusCode.Unauthorized, "not-taken");
        ben.MustChangePassword = false;
        ben.IsDisabled = true;
        await AssertNotLetInAsync(await SignInAsync(own, "ben", "what ben signs in to Windows with"), HttpStatusCode.Forbidden, "not-allowed-at-provider");
        await AssertNotLetInAsync(await SignInAsync(own, "ben", "wrong"), HttpStatusCode.Unauthorized, "not-taken");

        // Neither counts against the name: the password was right.
        ben.IsDisabled = false;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            await AssertNotLetInAsync(await SignInAsync(own, "ben", "wrong"), HttpStatusCode.Unauthorized, "not-taken");
        }

        await AssertLetInAsync(await SignInAsync(own, "ben", "what ben signs in to Windows with"), "ben");
    }

    [Fact]
    public async Task ACertificateIsToBeGoodForTheNameTheDirectoryIsAskedByUnlessItIsTheOneThatWasGiven()
    {
        // A certificate that is good for the controller's name, and not for the address it is asked at.
        var elsewhere = TestCertificates.Make("The authority of contoso.test", "dc1.contoso.test");
        var (own, directory) = await StartDeploymentAsync(certificates: elsewhere);
        await using var disposing = own;
        await using var stopping = directory;

        // Issued by the authority the method trusts, and for another name: nothing is shown to whoever presents it.
        await AssertNotLetInAsync(await SignInAsync(own, "ana", Password), HttpStatusCode.ServiceUnavailable, "provider-unreachable");
        Assert.Contains(own.Log.Messages, message => message.Contains("it is not good for the name '127.0.0.1'"));
        Assert.Empty(directory.Shown);
        var tried = (await ReadAsync(await own.Client.PostAsJsonAsync($"{Methods}/contoso/try", new { }), HttpStatusCode.OK))["directory"]!;
        Assert.False(tried["isTrusted"]!.GetValue<bool>());
        Assert.Contains("not good for the name", tried["whyNotTrusted"]!.GetValue<string>());
        Assert.Equal(FakeDirectory.Domain, tried["domain"]!.GetValue<string>());

        // The certificate itself, given as the one to trust, is taken whatever name it is good for.
        await ReadAsync(await own.Client.PutAsJsonAsync($"{Methods}/contoso", Request(directory, elsewhere.ServerPem)), HttpStatusCode.OK);
        await AssertLetInAsync(await SignInAsync(own, "ana", Password), "ana");

        // Once it has run out, it is not taken any more, though it is the one that was given.
        var old = TestCertificates.Make("The authority of contoso.test", hasRunOut: true, "dc1.contoso.test", "127.0.0.1");
        await using var stale = new FakeDirectory(old.Server);
        stale.Add("ana", Password);
        foreach (var given in new[] { old.ServerPem, old.AuthorityPem })
        {
            await ReadAsync(await own.Client.PutAsJsonAsync($"{Methods}/contoso", Request(stale, given)), HttpStatusCode.OK);
            await AssertNotLetInAsync(await SignInAsync(own, "ana", Password), HttpStatusCode.ServiceUnavailable, "provider-unreachable");
        }

        Assert.Contains(own.Log.Messages, message => message.Contains("it is the one this method trusts, but it ran out on"));
        Assert.Contains(own.Log.Messages, message => message.Contains("is not trusted: it ran out on"));
        Assert.Empty(stale.Shown);

        // Another certificate of the same name, from an authority nobody named, is not.
        await using var impostor = new FakeDirectory(TestCertificates.Make("An authority of the same name", "dc1.contoso.test", "127.0.0.1").Server);
        impostor.Add("ana", Password);
        await ReadAsync(await own.Client.PutAsJsonAsync($"{Methods}/contoso", Request(impostor, elsewhere.AuthorityPem)), HttpStatusCode.OK);
        await AssertNotLetInAsync(await SignInAsync(own, "ana", Password), HttpStatusCode.ServiceUnavailable, "provider-unreachable");
        Assert.Empty(impostor.Shown);
    }

    [Fact]
    public async Task ADirectoryThatDoesNotAnswerOrIsNoneIsSaidSoAndCountsAgainstNobody()
    {
        var (own, directory) = await StartDeploymentAsync(startsInTheClear: true);
        await using var disposing = own;
        await using var stopping = directory;
        await AssertLetInAsync(await SignInAsync(own, "ana", Password), "ana");

        // Something that is no directory.
        directory.TalksNonsense = true;
        for (var attempt = 0; attempt < 6; attempt++)
        {
            var unanswered = await AssertNotLetInAsync(await SignInAsync(own, "ana", Password), HttpStatusCode.ServiceUnavailable, "provider-unreachable");
            Assert.Equal("Contoso", unanswered["method"]!.GetValue<string>());
        }

        Assert.Contains(own.Log.Messages, message => message.Contains("Signing in with the method 'contoso' did not work"));
        await AssertProblemAsync(await own.Client.PostAsJsonAsync($"{Methods}/contoso/try", new { }), HttpStatusCode.Conflict, "did not answer as one");

        // Nothing of that was a wrong password: once the directory answers, she is let in.
        directory.TalksNonsense = false;
        await AssertLetInAsync(await SignInAsync(own, "ana", Password), "ana");

        // A directory that answers without end is listened to for so long and no longer, and then is none.
        directory.SaysTooMuch = true;
        await AssertNotLetInAsync(await SignInAsync(own, "ana", Password), HttpStatusCode.ServiceUnavailable, "provider-unreachable");
        Assert.Contains(own.Log.Messages, message => message.Contains("bytes over one connection, which is more than is read from one"));
        Assert.InRange(directory.SaidTooMuch, 15, 64);
        directory.SaysTooMuch = false;
        await AssertLetInAsync(await SignInAsync(own, "ana", Password), "ana");

        // Nothing at the address at all.
        await ReadAsync(
            await own.Client.PutAsJsonAsync(
                $"{Methods}/contoso",
                new
                {
                    name = "Contoso",
                    kind = "ActiveDirectory",
                    activeDirectory = new { server = "127.0.0.1", port = 1, trustedCertificates = Certificates.Value.AuthorityPem },
                    whoGetsIn = "Everyone",
                }),
            HttpStatusCode.OK);
        await AssertNotLetInAsync(await SignInAsync(own, "ana", Password), HttpStatusCode.ServiceUnavailable, "provider-unreachable");

        // No password is written to the log, whatever came of it.
        Assert.DoesNotContain(own.Log.Messages, message => message.Contains(Password));
    }

    [Fact]
    public async Task AMethodOfTheKindSaysWhereItsDirectoryIsAndTrustsCertificatesAndNeverAKey()
    {
        var (own, directory) = await StartDeploymentAsync();
        await using var disposing = own;
        await using var stopping = directory;
        var certificates = Certificates.Value;

        object With(object activeDirectory) => new { id = "fabrikam", name = "Fabrikam", kind = "ActiveDirectory", activeDirectory };

        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync(Methods, new { id = "fabrikam", name = "Fabrikam", kind = "ActiveDirectory" }),
            HttpStatusCode.BadRequest,
            "says where its directory is");
        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync(Methods, With(new { server = "dc1.contoso.test:636" })), HttpStatusCode.BadRequest, "The server of the directory is");
        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync(Methods, With(new { server = "dc1.contoso.test", port = 70000 })), HttpStatusCode.BadRequest, "is not a port");
        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync(Methods, With(new { server = "dc1.contoso.test", trustedCertificates = "not a certificate" })),
            HttpStatusCode.BadRequest,
            "1 to 10 certificates as PEM text");
        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync(Methods, With(new { server = "dc1.contoso.test", encryption = "None" })), HttpStatusCode.BadRequest);

        // A key is not taken, and is not in what the refusal says.
        var key = certificates.Server.GetRSAPrivateKey()!.ExportPkcs8PrivateKeyPem();
        var refused = await own.Client.PostAsJsonAsync(Methods, With(new { server = "dc1.contoso.test", trustedCertificates = $"{certificates.ServerPem}\n{key}" }));
        await AssertProblemAsync(refused, HttpStatusCode.BadRequest, "hold a private key");
        Assert.DoesNotContain(key[30..80], await refused.Content.ReadAsStringAsync());

        // Said with its server alone, a method asks on the port for encrypted connections, and trusts what the host trusts.
        var plain = await ReadAsync(await own.Client.PostAsJsonAsync(Methods, With(new { server = " dc1.contoso.test " })), HttpStatusCode.Created);
        Assert.Equal(
            ("dc1.contoso.test", 636, "Ldaps"),
            (plain["activeDirectory"]!["server"]!.GetValue<string>(), plain["activeDirectory"]!["port"]!.GetValue<int>(), plain["activeDirectory"]!["encryption"]!.GetValue<string>()));
        Assert.Null(plain["activeDirectory"]!["trustedCertificates"]);
        Assert.Empty(plain["activeDirectory"]!["trusted"]!.AsArray());
        Assert.Null(plain["secret"]);

        // Its kind stays, and it names no secret: a directory is asked with what someone types.
        await AssertProblemAsync(
            await own.Client.PutAsJsonAsync(
                $"{Methods}/fabrikam",
                new { name = "Fabrikam", openIdConnect = new { authority = "https://sso.example.test", clientId = "abcdw" } }),
            HttpStatusCode.Conflict,
            "is of the kind ActiveDirectory, which it keeps");
        var two = await ReadAsync(
            await own.Client.PutAsJsonAsync(
                $"{Methods}/fabrikam",
                With(new { server = "dc1.contoso.test", encryption = "StartTls", trustedCertificates = $"{certificates.AuthorityPem}\n{certificates.ServerPem}" })),
            HttpStatusCode.OK);
        Assert.Equal(389, two["activeDirectory"]!["port"]!.GetValue<int>());
        Assert.Equal(
            ["CN=The authority of contoso.test", "CN=dc1.contoso.test"],
            two["activeDirectory"]!["trusted"]!.AsArray().Select(each => each!["subject"]!.GetValue<string>()));
    }
}
