using System.Security.Cryptography;
using System.Text;

namespace AbcDw;

/// <summary>
/// Signing in with a password that AbcDw keeps: one of the ways a <see cref="User"/> proves
/// who they are. It keeps what a user's password is, as its hash, and says whether a name
/// and a password that were typed are a user's.
/// </summary>
/// <remarks>
/// <para>
/// A password is never kept, only its <see cref="PasswordHash"/>, in a table that setting
/// the database up creates. Who chose a password matters: one that someone else chose for a
/// user has to be changed by the user before they do anything else.
/// </para>
/// <para>
/// A password that is got wrong <see cref="MaxFailedAttempts"/> times in a row holds its
/// user back for <see cref="LockDuration"/>, during which no password is taken for them, so
/// that a password cannot be found by trying. Why a name and a password were not taken is
/// never said: an unknown name, a wrong password, a user who may not sign in, one who is held
/// back, and one a password is not taken from all look the same from outside.
/// </para>
/// <para>
/// A deployment that has a <see cref="SignInMethod"/> for everyone else can keep passwords
/// for its administrators alone, as <see cref="LimitToAdministratorsAsync"/> does: the
/// password of anyone else is then kept and not taken. An administrator's still is, so that
/// the deployment is got into when a provider does not answer.
/// </para>
/// </remarks>
/// <param name="sql">The controller that reaches the deployment's database.</param>
/// <param name="clock">What tells the time, or null for the time it is.</param>
public sealed class PasswordSignIn(ISqlDbController sql, TimeProvider? clock = null)
{
    /// <summary>How many wrong passwords in a row hold a user back.</summary>
    public const int MaxFailedAttempts = 5;

    /// <summary>How long a user is held back for.</summary>
    public static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(15);

    // What a password is checked against when there is none to check it against, so that
    // an answer takes as long for a name nobody has as for one somebody has.
    private static readonly Lazy<string> NobodysHash =
        new(() => PasswordHash.Of(new SqlSecret(Convert.ToHexString(RandomNumberGenerator.GetBytes(16)))));

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>
    /// Whether a password is taken from administrators alone. False in a deployment where
    /// nobody said so, and in a database that was set up before that could be said.
    /// </summary>
    public async Task<bool> AreForAdministratorsOnlyAsync(CancellationToken cancellationToken = default)
    {
        if (!await sql.QueryAsync(new ObjectExistsQuery(AccessRegistry.Rules, SqlObjectKind.Table), cancellationToken: cancellationToken))
        {
            return false;
        }

        var rows = await RegistryRow.ReadAllAsync(
            sql, AccessRegistry.Rules, AccessRegistry.RuleIs(AccessRegistry.PasswordsAreFor), [], null, cancellationToken);
        return rows.Select(AccessRegistry.ToRuleValue).FirstOrDefault() == Administrators;
    }

    // What the rule is set to. Anything else, such as what a later version set it to, is as if nobody had set it.
    private const string Administrators = "administrators";
    private const string Everyone = "everyone";

