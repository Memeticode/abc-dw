namespace AbcDw;

/// <summary>
/// Reads and changes who may sign in to a deployment and what each may do: its
/// <see cref="User">users</see>.
/// </summary>
/// <remarks>
/// <para>
/// The users are kept in the deployment's database, in a table that setting the database up
/// creates. Until then there are none.
/// </para>
/// <para>
/// A deployment is not left without anyone who can change it: the last administrator who
/// may sign in keeps that role, stays enabled, and is not taken away. What a user may do is
/// part of their session, so a change to it ends the sessions they have, and they sign in
/// again to what they may do now.
/// </para>
/// <para>
/// A change is one <see cref="BatchCommand"/>, which the methods named Plan return without
/// running it.
/// </para>
/// </remarks>
public sealed class UserController(ISqlDbController sql)
{
    /// <summary>The users, by name.</summary>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps users is missing.</exception>
    public async Task<IReadOnlyList<User>> ListAsync(
        SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await ReadAsync([], context, cancellationToken);

    /// <summary>The user of a name, or null when there is none.</summary>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps users is missing.</exception>
    public async Task<User?> FindAsync(
        string name, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        UserRules.IsName(name)
            ? (await ReadAsync(AccessRegistry.UserIs(name), context, cancellationToken)).FirstOrDefault()
            : null;

    /// <summary>The user of a name.</summary>
    /// <exception cref="InvalidOperationException">There is no user of that name.</exception>
    public async Task<User> GetAsync(
        string name, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await FindAsync(name, context, cancellationToken)
        ?? throw new InvalidOperationException($"There is no user named '{name}'.");

    /// <summary>
    /// Whether the deployment has an administrator who may sign in. One that has none, as a
    /// new one has none, is first given one by whoever runs it. A database that was not set
    /// up has none.
    /// </summary>
    public async Task<bool> HasAdministratorAsync(
        SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        try
        {
            return (await ListAsync(context, cancellationToken)).Any(IsActingAdministrator);
        }
        catch (DatabaseNotSetUpException)
        {
            return false;
        }
    }

    /// <summary>Adds a user, who may sign in once they have something to sign in with.</summary>
    /// <exception cref="ArgumentException">The name breaks a rule of <see cref="UserRules"/>.</exception>
    /// <exception cref="InvalidOperationException">There is a user of that name already.</exception>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps users is missing.</exception>
    public async Task AddAsync(
        string name, UserRole role, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanAddAsync(name, role, context, cancellationToken), context, cancellationToken);

    /// <summary>The command that adds the user.</summary>
    public async Task<BatchCommand> PlanAddAsync(
        string name, UserRole role, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        UserRules.CheckName(name);
        CheckRole(role);
        if (await FindAsync(name, context, cancellationToken) is not null)
        {
            throw new InvalidOperationException($"There is a user named '{name}' already.");
        }

        var now = DateTimeOffset.UtcNow;
        return new BatchCommand([AccessRegistry.Add(new User(name, role, true, now, context?.User, now, context?.User))]);
    }

    /// <summary>
    /// Gives a user another role, or lets them sign in or not, and ends the sessions they
    /// have. Giving them what they have already does nothing.
    /// </summary>
    /// <param name="name">The user.</param>
    /// <param name="role">The role the user is to have.</param>
    /// <param name="isEnabled">Whether the user may sign in.</param>
    /// <param name="context">Who is making the change, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="InvalidOperationException">
    /// There is no user of that name, the change would leave the deployment without an
    /// administrator who may sign in, or it would make an administrator of a user who signs in
    /// with a token.
    /// </exception>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps users is missing.</exception>
    public async Task ChangeAsync(
        string name, UserRole role, bool isEnabled, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(
            await PlanChangeAsync(name, role, isEnabled, context, cancellationToken), context, cancellationToken);

    /// <summary>The command that changes the user, or none when they are that already.</summary>
    public async Task<BatchCommand> PlanChangeAsync(
        string name, UserRole role, bool isEnabled, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        CheckRole(role);
        var users = await ListAsync(context, cancellationToken);
        var user = users.FirstOrDefault(each => each.Name == name)
            ?? throw new InvalidOperationException($"There is no user named '{name}'.");
        if (user.Role == role && user.IsEnabled == isEnabled)
        {
            return new BatchCommand([]);
        }

        // No token is taken for an administrator, so a user a system signs in as is not made one.
        if (role == UserRole.Administrator && user.Role != role)
        {
            await new UserTokens(sql).RequireNoneAsync(name, "made an administrator", context, cancellationToken);
        }

        var changed = user with { Role = role, IsEnabled = isEnabled, ChangedAt = DateTimeOffset.UtcNow, ChangedBy = context?.User };
        if (IsActingAdministrator(user) && !IsActingAdministrator(changed) && IsTheOnlyOne(user, users))
        {
            throw new InvalidOperationException(
                $"User '{name}' is the only administrator who may sign in, so they stay one. Make someone else an " +
                "administrator first.");
        }

        return new BatchCommand([AccessRegistry.EndAllOf(name), AccessRegistry.Change(changed)]);
    }

    /// <summary>
    /// Takes a user away, with what they sign in with, the tokens of one a system signs in
    /// as, the sessions they have, and the chats they had with the agent. What they did stays
    /// recorded under their name.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// There is no user of that name, or they are the only administrator who may sign in.
    /// </exception>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps users is missing.</exception>
    public async Task RemoveAsync(string name, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanRemoveAsync(name, context, cancellationToken), context, cancellationToken);

    /// <summary>The command that takes the user away.</summary>
    public async Task<BatchCommand> PlanRemoveAsync(
        string name, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var users = await ListAsync(context, cancellationToken);
        var user = users.FirstOrDefault(each => each.Name == name)
            ?? throw new InvalidOperationException($"There is no user named '{name}'.");
        if (IsActingAdministrator(user) && IsTheOnlyOne(user, users))
        {
            throw new InvalidOperationException(
                $"User '{name}' is the only administrator who may sign in, so they stay. Make someone else an " +
                "administrator first.");
        }

        // Who they are to a provider goes with them, in a database that keeps that.
        var identitiesAreKept = await sql.QueryAsync(
            new ObjectExistsQuery(AccessRegistry.Identities, SqlObjectKind.Table), context, cancellationToken);

        // So do the tokens a system signed in with as them.
        var tokensAreKept = await sql.QueryAsync(
            new ObjectExistsQuery(AccessRegistry.Tokens, SqlObjectKind.Table), context, cancellationToken);

        // So do the chats they had with the agent, which are theirs alone: a user who is added
        // under the same name later starts with none.
        var chatsAreKept = await sql.QueryAsync(
            new ObjectExistsQuery(AgentRegistry.Chats, SqlObjectKind.Table), context, cancellationToken);
        return new BatchCommand(
        [
            AccessRegistry.EndAllOf(name),
            AccessRegistry.ForgetPassword(name),
            .. identitiesAreKept ? [AccessRegistry.ForgetIdentitiesOf(name)] : Array.Empty<ISqlCommand>(),
            .. tokensAreKept ? [AccessRegistry.RevokeAllOf(name)] : Array.Empty<ISqlCommand>(),
            .. chatsAreKept ? [AgentRegistry.RemoveAllOf(name)] : Array.Empty<ISqlCommand>(),
            AccessRegistry.Remove(name),
        ]);
    }

    /// <summary>Whether a user is an administrator who may sign in.</summary>
    internal static bool IsActingAdministrator(User user) => user is { Role: UserRole.Administrator, IsEnabled: true };

    /// <summary>Whether no other user is an administrator who may sign in.</summary>
    internal static bool IsTheOnlyOne(User administrator, IReadOnlyList<User> users) =>
        !users.Any(other => other.Name != administrator.Name && IsActingAdministrator(other));

    private static void CheckRole(UserRole role)
    {
        if (!Enum.IsDefined(role))
        {
            throw new ArgumentException($"There is no role '{role}'.");
        }
    }

    private async Task<List<User>> ReadAsync(
        IReadOnlyList<SqlFilter> filters, SqlContext? context, CancellationToken cancellationToken)
    {
        await AccessRegistry.RequireAsync(sql, AccessRegistry.Users, context, cancellationToken);
        var rows = await RegistryRow.ReadAllAsync(
            sql, AccessRegistry.Users, filters, AccessRegistry.ByName, context, cancellationToken);
        return rows.Select(AccessRegistry.ToUser).ToList();
    }
}
