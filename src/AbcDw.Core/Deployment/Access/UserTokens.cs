using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace AbcDw;

/// <summary>
/// The tokens a system signs in with: making one for a user that stands for a system, such
/// as what starts the nightly refresh from outside, telling whose token a request carries,
/// and taking one away.
/// </summary>
/// <remarks>
/// <para>
/// A token is a third way of proving who one is, beside a password and a
/// <see cref="SignInMethod"/>, and a user signs in one way. So a token is made for a user who
/// has neither a password nor a sign-in method, and a user who has tokens is given neither
/// until the tokens are taken away. Such a user is a <see cref="User"/> like any other: what
/// the system does is recorded under its name and held to its role, and it is stopped by
/// keeping the user from signing in or taking the user away.
/// </para>
/// <para>
/// A user that has tokens is what the pages call an API user, and is told from the others by
/// having them. So it keeps at least one: its last token is not taken away, and gives way to
/// another that is made first, or goes with the user. A token that has expired is still one.
/// </para>
/// <para>
/// No token is made for an administrator, and none is taken from one: a token is kept by a
/// system, in a file or a setting, where more can read it than a password in someone's head.
/// What it can do is what a consumer or an engineer can, and never changing the deployment.
/// </para>
/// <para>
/// A token is <see cref="Prefix"/> and 32 random bytes. It is shown once, to whoever made it.
/// The database keeps its hash and not the token, so nobody who reads the database can sign
/// in with a token that is kept there. A token is taken until it expires, a number of days
/// after it was made that is one of <see cref="Lifetimes"/>. A user can have several, so that
/// one can take the place of another without the system being stopped meanwhile.
/// </para>
/// </remarks>
/// <param name="sql">The controller that reaches the deployment's database.</param>
/// <param name="clock">What tells the time, or null for the time it is.</param>
public sealed class UserTokens(ISqlDbController sql, TimeProvider? clock = null)
{
    /// <summary>What every token begins with, so that one is known for what it is where it turns up.</summary>
    public const string Prefix = "abcdw_";

    /// <summary>For how many days a token can be made to last.</summary>
    public static IReadOnlyList<int> Lifetimes { get; } = [30, 90, 365];

    /// <summary>For how many days a token lasts when whoever makes it does not say.</summary>
    public const int DefaultLifetime = 90;

    /// <summary>How long before a token expires it is said to expire soon.</summary>
    public static readonly TimeSpan ExpiresSoon = TimeSpan.FromDays(14);

    /// <summary>How long a token is used for before it is written down again that it was.</summary>
    private static readonly TimeSpan TouchInterval = TimeSpan.FromMinutes(5);

    private const int TokenBytes = 32;

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>
    /// The tokens there are, by user, and those of a user in the order they were made, the
    /// expired ones among them: one that has expired is listed until it is taken away, so
    /// that it can be seen why a system was stopped. A database that keeps no tokens has none.
    /// </summary>
    public Task<IReadOnlyList<UserToken>> ListAsync(SqlContext? context = null, CancellationToken cancellationToken = default) =>
        ReadAsync([], context, cancellationToken);

