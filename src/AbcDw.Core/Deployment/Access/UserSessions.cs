using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace AbcDw;

/// <summary>
/// The sessions of the users who are signed in: beginning one once a user has proved who
/// they are, by whichever way, telling whose session a token is, and ending one.
/// </summary>
/// <remarks>
/// <para>
/// A session is known by a token, 32 random bytes, that only the browser it was given to
/// holds. The database keeps the token's hash and not the token, so nobody who reads the
/// database can use a session that is kept there.
/// </para>
/// <para>
/// A session ends when its user signs out, when what the user may do or signs in with
/// changes, when it has not been used for <see cref="IdleTimeout"/>, and
/// <see cref="MaxAge"/> after it began at the latest.
/// </para>
/// <para>
/// The session of someone who came in through a <see cref="SignInMethod"/> ends sooner: once
/// it has lasted the hours the method says, so that they are sent to the provider again, which
/// is when the deployment hears that the provider no longer vouches for them. A user signs in
/// one way, and a change to that ends their sessions, so whoever signs in with a method now
/// came in through it. How long a session has lasted is looked at whenever it is written down
/// that the session was used, so it ends within a few minutes of its hours.
/// </para>
/// </remarks>
/// <param name="sql">The controller that reaches the deployment's database.</param>
/// <param name="clock">What tells the time, or null for the time it is.</param>
public sealed class UserSessions(ISqlDbController sql, TimeProvider? clock = null)
{
    /// <summary>How long a session lasts without being used.</summary>
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromHours(8);

    /// <summary>How long a session lasts at most, however much it is used.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(7);

    /// <summary>How long a session is used for before it is written down again that it was.</summary>
    private static readonly TimeSpan TouchInterval = TimeSpan.FromMinutes(5);

    private const int TokenBytes = 32;

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>Begins a session for a user who has proved who they are, and answers with its token.</summary>
    /// <param name="user">The user.</param>
    /// <param name="mustChangePassword">Whether the session is for nothing but giving the user another password.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="InvalidOperationException">The user may not sign in.</exception>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps sessions is missing.</exception>
    public async Task<string> StartAsync(
        User user, bool mustChangePassword = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (!user.IsEnabled)
        {
            throw new InvalidOperationException($"User '{user.Name}' may not sign in.");
        }

        await AccessRegistry.RequireAsync(sql, AccessRegistry.Sessions, null, cancellationToken);
        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(TokenBytes));
        var now = _clock.GetUtcNow();

        // The sessions nobody can use any more are taken away as one begins, so they do not pile up.
        await sql.ExecuteAsync(
            new BatchCommand(
            [
                .. AccessRegistry.EndThoseBefore(now - MaxAge, now - IdleTimeout),
                AccessRegistry.Begin(HashOf(token), new UserSession(user.Name, user.Role, mustChangePassword, now, now)),
            ]),
            cancellationToken: cancellationToken);
        return token;
    }

    /// <summary>
    /// The session a token is the token of, or null when it is the token of none: one that
    /// was never given out, or whose session has ended. A database that was not set up has
    /// no sessions.
    /// </summary>
    public async Task<UserSession?> FindAsync(string? token, CancellationToken cancellationToken = default)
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
                sql, AccessRegistry.Sessions, AccessRegistry.SessionIs(hash), [], null, cancellationToken);
        }
        catch (InvalidOperationException)
        {
            // A table that is not there is a database that was not set up. Anything else is as wrong as it was.
            if (await HasTableAsync(cancellationToken))
            {
                throw;
            }

            return null;
        }

        var session = rows.Select(AccessRegistry.ToSession).FirstOrDefault();
        var now = _clock.GetUtcNow();
        if (session is null || now - session.CreatedAt >= MaxAge || now - session.LastSeenAt >= IdleTimeout)
        {
            return null;
        }

        if (now - session.LastSeenAt >= TouchInterval)
        {
            if (await HasOutlastedItsMethodAsync(session, now, cancellationToken))
            {
                await sql.ExecuteAsync(AccessRegistry.End(hash), cancellationToken: cancellationToken);
                return null;
            }

            await sql.ExecuteAsync(AccessRegistry.Touch(hash, now), cancellationToken: cancellationToken);
        }

        return session;
    }

    /// <summary>
    /// Whether a session has lasted as long as the method its user signs in with lets one
    /// last. Never for a user who signs in with a password.
    /// </summary>
    private async Task<bool> HasOutlastedItsMethodAsync(UserSession session, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // No method lets a session last less than this, so a younger one is not asked about.
        var lasted = now - session.CreatedAt;
        if (lasted < TimeSpan.FromHours(SignInMethod.MinSessionHours)
            || await new ProviderSignIn(sql, _clock).FindAsync(session.UserName, cancellationToken: cancellationToken) is not { } identity)
        {
            return false;
        }

        var method = await new SignInMethodController(sql).FindAsync(identity.MethodId, cancellationToken: cancellationToken);
        return method is not null && lasted >= TimeSpan.FromHours(method.SessionHours);
    }

    /// <summary>Ends the session of a token, when it has not ended already.</summary>
    public async Task EndAsync(string? token, CancellationToken cancellationToken = default)
    {
        if (IsToken(token) && await HasTableAsync(cancellationToken))
        {
            await sql.ExecuteAsync(AccessRegistry.End(HashOf(token!)), cancellationToken: cancellationToken);
        }
    }

    // What could be a token at all: nothing longer is hashed or looked for.
    private static bool IsToken(string? token) => token is { Length: > 0 and <= 100 };

    private static string HashOf(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private Task<bool> HasTableAsync(CancellationToken cancellationToken) =>
        sql.QueryAsync(new ObjectExistsQuery(AccessRegistry.Sessions, SqlObjectKind.Table), cancellationToken: cancellationToken);
}

/// <summary>Someone who is signed in.</summary>
/// <param name="UserName">The user whose session it is.</param>
/// <param name="Role">What the user may do in this session: the role they had when it began.</param>
/// <param name="MustChangePassword">Whether the session is for nothing but giving the user another password.</param>
/// <param name="CreatedAt">When the session began.</param>
/// <param name="LastSeenAt">When the session was last used, to within a few minutes.</param>
public sealed record UserSession(
    string UserName, UserRole Role, bool MustChangePassword, DateTimeOffset CreatedAt, DateTimeOffset LastSeenAt);
