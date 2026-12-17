namespace AbcDw;

/// <summary>
/// Signing in through a <see cref="SignInMethod"/>: one of the ways a <see cref="User"/>
/// proves who they are. It keeps who a user is to the provider of the method they sign in
/// with, and says whose proof it is, and whether they are let in, when a provider says who
/// signed in there.
/// </summary>
/// <remarks>
/// <para>
/// A user signs in one way: with a password, as <see cref="PasswordSignIn"/> keeps it, or
/// with one method. A user who signs in with a method has no password, and one who is given
/// a password signs in with no method any more.
/// </para>
/// <para>
/// A user is first told by what the provider calls them, and from then on by the ID the
/// provider knows them by for good: someone who is called otherwise at the provider later
/// stays the user they were, and someone else who is given their old name there does not
/// become them. So a provider never makes anyone a user who is one already under the same
/// name, such as one who signs in with a password.
/// </para>
/// <para>
/// Who is let in of those a provider vouches for is the method's to say, as
/// <see cref="WhoGetsIn"/> lists. Through a method that lets in those an administrator added,
/// nobody else comes in. Through one that lets in everyone, someone who comes for the first
/// time is made a user, as a consumer. Through one that lets in those with a role, the
/// provider's groups say who may do what: someone is made a user the first time they come,
/// has the role their groups give each time they sign in, and is not let in once their groups
/// give none. They are then signed out wherever they are signed in, and stay the user they
/// were: a group that is written otherwise in the method than the provider names it looks the
/// same as someone who is in none, so nothing is taken away on the strength of it. A user an
/// administrator keeps from signing in is let in through no method.
/// </para>
/// <para>
/// A deployment is not left without anyone who can change it: the only administrator who may
/// sign in stays one, and is let in, whatever a provider says of their groups, until there is
/// another. What a provider's word does to a user is recorded under the name of the method.
/// </para>
/// </remarks>
/// <param name="sql">The controller that reaches the deployment's database.</param>
/// <param name="clock">What tells the time, or null for the time it is.</param>
public sealed class ProviderSignIn(ISqlDbController sql, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>
    /// Who each user who signs in with a method is to its provider, by user. None in a
    /// database that was set up before this was kept, where everyone signs in with a password.
    /// </summary>
    public async Task<IReadOnlyList<UserIdentity>> ListAsync(
        SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await IsKeptAsync(cancellationToken) ? await ReadAsync([], context, cancellationToken) : [];

    /// <summary>Who a user is to the provider of the method they sign in with, or null when they sign in with none.</summary>
    public async Task<UserIdentity?> FindAsync(
        string userName, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        UserRules.IsName(userName) && await IsKeptAsync(cancellationToken)
            ? (await ReadAsync(AccessRegistry.IdentityOf(userName), context, cancellationToken)).FirstOrDefault()
            : null;

    /// <summary>
    /// Says that a user signs in with a method from now on, and what its provider calls them.
    /// The password they had is forgotten, the sessions they have end, and whoever the
    /// provider knew them as before is forgotten too, so that they are told by the name again
    /// when they next come.
    /// </summary>
    /// <param name="userName">The user.</param>
    /// <param name="methodId">The method they are to sign in with.</param>
    /// <param name="nameAtProvider">
    /// What the provider calls them, or null when that is their name as a user. Capitals and
    /// the blanks around it do not matter.
    /// </param>
    /// <param name="context">Who says so, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="ArgumentException">The name at the provider is longer than <see cref="UserIdentity.MaxNameAtProviderLength"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// There is no such user or no such method, or another user signs in with the method
    /// under that name.
    /// </exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that keep sign-in methods and identities are missing.</exception>
    public async Task ExpectAsync(
        string userName,
        string methodId,
        string? nameAtProvider = null,
        SqlContext? context = null,
        CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(
            await PlanExpectAsync(userName, methodId, nameAtProvider, userIsNew: false, context, cancellationToken),
            context,
            cancellationToken);

    /// <summary>The command that says the user signs in with the method.</summary>
    /// <param name="userName">The user.</param>
    /// <param name="methodId">The method they are to sign in with.</param>
    /// <param name="nameAtProvider">What the provider calls them, or null when that is their name as a user.</param>
    /// <param name="userIsNew">
    /// True when the command follows the one that adds the user in one batch, so that the
    /// user is not there yet to be looked for.
    /// </param>
    /// <param name="context">Who says so, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the planning.</param>
    public async Task<BatchCommand> PlanExpectAsync(
        string userName,
        string methodId,
        string? nameAtProvider,
        bool userIsNew,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        UserRules.CheckName(userName);
        var called = UserIdentity.NameAsGiven(string.IsNullOrWhiteSpace(nameAtProvider) ? userName : nameAtProvider);
        if (called.Length > UserIdentity.MaxNameAtProviderLength)
        {
            throw new ArgumentException(
                $"What a provider calls someone is at most {UserIdentity.MaxNameAtProviderLength} characters.");
        }

        await AccessRegistry.RequireAsync(sql, AccessRegistry.Identities, context, cancellationToken);
        var method = await new SignInMethodController(sql).GetAsync(methodId, context, cancellationToken);
        if (!userIsNew)
        {
            await new UserController(sql).GetAsync(userName, context, cancellationToken);
        }

        var taken = (await ReadAsync(AccessRegistry.CalledAt(method.Id, called), context, cancellationToken))
            .FirstOrDefault(identity => identity.UserName != userName);
        if (taken is not null)
        {
            throw new InvalidOperationException(
                $"User '{taken.UserName}' signs in with '{method.Id}' as '{called}' already. What a provider calls " +
                "someone is one user's.");
        }

        return new BatchCommand(
        [
            AccessRegistry.EndAllOf(userName),
            AccessRegistry.ForgetPassword(userName),
            AccessRegistry.ForgetIdentitiesOf(userName),
            AccessRegistry.Add(new UserIdentity(userName, method.Id, called, null, null, _clock.GetUtcNow(), context?.User)),
        ]);
    }

    /// <summary>
    /// The command that forgets that a user signs in with a method, as when they are given a
    /// password or taken away. None when they sign in with no method.
    /// </summary>
    public async Task<BatchCommand> PlanForgetAsync(
        string userName, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await FindAsync(userName, context, cancellationToken) is null
            ? new BatchCommand([])
            : new BatchCommand([AccessRegistry.EndAllOf(userName), AccessRegistry.ForgetIdentitiesOf(userName)]);

    /// <summary>
    /// Says whose proof it is when the provider of a method says who signed in there, and
    /// whether the method lets them in. It remembers the ID the provider knows them by when
    /// they come for the first time, makes them a user when the method lets in more than those
    /// an administrator added, and gives them the role their groups give when the method goes
    /// by those.
    /// </summary>
    /// <param name="method">The method whose provider said so.</param>
    /// <param name="subject">The ID the provider knows them by for good.</param>
    /// <param name="nameAtProvider">What the provider calls them now.</param>
    /// <param name="groups">
    /// The groups the provider says they are in, or null when it said nothing of groups. Only
    /// a method that lets in <see cref="WhoGetsIn.ThoseWithARole"/> looks at them.
    /// </param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <returns>The user, or why nobody is let in.</returns>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps identities is missing.</exception>
    public async Task<ProviderCheck> CheckAsync(
        SignInMethod method,
        string subject,
        string nameAtProvider,
        IReadOnlyCollection<string>? groups = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentException.ThrowIfNullOrEmpty(subject);
        var called = UserIdentity.NameAsGiven(nameAtProvider);
        if (subject.Length > UserIdentity.MaxSubjectLength || called.Length is 0 or > UserIdentity.MaxNameAtProviderLength)
        {
            return new ProviderCheck(null, ProviderRefusal.NotAdded, called);
        }

        var goesByRole = method.WhoGetsIn == WhoGetsIn.ThoseWithARole;
        var given = goesByRole ? method.RoleOf(groups ?? []) : null;

        // Known to the provider by this ID already: the same user, whatever they are called there now.
        var known = (await ReadAsync(AccessRegistry.KnownAs(method.Id, subject), null, cancellationToken)).FirstOrDefault();
        if (known is null)
        {
            // Come for the first time: told by what the provider calls them, when an administrator gave that.
            var expected = (await ReadAsync(AccessRegistry.CalledAt(method.Id, called), null, cancellationToken)).FirstOrDefault();
            if (expected is null)
            {
                var (made, refusal) = await MakeUserAsync(method, subject, called, given, cancellationToken);
                if (made is null)
                {
                    return new ProviderCheck(null, refusal, called);
                }

                known = made;
            }
            else if (expected.Subject is not null)
            {
                // The provider knows whoever came under this name before by another ID.
                return new ProviderCheck(null, ProviderRefusal.AnotherPerson, called);
            }
            else
            {
                if (await FindEnabledAsync(expected.UserName, cancellationToken) is null)
                {
                    return new ProviderCheck(null, ProviderRefusal.MayNotSignIn, called);
                }

                try
                {
                    await sql.ExecuteAsync(
                        AccessRegistry.Link(expected, subject, _clock.GetUtcNow()), cancellationToken: cancellationToken);
                }
                catch (InvalidOperationException)
                {
                    // Someone came under the name at the same moment. Whether that was the same one is told by the ID.
                    var first = (await ReadAsync(AccessRegistry.KnownAs(method.Id, subject), null, cancellationToken)).FirstOrDefault();
                    if (first is null)
                    {
                        return new ProviderCheck(null, ProviderRefusal.AnotherPerson, called);
                    }
                }

                known = expected;
            }
        }
        else if (known.NameAtProvider != called)
        {
            // Called otherwise at the provider now. A name that is someone else's here already stays theirs.
            var others = await ReadAsync(AccessRegistry.CalledAt(method.Id, called), null, cancellationToken);
            if (others.Count == 0)
            {
                await sql.ExecuteAsync(AccessRegistry.Rename(known, called), cancellationToken: cancellationToken);
            }
        }

        var controller = new UserController(sql);
        var users = await controller.ListAsync(cancellationToken: cancellationToken);
        if (users.FirstOrDefault(each => each.Name == known.UserName) is not { IsEnabled: true } user)
        {
            return new ProviderCheck(null, ProviderRefusal.MayNotSignIn, called);
        }

        // Where the provider's groups say who may do what, they say it each time someone comes.
        // Not of the only administrator who may sign in, who stays one until there is another.
        if (goesByRole && given != user.Role && !(UserController.IsActingAdministrator(user) && UserController.IsTheOnlyOne(user, users)))
        {
            if (given is not { } role)
            {
                // In none of the groups that give a role: not let in, and signed out wherever they are signed in.
                // The user they are is left as it was, since a group that is written otherwise here than the
                // provider names it looks the same.
                await sql.ExecuteAsync(AccessRegistry.EndAllOf(user.Name), cancellationToken: cancellationToken);
                return new ProviderCheck(null, ProviderRefusal.NoRole, called);
            }

            var by = ByThe(method);
            await sql.ExecuteAsync(
                await controller.PlanChangeAsync(user.Name, role, isEnabled: true, by, cancellationToken), by, cancellationToken);
            user = await controller.GetAsync(user.Name, cancellationToken: cancellationToken);
        }

        return new ProviderCheck(user, null, called);
    }

    /// <summary>
    /// Makes a user of someone who comes for the first time through a method that lets in more
    /// than those an administrator added: under what the provider calls them, known to the
    /// provider by its ID for them from the start.
    /// </summary>
    /// <returns>Who they are to the provider from now on, or why they were not made a user.</returns>
    private async Task<(UserIdentity? Made, ProviderRefusal? Refusal)> MakeUserAsync(
        SignInMethod method, string subject, string called, UserRole? given, CancellationToken cancellationToken)
    {
        if (method.WhoGetsIn == WhoGetsIn.ThoseAdded)
        {
            return (null, ProviderRefusal.NotAdded);
        }

        if (method.WhoGetsIn == WhoGetsIn.ThoseWithARole && given is null)
        {
            return (null, ProviderRefusal.NoRole);
        }

        // What the provider calls them is to be a name a user can have, and nobody's here yet:
        // a provider never takes over a user who is here already.
        if (!UserRules.IsName(called))
        {
            return (null, ProviderRefusal.NameUnusable);
        }

        var controller = new UserController(sql);
        if (await controller.FindAsync(called, cancellationToken: cancellationToken) is not null)
        {
            return (null, ProviderRefusal.NameTaken);
        }

        var by = ByThe(method);
        var now = _clock.GetUtcNow();
        var identity = new UserIdentity(called, method.Id, called, subject, now, now, by.User);
        try
        {
            await sql.ExecuteAsync(
                new BatchCommand(
                [
                    .. (await controller.PlanAddAsync(called, given ?? UserRole.Consumer, by, cancellationToken)).Commands,
                    AccessRegistry.Add(identity),
                ]),
                by,
                cancellationToken);
            return (identity, null);
        }
        catch (Exception taken) when (taken is SqlBatchException or InvalidOperationException and not DatabaseNotSetUpException)
        {
            // Someone was made a user under the name at the same moment. Whether that was the same one is told by the ID.
            var first = (await ReadAsync(AccessRegistry.KnownAs(method.Id, subject), null, cancellationToken)).FirstOrDefault();
            return first is null ? (null, ProviderRefusal.NameTaken) : (first, null);
        }
    }

    /// <summary>Who a change is recorded as made by when a provider's word made it: the method, which no user can be named as.</summary>
    private static SqlContext ByThe(SignInMethod method) => new() { User = $"sign-in method {method.Id}" };

    private async Task<User?> FindEnabledAsync(string userName, CancellationToken cancellationToken) =>
        await new UserController(sql).FindAsync(userName, cancellationToken: cancellationToken) is { IsEnabled: true } user
            ? user
            : null;

    private Task<bool> IsKeptAsync(CancellationToken cancellationToken) =>
        sql.QueryAsync(new ObjectExistsQuery(AccessRegistry.Identities, SqlObjectKind.Table), cancellationToken: cancellationToken);

    private async Task<List<UserIdentity>> ReadAsync(
        IReadOnlyList<SqlFilter> filters, SqlContext? context, CancellationToken cancellationToken)
    {
        await AccessRegistry.RequireAsync(sql, AccessRegistry.Identities, context, cancellationToken);
        var rows = await RegistryRow.ReadAllAsync(
            sql, AccessRegistry.Identities, filters, AccessRegistry.ByUser, context, cancellationToken);
        return rows.Select(AccessRegistry.ToIdentity).ToList();
    }
}

/// <summary>Who a user is to the provider of the method they sign in with.</summary>
/// <param name="UserName">The user.</param>
/// <param name="MethodId">The method they sign in with.</param>
/// <param name="NameAtProvider">
/// What the provider calls them, in lower case: as an administrator gave it, until they have
/// come through the provider, and as the provider last said it from then on.
/// </param>
/// <param name="Subject">
/// The ID the provider knows them by for good, or null until they have come through the
/// provider for the first time.
/// </param>
/// <param name="LinkedAt">When they first came through the provider, or null when they have not yet.</param>
/// <param name="CreatedAt">When it was said that they sign in with the method.</param>
/// <param name="CreatedBy">Who said so, when that is known: the method, for someone who was made a user when they first came.</param>
public sealed record UserIdentity(
    string UserName,
    string MethodId,
    string NameAtProvider,
    string? Subject,
    DateTimeOffset? LinkedAt,
    DateTimeOffset CreatedAt,
    string? CreatedBy)
{
    /// <summary>The longest name a provider can call someone by: the longest an address can be.</summary>
    public const int MaxNameAtProviderLength = 320;

    /// <summary>The longest ID a provider can know someone by.</summary>
    public const int MaxSubjectLength = 255;

    /// <summary>
    /// What a provider calls someone, as it is kept and compared: without the blanks around
    /// it and in lower case, so that two names never differ in capitals alone.
    /// </summary>
    public static string NameAsGiven(string? name) => (name ?? "").Trim().ToLowerInvariant();
}

/// <summary>Whose proof it was when a provider said who signed in there.</summary>
/// <param name="User">The user who is let in, or null when nobody is.</param>
/// <param name="Refusal">Why nobody is let in, or null when someone is.</param>
/// <param name="NameAtProvider">What the provider calls whoever signed in there, as it is compared.</param>
public sealed record ProviderCheck(User? User, ProviderRefusal? Refusal, string NameAtProvider);

/// <summary>Why someone who proved who they are to a provider is not let in.</summary>
public enum ProviderRefusal
{
    /// <summary>The method lets in those an administrator added, and no administrator said that someone the provider calls by that name signs in with it.</summary>
    NotAdded,

    /// <summary>They are a user who is kept and may not sign in.</summary>
    MayNotSignIn,

    /// <summary>The provider knows whoever came under that name before by another ID, so this is someone else, or the provider was set up again.</summary>
    AnotherPerson,

    /// <summary>The method lets in those the provider's groups give a role, and theirs give none.</summary>
    NoRole,

    /// <summary>
    /// They came for the first time, and there is a user here already under what the provider
    /// calls them: someone who signs in another way, whom a provider does not take over.
    /// </summary>
    NameTaken,

    /// <summary>They came for the first time, and what the provider calls them is nothing a user can be named here.</summary>
    NameUnusable,
}
