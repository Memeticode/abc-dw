using Xunit;

namespace AbcDw.Core.Tests.Deployment;

/// <summary>What a sign-in method must be before it is kept, whatever the database holds.</summary>
public sealed class SignInMethodTests
{
    private static SignInMethod Method(
        string id = "contoso",
        string name = "Contoso",
        string? secret = null,
        string authority = "https://sso.example.com/realms/main",
        string clientId = "abcdw",
        string nameClaim = "preferred_username") => new()
        {
            Id = id,
            Name = name,
            Secret = secret,
            OpenIdConnect = new OpenIdConnectSettings { Authority = authority, ClientId = clientId, NameClaim = nameClaim },
        };

    [Fact]
    public void AMethodIsKeptWithoutTheBlanksAroundWhatWasTyped()
    {
        var kept = Method(
            name: "  Contoso Ltd ",
            secret: " contoso_sign_in ",
            authority: " https://sso.example.com/realms/main/ ",
            clientId: " abcdw ",
            nameClaim: " email ").Checked();

        Assert.Equal(("contoso", "Contoso Ltd", "contoso_sign_in"), (kept.Id, kept.Name, kept.Secret));
        Assert.Equal(
            new OpenIdConnectSettings { Authority = "https://sso.example.com/realms/main", ClientId = "abcdw", NameClaim = "email" },
            kept.OpenIdConnect);

        // A secret that is blank is none, and a claim that is blank is the one providers agree on.
        var bare = Method(secret: "  ", nameClaim: " ").Checked();
        Assert.Null(bare.Secret);
        Assert.Equal("preferred_username", bare.OpenIdConnect!.NameClaim);
    }

    [Theory]
    [InlineData("a")]
    [InlineData("contoso")]
    [InlineData("entra_id_2")]
    [InlineData("abcdefghijklmnopqrstuvwxyz01234567890123")]
    public void AnIdIsLowerCaseLettersDigitsAndUnderscoresAfterALetter(string id) => Assert.Equal(id, Method(id: id).Checked().Id);

