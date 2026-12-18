using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// The ways of signing in besides a password, as a deployment's database keeps them: the
/// methods, who a user is to the provider of the one they sign in with, whose proof it is and
/// whether they are let in when a provider says who signed in there, for how long they stay
/// signed in, and whom a password is taken from. Each test has a database of its own.
/// </summary>
public abstract class SignInMethodContractTests(SqlEngineFixture engine)
{
    private const string Password = "a password of some length";

    private static readonly SqlObjectName Passwords = new("access_registry", "user_password");
    private static readonly SqlObjectName Identities = new("access_registry", "user_identity");
    private static readonly SqlObjectName Sessions = new("access_registry", "user_session");

    private static readonly SqlContext Ada = new() { User = "ada" };

    /// <summary>Runs a test over a database of its own that has been set up, and disposes it afterwards.</summary>
    private async Task WithDatabaseAsync(Func<ISqlDbController, Task> test)
    {
        var database = await engine.CreateSetUpDatabaseAsync();
        await using var disposal = database as IAsyncDisposable;
        await test(database);
    }

    private static async Task<long> CountAsync(ISqlDbController database, SqlObjectName table) =>
        (await database.QueryAsync(new GetRowsQuery(table, 1, 0))).TotalRowCount;

    private static async Task<string[]> NamesAsync(UserController users) =>
        (await users.ListAsync()).Select(user => user.Name).ToArray();

    /// <summary>A method that asks a provider at an address of its own, named for its ID, and lets in those an administrator added.</summary>
    private static SignInMethod Method(string id, bool isEnabled = true) => new()
    {
        Id = id,
        Name = id,
        IsEnabled = isEnabled,
        OpenIdConnect = new OpenIdConnectSettings { Authority = $"https://{id}.example.com", ClientId = "abcdw" },
    };

    /// <summary>A method that lets in whoever its provider puts in one of three groups, with the role that group gives.</summary>
    private static SignInMethod ByRole(string id) => Method(id) with
    {
        WhoGetsIn = WhoGetsIn.ThoseWithARole,
        GroupRoles =
        [
            new("abcdw-admins", UserRole.Administrator),
            new("abcdw-engineers", UserRole.Engineer),
            new("abcdw-readers", UserRole.Consumer),
        ],
    };

    /// <summary>A clock that stands still until a test moves it.</summary>
    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    // Methods

