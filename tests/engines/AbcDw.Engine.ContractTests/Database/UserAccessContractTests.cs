using System.Text;
using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Who may sign in to a deployment, as its database keeps it: the users and their roles, the
/// password of a user as its hash, and the sessions of those who are signed in. Each test
/// has a database of its own, since a deployment has one list of users.
/// </summary>
public abstract class UserAccessContractTests(SqlEngineFixture engine)
{
    private const string Password = "S3cret-pässword 市場, long enough";

    private static readonly SqlObjectName Users = new("access_registry", "user_account");
    private static readonly SqlObjectName Passwords = new("access_registry", "user_password");
    private static readonly SqlObjectName Sessions = new("access_registry", "user_session");

    private static readonly SqlContext Ada = new() { User = "ada" };

    /// <summary>Runs a test over a database of its own that has been set up, and disposes it afterwards.</summary>
    private async Task WithDatabaseAsync(Func<ISqlDbController, Task> test)
    {
        var database = await engine.CreateSetUpDatabaseAsync();
        await using var disposal = database as IAsyncDisposable;
        await test(database);
    }

    /// <summary>Everything a table holds, as text, for looking for what must not be in it.</summary>
    private static async Task<string> EverythingInAsync(ISqlDbController database, SqlObjectName table)
    {
        var rows = await database.QueryAsync(new GetRowsQuery(table, 100, 0));
        var text = new StringBuilder();
        foreach (var value in rows.Rows.SelectMany(row => row))
        {
            text.Append(value).Append('\n');
        }

        return text.ToString();
    }

    private static async Task<long> CountAsync(ISqlDbController database, SqlObjectName table) =>
        (await database.QueryAsync(new GetRowsQuery(table, 1, 0))).TotalRowCount;

    /// <summary>A clock that stands still until a test moves it.</summary>
    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    // Users