    [Theory]
    [InlineData("")]
    [InlineData("Contoso")]
    [InlineData("1st")]
    [InlineData("_contoso")]
    [InlineData("entra-id")]
    [InlineData("entra id")]
    [InlineData("contoso\n")]
    [InlineData("abcdefghijklmnopqrstuvwxyz012345678901234")]
    public void AnIdThatIsNotOneIsRefused(string id)
    {
        var refused = Assert.Throws<ArgumentException>(() => Method(id: id).Checked());
        Assert.Contains("of a sign-in method must be 1 to 40 characters", refused.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Contoso\nLtd")]
    [InlineData("A name that is longer than the sixty characters a name can be!")]
    public void ANameIsOneLineOfAtMostSixtyCharacters(string name)
    {
        var refused = Assert.Throws<ArgumentException>(() => Method(name: name).Checked());
        Assert.Contains("The name of a sign-in method is 1 to 60 characters on one line", refused.Message);
    }

    [Theory]
    [InlineData("https://login.microsoftonline.com/8f6b9b4e-0000-4000-8000-3d5c2a1f7e11/v2.0")]
    [InlineData("https://accounts.google.com")]
    [InlineData("https://sso.example.com:8443/realms/main")]
    [InlineData("http://localhost:8080/realms/abcdw")]
    [InlineData("http://127.0.0.1:15480/realms/abcdw")]
    [InlineData("http://[::1]:8080")]
    public void AProviderIsAskedOverHttpsOrOnTheHostsOwnMachine(string authority) =>
        Assert.Equal(authority, Method(authority: authority).Checked().OpenIdConnect!.Authority);

    [Theory]
    [InlineData("")]
    [InlineData("sso.example.com")]
    [InlineData("http://sso.example.com/realms/main")]
    [InlineData("http://10.0.0.7:8080/realms/main")]
    [InlineData("ftp://sso.example.com")]
    [InlineData("https://someone@sso.example.com")]
    [InlineData("https://sso.example.com/realms/main?tenant=one")]
    [InlineData("https://sso.example.com/realms/main#top")]
    public void AnAddressThatIsNotAProvidersIsRefused(string authority)
    {
        var refused = Assert.Throws<ArgumentException>(() => Method(authority: authority).Checked());
        Assert.Contains($"The address of the provider is '{authority}'.", refused.Message);
    }

    [Fact]
    public void TheRestOfWhatAMethodNeedsIsHeldToItsRulesToo()
    {
        Assert.Contains("The client ID is 1 to 200 characters", Assert.Throws<ArgumentException>(() => Method(clientId: " ").Checked()).Message);
        Assert.Contains("The client ID is 1 to 200 characters", Assert.Throws<ArgumentException>(() => Method(clientId: new string('c', 201)).Checked()).Message);
        Assert.Contains("is one word", Assert.Throws<ArgumentException>(() => Method(nameClaim: "user name").Checked()).Message);
        Assert.Contains("The secret name 'Contoso Secret'", Assert.Throws<ArgumentException>(() => Method(secret: "Contoso Secret").Checked()).Message);

        // A method of the one kind there is says where its provider is.
        var bare = new SignInMethod { Id = "contoso", Name = "Contoso" };
        Assert.Contains("says where its provider is", Assert.Throws<ArgumentException>(() => bare.Checked()).Message);
        Assert.Contains("There is no kind", Assert.Throws<ArgumentException>(() => (Method() with { Kind = (SignInMethodKind)7 }).Checked()).Message);
    }

    [Fact]
    public void WhatAProviderCallsSomeoneIsComparedWithoutCapitalsAndTheBlanksAroundIt()
    {
        Assert.Equal("ana.silva@contoso.com", UserIdentity.NameAsGiven("  Ana.Silva@CONTOSO.com "));
        Assert.Equal("", UserIdentity.NameAsGiven(null));
    }

    // Who gets in

    private static readonly GroupRole[] ThreeGroups =
    [
        new("abcdw-admins", UserRole.Administrator),
        new("abcdw-engineers", UserRole.Engineer),
        new("abcdw-readers", UserRole.Consumer),
    ];

    [Fact]
    public void AMethodLetsInThoseAnAdministratorAddedForAWorkingDayUnlessItSaysOtherwise()
    {
        var kept = Method().Checked();
        Assert.Equal((WhoGetsIn.ThoseAdded, 10), (kept.WhoGetsIn, kept.SessionHours));
        Assert.Empty(kept.GroupRoles);
        Assert.Null(kept.OpenIdConnect!.GroupClaim);
        Assert.Null(kept.OpenIdConnect.Scopes);
        Assert.Equal("openid profile email", kept.OpenIdConnect.AllScopes);

        var refused = Assert.Throws<ArgumentException>(() => (Method() with { WhoGetsIn = (WhoGetsIn)7 }).Checked());
        Assert.Contains("among who a sign-in method lets in: ThoseAdded, Everyone, ThoseWithARole.", refused.Message);
    }

    [Fact]
    public void AMethodThatGoesByRolesSaysWhichGroupGivesWhichRole()
    {
        var kept = (Method() with
        {
            WhoGetsIn = WhoGetsIn.ThoseWithARole,
            GroupRoles = [new("  abcdw-admins ", UserRole.Administrator), new("/teams/data", UserRole.Engineer)],
        }).Checked();
        Assert.Equal(
            [new GroupRole("abcdw-admins", UserRole.Administrator), new GroupRole("/teams/data", UserRole.Engineer)], kept.GroupRoles);

        // Where the provider names someone's groups is `groups`, unless the method names another claim.
        Assert.Equal("groups", kept.OpenIdConnect!.GroupClaim);
        var named = (kept with { OpenIdConnect = kept.OpenIdConnect with { GroupClaim = " roles " } }).Checked();
        Assert.Equal("roles", named.OpenIdConnect!.GroupClaim);
        Assert.Contains(
            "The claim that names someone's groups is one word",
            Assert.Throws<ArgumentException>(() => (kept with { OpenIdConnect = kept.OpenIdConnect with { GroupClaim = "the groups" } }).Checked()).Message);

        SignInMethod With(params GroupRole[] roles) => Method() with { WhoGetsIn = WhoGetsIn.ThoseWithARole, GroupRoles = roles };

        // Until a group gives a role, nobody would get in.
        Assert.Contains("Until one does, nobody would get in.", Assert.Throws<ArgumentException>(() => With().Checked()).Message);
        Assert.Contains(
            "1 to 100 of them",
            Assert.Throws<ArgumentException>(
                () => With(Enumerable.Range(0, 101).Select(number => new GroupRole($"group-{number}", UserRole.Consumer)).ToArray()).Checked()).Message);

        // A group is named on one line, has a role there is, and gives one role, whatever its capitals.
        Assert.Contains("is named as the provider names it", Assert.Throws<ArgumentException>(() => With(new GroupRole("  ", UserRole.Consumer)).Checked()).Message);
        Assert.Contains("is named as the provider names it", Assert.Throws<ArgumentException>(() => With(new GroupRole("two\nlines", UserRole.Consumer)).Checked()).Message);
        Assert.Contains("is named as the provider names it", Assert.Throws<ArgumentException>(() => With(new GroupRole(new string('g', 401), UserRole.Consumer)).Checked()).Message);
        Assert.Contains("There is no role '7'", Assert.Throws<ArgumentException>(() => With(new GroupRole("admins", (UserRole)7)).Checked()).Message);
        var twice = Assert.Throws<ArgumentException>(
            () => With(new GroupRole("Admins", UserRole.Administrator), new GroupRole("admins", UserRole.Engineer)).Checked());
        Assert.Contains("The group 'Admins' is given a role more than once.", twice.Message);
    }

    [Theory]
    [InlineData(WhoGetsIn.ThoseAdded)]
    [InlineData(WhoGetsIn.Everyone)]
    public void AMethodThatDoesNotGoByRolesKeepsNothingOfGroups(WhoGetsIn who)
    {
        var kept = (Method() with
        {
            WhoGetsIn = who,
            GroupRoles = ThreeGroups,
            OpenIdConnect = new OpenIdConnectSettings { Authority = "https://sso.example.com", ClientId = "abcdw", GroupClaim = "groups" },
        }).Checked();
        Assert.Equal(who, kept.WhoGetsIn);
        Assert.Empty(kept.GroupRoles);
        Assert.Null(kept.OpenIdConnect!.GroupClaim);
    }

    [Fact]
    public void SomeoneInSeveralGroupsHasTheHighestOfTheirRolesAndSomeoneInNoneHasNone()
    {
        var method = Method() with { WhoGetsIn = WhoGetsIn.ThoseWithARole, GroupRoles = ThreeGroups };
        Assert.Equal(UserRole.Engineer, method.RoleOf(["abcdw-engineers"]));
        Assert.Equal(UserRole.Consumer, method.RoleOf([" abcdw-readers ", "everyone"]));
        Assert.Equal(UserRole.Administrator, method.RoleOf(["abcdw-readers", "ABCDW-Admins", "abcdw-engineers"]));
        Assert.Equal(UserRole.Administrator, method.RoleOf(["abcdw-admins", "abcdw-readers"]));
        Assert.Null(method.RoleOf(["everyone", "abcdw"]));
        Assert.Null(method.RoleOf([]));
        Assert.Null(Method().RoleOf(["abcdw-admins"]));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(10)]
    [InlineData(168)]
    public void SomeoneStaysSignedInForAnHourToAWeek(int hours) =>
        Assert.Equal(hours, (Method() with { SessionHours = hours }).Checked().SessionHours);

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(169)]
    public void HoursOutsideThatAreRefused(int hours)
    {
        var refused = Assert.Throws<ArgumentException>(() => (Method() with { SessionHours = hours }).Checked());
        Assert.Contains($"stays signed in for 1 to 168 hours. {hours} is not in that range.", refused.Message);
    }

    [Fact]
    public void OtherScopesAreAskedForBesideTheOnesThatAlwaysAre()
    {
        OpenIdConnectSettings With(string? scopes) =>
            new OpenIdConnectSettings { Authority = "https://sso.example.com", ClientId = "abcdw", Scopes = scopes }.Checked();

        // Each once, without the ones that are asked for anyway.
        var kept = With("  groups   offline_access groups openid ");
        Assert.Equal("groups offline_access", kept.Scopes);
        Assert.Equal("openid profile email groups offline_access", kept.AllScopes);
        Assert.Null(With("   ").Scopes);
        Assert.Null(With("openid email").Scopes);
        Assert.Equal("api://abcdw/.default", With("api://abcdw/.default").Scopes);

        Assert.Contains("The other scopes to ask the provider for", Assert.Throws<ArgumentException>(() => With("gr\"oups")).Message);
        Assert.Contains("The other scopes to ask the provider for", Assert.Throws<ArgumentException>(() => With("gr\\oups")).Message);
        Assert.Contains("The other scopes to ask the provider for", Assert.Throws<ArgumentException>(() => With(new string('s', 201))).Message);
    }

    // A directory

    private static SignInMethod Directory(string server = "dc1.contoso.local", int? port = null, DirectoryEncryption encryption = DirectoryEncryption.Ldaps, string? trusted = null) => new()
    {
        Id = "contoso",
        Name = "Contoso",
        Kind = SignInMethodKind.ActiveDirectory,
        ActiveDirectory = new ActiveDirectorySettings { Server = server, Port = port, Encryption = encryption, TrustedCertificates = trusted },
    };

    /// <summary>A certificate that vouches for itself, as PEM text, and its key likewise.</summary>
    private static (string Certificate, string Key) MakeCertificate(string name)
    {
        using var key = System.Security.Cryptography.RSA.Create(2048);
        var request = new System.Security.Cryptography.X509Certificates.CertificateRequest(
            $"CN={name}", key, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return (certificate.ExportCertificatePem(), key.ExportPkcs8PrivateKeyPem());
    }

    [Fact]
    public void AMethodForADirectorySaysWhereItIsAndIsAskedEncrypted()
    {
        var kept = Directory(server: "  dc1.contoso.local ").Checked();
        Assert.Equal(SignInMethodKind.ActiveDirectory, kept.Kind);
        Assert.Null(kept.OpenIdConnect);
        var directory = kept.ActiveDirectory!;
        Assert.Equal(("dc1.contoso.local", null, DirectoryEncryption.Ldaps, 636), (directory.Server, directory.Port, directory.Encryption, directory.PortToUse));
        Assert.Null(directory.TrustedCertificates);

        // The port is the one the encryption goes by unless another is said, and that one is not kept.
        Assert.Equal(389, Directory(encryption: DirectoryEncryption.StartTls).Checked().ActiveDirectory!.PortToUse);
        Assert.Null(Directory(port: 636).Checked().ActiveDirectory!.Port);
        Assert.Null(Directory(port: 389, encryption: DirectoryEncryption.StartTls).Checked().ActiveDirectory!.Port);
        Assert.Equal(3269, Directory(port: 3269).Checked().ActiveDirectory!.PortToUse);

        // A directory is asked with what someone types, so a method of the kind names no secret, and nothing of another kind.
        var mixed = (Directory() with
        {
            Secret = "a_secret",
            OpenIdConnect = new OpenIdConnectSettings { Authority = "not an address", ClientId = "" },
        }).Checked();
        Assert.Null(mixed.Secret);
        Assert.Null(mixed.OpenIdConnect);

        // Who gets in, and the groups that give a role, are said as for any method. Nothing is said of a claim.
        var byRole = (Directory() with
        {
            WhoGetsIn = WhoGetsIn.ThoseWithARole,
            GroupRoles = [new(" AbcDw Engineers ", UserRole.Engineer), new("CN=Admins,OU=Groups,DC=contoso,DC=local", UserRole.Administrator)],
        }).Checked();
        Assert.Equal(["AbcDw Engineers", "CN=Admins,OU=Groups,DC=contoso,DC=local"], byRole.GroupRoles.Select(each => each.Group));

        // And a method of the other kind keeps nothing of a directory.
        Assert.Null((Method() with { ActiveDirectory = new ActiveDirectorySettings { Server = "not a server at all!" } }).Checked().ActiveDirectory);
    }

    [Theory]
    [InlineData("dc1.contoso.local")]
    [InlineData("contoso.local")]
    [InlineData("dc1")]
    [InlineData("10.0.0.7")]
    [InlineData("fd00::7")]
    public void AServerIsANameOrAnAddress(string server) => Assert.Equal(server, Directory(server: server).Checked().ActiveDirectory!.Server);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("dc1.contoso.local:636")]
    [InlineData("ldaps://dc1.contoso.local")]
    [InlineData("dc1.contoso.local/path")]
    [InlineData("dc1 contoso")]
    public void WhatIsNoServerIsRefused(string server)
    {
        var refused = Assert.Throws<ArgumentException>(() => Directory(server: server).Checked());
        Assert.Contains($"The server of the directory is '{server}'.", refused.Message);
    }

    [Fact]
    public void TheRestOfWhatADirectoryNeedsIsHeldToItsRulesToo()
    {
        Assert.Contains("is not a port", Assert.Throws<ArgumentException>(() => Directory(port: 0).Checked()).Message);
        Assert.Contains("is not a port", Assert.Throws<ArgumentException>(() => Directory(port: 65536).Checked()).Message);
        Assert.Contains(
            "among the ways a connection to a directory is encrypted: Ldaps, StartTls.",
            Assert.Throws<ArgumentException>(() => Directory(encryption: (DirectoryEncryption)7).Checked()).Message);
        Assert.Contains(
            "says where its directory is",
            Assert.Throws<ArgumentException>(() => new SignInMethod { Id = "contoso", Name = "Contoso", Kind = SignInMethodKind.ActiveDirectory }.Checked()).Message);
    }

    [Fact]
    public void WhatVouchesForADirectoryIsCertificatesAndNeverAKey()
    {
        var (authority, authorityKey) = MakeCertificate("Contoso Root Authority");
        var (controller, _) = MakeCertificate("dc1.contoso.local");

        // Kept as the certificates alone, whatever stood around them.
        var kept = Directory(trusted: $"The authority of the domain:\n{authority}\n\n{controller}\n").Checked().ActiveDirectory!;
        Assert.Equal($"{authority}\n{controller}", kept.TrustedCertificates);
        Assert.Equal(["CN=Contoso Root Authority", "CN=dc1.contoso.local"], kept.ReadTrustedCertificates().Select(certificate => certificate.Subject));
        Assert.Null(Directory(trusted: "  \n ").Checked().ActiveDirectory!.TrustedCertificates);
        Assert.Empty(Directory().Checked().ActiveDirectory!.ReadTrustedCertificates());

        // A key is not kept, and is not in what says so.
        var withKey = Assert.Throws<ArgumentException>(() => Directory(trusted: $"{authority}\n{authorityKey}").Checked());
        Assert.Contains("hold a private key", withKey.Message);
        Assert.DoesNotContain(authorityKey[40..90], withKey.Message);

        // What is no certificate, and more of them than a method trusts.
        Assert.Contains("1 to 10 certificates as PEM text", Assert.Throws<ArgumentException>(() => Directory(trusted: "not a certificate").Checked()).Message);
        Assert.Contains(
            "1 to 10 certificates as PEM text",
            Assert.Throws<ArgumentException>(() => Directory(trusted: string.Join('\n', Enumerable.Repeat(controller, 11))).Checked()).Message);
        Assert.Contains(
            "at most 100000 characters",
            Assert.Throws<ArgumentException>(() => Directory(trusted: new string('c', 100_001)).Checked()).Message);
    }

    [Fact]
    public void ADirectoryTakesWhatIsTypedOrTheWindowsSignInOfAPcOrBoth()
    {
        static SignInMethod With(bool takesPassword = true, string? serviceAccount = null, string? secret = null) => Directory() with
        {
            Secret = secret,
            ActiveDirectory = new ActiveDirectorySettings { Server = "dc1.contoso.local", TakesPassword = takesPassword, ServiceAccount = serviceAccount },
        };

        // As a method was before there was another way: it takes what is typed, and says nothing of an account.
        var typed = Directory().Checked().ActiveDirectory!;
        Assert.Equal((true, null, false), (typed.TakesPassword, typed.ServiceAccount, typed.TakesWindowsSignIn));

        // The Windows sign-in of a PC takes an account that reads tickets, and the secret that holds its password.
        var both = With(serviceAccount: " svc-abcdw ", secret: " directory_service ").Checked();
        Assert.Equal(
            ("directory_service", "svc-abcdw", true, true),
            (both.Secret, both.ActiveDirectory!.ServiceAccount, both.ActiveDirectory.TakesWindowsSignIn, both.ActiveDirectory.TakesPassword));
        foreach (var account in new[] { @"CONTOSO\svc-abcdw", "svc-abcdw@contoso.local", "svc abcdw$" })
        {
            Assert.Equal(account, With(serviceAccount: account, secret: "directory_service").Checked().ActiveDirectory!.ServiceAccount);
        }

        // It alone, with nothing typed.
        var only = With(takesPassword: false, serviceAccount: "svc-abcdw", secret: "directory_service").Checked().ActiveDirectory!;
        Assert.Equal((false, true), (only.TakesPassword, only.TakesWindowsSignIn));

        // Without the secret there is no key to read a ticket with, and what is no account name is no account.
        Assert.Contains(
            "names the secret that holds the password of that account",
            Assert.Throws<ArgumentException>(() => With(serviceAccount: "svc-abcdw").Checked()).Message);
        Assert.Contains(
            "names the secret that holds the password of that account",
            Assert.Throws<ArgumentException>(() => With(serviceAccount: "svc-abcdw", secret: "  ").Checked()).Message);
        foreach (var account in new[] { "CN=svc-abcdw,CN=Users,DC=contoso,DC=local", "HTTP/abcdw.contoso.local", @"a\b\c", new string('s', 257) })
        {
            Assert.Contains(
                "The account that reads tickets is",
                Assert.Throws<ArgumentException>(() => With(serviceAccount: account, secret: "directory_service").Checked()).Message);
        }

        // A method that takes neither way is one nobody could sign in with.
        Assert.Contains("This one takes neither", Assert.Throws<ArgumentException>(() => With(takesPassword: false).Checked()).Message);
        Assert.Contains("This one takes neither", Assert.Throws<ArgumentException>(() => With(takesPassword: false, serviceAccount: "  ", secret: "directory_service").Checked()).Message);

        // An account of blanks is none, and a method without one names no secret.
        var none = With(serviceAccount: "   ", secret: "directory_service").Checked();
        Assert.Equal((null, null), (none.Secret, none.ActiveDirectory!.ServiceAccount));
    }

    [Fact]
    public void TwoMethodsAreTheSameWhenEachGroupGivesTheSameRole()
    {
        var one = Method() with { WhoGetsIn = WhoGetsIn.ThoseWithARole, GroupRoles = ThreeGroups.ToArray() };
        var other = Method() with { WhoGetsIn = WhoGetsIn.ThoseWithARole, GroupRoles = ThreeGroups.ToList() };
        Assert.Equal(one, other);
        Assert.Equal(one.GetHashCode(), other.GetHashCode());
        Assert.NotEqual(one, other with { GroupRoles = ThreeGroups.Take(2).ToArray() });
        Assert.NotEqual(one, other with { GroupRoles = [.. ThreeGroups.Take(2), new GroupRole("abcdw-readers", UserRole.Engineer)] });
        Assert.NotEqual(one, other with { SessionHours = 8 });
        Assert.NotEqual(one, other with { WhoGetsIn = WhoGetsIn.Everyone });
    }
}
