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