    [Fact]
    public Task MethodsAreAddedListedByIdChangedAndTakenAway() => WithDatabaseAsync(async database =>
    {
        var methods = new SignInMethodController(database);
        var before = DateTimeOffset.UtcNow.AddSeconds(-5);
        Assert.Empty(await methods.ListAsync());
        Assert.Empty(await methods.ListOfferedAsync());

        await methods.AddAsync(
            new SignInMethod
            {
                Id = "contoso",
                Name = "  Contoso  ",
                Secret = " contoso_sign_in ",
                OpenIdConnect = new OpenIdConnectSettings { Authority = " https://sso.example.com/realms/main/ ", ClientId = " abcdw " },
            },
            Ada);
        await methods.AddAsync(Method("another", isEnabled: false));

        // Kept without the blanks around what was typed, and the address without the slash at its end.
        var listed = await methods.ListAsync();
        Assert.Equal(["another", "contoso"], listed.Select(method => method.Id));
        var contoso = listed[1];
        Assert.Equal(("Contoso", SignInMethodKind.OpenIdConnect, true, "contoso_sign_in"), (contoso.Name, contoso.Kind, contoso.IsEnabled, contoso.Secret));
        Assert.Equal(
            new OpenIdConnectSettings { Authority = "https://sso.example.com/realms/main", ClientId = "abcdw", NameClaim = "preferred_username" },
            contoso.OpenIdConnect);
        Assert.Equal(("ada", "ada"), (contoso.CreatedBy, contoso.ChangedBy));
        Assert.InRange(contoso.CreatedAt, before, DateTimeOffset.UtcNow.AddSeconds(5));
        Assert.Null(listed[0].Secret);
        Assert.Null(listed[0].CreatedBy);

        // Said nothing else, a method lets in those an administrator added, for a working day.
        Assert.Equal((WhoGetsIn.ThoseAdded, 10), (contoso.WhoGetsIn, contoso.SessionHours));
        Assert.Empty(contoso.GroupRoles);

        // Only the ones that are offered are shown to someone who is about to sign in.
        Assert.Equal(["contoso"], (await methods.ListOfferedAsync()).Select(method => method.Id));
        Assert.Equal(contoso, await methods.FindAsync("contoso"));
        Assert.Equal(contoso, await methods.GetAsync("contoso"));
        Assert.Null(await methods.FindAsync("nobody"));
        Assert.Null(await methods.FindAsync("No Such Method"));
        Assert.Equal(
            "There is no sign-in method 'nobody'.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => methods.GetAsync("nobody"))).Message);

        // An ID is one method's.
        var again = await Assert.ThrowsAsync<InvalidOperationException>(() => methods.AddAsync(Method("contoso")));
        Assert.Equal("There is a sign-in method 'contoso' already.", again.Message);
        await Assert.ThrowsAsync<ArgumentException>(() => methods.AddAsync(Method("Contoso")));

        // Everything but its ID and its kind changes, with who said so: who it lets in and for how long too.
        await methods.ChangeAsync(
            contoso with
            {
                Name = "Contoso Ltd",
                IsEnabled = false,
                Secret = null,
                OpenIdConnect = new OpenIdConnectSettings
                {
                    Authority = "https://login.example.com", ClientId = "warehouse", NameClaim = "email", Scopes = " groups  groups ",
                },
                WhoGetsIn = WhoGetsIn.ThoseWithARole,
                GroupRoles = [new(" Warehouse Admins ", UserRole.Administrator), new("staff", UserRole.Consumer)],
                SessionHours = 8,
            },
            new SqlContext { User = "grace" });
        var changed = await methods.GetAsync("contoso");
        Assert.Equal(("Contoso Ltd", false, null, "ada", "grace"), (changed.Name, changed.IsEnabled, changed.Secret, changed.CreatedBy, changed.ChangedBy));
        Assert.Equal(
            new OpenIdConnectSettings
            {
                Authority = "https://login.example.com", ClientId = "warehouse", NameClaim = "email", GroupClaim = "groups", Scopes = "groups",
            },
            changed.OpenIdConnect);
        Assert.Equal((WhoGetsIn.ThoseWithARole, 8), (changed.WhoGetsIn, changed.SessionHours));
        Assert.Equal([new GroupRole("Warehouse Admins", UserRole.Administrator), new GroupRole("staff", UserRole.Consumer)], changed.GroupRoles);
        Assert.True(changed.ChangedAt >= changed.CreatedAt);
        Assert.Empty(await methods.ListOfferedAsync());

        // What it is already is no change.
        Assert.Empty((await methods.PlanChangeAsync(changed, Ada)).Commands);
        await methods.ChangeAsync(changed, Ada);
        Assert.Equal(changed, await methods.GetAsync("contoso"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => methods.ChangeAsync(Method("nobody")));

        // A method that no longer goes by roles keeps nothing of the groups it went by.
        await methods.ChangeAsync(changed with { WhoGetsIn = WhoGetsIn.Everyone });
        var open = await methods.GetAsync("contoso");
        Assert.Equal(WhoGetsIn.Everyone, open.WhoGetsIn);
        Assert.Empty(open.GroupRoles);
        Assert.Null(open.OpenIdConnect!.GroupClaim);

        // One that breaks a rule is not kept.
        await Assert.ThrowsAsync<ArgumentException>(() => methods.ChangeAsync(open with { WhoGetsIn = WhoGetsIn.ThoseWithARole }));
        await Assert.ThrowsAsync<ArgumentException>(() => methods.ChangeAsync(open with { SessionHours = 0 }));
        Assert.Equal(open, await methods.GetAsync("contoso"));

        await methods.RemoveAsync("contoso", Ada);
        Assert.Equal(["another"], (await methods.ListAsync()).Select(method => method.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => methods.RemoveAsync("contoso"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => methods.RemoveAsync("No Such Method"));
    });

    [Fact]
    public Task AMethodForADirectoryIsKeptWithTheWaysItTakesAndTheAccountThatReadsTickets() => WithDatabaseAsync(async database =>
    {
        var methods = new SignInMethodController(database);
        var both = new ActiveDirectorySettings { Server = "dc1.contoso.local", ServiceAccount = "svc-abcdw" };
        await methods.AddAsync(
            new SignInMethod { Id = "contoso", Name = "Contoso", Kind = SignInMethodKind.ActiveDirectory, Secret = "directory_service", ActiveDirectory = both },
            Ada);

        // Kept with both ways, the account, and the name of the secret that holds the account's password.
        var kept = await methods.GetAsync("contoso");
        Assert.Equal((both, "directory_service"), (kept.ActiveDirectory, kept.Secret));
        Assert.True(kept.ActiveDirectory!.TakesPassword && kept.ActiveDirectory.TakesWindowsSignIn);
        Assert.Empty((await methods.PlanChangeAsync(kept)).Commands);

        // The Windows sign-in alone, and then what is typed alone, which forgets the account and the secret.
        await methods.ChangeAsync(kept with { ActiveDirectory = both with { TakesPassword = false } });
        var only = await methods.GetAsync("contoso");
        Assert.Equal((false, true, "directory_service"), (only.ActiveDirectory!.TakesPassword, only.ActiveDirectory.TakesWindowsSignIn, only.Secret));
        await methods.ChangeAsync(only with { ActiveDirectory = new ActiveDirectorySettings { Server = "dc1.contoso.local" } });
        var typed = await methods.GetAsync("contoso");
        Assert.Equal((true, null, null), (typed.ActiveDirectory!.TakesPassword, typed.ActiveDirectory.ServiceAccount, typed.Secret));

        // Neither way, and an account with no secret, are refused, and nothing changes.
        await Assert.ThrowsAsync<ArgumentException>(
            () => methods.ChangeAsync(typed with { ActiveDirectory = typed.ActiveDirectory with { TakesPassword = false } }));
        await Assert.ThrowsAsync<ArgumentException>(
            () => methods.ChangeAsync(typed with { ActiveDirectory = typed.ActiveDirectory with { ServiceAccount = "svc-abcdw" } }));
        Assert.Equal(typed, await methods.GetAsync("contoso"));
    });

    [Fact]
    public Task AMethodForADirectoryIsKeptWithWhereItsDirectoryIsAndWhatVouchesForIt() => WithDatabaseAsync(async database =>
    {
        var methods = new SignInMethodController(database);
        using var key = System.Security.Cryptography.RSA.Create(2048);
        using var made = new System.Security.Cryptography.X509Certificates.CertificateRequest(
                "CN=Contoso Root Authority", key, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        var certificate = made.ExportCertificatePem();

        await methods.AddAsync(
            new SignInMethod
            {
                Id = "contoso",
                Name = "Contoso",
                Kind = SignInMethodKind.ActiveDirectory,
                Secret = "a_secret_it_has_no_use_for",
                ActiveDirectory = new ActiveDirectorySettings { Server = " dc1.contoso.local ", Port = 636, TrustedCertificates = $"\n{certificate}\n" },
                WhoGetsIn = WhoGetsIn.ThoseWithARole,
                GroupRoles = [new("AbcDw Engineers", UserRole.Engineer)],
                SessionHours = 9,
            },
            Ada);

        // Kept with where its directory is and what vouches for it, and with no secret: a directory is asked with what someone types.
        var kept = await methods.GetAsync("contoso");
        Assert.Equal((SignInMethodKind.ActiveDirectory, null, null), (kept.Kind, kept.Secret, kept.OpenIdConnect));
        Assert.Equal(new ActiveDirectorySettings { Server = "dc1.contoso.local", TrustedCertificates = certificate }, kept.ActiveDirectory);
        Assert.Equal(636, kept.ActiveDirectory!.PortToUse);
        Assert.Equal((WhoGetsIn.ThoseWithARole, 9), (kept.WhoGetsIn, kept.SessionHours));
        Assert.Equal([new GroupRole("AbcDw Engineers", UserRole.Engineer)], kept.GroupRoles);
        Assert.Equal(kept, Assert.Single(await methods.ListOfferedAsync()));

        // Where it is, and how it is asked, change. What it is already is no change.
        var elsewhere = new ActiveDirectorySettings { Server = "contoso.local", Encryption = DirectoryEncryption.StartTls, Port = 3268 };
        await methods.ChangeAsync(kept with { ActiveDirectory = elsewhere });
        var changed = await methods.GetAsync("contoso");
        Assert.Equal(elsewhere, changed.ActiveDirectory);
        Assert.Empty((await methods.PlanChangeAsync(changed)).Commands);
        await Assert.ThrowsAsync<ArgumentException>(() => methods.ChangeAsync(changed with { ActiveDirectory = null }));

        // Its kind stays, and a method of each kind is kept beside the other.
        var another = await Assert.ThrowsAsync<InvalidOperationException>(() => methods.ChangeAsync(Method("contoso")));
        Assert.Contains("is of the kind ActiveDirectory, which it keeps", another.Message);
        await methods.AddAsync(Method("fabrikam"));
        Assert.Equal(
            [SignInMethodKind.ActiveDirectory, SignInMethodKind.OpenIdConnect], (await methods.ListAsync()).Select(method => method.Kind));
    });

    // Who a user is to a provider

    [Fact]
    public Task AUserIsToldByTheirNameAtTheProviderTheFirstTimeAndByTheProvidersIdFromThenOn() =>
        WithDatabaseAsync(async database =>
        {
            var users = new UserController(database);
            var methods = new SignInMethodController(database);
            var provider = new ProviderSignIn(database);
            await users.AddAsync("ana", UserRole.Administrator);
            await users.AddAsync("ben", UserRole.Engineer);
            await methods.AddAsync(Method("contoso"));
            await methods.AddAsync(Method("fabrikam"));
            var contoso = await methods.GetAsync("contoso");
            var fabrikam = await methods.GetAsync("fabrikam");
            var before = DateTimeOffset.UtcNow.AddSeconds(-5);

            // An administrator says that ben signs in with Contoso, and what Contoso calls him.
            await provider.ExpectAsync("ben", "contoso", "  Ben.Silva@Contoso.com ", Ada);
            var expected = await provider.FindAsync("ben");
            Assert.Equal(
                new UserIdentity("ben", "contoso", "ben.silva@contoso.com", null, null, expected!.CreatedAt, "ada"), expected);
            Assert.InRange(expected.CreatedAt, before, DateTimeOffset.UtcNow.AddSeconds(5));
            Assert.Null(await provider.FindAsync("ana"));
            Assert.Null(await provider.FindAsync("nobody"));
            Assert.Equal([expected], await provider.ListAsync());

            // Someone Contoso vouches for whom nobody added is not let in, and neither is ben through another provider.
            var stranger = await provider.CheckAsync(contoso, "sub-of-eve", "eve@contoso.com");
            Assert.Equal((null, ProviderRefusal.NotAdded, "eve@contoso.com"), (stranger.User, stranger.Refusal, stranger.NameAtProvider));
            Assert.Equal(ProviderRefusal.NotAdded, (await provider.CheckAsync(fabrikam, "sub-of-ben", "ben.silva@contoso.com")).Refusal);
            Assert.Null((await provider.FindAsync("ben"))!.Subject);
            Assert.Equal(["ana", "ben"], await NamesAsync(users));

            // The first time he comes he is told by the name, in any capitals, and the provider's ID for him is remembered.
            // What the provider says of his groups is nothing to a method that does not go by them.
            var first = await provider.CheckAsync(contoso, "sub-of-ben", " BEN.SILVA@contoso.com ", ["abcdw-admins"]);
            Assert.Equal(("ben", UserRole.Engineer, null), (first.User!.Name, first.User.Role, first.Refusal));
            var linked = await provider.FindAsync("ben");
            Assert.Equal(("sub-of-ben", "ben.silva@contoso.com"), (linked!.Subject, linked.NameAtProvider));
            Assert.InRange(linked.LinkedAt!.Value, before, DateTimeOffset.UtcNow.AddSeconds(5));

            // Called otherwise at the provider later, he is the user he was, and what he is called now is kept.
            Assert.Equal("ben", (await provider.CheckAsync(contoso, "sub-of-ben", "ben.s@contoso.com")).User!.Name);
            Assert.Equal("ben.s@contoso.com", (await provider.FindAsync("ben"))!.NameAtProvider);

            // Someone else who is given his name at the provider does not become him, and his old name is nobody's.
            Assert.Equal(ProviderRefusal.AnotherPerson, (await provider.CheckAsync(contoso, "sub-of-someone-else", "ben.s@contoso.com")).Refusal);
            Assert.Equal(ProviderRefusal.NotAdded, (await provider.CheckAsync(contoso, "sub-of-someone-else", "ben.silva@contoso.com")).Refusal);
            Assert.Equal("sub-of-ben", (await provider.FindAsync("ben"))!.Subject);

            // What no provider could have said is nobody's.
            Assert.Equal(ProviderRefusal.NotAdded, (await provider.CheckAsync(contoso, "sub", "   ")).Refusal);
            Assert.Equal(ProviderRefusal.NotAdded, (await provider.CheckAsync(contoso, new string('s', 256), "ben.s@contoso.com")).Refusal);

            // Said again how he signs in, he is told by the name once more: as when the provider was set up again.
            await provider.ExpectAsync("ben", "contoso", "ben.s@contoso.com");
            Assert.Null((await provider.FindAsync("ben"))!.Subject);
            Assert.Equal("ben", (await provider.CheckAsync(contoso, "another-sub-of-ben", "ben.s@contoso.com")).User!.Name);
            Assert.Equal("another-sub-of-ben", (await provider.FindAsync("ben"))!.Subject);
        });

    [Fact]
    public Task AUserSignsInOneWayWithAPasswordOrWithOneMethod() => WithDatabaseAsync(async database =>
    {
        var users = new UserController(database);
        var methods = new SignInMethodController(database);
        var passwords = new PasswordSignIn(database);
        var sessions = new UserSessions(database);
        var provider = new ProviderSignIn(database);
        await users.AddAsync("ana", UserRole.Administrator);
        await users.AddAsync("ben", UserRole.Engineer);
        await methods.AddAsync(Method("contoso"));
        await methods.AddAsync(Method("fabrikam"));
        var contoso = await methods.GetAsync("contoso");
        var fabrikam = await methods.GetAsync("fabrikam");
        await passwords.SetAsync("ana", new SqlSecret(Password), mustChange: false);
        await passwords.SetAsync("ben", new SqlSecret(Password), mustChange: false);
        var anas = await sessions.StartAsync(await users.GetAsync("ana"));
        var bens = await sessions.StartAsync(await users.GetAsync("ben"));

        // Signing in with a method from now on, his password is gone and his sessions are over. Nobody else's are.
        await provider.ExpectAsync("ben", "contoso");
        Assert.Equal("ben", (await provider.FindAsync("ben"))!.NameAtProvider);
        Assert.Null(await passwords.CheckAsync("ben", new SqlSecret(Password)));
        Assert.Equal(["ana"], (await passwords.ListAsync()).Select(state => state.UserName));
        Assert.Null(await sessions.FindAsync(bens));
        Assert.NotNull(await sessions.FindAsync(anas));
        Assert.NotNull(await passwords.CheckAsync("ana", new SqlSecret(Password)));

        // With another method, he signs in with that one alone.
        await provider.ExpectAsync("ben", "fabrikam", "ben@fabrikam.com");
        Assert.Equal(("fabrikam", "ben@fabrikam.com"), ((await provider.FindAsync("ben"))!.MethodId, (await provider.FindAsync("ben"))!.NameAtProvider));
        Assert.Single(await provider.ListAsync());
        Assert.Equal(ProviderRefusal.NotAdded, (await provider.CheckAsync(contoso, "sub-of-ben", "ben")).Refusal);

        // Given a password again, he signs in with no method. One who signs in with none has nothing to forget.
        bens = await sessions.StartAsync(await users.GetAsync("ben"));
        await database.ExecuteAsync(new BatchCommand(
        [
            .. (await provider.PlanForgetAsync("ben")).Commands,
            .. passwords.PlanSet("ben", new SqlSecret(Password), mustChange: true).Commands,
        ]));
        Assert.Null(await provider.FindAsync("ben"));
        Assert.Empty(await provider.ListAsync());
        Assert.Null(await sessions.FindAsync(bens));
        Assert.True((await passwords.CheckAsync("ben", new SqlSecret(Password)))!.MustChange);
        Assert.Equal(ProviderRefusal.NotAdded, (await provider.CheckAsync(fabrikam, "sub-of-ben", "ben@fabrikam.com")).Refusal);
        Assert.Empty((await provider.PlanForgetAsync("ana")).Commands);
    });

    [Fact]
    public Task WhatAProviderCallsSomeoneIsOneUsersAndTheUserAndTheMethodAreThere() => WithDatabaseAsync(async database =>
    {
        var users = new UserController(database);
        var provider = new ProviderSignIn(database);
        await users.AddAsync("ben", UserRole.Engineer);
        await users.AddAsync("cy", UserRole.Consumer);
        await new SignInMethodController(database).AddAsync(Method("contoso"));
        await new SignInMethodController(database).AddAsync(Method("fabrikam"));
        await provider.ExpectAsync("ben", "contoso", "someone@contoso.com");

        var taken = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.ExpectAsync("cy", "contoso", "Someone@Contoso.com"));
        Assert.Equal(
            "User 'ben' signs in with 'contoso' as 'someone@contoso.com' already. What a provider calls someone is one user's.",
            taken.Message);
        Assert.Null(await provider.FindAsync("cy"));

        // At another provider the same name is someone else, and saying again what was said of a user is fine.
        await provider.ExpectAsync("cy", "fabrikam", "someone@contoso.com");
        await provider.ExpectAsync("ben", "contoso", "someone@contoso.com");
        Assert.Equal(["ben", "cy"], (await provider.ListAsync()).Select(identity => identity.UserName));

        Assert.Equal(
            "There is no user named 'nobody'.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => provider.ExpectAsync("nobody", "contoso"))).Message);
        Assert.Equal(
            "There is no sign-in method 'nowhere'.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => provider.ExpectAsync("ben", "nowhere"))).Message);
        await Assert.ThrowsAsync<ArgumentException>(() => provider.ExpectAsync("ben", "contoso", new string('n', 321)));
        Assert.Equal("someone@contoso.com", (await provider.FindAsync("ben"))!.NameAtProvider);
    });

    [Fact]
    public Task AUserWhoMayNotSignInIsNotLetInThroughAProviderEither() => WithDatabaseAsync(async database =>
    {
        var users = new UserController(database);
        var methods = new SignInMethodController(database);
        var provider = new ProviderSignIn(database);
        await users.AddAsync("ana", UserRole.Administrator);
        await users.AddAsync("ben", UserRole.Engineer);
        await users.AddAsync("cy", UserRole.Consumer);
        await methods.AddAsync(Method("contoso"));
        var contoso = await methods.GetAsync("contoso");
        await provider.ExpectAsync("ben", "contoso");
        await provider.ExpectAsync("cy", "contoso");

        // Kept out before he ever came: he is not let in, and the provider's ID for him is not taken down.
        await users.ChangeAsync("ben", UserRole.Engineer, isEnabled: false);
        var refused = await provider.CheckAsync(contoso, "sub-of-ben", "ben");
        Assert.Equal((null, ProviderRefusal.MayNotSignIn), (refused.User, refused.Refusal));
        Assert.Null((await provider.FindAsync("ben"))!.Subject);

        // Kept out after she had come.
        Assert.NotNull((await provider.CheckAsync(contoso, "sub-of-cy", "cy")).User);
        await users.ChangeAsync("cy", UserRole.Consumer, isEnabled: false);
        Assert.Equal(ProviderRefusal.MayNotSignIn, (await provider.CheckAsync(contoso, "sub-of-cy", "cy")).Refusal);

        // Let in again, each is who they were.
        await users.ChangeAsync("ben", UserRole.Engineer, isEnabled: true);
        await users.ChangeAsync("cy", UserRole.Consumer, isEnabled: true);
        Assert.Equal("ben", (await provider.CheckAsync(contoso, "sub-of-ben", "ben")).User!.Name);
        Assert.Equal("cy", (await provider.CheckAsync(contoso, "sub-of-cy", "cy")).User!.Name);
    });

    // Who a method lets in

    [Fact]
    public Task ThroughAMethodThatLetsInEveryoneSomeoneIsMadeAUserAsAConsumerTheFirstTimeTheyCome() =>
        WithDatabaseAsync(async database =>
        {
            var users = new UserController(database);
            var methods = new SignInMethodController(database);
            var passwords = new PasswordSignIn(database);
            var provider = new ProviderSignIn(database);
            await users.AddAsync("ana", UserRole.Administrator);
            await passwords.SetAsync("ana", new SqlSecret(Password), mustChange: false);
            await methods.AddAsync(Method("contoso") with { WhoGetsIn = WhoGetsIn.Everyone });
            var contoso = await methods.GetAsync("contoso");
            var before = DateTimeOffset.UtcNow.AddSeconds(-5);

            // Nobody added Dee. She is made a user under what the provider calls her, as a consumer, and the method is who made her one.
            var first = await provider.CheckAsync(contoso, "sub-of-dee", " Dee@Contoso.com ");
            Assert.Null(first.Refusal);
            Assert.Equal(
                ("dee@contoso.com", UserRole.Consumer, true, "sign-in method contoso"),
                (first.User!.Name, first.User.Role, first.User.IsEnabled, first.User.CreatedBy));
            var identity = await provider.FindAsync("dee@contoso.com");
            Assert.Equal(
                ("contoso", "dee@contoso.com", "sub-of-dee", "sign-in method contoso"),
                (identity!.MethodId, identity.NameAtProvider, identity.Subject, identity.CreatedBy));
            Assert.InRange(identity.LinkedAt!.Value, before, DateTimeOffset.UtcNow.AddSeconds(5));
            Assert.Equal(["ana"], (await passwords.ListAsync()).Select(state => state.UserName));

            // She is the same user when she comes again, with the role an administrator has given her since,
            // whatever the provider says of her groups.
            await users.ChangeAsync("dee@contoso.com", UserRole.Engineer, isEnabled: true, Ada);
            var again = await provider.CheckAsync(contoso, "sub-of-dee", "dee@contoso.com", ["abcdw-admins"]);
            Assert.Equal(("dee@contoso.com", UserRole.Engineer), (again.User!.Name, again.User.Role));
            Assert.Equal(["ana", "dee@contoso.com"], await NamesAsync(users));

            // A provider takes over nobody who is a user already: someone it calls ana is not let in, and ana is as she was.
            var taken = await provider.CheckAsync(contoso, "sub-of-another-ana", "Ana");
            Assert.Equal((null, ProviderRefusal.NameTaken, "ana"), (taken.User, taken.Refusal, taken.NameAtProvider));
            Assert.Null(await provider.FindAsync("ana"));
            Assert.NotNull(await passwords.CheckAsync("ana", new SqlSecret(Password)));

            // What a provider calls someone has to be a name a user can have. An administrator can add them under another.
            var unusable = await provider.CheckAsync(contoso, "sub-of-eve", "Eve Adams");
            Assert.Equal((null, ProviderRefusal.NameUnusable), (unusable.User, unusable.Refusal));
            Assert.Equal(["ana", "dee@contoso.com"], await NamesAsync(users));
            await users.AddAsync("eve", UserRole.Engineer);
            await provider.ExpectAsync("eve", "contoso", "Eve Adams");
            var eve = await provider.CheckAsync(contoso, "sub-of-eve", "eve adams");
            Assert.Equal(("eve", UserRole.Engineer), (eve.User!.Name, eve.User.Role));

            // Kept from signing in by an administrator, she is not let in, and is not made a user anew.
            await users.ChangeAsync("dee@contoso.com", UserRole.Engineer, isEnabled: false);
            Assert.Equal(ProviderRefusal.MayNotSignIn, (await provider.CheckAsync(contoso, "sub-of-dee", "dee@contoso.com")).Refusal);
            Assert.Equal(3L, await CountAsync(database, new SqlObjectName("access_registry", "user_account")));

            // Taken away, she is a new user when she comes back, and a consumer once more.
            await users.RemoveAsync("dee@contoso.com");
            var back = await provider.CheckAsync(contoso, "sub-of-dee", "dee@contoso.com");
            Assert.Equal(("dee@contoso.com", UserRole.Consumer), (back.User!.Name, back.User.Role));
        });

    [Fact]
    public Task ThroughAMethodThatGoesByRolesTheProvidersGroupsSayWhoMayDoWhat() => WithDatabaseAsync(async database =>
    {
        var users = new UserController(database);
        var methods = new SignInMethodController(database);
        var sessions = new UserSessions(database);
        var provider = new ProviderSignIn(database);
        await users.AddAsync("ana", UserRole.Administrator);
        await methods.AddAsync(ByRole("contoso"));
        var contoso = await methods.GetAsync("contoso");

        // In none of the groups the method gives a role for, or with nothing said of groups: not let in, and no user is made.
        Assert.Equal(ProviderRefusal.NoRole, (await provider.CheckAsync(contoso, "sub-of-ben", "ben", ["everyone"])).Refusal);
        Assert.Equal(ProviderRefusal.NoRole, (await provider.CheckAsync(contoso, "sub-of-ben", "ben", [])).Refusal);
        Assert.Equal(ProviderRefusal.NoRole, (await provider.CheckAsync(contoso, "sub-of-ben", "ben")).Refusal);
        Assert.Equal(["ana"], await NamesAsync(users));
        Assert.Empty(await provider.ListAsync());

        // In one that does, in any capitals: made a user with its role the first time he comes, by the method.
        var first = await provider.CheckAsync(contoso, "sub-of-ben", "Ben", ["everyone", "ABCDW-Engineers"]);
        Assert.Equal(("ben", UserRole.Engineer, "sign-in method contoso"), (first.User!.Name, first.User.Role, first.User.CreatedBy));
        Assert.Equal("sub-of-ben", (await provider.FindAsync("ben"))!.Subject);

        // Each time he comes he has the role his groups give then, the highest of them. The same role changes nothing.
        var bens = await sessions.StartAsync(first.User);
        var same = await provider.CheckAsync(contoso, "sub-of-ben", "ben", ["abcdw-engineers"]);
        Assert.Equal((UserRole.Engineer, first.User.ChangedAt), (same.User!.Role, same.User.ChangedAt));
        Assert.NotNull(await sessions.FindAsync(bens));

        // Another role is his from then on, with the method as who gave it, and ends the sessions he had.
        var raised = await provider.CheckAsync(contoso, "sub-of-ben", "ben", ["abcdw-readers", "abcdw-admins"]);
        Assert.Equal((UserRole.Administrator, "sign-in method contoso"), (raised.User!.Role, raised.User.ChangedBy));
        Assert.Equal(UserRole.Administrator, (await users.GetAsync("ben")).Role);
        Assert.Null(await sessions.FindAsync(bens));
        var lowered = await provider.CheckAsync(contoso, "sub-of-ben", "ben", ["abcdw-readers"]);
        Assert.Equal(UserRole.Consumer, lowered.User!.Role);
        Assert.Equal(UserRole.Consumer, (await users.GetAsync("ben")).Role);

        // An administrator who keeps him from signing in is not overruled by the provider, and he stays the user he is.
        await users.ChangeAsync("ben", UserRole.Consumer, isEnabled: false);
        Assert.Equal(ProviderRefusal.MayNotSignIn, (await provider.CheckAsync(contoso, "sub-of-ben", "ben", ["abcdw-admins"])).Refusal);
        Assert.Equal(ProviderRefusal.MayNotSignIn, (await provider.CheckAsync(contoso, "sub-of-ben", "ben", [])).Refusal);
        var kept = await users.GetAsync("ben");
        Assert.Equal((UserRole.Consumer, false), (kept.Role, kept.IsEnabled));
        await users.ChangeAsync("ben", UserRole.Consumer, isEnabled: true);

        // In none of the groups any more, or with nothing said of his groups, he is not let in and is signed
        // out. He stays the user he was: a group that is named otherwise in the method looks the same.
        bens = await sessions.StartAsync(await users.GetAsync("ben"));
        var refused = await provider.CheckAsync(contoso, "sub-of-ben", "ben", ["everyone"]);
        Assert.Equal((null, ProviderRefusal.NoRole), (refused.User, refused.Refusal));
        Assert.Null(await sessions.FindAsync(bens));
        Assert.Equal(ProviderRefusal.NoRole, (await provider.CheckAsync(contoso, "sub-of-ben", "ben")).Refusal);
        var still = await users.GetAsync("ben");
        Assert.Equal((UserRole.Consumer, true), (still.Role, still.IsEnabled));
        Assert.Equal("sub-of-ben", (await provider.FindAsync("ben"))!.Subject);

        // In a group again, he has its role again.
        Assert.Equal(UserRole.Engineer, (await provider.CheckAsync(contoso, "sub-of-ben", "ben", ["abcdw-engineers"])).User!.Role);

        // Someone an administrator added has the role their groups give too, from the first time they come.
        await users.AddAsync("cy", UserRole.Administrator);
        await provider.ExpectAsync("cy", "contoso", "cy@contoso.com");
        var cy = await provider.CheckAsync(contoso, "sub-of-cy", "cy@contoso.com", ["abcdw-readers"]);
        Assert.Equal(("cy", UserRole.Consumer), (cy.User!.Name, cy.User.Role));
        Assert.Equal(["ana", "ben", "cy"], await NamesAsync(users));
    });

    [Fact]
    public Task TheOnlyAdministratorWhoMaySignInStaysOneWhateverAProviderSays() => WithDatabaseAsync(async database =>
    {
        var users = new UserController(database);
        var methods = new SignInMethodController(database);
        var provider = new ProviderSignIn(database);
        await methods.AddAsync(ByRole("contoso"));
        var contoso = await methods.GetAsync("contoso");

        // The first to come through the method is an administrator, and the only one.
        Assert.Equal(UserRole.Administrator, (await provider.CheckAsync(contoso, "sub-of-ana", "ana", ["abcdw-admins"])).User!.Role);

        // Given a lesser role at the provider, or taken out of every group, she stays an administrator
        // and is let in: nobody else could change the deployment.
        Assert.Equal(UserRole.Administrator, (await provider.CheckAsync(contoso, "sub-of-ana", "ana", ["abcdw-readers"])).User!.Role);
        var let = await provider.CheckAsync(contoso, "sub-of-ana", "ana", []);
        Assert.Equal(("ana", UserRole.Administrator, null), (let.User!.Name, let.User.Role, let.Refusal));
        Assert.Equal(UserRole.Administrator, (await users.GetAsync("ana")).Role);
        Assert.True(await users.HasAdministratorAsync());

        // Once there is another administrator who may sign in, what the provider says holds for her as for anyone.
        Assert.Equal(UserRole.Administrator, (await provider.CheckAsync(contoso, "sub-of-ben", "ben", ["abcdw-admins"])).User!.Role);
        Assert.Equal(UserRole.Consumer, (await provider.CheckAsync(contoso, "sub-of-ana", "ana", ["abcdw-readers"])).User!.Role);
        Assert.Equal(ProviderRefusal.NoRole, (await provider.CheckAsync(contoso, "sub-of-ana", "ana", [])).Refusal);
        Assert.Equal(["ana", "ben"], await NamesAsync(users));

        // An administrator who may not sign in is none to count on: ben is the only one, and stays one.
        await users.AddAsync("root", UserRole.Administrator);
        await users.ChangeAsync("root", UserRole.Administrator, isEnabled: false);
        Assert.Equal(UserRole.Administrator, (await provider.CheckAsync(contoso, "sub-of-ben", "ben", [])).User!.Role);
        Assert.Equal(["ana", "ben", "root"], await NamesAsync(users));
    });

    [Fact]
    public Task AMethodThatUsersSignInWithStaysAndOneThatStopsBeingOfferedSignsThemOut() => WithDatabaseAsync(async database =>
    {
        var users = new UserController(database);
        var methods = new SignInMethodController(database);
        var sessions = new UserSessions(database);
        var provider = new ProviderSignIn(database);
        await users.AddAsync("ana", UserRole.Administrator);
        await users.AddAsync("ben", UserRole.Engineer);
        await users.AddAsync("cy", UserRole.Consumer);
        await methods.AddAsync(Method("contoso"));
        await provider.ExpectAsync("ben", "contoso");

        // Not taken away while someone would be left with no way in.
        var one = await Assert.ThrowsAsync<InvalidOperationException>(() => methods.RemoveAsync("contoso"));
        Assert.Contains("User 'ben' signs in with sign-in method 'contoso', and would be left with no way in.", one.Message);
        await provider.ExpectAsync("cy", "contoso");
        var two = await Assert.ThrowsAsync<InvalidOperationException>(() => methods.RemoveAsync("contoso"));
        Assert.Contains("2 users sign in with sign-in method 'contoso'", two.Message);

        // No longer offered, it signs out those who came in through it, and nobody else.
        var anas = await sessions.StartAsync(await users.GetAsync("ana"));
        var bens = await sessions.StartAsync(await users.GetAsync("ben"));
        await methods.ChangeAsync(await methods.GetAsync("contoso") with { Name = "Contoso Ltd" });
        Assert.NotNull(await sessions.FindAsync(bens));
        await methods.ChangeAsync(await methods.GetAsync("contoso") with { IsEnabled = false });
        Assert.Null(await sessions.FindAsync(bens));
        Assert.NotNull(await sessions.FindAsync(anas));

        // A user who is taken away takes who they were to the provider along, and then the method can go.
        await users.RemoveAsync("ben");
        Assert.Equal(["cy"], (await provider.ListAsync()).Select(identity => identity.UserName));
        await users.RemoveAsync("cy");
        Assert.Equal(0L, await CountAsync(database, Identities));
        await methods.RemoveAsync("contoso");
        Assert.Empty(await methods.ListAsync());
    });

    [Fact]
    public Task AMethodThatLetsInOthersThanBeforeHasItsUsersComeAgainButForWhoeverSaysSo() => WithDatabaseAsync(async database =>
    {
        var users = new UserController(database);
        var methods = new SignInMethodController(database);
        var sessions = new UserSessions(database);
        var provider = new ProviderSignIn(database);
        var ana = new SqlContext { User = "ana" };
        var root = new SqlContext { User = "root" };
        await users.AddAsync("root", UserRole.Administrator);
        await users.AddAsync("ana", UserRole.Administrator);
        await users.AddAsync("ben", UserRole.Engineer);
        await methods.AddAsync(Method("contoso"));
        await provider.ExpectAsync("ana", "contoso");
        await provider.ExpectAsync("ben", "contoso");
        var roots = await sessions.StartAsync(await users.GetAsync("root"));
        var anas = await sessions.StartAsync(await users.GetAsync("ana"));
        var bens = await sessions.StartAsync(await users.GetAsync("ben"));

        // What it is called, and for how long someone stays signed in, signs nobody out.
        await methods.ChangeAsync(await methods.GetAsync("contoso") with { Name = "Contoso Ltd", SessionHours = 4 }, ana);
        Assert.NotNull(await sessions.FindAsync(bens));

        // Ana says it lets in everyone from now on. Ben, who came in through it, is signed out. She is not, who
        // would otherwise find out too late what she said, and neither is root, who signs in another way.
        await methods.ChangeAsync(await methods.GetAsync("contoso") with { WhoGetsIn = WhoGetsIn.Everyone }, ana);
        Assert.Null(await sessions.FindAsync(bens));
        Assert.NotNull(await sessions.FindAsync(anas));
        Assert.NotNull(await sessions.FindAsync(roots));

        // Said by root, that it goes by roles signs out both of them.
        bens = await sessions.StartAsync(await users.GetAsync("ben"));
        var byRole = await methods.GetAsync("contoso") with
        {
            WhoGetsIn = WhoGetsIn.ThoseWithARole, GroupRoles = [new("abcdw-admins", UserRole.Administrator)],
        };
        await methods.ChangeAsync(byRole, root);
        Assert.Null(await sessions.FindAsync(bens));
        Assert.Null(await sessions.FindAsync(anas));
        Assert.NotNull(await sessions.FindAsync(roots));

        // So do other roles for its groups, and another place to read the groups from.
        bens = await sessions.StartAsync(await users.GetAsync("ben"));
        await methods.ChangeAsync(
            byRole with { GroupRoles = [new("abcdw-admins", UserRole.Administrator), new("abcdw-engineers", UserRole.Engineer)] }, root);
        Assert.Null(await sessions.FindAsync(bens));
        bens = await sessions.StartAsync(await users.GetAsync("ben"));
        var current = await methods.GetAsync("contoso");
        await methods.ChangeAsync(current with { OpenIdConnect = current.OpenIdConnect! with { GroupClaim = "roles" } }, root);
        Assert.Null(await sessions.FindAsync(bens));

        // Ana does not stop it from being offered herself: she would be signed out with no way back in. Root can.
        anas = await sessions.StartAsync(await users.GetAsync("ana"));
        current = await methods.GetAsync("contoso");
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => methods.ChangeAsync(current with { IsEnabled = false }, ana));
        Assert.Contains("You sign in with sign-in method 'contoso' yourself", refused.Message);
        Assert.True((await methods.GetAsync("contoso")).IsEnabled);
        Assert.NotNull(await sessions.FindAsync(anas));
        await methods.ChangeAsync(current with { IsEnabled = false }, root);
        Assert.Null(await sessions.FindAsync(anas));
        Assert.NotNull(await sessions.FindAsync(roots));
    });

    // For how long someone stays signed in

    [Fact]
    public Task ASessionThatCameThroughAMethodEndsOnceItHasLastedTheHoursTheMethodSays() => WithDatabaseAsync(async database =>
    {
        var clock = new Clock();
        var users = new UserController(database);
        var methods = new SignInMethodController(database);
        var sessions = new UserSessions(database, clock);
        var provider = new ProviderSignIn(database, clock);
        await users.AddAsync("ana", UserRole.Administrator);
        await users.AddAsync("ben", UserRole.Engineer);
        await methods.AddAsync(Method("contoso") with { SessionHours = 2 });
        await provider.ExpectAsync("ben", "contoso");
        var anas = await sessions.StartAsync(await users.GetAsync("ana"));
        var bens = await sessions.StartAsync(await users.GetAsync("ben"));

        // Used all along, both are there until the two hours are up.
        for (var minutes = 10; minutes <= 110; minutes += 10)
        {
            clock.Advance(TimeSpan.FromMinutes(10));
            Assert.NotNull(await sessions.FindAsync(anas));
            Assert.NotNull(await sessions.FindAsync(bens));
        }

        // Then his is over, for good. Hers is not the method's to end: she signs in with a password.
        clock.Advance(TimeSpan.FromMinutes(15));
        Assert.Null(await sessions.FindAsync(bens));
        Assert.NotNull(await sessions.FindAsync(anas));
        Assert.Null(await sessions.FindAsync(bens));
        Assert.Equal(1L, await CountAsync(database, Sessions));

        // A method that says more hours lets a session last that long, from the moment it says so.
        bens = await sessions.StartAsync(await users.GetAsync("ben"));
        clock.Advance(TimeSpan.FromMinutes(100));
        Assert.NotNull(await sessions.FindAsync(bens));
        await methods.ChangeAsync(await methods.GetAsync("contoso") with { SessionHours = 5 });
        clock.Advance(TimeSpan.FromMinutes(100));
        Assert.NotNull(await sessions.FindAsync(bens));
        clock.Advance(TimeSpan.FromMinutes(95));
        Assert.NotNull(await sessions.FindAsync(bens));
        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Null(await sessions.FindAsync(bens));

        // Given a password, he signs in with no method, and a session of his lasts as long as hers.
        await database.ExecuteAsync(new BatchCommand(
        [
            .. (await provider.PlanForgetAsync("ben")).Commands,
            .. new PasswordSignIn(database, clock).PlanSet("ben", new SqlSecret(Password), mustChange: false).Commands,
        ]));
        bens = await sessions.StartAsync(await users.GetAsync("ben"));
        for (var hours = 1; hours <= 12; hours++)
        {
            clock.Advance(TimeSpan.FromHours(1));
            Assert.NotNull(await sessions.FindAsync(bens));
        }
    });

    // Whom a password is taken from

    [Fact]
    public Task PasswordsCanBeKeptForAdministratorsAlone() => WithDatabaseAsync(async database =>
    {
        var users = new UserController(database);
        var passwords = new PasswordSignIn(database);
        var sessions = new UserSessions(database);
        var provider = new ProviderSignIn(database);
        await users.AddAsync("ana", UserRole.Administrator);
        await users.AddAsync("ben", UserRole.Engineer);
        await users.AddAsync("cy", UserRole.Consumer);
        await new SignInMethodController(database).AddAsync(Method("contoso"));
        await passwords.SetAsync("ana", new SqlSecret(Password), mustChange: false);
        await passwords.SetAsync("ben", new SqlSecret(Password), mustChange: false);
        await provider.ExpectAsync("cy", "contoso");
        var anas = await sessions.StartAsync(await users.GetAsync("ana"));
        var bens = await sessions.StartAsync(await users.GetAsync("ben"));
        var cys = await sessions.StartAsync(await users.GetAsync("cy"));

        // Until someone says otherwise, a password is taken from everyone who has one.
        Assert.False(await passwords.AreForAdministratorsOnlyAsync());
        Assert.NotNull(await passwords.CheckAsync("ben", new SqlSecret(Password)));
        Assert.Empty((await passwords.PlanLimitToAdministratorsAsync(false)).Commands);

        // For administrators alone: his is not taken, right as it is, and he is signed out. Hers is, and she
        // stays signed in, as does cy, who signs in with a method.
        await passwords.LimitToAdministratorsAsync(true, Ada);
        Assert.True(await passwords.AreForAdministratorsOnlyAsync());
        Assert.Null(await passwords.CheckAsync("ben", new SqlSecret(Password)));
        Assert.NotNull(await passwords.CheckAsync("ana", new SqlSecret(Password)));
        Assert.Null(await sessions.FindAsync(bens));
        Assert.NotNull(await sessions.FindAsync(anas));
        Assert.NotNull(await sessions.FindAsync(cys));

        // His password is kept, and not counted against him while it is not taken.
        var state = Assert.Single(await passwords.ListAsync(), each => each.UserName == "ben");
        Assert.Null(state.LockedUntil);
        for (var attempt = 0; attempt <= PasswordSignIn.MaxFailedAttempts; attempt++)
        {
            Assert.Null(await passwords.CheckAsync("ben", new SqlSecret("not his password at all")));
        }

        Assert.Null(Assert.Single(await passwords.ListAsync(), each => each.UserName == "ben").LockedUntil);
        Assert.Empty((await passwords.PlanLimitToAdministratorsAsync(true)).Commands);

        // It goes by the role he has when he signs in.
        await users.ChangeAsync("ben", UserRole.Administrator, isEnabled: true);
        Assert.NotNull(await passwords.CheckAsync("ben", new SqlSecret(Password)));
        await users.ChangeAsync("ben", UserRole.Engineer, isEnabled: true);
        Assert.Null(await passwords.CheckAsync("ben", new SqlSecret(Password)));

        // For everyone again, his is taken as it was.
        await passwords.LimitToAdministratorsAsync(false, Ada);
        Assert.False(await passwords.AreForAdministratorsOnlyAsync());
        Assert.NotNull(await passwords.CheckAsync("ben", new SqlSecret(Password)));
        Assert.NotNull(await sessions.FindAsync(anas));
    });

    // A database that was set up before all of this was kept

    [Fact]
    public async Task ADatabaseThatWasSetUpBeforeMethodsWereKeptGoesOnLettingItsUsersInWithTheirPasswords()
    {
        var database = await engine.CreateEmptyDatabaseAsync();
        await using var disposal = database as IAsyncDisposable;
        await new AbcDwDatabase(
            database,
            AbcDwDatabase.OwnSchemas,
            AbcDwDatabase.OwnTables.Where(table => table.Name.Name is not ("sign_in_method" or "user_identity" or "sign_in_rule")).ToArray())
            .SetUpAsync();
        var clock = new Clock();
        var users = new UserController(database);
        var passwords = new PasswordSignIn(database, clock);
        var sessions = new UserSessions(database, clock);
        var methods = new SignInMethodController(database);
        var provider = new ProviderSignIn(database, clock);

        // It offers no method and nobody signs in with one, and its users come, sign in, and go as before.
        Assert.Empty(await methods.ListOfferedAsync());
        Assert.Null(await methods.FindAsync("contoso"));
        Assert.Empty(await provider.ListAsync());
        await users.AddAsync("ana", UserRole.Administrator);
        await users.AddAsync("ben", UserRole.Engineer);
        await passwords.SetAsync("ben", new SqlSecret(Password), mustChange: false);
        Assert.Null(await provider.FindAsync("ben"));
        Assert.Empty((await provider.PlanForgetAsync("ben")).Commands);
        Assert.NotNull(await passwords.CheckAsync("ben", new SqlSecret(Password)));

        // A password is taken from everyone, and a session lasts as long as it did.
        Assert.False(await passwords.AreForAdministratorsOnlyAsync());
        var bens = await sessions.StartAsync(await users.GetAsync("ben"));
        for (var hours = 1; hours <= 12; hours++)
        {
            clock.Advance(TimeSpan.FromHours(1));
            Assert.NotNull(await sessions.FindAsync(bens));
        }

        await users.RemoveAsync("ben");
        Assert.Equal(["ana"], await NamesAsync(users));
        Assert.Equal(0L, await CountAsync(database, Passwords));

        // What needs the tables says that they are missing.
        var missing = await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => methods.ListAsync());
        Assert.Contains("access_registry.sign_in_method", missing.Message);
        await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => methods.AddAsync(Method("contoso")));
        await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => provider.ExpectAsync("ana", "contoso"));
        await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => provider.CheckAsync(Method("contoso"), "sub", "ana"));
        var noRules = await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => passwords.LimitToAdministratorsAsync(true));
        Assert.Contains("access_registry.sign_in_rule", noRules.Message);

        // Set up again, it has the three tables, and what it held is as it was.
        await new AbcDwDatabase(database).SetUpAsync();
        Assert.Empty(await methods.ListAsync());
        await methods.AddAsync(Method("contoso"));
        await provider.ExpectAsync("ana", "contoso");
        Assert.Equal("ana", (await provider.CheckAsync(await methods.GetAsync("contoso"), "sub-of-ana", "ana")).User!.Name);
        await passwords.LimitToAdministratorsAsync(true);
        Assert.True(await passwords.AreForAdministratorsOnlyAsync());
    }
}