    /// <summary>The tokens of one user, in the order they were made.</summary>
    public Task<IReadOnlyList<UserToken>> ListOfAsync(
        string userName, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        ReadAsync(AccessRegistry.TokensOf(userName ?? ""), context, cancellationToken);

    /// <summary>Makes a token for a user, and answers with it. It is shown this once.</summary>
    /// <param name="userName">The user the token signs in as.</param>
    /// <param name="label">What the token is for, such as the system that is given it.</param>
    /// <param name="lifetimeDays">For how many days it is taken, one of <see cref="Lifetimes"/>, or null for <see cref="DefaultLifetime"/>.</param>
    /// <param name="context">Who is making it, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="ArgumentException">The label breaks a rule of <see cref="UserToken.CheckLabel"/>, or the lifetime is none of <see cref="Lifetimes"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// There is no such user, they are an administrator, they sign in with a password or a
    /// sign-in method, or they have a token of that label already.
    /// </exception>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps tokens is missing.</exception>
    public async Task<IssuedUserToken> CreateAsync(
        string userName,
        string? label,
        int? lifetimeDays = null,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        var (commands, issued) = await PlanCreateAsync(userName, label, lifetimeDays, null, context, cancellationToken);
        await sql.ExecuteAsync(commands, context, cancellationToken);
        return issued;
    }

    /// <summary>The command that keeps a token for a user, and the token it keeps.</summary>
    /// <param name="userName">The user the token signs in as.</param>
    /// <param name="label">What the token is for.</param>
    /// <param name="lifetimeDays">For how many days it is taken, or null for <see cref="DefaultLifetime"/>.</param>
    /// <param name="roleOfNewUser">
    /// The role of the user, when the command follows the one that adds the user in one batch,
    /// so that the user is not there yet to be looked for. Null for a user who is.
    /// </param>
    /// <param name="context">Who is making it, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the planning.</param>
    public async Task<(BatchCommand Commands, IssuedUserToken Issued)> PlanCreateAsync(
        string userName,
        string? label,
        int? lifetimeDays,
        UserRole? roleOfNewUser = null,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        UserRules.CheckName(userName);
        var called = UserToken.CheckLabel(label);
        var days = lifetimeDays ?? DefaultLifetime;
        if (!Lifetimes.Contains(days))
        {
            throw new ArgumentException($"A token lasts {string.Join(", ", Lifetimes.SkipLast(1))} or {Lifetimes[^1]} days. {days} is none of them.");
        }

        await AccessRegistry.RequireAsync(sql, AccessRegistry.Tokens, context, cancellationToken);
        var role = roleOfNewUser ?? (await new UserController(sql).GetAsync(userName, context, cancellationToken)).Role;
        if (role == UserRole.Administrator)
        {
            throw new InvalidOperationException(
                $"No token is made for an administrator, and '{userName}' is one. A system signs in as a consumer or an engineer.");
        }

        if (roleOfNewUser is null)
        {
            if (await WayOfSigningInAsync(userName, context, cancellationToken) is { } way)
            {
                throw new InvalidOperationException(
                    $"User '{userName}' signs in with {way}, and a user signs in one way. A token is for a user that " +
                    "stands for a system: add one for it.");
            }

            if ((await ListOfAsync(userName, context, cancellationToken)).Any(token => token.Label == called))
            {
                throw new InvalidOperationException($"User '{userName}' has a token '{called}' already. Give this one another label.");
            }
        }

        var secret = Prefix + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(TokenBytes));
        var now = _clock.GetUtcNow();
        var token = new UserToken(Guid.CreateVersion7(now), userName, called, now, context?.User, now.AddDays(days), null);
        return (new BatchCommand([AccessRegistry.Add(HashOf(secret), token)]), new IssuedUserToken(token, new SqlSecret(secret)));
    }

    /// <summary>
    /// Takes a token of a user away. Whatever signed in with it is refused from then on. The
    /// only token a user has is not taken away: another is made first, or the user is.
    /// </summary>
    /// <exception cref="InvalidOperationException">The user has no token of that ID, or it is the only one they have.</exception>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps tokens is missing.</exception>
    public async Task RevokeAsync(
        string userName, Guid id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await AccessRegistry.RequireAsync(sql, AccessRegistry.Tokens, context, cancellationToken);
        var theirs = await ListOfAsync(userName, context, cancellationToken);
        if (theirs.FirstOrDefault(token => token.Id == id) is not { } token)
        {
            throw new InvalidOperationException($"User '{userName}' has no token {id}.");
        }

        if (theirs.Count == 1)
        {
            throw new InvalidOperationException(
                $"'{token.Label}' is the only token of '{userName}', and an API user keeps at least one. Make another " +
                "first, or keep the user from signing in, or remove the user.");
        }

        await sql.ExecuteAsync(AccessRegistry.Revoke(userName, id), context, cancellationToken);
    }

    /// <summary>
    /// The user a token signs in as, or null when it signs in as nobody: it is none that was
    /// made, was taken away, has expired, or its user is gone, may not sign in, or has become
    /// an administrator. A database that keeps no tokens takes none.
    /// </summary>
    public async Task<User?> FindUserAsync(string? token, CancellationToken cancellationToken = default)
    {
        if (!IsToken(token))
        {
            return null;
        }

        var hash = HashOf(token!);
        List<RegistryRow> rows;
        try
        {
            rows = await RegistryRow.ReadAllAsync(
                sql, AccessRegistry.Tokens, AccessRegistry.TokenIs(hash), [], null, cancellationToken);
        }
        catch (InvalidOperationException)
        {
            // A table that is not there is a database that keeps no tokens. Anything else is as wrong as it was.
            if (await HasTableAsync(null, cancellationToken))
            {
                throw;
            }

            return null;
        }

        var now = _clock.GetUtcNow();
        if (rows.Select(AccessRegistry.ToToken).FirstOrDefault() is not { } kept || now >= kept.ExpiresAt)
        {
            return null;
        }

        var user = await new UserController(sql).FindAsync(kept.UserName, cancellationToken: cancellationToken);
        if (user is not { IsEnabled: true } || user.Role == UserRole.Administrator)
        {
            return null;
        }

        if (kept.LastUsedAt is not { } used || now - used >= TouchInterval)
        {
            await sql.ExecuteAsync(AccessRegistry.Used(hash, now), cancellationToken: cancellationToken);
        }

        return user;
    }

