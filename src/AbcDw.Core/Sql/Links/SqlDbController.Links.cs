namespace AbcDw;

// Links to other servers.
public abstract partial class SqlDbController
{
    /// <summary>
    /// Whether this database can make links of the kind, and read the constraints and indexes
    /// at the other end of one, and why not when it cannot.
    /// </summary>
    protected abstract Task<SqlLinkKindState> GetLinkKindStateAsync(SqlLinkKind kind, CancellationToken cancellationToken);

    /// <summary>
    /// Installs what the state of a kind says is missing and
    /// <see cref="SqlLinkAvailability.CanBeEnabled"/>, and nothing else. It is called only
    /// with a state that says so of something.
    /// </summary>
    protected abstract Task InstallLinkKindAsync(SqlLinkKindState state, CancellationToken cancellationToken);

    /// <summary>
    /// Reads a link as the database has it, or null when there is none of that name. The
    /// answer never holds the password, however the engine keeps it.
    /// </summary>
    protected abstract Task<SqlLink?> ReadLinkAsync(string name, CancellationToken cancellationToken);

    /// <summary>
    /// Makes a link. It is called inside a transaction, with a link that passed
    /// <see cref="SqlLinkRules"/>, of a kind that is available, under a name that is free.
    /// </summary>
    /// <remarks>
    /// The password must reach the database apart from the text of every statement, so that
    /// it is in nothing the database logs or remembers of the statements it ran. An engine
    /// that cannot make sure of that refuses with <see cref="InvalidOperationException"/>.
    /// </remarks>
    protected abstract Task AddLinkAsync(SqlLink link, SqlSecret password, CancellationToken cancellationToken);

    /// <summary>
    /// Changes a link that exists to go where the given one goes, and gives it a new password
    /// when there is one. It is called inside a transaction, and what
    /// <see cref="AddLinkAsync"/> says about the password holds here too.
    /// </summary>
    protected abstract Task ChangeLinkAsync(SqlLink link, SqlSecret? password, CancellationToken cancellationToken);

    /// <summary>
    /// Drops a link when it exists, with everything the database kept for it. Returns false,
    /// having dropped nothing, when something still reads through the link.
    /// </summary>
    protected abstract Task<bool> TryRemoveLinkAsync(string name, CancellationToken cancellationToken);

    /// <summary>
    /// Reaches through a link and reports what it found. It is called inside a transaction,
    /// which it leaves as it found it and fit to go on, whatever the other server did.
    /// </summary>
    protected abstract Task<SqlLinkTest> ReachThroughLinkAsync(SqlLink link, CancellationToken cancellationToken);

    private async Task<IReadOnlyList<SqlLinkKindState>> GetLinkKindsAsync(CancellationToken cancellationToken)
    {
        var states = new List<SqlLinkKindState>();
        foreach (var kind in Enum.GetValues<SqlLinkKind>())
        {
            states.Add(await GetLinkKindStateAsync(kind, cancellationToken));
        }

        return states;
    }

    private async Task EnableLinkKindAsync(SqlLinkKind kind, CancellationToken cancellationToken)
    {
        var state = await GetLinkKindStateAsync(Known(kind), cancellationToken);
        if (state.Availability == SqlLinkAvailability.NotAvailable)
        {
            throw new InvalidOperationException(
                $"Links to {SqlLinkRules.Describe(kind)} cannot be enabled here. {state.Reason}");
        }

        // What reading constraints and indexes needs is installed with the rest when it can
        // be. When it cannot, links are still made, and the state goes on saying what is missing.
        if (state.Availability == SqlLinkAvailability.CanBeEnabled
            || state.Definitions == SqlLinkAvailability.CanBeEnabled)
        {
            await InstallLinkKindAsync(state, cancellationToken);
        }
    }

    private async Task<SqlLink?> GetLinkAsync(string name, CancellationToken cancellationToken)
    {
        SqlLinkRules.CheckName(name);
        return await ReadLinkAsync(name, cancellationToken);
    }

    private async Task CreateLinkAsync(CreateLinkCommand command, CancellationToken cancellationToken)
    {
        SqlLinkRules.Check(command.Link);
        SqlLinkRules.CheckPassword(command.Password);
        await InTransactionAsync(
            async () =>
            {
                var state = await GetLinkKindStateAsync(command.Link.Kind, cancellationToken);
                if (state.Availability != SqlLinkAvailability.Available)
                {
                    throw new InvalidOperationException(
                        $"A link to {SqlLinkRules.Describe(command.Link.Kind)} cannot be made here. {state.Reason}");
                }

                state.CheckEncryption(command.Link);

                if (await ReadLinkAsync(command.Link.Name, cancellationToken) is not null)
                {
                    throw new InvalidOperationException($"Link {command.Link.Name} already exists.");
                }

                await AddLinkAsync(command.Link, command.Password, cancellationToken);
            },
            cancellationToken);
    }

    private async Task AlterLinkAsync(AlterLinkCommand command, CancellationToken cancellationToken)
    {
        SqlLinkRules.Check(command.Link);
        if (command.Password is not null)
        {
            SqlLinkRules.CheckPassword(command.Password);
        }

        await InTransactionAsync(
            async () =>
            {
                var current = await ReadLinkAsync(command.Link.Name, cancellationToken)
                    ?? throw new InvalidOperationException($"Link {command.Link.Name} does not exist.");
                if (current.Kind != command.Link.Kind)
                {
                    throw new InvalidOperationException(
                        $"Link {command.Link.Name} goes to {SqlLinkRules.Describe(current.Kind)}, and cannot be " +
                        $"changed to go to {SqlLinkRules.Describe(command.Link.Kind)}.");
                }

                (await GetLinkKindStateAsync(command.Link.Kind, cancellationToken)).CheckEncryption(command.Link);

                await ChangeLinkAsync(command.Link, command.Password, cancellationToken);
            },
            cancellationToken);
    }

    private async Task DropLinkAsync(string name, CancellationToken cancellationToken)
    {
        SqlLinkRules.CheckName(name);
        if (!await TryRemoveLinkAsync(name, cancellationToken))
        {
            throw new InvalidOperationException(
                $"Link {name} cannot be dropped because something still reads through it.");
        }
    }

    private async Task<SqlLinkTest> TestLinkAsync(string name, CancellationToken cancellationToken)
    {
        SqlLinkRules.CheckName(name);
        SqlLinkTest? found = null;
        await InTransactionAsync(
            async () =>
            {
                var link = await ReadLinkAsync(name, cancellationToken)
                    ?? throw new InvalidOperationException($"Link {name} does not exist.");
                found = await ReachThroughLinkAsync(link, cancellationToken);
            },
            cancellationToken);
        return found!;
    }

    private static SqlLinkKind Known(SqlLinkKind kind) => Enum.IsDefined(kind)
        ? kind
        : throw new ArgumentException($"The kind of link '{kind}' is not known.");
}
