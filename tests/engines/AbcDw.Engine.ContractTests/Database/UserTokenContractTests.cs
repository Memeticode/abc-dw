using System.Text;
using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// The tokens a system signs in with, as the deployment's database keeps them: for whom one
/// is made, what is kept of it, whose token a request carries, and until when it is taken.
/// Each test has a database of its own, since a deployment has one list of users.
/// </summary>
public abstract class UserTokenContractTests(SqlEngineFixture engine)
{
    private static readonly SqlObjectName Tokens = new("access_registry", "user_token");

    private static readonly SqlContext Ada = new() { User = "ada" };

    /// <summary>Runs a test over a database of its own that has been set up, and disposes it afterwards.</summary>
    private async Task WithDatabaseAsync(Func<ISqlDbController, Task> test)
    {
        var database = await engine.CreateSetUpDatabaseAsync();
        await using var disposal = database as IAsyncDisposable;
        await test(database);
    }

    /// <summary>Everything the table of tokens holds, as text, for looking for what must not be in it.</summary>
    private static async Task<string> EverythingKeptAsync(ISqlDbController database)
    {
        var rows = await database.QueryAsync(new GetRowsQuery(Tokens, 100, 0));
        var text = new StringBuilder();
        foreach (var value in rows.Rows.SelectMany(row => row))
        {
            text.Append(value).Append('\n');
        }

        return text.ToString();
    }