    /// <summary>
    /// Refuses to give a user who has tokens another way of signing in, or another role that
    /// no token is taken for: a user signs in one way, and the tokens are taken away first.
    /// </summary>
    /// <param name="userName">The user.</param>
    /// <param name="what">What was to be done, as it follows "cannot be": <c>given a password</c>.</param>
    /// <param name="context">Who is asking, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="InvalidOperationException">The user has a token.</exception>
    public async Task RequireNoneAsync(
        string userName, string what, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        if ((await ListOfAsync(userName, context, cancellationToken)).Count > 0)
        {
            throw new InvalidOperationException(
                $"User '{userName}' signs in with a token, as a system does, and cannot be {what}. Take its tokens away first.");
        }
    }

    /// <summary>What a user signs in with besides a token, in words, or null when with nothing.</summary>
    private async Task<string?> WayOfSigningInAsync(string userName, SqlContext? context, CancellationToken cancellationToken)
    {
        var passwords = await RegistryRow.ReadAllAsync(
            sql, AccessRegistry.Passwords, AccessRegistry.PasswordOf(userName), [], context, cancellationToken);
        if (passwords.Count > 0)
        {
            return "a password";
        }

        // In a database that keeps who a user is to a provider.
        return await sql.QueryAsync(new ObjectExistsQuery(AccessRegistry.Identities, SqlObjectKind.Table), context, cancellationToken)
            && (await RegistryRow.ReadAllAsync(
                sql, AccessRegistry.Identities, AccessRegistry.IdentityOf(userName), [], context, cancellationToken)).Count > 0
            ? "a sign-in method"
            : null;
    }

    private async Task<IReadOnlyList<UserToken>> ReadAsync(
        IReadOnlyList<SqlFilter> filters, SqlContext? context, CancellationToken cancellationToken)
    {
        if (!await HasTableAsync(context, cancellationToken))
        {
            return [];
        }

        var rows = await RegistryRow.ReadAllAsync(
            sql, AccessRegistry.Tokens, filters, AccessRegistry.ByUserAndAge, context, cancellationToken);
        return rows.Select(AccessRegistry.ToToken).ToArray();
    }

    // What could be a token at all: nothing else is hashed or looked for.
    private static bool IsToken(string? token) =>
        token is { Length: > 0 and <= 100 } && token.StartsWith(Prefix, StringComparison.Ordinal);

    private static string HashOf(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private Task<bool> HasTableAsync(SqlContext? context, CancellationToken cancellationToken) =>
        sql.QueryAsync(new ObjectExistsQuery(AccessRegistry.Tokens, SqlObjectKind.Table), context, cancellationToken);
}

/// <summary>A token a system signs in with, as it is kept: everything of it but the token.</summary>
/// <param name="Id">What the token is told by, since the token itself is kept nowhere.</param>
/// <param name="UserName">The user it signs in as.</param>
/// <param name="Label">What it is for, such as the system that was given it.</param>
/// <param name="CreatedAt">When it was made.</param>
/// <param name="CreatedBy">Who made it, when that is known.</param>
/// <param name="ExpiresAt">From when it is taken no longer.</param>
/// <param name="LastUsedAt">When it was last signed in with, to within a few minutes. Null when it never was.</param>
public sealed record UserToken(
    Guid Id,
    string UserName,
    string Label,
    DateTimeOffset CreatedAt,
    string? CreatedBy,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? LastUsedAt)
{
    /// <summary>The longest label of a token, in characters.</summary>
    public const int MaxLabelLength = 100;

    /// <summary>Checks that text can be the label of a token, and returns it without the blanks around it.</summary>
    /// <exception cref="ArgumentException">It is empty, longer than <see cref="MaxLabelLength"/>, or holds a character that is no part of a line of text.</exception>
    public static string CheckLabel(string? label)
    {
        var called = (label ?? "").Trim();
        if (called.Length is 0 or > MaxLabelLength || called.Any(char.IsControl))
        {
            throw new ArgumentException(
                $"The label of a token says what it is for, such as the system that is given it, in 1 to {MaxLabelLength} " +
                "characters on one line.");
        }

        return called;
    }
}

/// <summary>A token that was just made: what is kept of it, and the token itself, which is kept nowhere and shown this once.</summary>
/// <param name="Token">What is kept of it.</param>
/// <param name="Secret">The token, for whoever made it to hand to the system that is to sign in with it.</param>
public sealed record IssuedUserToken(UserToken Token, SqlSecret Secret);