    /// <summary>
    /// Says whether a password is taken from administrators alone, or from every user who has
    /// one. Kept for administrators alone, the sessions of everyone else who has a password
    /// end: they signed in with something that is no longer taken. Their passwords are kept,
    /// and are taken again once passwords are for everyone again. Saying what holds already
    /// does nothing.
    /// </summary>
    /// <param name="administratorsOnly">True to take a password from administrators alone.</param>
    /// <param name="context">Who says so, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps the rules for signing in is missing.</exception>
    public async Task LimitToAdministratorsAsync(
        bool administratorsOnly, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(
            await PlanLimitToAdministratorsAsync(administratorsOnly, context, cancellationToken), context, cancellationToken);

    /// <summary>The command that says whom a password is taken from, or none when that holds already.</summary>
    public async Task<BatchCommand> PlanLimitToAdministratorsAsync(
        bool administratorsOnly, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await AccessRegistry.RequireAsync(sql, AccessRegistry.Rules, context, cancellationToken);
        if (await AreForAdministratorsOnlyAsync(cancellationToken) == administratorsOnly)
        {
            return new BatchCommand([]);
        }

        // Whoever is signed in with a password that is no longer taken does not stay signed in.
        IEnumerable<ISqlCommand> signedOut = [];
        if (administratorsOnly)
        {
            var withPassword = (await ReadAsync([], context, cancellationToken)).Select(kept => kept.UserName).ToHashSet();
            signedOut = (await new UserController(sql).ListAsync(context, cancellationToken))
                .Where(user => user.Role != UserRole.Administrator && withPassword.Contains(user.Name))
                .Select(user => AccessRegistry.EndAllOf(user.Name));
        }

        return new BatchCommand(
        [
            .. signedOut,
            AccessRegistry.Set(
                AccessRegistry.PasswordsAreFor, administratorsOnly ? Administrators : Everyone, _clock.GetUtcNow(), context?.User),
        ]);
    }

    /// <summary>
    /// What is known of the password of each user who has one, by user: whether it has to
    /// be changed, and whether the user is held back. Never the password or its hash.
    /// </summary>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps passwords is missing.</exception>
    public async Task<IReadOnlyList<PasswordState>> ListAsync(
        SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var now = _clock.GetUtcNow();
        return (await ReadAsync([], context, cancellationToken))
            .Select(kept => new PasswordState(
                kept.UserName, kept.MustChange, kept.LockedUntil > now ? kept.LockedUntil : null, kept.ChangedAt))
            .OrderBy(state => state.UserName, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// Gives a user a password, in place of the one they had, and ends the sessions they
    /// have. A user who was held back is held back no longer.
    /// </summary>
    /// <param name="userName">The user.</param>
    /// <param name="password">The password.</param>
    /// <param name="mustChange">
    /// Whether the user has to change it before they do anything else: true when someone
    /// else chose it for them.
    /// </param>
    /// <param name="context">Who gives it, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="ArgumentException">The password breaks a rule of <see cref="UserRules"/>.</exception>
    /// <exception cref="SqlBatchException">There is no user of that name.</exception>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps passwords is missing.</exception>
    public async Task SetAsync(
        string userName,
        SqlSecret password,
        bool mustChange,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        await AccessRegistry.RequireAsync(sql, AccessRegistry.Passwords, context, cancellationToken);
        await sql.ExecuteAsync(PlanSet(userName, password, mustChange), context, cancellationToken);
    }

    /// <summary>
    /// The command that gives the user the password. It can follow the command that adds the
    /// user in one batch. What it writes of the password is its hash.
    /// </summary>
    public BatchCommand PlanSet(string userName, SqlSecret password, bool mustChange)
    {
        UserRules.CheckName(userName);
        UserRules.CheckPassword(userName, password);
        return new BatchCommand(
        [
            AccessRegistry.EndAllOf(userName),
            AccessRegistry.Keep(new KeptPassword(
                userName, PasswordHash.Of(password), mustChange, 0, null, _clock.GetUtcNow())),
        ]);
    }

    /// <summary>
    /// Says whether a name and a password that were typed are those of a user who may sign
    /// in, and counts it against the user when the password is wrong.
    /// </summary>
    /// <param name="typedName">The name as it was typed. Capitals and the blanks around it do not matter.</param>
    /// <param name="password">The password as it was typed.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <returns>
    /// The user, and whether they have to change their password, or null when the name and
    /// the password are not taken, for whichever reason.
    /// </returns>
    /// <exception cref="DatabaseNotSetUpException">The tables that keep users and passwords are missing.</exception>
    public async Task<PasswordCheck?> CheckAsync(
        string? typedName, SqlSecret password, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(password);
        var name = UserRules.NameAsTyped(typedName);
        if (!UserRules.IsName(name) || password.Reveal().Length > UserRules.MaxPasswordLength)
        {
            SpendTheTimeOfACheck();
            return null;
        }

        // One check of a user's password at a time, so that the count of wrong ones cannot
        // be outrun by trying many at once. A check that finds another under way is not taken.
        await using var only = await sql.TryLockAsync(LockNameOf(name), cancellationToken);
        if (only is null)
        {
            return null;
        }

        var user = await new UserController(sql).FindAsync(name, cancellationToken: cancellationToken);
        var kept = (await ReadAsync(AccessRegistry.PasswordOf(name), null, cancellationToken)).FirstOrDefault();
        var now = _clock.GetUtcNow();
        if (user is not { IsEnabled: true } || kept is null || kept.LockedUntil > now)
        {
            SpendTheTimeOfACheck();
            return null;
        }

        // Where passwords are for administrators alone, the password of anyone else is not
        // looked at, right or wrong.
        if (user.Role != UserRole.Administrator && await AreForAdministratorsOnlyAsync(cancellationToken))
        {
            SpendTheTimeOfACheck();
            return null;
        }

        if (!PasswordHash.Matches(kept.Hash, password))
        {
            // Wrong passwords from before the user was last held back are not counted again.
            var attempts = (kept.LockedUntil is null ? kept.FailedAttempts : 0) + 1;
            await sql.ExecuteAsync(
                AccessRegistry.Keep(attempts >= MaxFailedAttempts
                    ? kept with { FailedAttempts = 0, LockedUntil = now + LockDuration }
                    : kept with { FailedAttempts = attempts, LockedUntil = null }),
                cancellationToken: cancellationToken);
            return null;
        }

        if (kept.FailedAttempts != 0 || kept.LockedUntil is not null || !PasswordHash.IsCurrent(kept.Hash))
        {
            // The count starts over, and a hash that was made as hashes were made before is made as they are now.
            await sql.ExecuteAsync(
                AccessRegistry.Keep(kept with
                {
                    Hash = PasswordHash.IsCurrent(kept.Hash) ? kept.Hash : PasswordHash.Of(password),
                    FailedAttempts = 0,
                    LockedUntil = null,
                }),
                cancellationToken: cancellationToken);
        }

        return new PasswordCheck(user, kept.MustChange);
    }

    // The work of checking a password, done for nothing, and never on what was typed, which may be of any length.
    private static void SpendTheTimeOfACheck() => PasswordHash.Matches(NobodysHash.Value, new SqlSecret("nobody"));

    // A name can hold what the name of a lock cannot, so the lock is named for the name's hash.
    private static string LockNameOf(string userName) =>
        "sign_in_" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(userName)))[..32];

    private async Task<List<KeptPassword>> ReadAsync(
        IReadOnlyList<SqlFilter> filters, SqlContext? context, CancellationToken cancellationToken)
    {
        await AccessRegistry.RequireAsync(sql, AccessRegistry.Passwords, context, cancellationToken);
        var rows = await RegistryRow.ReadAllAsync(sql, AccessRegistry.Passwords, filters, [], context, cancellationToken);
        return rows.Select(AccessRegistry.ToPassword).ToList();
    }
}

/// <summary>A user whose name and password were taken.</summary>
/// <param name="User">The user.</param>
/// <param name="MustChange">Whether they have to give themselves another password before doing anything else.</param>
public sealed record PasswordCheck(User User, bool MustChange);

/// <summary>What is known of a user's password besides the password, which this never holds.</summary>
/// <param name="UserName">The user whose password it is.</param>
/// <param name="MustChange">Whether the user has to change it before doing anything else.</param>
/// <param name="LockedUntil">Until when the user is held back after too many wrong passwords, or null when they are not.</param>
/// <param name="ChangedAt">When the password became what it is.</param>
public sealed record PasswordState(string UserName, bool MustChange, DateTimeOffset? LockedUntil, DateTimeOffset ChangedAt);