    /// <summary>A clock that stands still until a test moves it.</summary>
    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    [Fact]
    public Task ATokenIsMadeForAUserShownOnceKeptAsItsHashAndTakenAway() => WithDatabaseAsync(async database =>
    {
        var clock = new Clock();
        var tokens = new UserTokens(database, clock);
        await new UserController(database).AddAsync("nightly_refresh", UserRole.Engineer, Ada);
        Assert.Empty(await tokens.ListAsync());

        var issued = await tokens.CreateAsync("nightly_refresh", "  Airflow production ", context: Ada);

        // The token is told for what it is by how it begins, and is long enough that none is guessed.
        var secret = issued.Secret.Reveal();
        Assert.StartsWith("abcdw_", secret);
        Assert.Equal(49, secret.Length);
        Assert.Equal("***", issued.Secret.ToString());
        Assert.DoesNotContain(secret, issued.ToString());

        // What is kept says what it is for, who made it, and until when it is taken, which is ninety days when nobody says.
        Assert.Equal(
            new UserToken(issued.Token.Id, "nightly_refresh", "Airflow production", clock.GetUtcNow(), "ada", clock.GetUtcNow().AddDays(90), null),
            issued.Token);
        Assert.Equal([issued.Token], await tokens.ListAsync());
        var kept = await EverythingKeptAsync(database);
        Assert.DoesNotContain(secret, kept);
        Assert.DoesNotContain(secret["abcdw_".Length..], kept);

        // It signs in as its user, and when it was used is written down, once for a few minutes.
        var user = await tokens.FindUserAsync(secret);
        Assert.Equal(("nightly_refresh", UserRole.Engineer), (user!.Name, user.Role));
        Assert.Equal(clock.GetUtcNow(), Assert.Single(await tokens.ListAsync()).LastUsedAt);
        var first = clock.GetUtcNow();
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.NotNull(await tokens.FindUserAsync(secret));
        Assert.Equal(first, Assert.Single(await tokens.ListAsync()).LastUsedAt);
        clock.Advance(TimeSpan.FromMinutes(4));
        Assert.NotNull(await tokens.FindUserAsync(secret));
        Assert.Equal(clock.GetUtcNow(), Assert.Single(await tokens.ListAsync()).LastUsedAt);

        // What is no token of this deployment signs in as nobody.
        Assert.Null(await tokens.FindUserAsync(null));
        Assert.Null(await tokens.FindUserAsync(""));
        Assert.Null(await tokens.FindUserAsync(secret[..^1] + (secret[^1] == 'A' ? 'B' : 'A')));
        Assert.Null(await tokens.FindUserAsync(secret["abcdw_".Length..]));
        Assert.Null(await tokens.FindUserAsync("abcdw_" + new string('x', 200)));

        // A user can have several, each under a label of its own, for 30, 90, or 365 days.
        clock.Advance(TimeSpan.FromSeconds(1));
        var second = await tokens.CreateAsync("nightly_refresh", "Airflow test", 30, Ada);
        Assert.Equal(clock.GetUtcNow().AddDays(30), second.Token.ExpiresAt);
        Assert.NotEqual(secret, second.Secret.Reveal());
        Assert.Equal(["Airflow production", "Airflow test"], (await tokens.ListOfAsync("nightly_refresh")).Select(token => token.Label));
        var taken = await Assert.ThrowsAsync<InvalidOperationException>(() => tokens.CreateAsync("nightly_refresh", "Airflow test"));
        Assert.Equal("User 'nightly_refresh' has a token 'Airflow test' already. Give this one another label.", taken.Message);
        var lifetime = await Assert.ThrowsAsync<ArgumentException>(() => tokens.CreateAsync("nightly_refresh", "For a week", 7));
        Assert.Equal("A token lasts 30, 90 or 365 days. 7 is none of them.", lifetime.Message);
        await Assert.ThrowsAsync<ArgumentException>(() => tokens.CreateAsync("nightly_refresh", "   "));
        await Assert.ThrowsAsync<ArgumentException>(() => tokens.CreateAsync("nightly_refresh", "two\nlines"));
        await Assert.ThrowsAsync<ArgumentException>(() => tokens.CreateAsync("nightly_refresh", new string('x', 101)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => tokens.CreateAsync("nobody", "For nobody"));
        Assert.Equal(2, (await tokens.ListAsync()).Count);

        // Taken away, a token signs in as nobody, and the other is as it was.
        await tokens.RevokeAsync("nightly_refresh", issued.Token.Id, Ada);
        Assert.Null(await tokens.FindUserAsync(secret));
        Assert.NotNull(await tokens.FindUserAsync(second.Secret.Reveal()));
        Assert.Equal(["Airflow test"], (await tokens.ListAsync()).Select(token => token.Label));
        var gone = await Assert.ThrowsAsync<InvalidOperationException>(() => tokens.RevokeAsync("nightly_refresh", issued.Token.Id));
        Assert.Equal($"User 'nightly_refresh' has no token {issued.Token.Id}.", gone.Message);

        // The only one a user has is not taken away: another is made first, so that the user stays what it is.
        var last = await Assert.ThrowsAsync<InvalidOperationException>(() => tokens.RevokeAsync("nightly_refresh", second.Token.Id));
        Assert.Equal(
            "'Airflow test' is the only token of 'nightly_refresh', and an API user keeps at least one. Make another first, " +
            "or keep the user from signing in, or remove the user.",
            last.Message);
        Assert.NotNull(await tokens.FindUserAsync(second.Secret.Reveal()));
        var third = await tokens.CreateAsync("nightly_refresh", "Airflow production");
        await tokens.RevokeAsync("nightly_refresh", second.Token.Id);
        Assert.Equal([third.Token.Id], (await tokens.ListAsync()).Select(token => token.Id));
    });

    [Fact]
    public Task ATokenIsTakenUntilItExpiresAndWhileItsUserMaySignIn() => WithDatabaseAsync(async database =>
    {
        var clock = new Clock();
        var tokens = new UserTokens(database, clock);
        var users = new UserController(database);
        await users.AddAsync("nightly_refresh", UserRole.Engineer, Ada);
        var forAMonth = (await tokens.CreateAsync("nightly_refresh", "For a month", 30)).Secret.Reveal();
        var forAYear = (await tokens.CreateAsync("nightly_refresh", "For a year", 365)).Secret.Reveal();

        // To the end of its last day, and no longer. An expired token stays listed, so that it is seen why a system stopped.
        clock.Advance(TimeSpan.FromDays(30) - TimeSpan.FromSeconds(1));
        Assert.NotNull(await tokens.FindUserAsync(forAMonth));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(await tokens.FindUserAsync(forAMonth));
        Assert.NotNull(await tokens.FindUserAsync(forAYear));
        Assert.Equal(2, (await tokens.ListAsync()).Count);

        // Its user is who it signs in as, with the role they have at that moment, and only while they may sign in.
        await users.ChangeAsync("nightly_refresh", UserRole.Consumer, isEnabled: true, Ada);
        Assert.Equal(UserRole.Consumer, (await tokens.FindUserAsync(forAYear))!.Role);
        await users.ChangeAsync("nightly_refresh", UserRole.Consumer, isEnabled: false, Ada);
        Assert.Null(await tokens.FindUserAsync(forAYear));
        await users.ChangeAsync("nightly_refresh", UserRole.Engineer, isEnabled: true, Ada);
        Assert.Equal(UserRole.Engineer, (await tokens.FindUserAsync(forAYear))!.Role);

        // A user a system signs in as is not made an administrator.
        var never = await Assert.ThrowsAsync<InvalidOperationException>(
            () => users.ChangeAsync("nightly_refresh", UserRole.Administrator, isEnabled: true, Ada));
        Assert.Equal(
            "User 'nightly_refresh' signs in with a token, as a system does, and cannot be made an administrator. Take its tokens away first.",
            never.Message);
        Assert.Equal(UserRole.Engineer, (await users.GetAsync("nightly_refresh")).Role);

        // Taken away, the user takes its tokens along.
        await users.RemoveAsync("nightly_refresh", Ada);
        Assert.Null(await tokens.FindUserAsync(forAYear));
        Assert.Empty(await tokens.ListAsync());
    });

    [Fact]
    public Task AUserSignsInOneWaySoATokenIsForOneWithNothingElseToSignInWithAndForNoAdministrator() => WithDatabaseAsync(async database =>
    {
        var tokens = new UserTokens(database);
        var users = new UserController(database);
        await users.AddAsync("ana", UserRole.Administrator, Ada);
        await users.AddAsync("grace", UserRole.Engineer, Ada);
        await users.AddAsync("ben", UserRole.Consumer, Ada);
        await users.AddAsync("loader", UserRole.Consumer, Ada);
        await new PasswordSignIn(database).SetAsync("grace", new SqlSecret("S3cret-pässword, long enough"), mustChange: false);
        await new SignInMethodController(database).AddAsync(new SignInMethod
        {
            Id = "contoso",
            Name = "Contoso",
            OpenIdConnect = new OpenIdConnectSettings { Authority = "https://contoso.example.com", ClientId = "abcdw" },
        });
        await new ProviderSignIn(database).ExpectAsync("ben", "contoso");

        var administrator = await Assert.ThrowsAsync<InvalidOperationException>(() => tokens.CreateAsync("ana", "For Ana"));
        var password = await Assert.ThrowsAsync<InvalidOperationException>(() => tokens.CreateAsync("grace", "For Grace"));
        var method = await Assert.ThrowsAsync<InvalidOperationException>(() => tokens.CreateAsync("ben", "For Ben"));

        Assert.Equal(
            "No token is made for an administrator, and 'ana' is one. A system signs in as a consumer or an engineer.",
            administrator.Message);
        Assert.Equal(
            "User 'grace' signs in with a password, and a user signs in one way. A token is for a user that stands for a system: add one for it.",
            password.Message);
        Assert.StartsWith("User 'ben' signs in with a sign-in method, and a user signs in one way.", method.Message);
        Assert.Empty(await tokens.ListAsync());

        // One with nothing else to sign in with is given one, also as a consumer, and is then given nothing else.
        var issued = await tokens.CreateAsync("loader", "The loader");
        Assert.Equal(UserRole.Consumer, (await tokens.FindUserAsync(issued.Secret.Reveal()))!.Role);
        await tokens.RequireNoneAsync("grace", "given a password");
        var other = await Assert.ThrowsAsync<InvalidOperationException>(() => tokens.RequireNoneAsync("loader", "given a password"));
        Assert.Equal(
            "User 'loader' signs in with a token, as a system does, and cannot be given a password. Take its tokens away first.",
            other.Message);

        // A token that was made for someone who became an administrator in another way signs in as nobody.
        var stale = issued;
        await database.ExecuteAsync(new UpdateRowsCommand(
            new SqlObjectName("access_registry", "user_account"), [new SqlColumnValue(new("role"), "Administrator")])
        {
            Filters = [new SqlFilter(new("name"), SqlFilterOperator.Equal, "loader")],
        });
        Assert.Null(await tokens.FindUserAsync(stale.Secret.Reveal()));
    });

    [Fact]
    public async Task ADatabaseThatWasSetUpBeforeTokensWereKeptHasNoneAndGoesOnAsItWas()
    {
        var database = await engine.CreateEmptyDatabaseAsync();
        await using var disposal = database as IAsyncDisposable;
        await new AbcDwDatabase(
            database, AbcDwDatabase.OwnSchemas, AbcDwDatabase.OwnTables.Where(table => table.Name != Tokens).ToArray()).SetUpAsync();
        var tokens = new UserTokens(database);
        var users = new UserController(database);
        await users.AddAsync("nightly_refresh", UserRole.Engineer, Ada);

        Assert.Empty(await tokens.ListAsync());
        Assert.Null(await tokens.FindUserAsync("abcdw_" + new string('x', 43)));
        await tokens.RequireNoneAsync("nightly_refresh", "given a password");
        await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => tokens.CreateAsync("nightly_refresh", "Airflow"));

        // Its users are changed and taken away as before.
        await users.AddAsync("ana", UserRole.Administrator, Ada);
        await users.ChangeAsync("nightly_refresh", UserRole.Administrator, isEnabled: true, Ada);
        await users.RemoveAsync("nightly_refresh", Ada);
        Assert.Equal(["ana"], (await users.ListAsync()).Select(user => user.Name));

        // Set up again, it keeps tokens.
        await new AbcDwDatabase(database).SetUpAsync();
        await users.AddAsync("loader", UserRole.Engineer, Ada);
        var issued = await tokens.CreateAsync("loader", "The loader");
        Assert.Equal("loader", (await tokens.FindUserAsync(issued.Secret.Reveal()))!.Name);
    }
}
