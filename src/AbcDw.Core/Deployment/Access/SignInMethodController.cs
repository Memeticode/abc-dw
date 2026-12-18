namespace AbcDw;

/// <summary>
/// Reads and changes the ways of signing in to a deployment besides the password AbcDw keeps:
/// its <see cref="SignInMethod">sign-in methods</see>.
/// </summary>
/// <remarks>
/// <para>
/// The methods are kept in the deployment's database, in a table that setting the database up
/// creates. A database that was set up before they were kept has none, and goes on letting
/// its users in with their passwords: which methods are offered is asked of any database.
/// </para>
/// <para>
/// A method that users sign in with is not taken away, since they would be left with no way
/// in. It can be kept and not offered. Whoever came in through a method is signed out when it
/// stops being offered, and when who it lets in changes, so that what it says now holds from
/// that moment on. An administrator who signs in with a method does not stop it from being
/// offered themselves, which would leave them with no way back in. A change is one
/// <see cref="BatchCommand"/>, which the methods named Plan return without running it.
/// </para>
/// </remarks>
public sealed class SignInMethodController(ISqlDbController sql)
{
    /// <summary>The methods, by ID.</summary>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps sign-in methods is missing.</exception>
    public async Task<IReadOnlyList<SignInMethod>> ListAsync(
        SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await ReadAsync([], context, cancellationToken);

    /// <summary>
    /// The methods that are offered to someone who is about to sign in, by ID. None in a
    /// database that does not keep methods yet.
    /// </summary>
    public async Task<IReadOnlyList<SignInMethod>> ListOfferedAsync(CancellationToken cancellationToken = default) =>
        await IsKeptAsync(cancellationToken)
            ? (await ReadAsync([], null, cancellationToken)).Where(method => method.IsEnabled).ToArray()
            : [];

    /// <summary>The method of an ID, or null when there is none, as in a database that does not keep methods yet.</summary>
    public async Task<SignInMethod?> FindAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        IsId(id) && await IsKeptAsync(cancellationToken)
            ? (await ReadAsync(AccessRegistry.MethodIs(id), context, cancellationToken)).FirstOrDefault()
            : null;

    /// <summary>The method of an ID.</summary>
    /// <exception cref="InvalidOperationException">There is no method of that ID.</exception>
    public async Task<SignInMethod> GetAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await FindAsync(id, context, cancellationToken)
        ?? throw new InvalidOperationException($"There is no sign-in method '{id}'.");

    /// <summary>Adds a method.</summary>
    /// <exception cref="ArgumentException">The method breaks a rule of <see cref="SignInMethod"/>.</exception>
    /// <exception cref="InvalidOperationException">There is a method of that ID already.</exception>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps sign-in methods is missing.</exception>
    public async Task AddAsync(SignInMethod method, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanAddAsync(method, context, cancellationToken), context, cancellationToken);

    /// <summary>The command that adds the method.</summary>
    public async Task<BatchCommand> PlanAddAsync(
        SignInMethod method, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(method);
        var added = method.Checked();
        if ((await ReadAsync(AccessRegistry.MethodIs(added.Id), context, cancellationToken)).Count > 0)
        {
            throw new InvalidOperationException($"There is a sign-in method '{added.Id}' already.");
        }

        var now = DateTimeOffset.UtcNow;
        return new BatchCommand(
        [
            AccessRegistry.Add(added with { CreatedAt = now, CreatedBy = context?.User, ChangedAt = now, ChangedBy = context?.User }),
        ]);
    }

    /// <summary>
    /// Changes a method: its name, whether it is offered, its secret, what its kind needs, who
    /// it lets in, and for how long. Its ID and its kind stay. Giving it what it has already
    /// does nothing. A method that stops being offered ends the sessions of the users who sign
    /// in with it. So does one that lets in others than before, or gives other roles, but for
    /// the session of whoever makes the change, who can then still put right what they said.
    /// </summary>
    /// <exception cref="ArgumentException">The method breaks a rule of <see cref="SignInMethod"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// There is no method of that ID, it is of another kind, or whoever makes the change signs
    /// in with it and would stop it from being offered.
    /// </exception>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps sign-in methods is missing.</exception>
    public async Task ChangeAsync(SignInMethod method, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanChangeAsync(method, context, cancellationToken), context, cancellationToken);

    /// <summary>The command that changes the method, or none when it is that already.</summary>
    public async Task<BatchCommand> PlanChangeAsync(
        SignInMethod method, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(method);
        var asked = method.Checked();
        var current = (await ReadAsync(AccessRegistry.MethodIs(asked.Id), context, cancellationToken)).FirstOrDefault()
            ?? throw new InvalidOperationException($"There is no sign-in method '{asked.Id}'.");
        if (asked.Kind != current.Kind)
        {
            throw new InvalidOperationException(
                $"Sign-in method '{asked.Id}' is of the kind {current.Kind}, which it keeps. A method of another kind " +
                "is another method.");
        }

        var changed = current with
        {
            Name = asked.Name,
            IsEnabled = asked.IsEnabled,
            Secret = asked.Secret,
            OpenIdConnect = asked.OpenIdConnect,
            ActiveDirectory = asked.ActiveDirectory,
            WhoGetsIn = asked.WhoGetsIn,
            GroupRoles = asked.GroupRoles,
            SessionHours = asked.SessionHours,
        };
        if (changed == current)
        {
            return new BatchCommand([]);
        }

        var stopsBeingOffered = current.IsEnabled && !changed.IsEnabled;
        var letsInOthers = changed.WhoGetsIn != current.WhoGetsIn
            || !changed.GroupRoles.SequenceEqual(current.GroupRoles)
            || changed.OpenIdConnect?.GroupClaim != current.OpenIdConnect?.GroupClaim;
        var users = stopsBeingOffered || letsInOthers
            ? (await new ProviderSignIn(sql).ListAsync(context, cancellationToken))
                .Where(identity => identity.MethodId == current.Id)
                .Select(identity => identity.UserName)
                .ToArray()
            : [];
        if (stopsBeingOffered && context?.User is { } changer && users.Contains(changer))
        {
            throw new InvalidOperationException(
                $"You sign in with sign-in method '{current.Id}' yourself, so you would be signed out with no way back " +
                "in. An administrator who signs in another way can stop offering it.");
        }

        // A method that is no longer offered lets nobody stay in who came in through it. One
        // that lets in others than before has everyone come through its provider again, but
        // for whoever says so, who would otherwise find out too late what they said.
        var signedOut = users
            .Where(user => stopsBeingOffered || user != context?.User)
            .Select(AccessRegistry.EndAllOf);
        return new BatchCommand(
        [
            .. signedOut,
            AccessRegistry.Change(changed with { ChangedAt = DateTimeOffset.UtcNow, ChangedBy = context?.User }),
        ]);
    }

    /// <summary>Takes a method away, which no user may still sign in with.</summary>
    /// <exception cref="InvalidOperationException">There is no method of that ID, or users sign in with it.</exception>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps sign-in methods is missing.</exception>
    public async Task RemoveAsync(string id, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanRemoveAsync(id, context, cancellationToken), context, cancellationToken);

    /// <summary>The command that takes the method away.</summary>
    public async Task<BatchCommand> PlanRemoveAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        if (!IsId(id) || (await ReadAsync(AccessRegistry.MethodIs(id), context, cancellationToken)).Count == 0)
        {
            throw new InvalidOperationException($"There is no sign-in method '{id}'.");
        }

        var users = (await new ProviderSignIn(sql).ListAsync(context, cancellationToken))
            .Where(identity => identity.MethodId == id)
            .Select(identity => identity.UserName)
            .ToArray();
        if (users.Length > 0)
        {
            throw new InvalidOperationException(
                $"{(users.Length == 1 ? $"User '{users[0]}' signs" : $"{users.Length} users sign")} in with sign-in " +
                $"method '{id}', and would be left with no way in. Give {(users.Length == 1 ? "them" : "each")} " +
                "another way to sign in first, or keep the method and stop offering it.");
        }

        return new BatchCommand([AccessRegistry.RemoveMethod(id)]);
    }

    private static bool IsId(string? id) =>
        !string.IsNullOrEmpty(id) && id.Length <= SignInMethod.MaxIdLength && id.All(character => character is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_');

    private Task<bool> IsKeptAsync(CancellationToken cancellationToken) =>
        sql.QueryAsync(new ObjectExistsQuery(AccessRegistry.SignInMethods, SqlObjectKind.Table), cancellationToken: cancellationToken);

    private async Task<List<SignInMethod>> ReadAsync(
        IReadOnlyList<SqlFilter> filters, SqlContext? context, CancellationToken cancellationToken)
    {
        await AccessRegistry.RequireAsync(sql, AccessRegistry.SignInMethods, context, cancellationToken);
        var rows = await RegistryRow.ReadAllAsync(
            sql, AccessRegistry.SignInMethods, filters, AccessRegistry.ById, context, cancellationToken);
        return rows.Select(AccessRegistry.ToMethod).ToList();
    }
}