    [Fact]
    public Task UsersAreAddedListedByNameChangedAndTakenAway() => WithDatabaseAsync(async database =>
    {
        var users = new UserController(database);
        var before = DateTimeOffset.UtcNow.AddSeconds(-5);
        Assert.Empty(await users.ListAsync());
        Assert.False(await users.HasAdministratorAsync());

        await users.AddAsync("grace", UserRole.Engineer, Ada);
        await users.AddAsync("ana@example.com", UserRole.Administrator, Ada);
        await users.AddAsync("ben", UserRole.Consumer);

        var listed = await users.ListAsync();
        Assert.Equal(["ana@example.com", "ben", "grace"], listed.Select(user => user.Name));
        Assert.Equal([UserRole.Administrator, UserRole.Consumer, UserRole.Engineer], listed.Select(user => user.Role));
        Assert.All(listed, user => Assert.True(user.IsEnabled));
        Assert.Equal(["ada", null, "ada"], listed.Select(user => user.CreatedBy));
        Assert.All(listed, user => Assert.InRange(user.CreatedAt, before, DateTimeOffset.UtcNow.AddSeconds(5)));
        Assert.True(await users.HasAdministratorAsync());
        Assert.Equal(listed[2], await users.FindAsync("grace"));
        Assert.Equal(listed[2], await users.GetAsync("grace"));

        // A name is one user's: another of it is refused, in any capitals, which no name has.
        var again = await Assert.ThrowsAsync<InvalidOperationException>(() => users.AddAsync("grace", UserRole.Consumer));
        Assert.Equal("There is a user named 'grace' already.", again.Message);
        await Assert.ThrowsAsync<ArgumentException>(() => users.AddAsync("Grace", UserRole.Consumer));
        await Assert.ThrowsAsync<ArgumentException>(() => users.AddAsync("hal", (UserRole)7));
        Assert.Null(await users.FindAsync("Grace"));
        Assert.Null(await users.FindAsync("nobody"));
        Assert.Equal(
            "There is no user named 'nobody'.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => users.GetAsync("nobody"))).Message);

        // Another role, and not to sign in, each with who said so.
        await users.ChangeAsync("grace", UserRole.Administrator, isEnabled: false, new SqlContext { User = "ana@example.com" });
        var changed = await users.GetAsync("grace");
        Assert.Equal(
            (UserRole.Administrator, false, "ada", "ana@example.com"),
            (changed.Role, changed.IsEnabled, changed.CreatedBy, changed.ChangedBy));
        Assert.True(changed.ChangedAt >= changed.CreatedAt);

        // What they are already is no change.
        Assert.Empty((await users.PlanChangeAsync("grace", UserRole.Administrator, isEnabled: false, Ada)).Commands);
        await users.ChangeAsync("grace", UserRole.Administrator, isEnabled: false, Ada);
        Assert.Equal(changed, await users.GetAsync("grace"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => users.ChangeAsync("nobody", UserRole.Consumer, true));

        // Taken away, with what they signed in with.
        await new PasswordSignIn(database).SetAsync("ben", new SqlSecret(Password), mustChange: false);
        await users.RemoveAsync("ben", Ada);
        Assert.Equal(["ana@example.com", "grace"], (await users.ListAsync()).Select(user => user.Name));
        Assert.Equal(0L, await CountAsync(database, Passwords));
        await Assert.ThrowsAsync<InvalidOperationException>(() => users.RemoveAsync("ben"));
    });

    [Fact]
    public Task TheOnlyAdministratorWhoMaySignInKeepsTheRoleStaysEnabledAndIsNotTakenAway() =>
        WithDatabaseAsync(async database =>
        {
            var users = new UserController(database);
            await users.AddAsync("ana", UserRole.Administrator);
            await users.AddAsync("ben", UserRole.Engineer);
            await users.AddAsync("old.admin", UserRole.Administrator);
            await users.ChangeAsync("old.admin", UserRole.Administrator, isEnabled: false);

            // An administrator who may not sign in is none to count on.
            foreach (var refused in new Func<Task>[]
            {
                () => users.ChangeAsync("ana", UserRole.Engineer, isEnabled: true),
                () => users.ChangeAsync("ana", UserRole.Administrator, isEnabled: false),
                () => users.RemoveAsync("ana"),
            })
            {
                var refusal = await Assert.ThrowsAsync<InvalidOperationException>(refused);
                Assert.Contains("the only administrator who may sign in", refusal.Message);
            }

            Assert.Equal((UserRole.Administrator, true), ((await users.GetAsync("ana")).Role, (await users.GetAsync("ana")).IsEnabled));
            Assert.True(await users.HasAdministratorAsync());

            // Once there is another, the first can go.
            await users.ChangeAsync("ben", UserRole.Administrator, isEnabled: true);
            await users.ChangeAsync("ana", UserRole.Consumer, isEnabled: true);
            await users.RemoveAsync("ana");
            await Assert.ThrowsAsync<InvalidOperationException>(() => users.RemoveAsync("ben"));
            await users.RemoveAsync("old.admin");
            Assert.Equal(["ben"], (await users.ListAsync()).Select(user => user.Name));
        });

    // Passwords

    [Fact]
    public Task APasswordIsKeptAsItsHashAndTakenFromItsUserAlone() => WithDatabaseAsync(async database =>
    {
        var users = new UserController(database);
        var passwords = new PasswordSignIn(database);
        await users.AddAsync("ana", UserRole.Administrator);
        await users.AddAsync("ben", UserRole.Consumer);
        await passwords.SetAsync("ana", new SqlSecret(Password), mustChange: false);
        await passwords.SetAsync("ben", new SqlSecret("what an administrator chose"), mustChange: true);

        var ana = await passwords.CheckAsync("ana", new SqlSecret(Password));
        Assert.Equal(("ana", UserRole.Administrator, false), (ana!.User.Name, ana.User.Role, ana.MustChange));
        Assert.Equal("ana", (await passwords.CheckAsync("  ANA ", new SqlSecret(Password)))!.User.Name);
        Assert.True((await passwords.CheckAsync("ben", new SqlSecret("what an administrator chose")))!.MustChange);

        // Not the password, not the user's, nobody's, or nothing that could be either.
        Assert.Null(await passwords.CheckAsync("ana", new SqlSecret(Password + " ")));
        Assert.Null(await passwords.CheckAsync("ana", new SqlSecret("what an administrator chose")));
        Assert.Null(await passwords.CheckAsync("nobody", new SqlSecret(Password)));
        Assert.Null(await passwords.CheckAsync("", new SqlSecret(Password)));
        Assert.Null(await passwords.CheckAsync(null, new SqlSecret("")));
        Assert.Null(await passwords.CheckAsync("ana", new SqlSecret(new string('x', 100_000))));

        // A user who has none, and one who may not sign in.
        await users.AddAsync("cy", UserRole.Engineer);
        Assert.Null(await passwords.CheckAsync("cy", new SqlSecret(Password)));
        await users.ChangeAsync("ben", UserRole.Consumer, isEnabled: false);
        Assert.Null(await passwords.CheckAsync("ben", new SqlSecret("what an administrator chose")));

        // What is known of each is listed, and what the database holds is no password.
        var listed = await passwords.ListAsync();
        Assert.Equal(["ana", "ben"], listed.Select(state => state.UserName));
        Assert.Equal([false, true], listed.Select(state => state.MustChange));
        Assert.All(listed, state => Assert.Null(state.LockedUntil));
        var kept = await EverythingInAsync(database, Passwords);
        Assert.DoesNotContain(Password, kept);
        Assert.DoesNotContain("S3cret", kept);
        Assert.DoesNotContain("what an administrator chose", kept);
        Assert.Contains("pbkdf2-sha256$600000$", kept);

        // A password is held to the rules, and is the password of a user there is.
        await Assert.ThrowsAsync<ArgumentException>(() => passwords.SetAsync("ana", new SqlSecret("short"), false));
        await Assert.ThrowsAsync<ArgumentException>(() => passwords.SetAsync("ana@example.com", new SqlSecret("ana@example.com"), false));
        await Assert.ThrowsAnyAsync<Exception>(() => passwords.SetAsync("nobody", new SqlSecret(Password), false));
        Assert.Equal(2L, await CountAsync(database, Passwords));
    });

    [Fact]
    public Task FiveWrongPasswordsInARowHoldAUserBackUntilTimeOrANewPasswordLetsThemGo() =>
        WithDatabaseAsync(async database =>
        {
            var clock = new Clock();
            var passwords = new PasswordSignIn(database, clock);
            await new UserController(database).AddAsync("ana", UserRole.Administrator);
            await passwords.SetAsync("ana", new SqlSecret(Password), mustChange: false);
            var right = new SqlSecret(Password);
            var wrong = new SqlSecret("a guess that is not right");
            Assert.Equal((5, TimeSpan.FromMinutes(15)), (PasswordSignIn.MaxFailedAttempts, PasswordSignIn.LockDuration));

            // Four wrong ones, then the right one, which starts the count over.
            for (var attempt = 0; attempt < 4; attempt++)
            {
                Assert.Null(await passwords.CheckAsync("ana", wrong));
            }

            Assert.NotNull(await passwords.CheckAsync("ana", right));
            for (var attempt = 0; attempt < 4; attempt++)
            {
                Assert.Null(await passwords.CheckAsync("ana", wrong));
            }

            Assert.NotNull(await passwords.CheckAsync("ana", right));

            // The fifth in a row holds her back: the right one is not taken either, and trying does not make it longer.
            for (var attempt = 0; attempt < 5; attempt++)
            {
                Assert.Null(await passwords.CheckAsync("ana", wrong));
            }

            Assert.Null(await passwords.CheckAsync("ana", right));
            Assert.Equal(clock.GetUtcNow() + TimeSpan.FromMinutes(15), Assert.Single(await passwords.ListAsync()).LockedUntil);
            clock.Advance(TimeSpan.FromMinutes(14));
            Assert.Null(await passwords.CheckAsync("ana", wrong));
            Assert.Null(await passwords.CheckAsync("ana", right));
            clock.Advance(TimeSpan.FromMinutes(1));

            // The quarter of an hour is over: wrong ones are counted from none again, and the right one is taken.
            Assert.Null(Assert.Single(await passwords.ListAsync()).LockedUntil);
            for (var attempt = 0; attempt < 4; attempt++)
            {
                Assert.Null(await passwords.CheckAsync("ana", wrong));
            }

            Assert.NotNull(await passwords.CheckAsync("ana", right));

            // Held back again, and let go by being given another password.
            for (var attempt = 0; attempt < 5; attempt++)
            {
                Assert.Null(await passwords.CheckAsync("ana", wrong));
            }

            Assert.NotNull(Assert.Single(await passwords.ListAsync()).LockedUntil);
            await passwords.SetAsync("ana", new SqlSecret("another one, chosen for her"), mustChange: true);
            Assert.Null(Assert.Single(await passwords.ListAsync()).LockedUntil);
            Assert.Null(await passwords.CheckAsync("ana", right));
            Assert.True((await passwords.CheckAsync("ana", new SqlSecret("another one, chosen for her")))!.MustChange);
        });

    // Sessions

    [Fact]
    public Task ASessionIsFoundByItsTokenWhichTheDatabaseDoesNotKeep() => WithDatabaseAsync(async database =>
    {
        var users = new UserController(database);
        var sessions = new UserSessions(database);
        await users.AddAsync("ana", UserRole.Engineer);
        var before = DateTimeOffset.UtcNow.AddSeconds(-5);

        var token = await sessions.StartAsync(await users.GetAsync("ana"));
        var other = await sessions.StartAsync(await users.GetAsync("ana"), mustChangePassword: true);

        Assert.Equal(43, token.Length);
        Assert.NotEqual(token, other);
        var found = await sessions.FindAsync(token);
        Assert.Equal(("ana", UserRole.Engineer, false), (found!.UserName, found.Role, found.MustChangePassword));
        Assert.InRange(found.CreatedAt, before, DateTimeOffset.UtcNow.AddSeconds(5));
        Assert.True((await sessions.FindAsync(other))!.MustChangePassword);

        // What is kept of a token is its hash, so reading the table gives nobody a session.
        var kept = await EverythingInAsync(database, Sessions);
        Assert.DoesNotContain(token, kept);
        Assert.DoesNotContain(other, kept);
        Assert.Equal(2L, await CountAsync(database, Sessions));

        // What is no token of a session finds none.
        foreach (var none in new[] { null, "", token[..^1], token + "x", token.ToUpperInvariant(), new string('x', 5000) })
        {
            Assert.Null(await sessions.FindAsync(none));
        }

        // Ended, it is gone for good, and the other goes on. Ending what has ended does nothing.
        await sessions.EndAsync(token);
        await sessions.EndAsync(token);
        await sessions.EndAsync(null);
        Assert.Null(await sessions.FindAsync(token));
        Assert.NotNull(await sessions.FindAsync(other));
    });

    [Fact]
    public Task AChangeToWhatAUserMayDoOrSignsInWithEndsTheirSessionsAndNobodyElses() => WithDatabaseAsync(async database =>
    {
        var users = new UserController(database);
        var sessions = new UserSessions(database);
        await users.AddAsync("ana", UserRole.Administrator);
        await users.AddAsync("ben", UserRole.Engineer);
        var ana = await sessions.StartAsync(await users.GetAsync("ana"));
        async Task<string[]> BeginTwoAsync() =>
            [await sessions.StartAsync(await users.GetAsync("ben")), await sessions.StartAsync(await users.GetAsync("ben"))];
        async Task AssertEndedAsync(string[] tokens)
        {
            foreach (var token in tokens)
            {
                Assert.Null(await sessions.FindAsync(token));
            }

            Assert.NotNull(await sessions.FindAsync(ana));
        }

        // Another role: the sessions that had the old one are over, and a new one has the new.
        var tokens = await BeginTwoAsync();
        await users.ChangeAsync("ben", UserRole.Consumer, isEnabled: true);
        await AssertEndedAsync(tokens);
        Assert.Equal(UserRole.Consumer, (await sessions.FindAsync(await sessions.StartAsync(await users.GetAsync("ben"))))!.Role);

        // Another password.
        tokens = await BeginTwoAsync();
        await new PasswordSignIn(database).SetAsync("ben", new SqlSecret(Password), mustChange: true);
        await AssertEndedAsync(tokens);

        // Not to sign in: the sessions end, and none begins.
        tokens = await BeginTwoAsync();
        await users.ChangeAsync("ben", UserRole.Consumer, isEnabled: false);
        await AssertEndedAsync(tokens);
        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await sessions.StartAsync(await users.GetAsync("ben")));
        Assert.Equal("User 'ben' may not sign in.", refusal.Message);

        // Taken away.
        await users.ChangeAsync("ben", UserRole.Consumer, isEnabled: true);
        tokens = await BeginTwoAsync();
        await users.RemoveAsync("ben");
        await AssertEndedAsync(tokens);
        Assert.Equal(1L, await CountAsync(database, Sessions));
    });

    [Fact]
    public Task ASessionEndsWhenItIsLeftUnusedAndWhenItIsOldAndIsThenTakenAway() => WithDatabaseAsync(async database =>
    {
        var clock = new Clock();
        var users = new UserController(database);
        var sessions = new UserSessions(database, clock);
        await users.AddAsync("ana", UserRole.Administrator);
        var ana = await users.GetAsync("ana");
        Assert.Equal((TimeSpan.FromHours(8), TimeSpan.FromDays(7)), (UserSessions.IdleTimeout, UserSessions.MaxAge));

        // Used within eight hours of the last use, it goes on.
        var used = await sessions.StartAsync(ana);
        var left = await sessions.StartAsync(ana);
        for (var use = 0; use < 4; use++)
        {
            clock.Advance(TimeSpan.FromHours(7.9));
            Assert.NotNull(await sessions.FindAsync(used));
        }

        // Left for eight, it has ended, and using it afterwards does not bring it back.
        Assert.Null(await sessions.FindAsync(left));
        clock.Advance(TimeSpan.FromHours(8));
        Assert.Null(await sessions.FindAsync(used));
        clock.Advance(TimeSpan.FromMinutes(-1));
        Assert.Null(await sessions.FindAsync(left));

        // However much it is used, it ends seven days after it began.
        var old = await sessions.StartAsync(ana);
        for (var use = 0; use < 23; use++)
        {
            clock.Advance(TimeSpan.FromHours(7));
            Assert.NotNull(await sessions.FindAsync(old));
        }

        clock.Advance(TimeSpan.FromHours(7));
        Assert.Null(await sessions.FindAsync(old));

        // The sessions nobody can use any more are taken away when one begins: the one that was left had gone
        // when the last began, and now the other two go.
        Assert.Equal(2L, await CountAsync(database, Sessions));
        clock.Advance(TimeSpan.FromHours(1));
        var fresh = await sessions.StartAsync(ana);
        Assert.Equal(1L, await CountAsync(database, Sessions));
        Assert.NotNull(await sessions.FindAsync(fresh));
    });

    // A database that was not set up

    [Fact]
    public async Task ADatabaseThatWasNotSetUpHasNoUsersAndNoSessionsAndSaysSoWhenAskedForMore()
    {
        var database = await engine.CreateEmptyDatabaseAsync();
        await using var disposal = database as IAsyncDisposable;
        var users = new UserController(database);
        var passwords = new PasswordSignIn(database);
        var sessions = new UserSessions(database);

        // Whether there is anyone to sign in as, and whose session a token is, are asked of any database.
        Assert.False(await users.HasAdministratorAsync());
        Assert.Null(await sessions.FindAsync(new string('x', 43)));
        await sessions.EndAsync(new string('x', 43));

        await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => users.ListAsync());
        await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => users.AddAsync("ana", UserRole.Administrator));
        await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => passwords.ListAsync());
        await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => passwords.SetAsync("ana", new SqlSecret(Password), false));
        await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => passwords.CheckAsync("ana", new SqlSecret(Password)));
        var refusal = await Assert.ThrowsAsync<DatabaseNotSetUpException>(
            () => sessions.StartAsync(new User("ana", UserRole.Administrator, true, DateTimeOffset.UtcNow, null, DateTimeOffset.UtcNow, null)));
        Assert.Contains("access_registry.user_session", refusal.Message);

        // Set up, it has the three tables, and holds nothing.
        await new AbcDwDatabase(database).SetUpAsync();
        Assert.Empty(await users.ListAsync());
        Assert.Equal((0L, 0L, 0L), (await CountAsync(database, Users), await CountAsync(database, Passwords), await CountAsync(database, Sessions)));
    }
}
