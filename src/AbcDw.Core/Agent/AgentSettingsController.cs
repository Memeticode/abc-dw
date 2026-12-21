namespace AbcDw;

/// <summary>
/// Reads and changes whether a deployment offers its users an agent and which provider
/// answers for it: its <see cref="AgentSettings"/>.
/// </summary>
/// <remarks>
/// <para>
/// The settings are kept in the deployment's database, every revision of them with who made
/// it, when, and why, in a table that setting the database up creates. A database that was
/// set up before they were kept offers no agent, and goes on doing what it did: whether an
/// agent is offered is asked of any database.
/// </para>
/// <para>
/// A change is one <see cref="BatchCommand"/>, which <see cref="PlanSetAsync"/> returns
/// without running it, for use with <see cref="PreviewBatchQuery"/>.
/// </para>
/// </remarks>
public sealed class AgentSettingsController(ISqlDbController sql)
{
    /// <summary>
    /// Reads what the deployment is set to now: what its latest revision says, or
    /// <see cref="AgentSettings.None"/> when it has not been given any.
    /// </summary>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps the settings is missing.</exception>
    public async Task<AgentSettings> GetAsync(
        SqlContext? context = null, CancellationToken cancellationToken = default) =>
        (await GetRevisionsAsync(context, cancellationToken)).FirstOrDefault()?.Settings ?? AgentSettings.None;

    /// <summary>
    /// The settings of the agent the deployment offers its users, or null when it offers
    /// none: one that says so, one that was given no settings, and a database that does not
    /// keep them yet, or lacks a table that chats with the agent are kept in.
    /// </summary>
    public async Task<AgentSettings?> FindOfferedAsync(CancellationToken cancellationToken = default)
    {
        foreach (var table in AgentRegistry.Tables)
        {
            if (!await sql.QueryAsync(new ObjectExistsQuery(table.Name, SqlObjectKind.Table), cancellationToken: cancellationToken))
            {
                return null;
            }
        }

        return await GetAsync(cancellationToken: cancellationToken) is { IsEnabled: true } settings ? settings : null;
    }

    /// <summary>
    /// Reads every revision of the settings, the latest first. Empty for a deployment that
    /// has not been given any.
    /// </summary>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps the settings is missing.</exception>
    public async Task<IReadOnlyList<AgentSettingsRevision>> GetRevisionsAsync(
        SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await AgentRegistry.RequireAsync(sql, AgentRegistry.Settings, context, cancellationToken);
        var rows = await RegistryRow.ReadAllAsync(
            sql, AgentRegistry.Settings, [], AgentRegistry.LatestFirst, context, cancellationToken);
        return rows.Select(AgentRegistry.ToRevision).ToArray();
    }

    /// <summary>
    /// Gives the deployment other settings in place of the ones it has, as their next
    /// revision. Giving it what it says already does nothing, and is no revision.
    /// </summary>
    /// <param name="settings">
    /// What the deployment is to say of its agent from now on, all of it: what is left out of
    /// it is taken away.
    /// </param>
    /// <param name="context">Who is making the change and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="ArgumentException">The settings break a rule that <see cref="AgentSettings.Check"/> checks.</exception>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps the settings is missing.</exception>
    /// <exception cref="SqlBatchException">Another change to the settings was recorded since they were read.</exception>
    public async Task SetAsync(
        AgentSettings settings, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanSetAsync(settings, context, cancellationToken), context, cancellationToken);

    /// <summary>The command that gives the deployment the settings, or none when it says that already.</summary>
    public async Task<BatchCommand> PlanSetAsync(
        AgentSettings settings, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Check();
        var revisions = await GetRevisionsAsync(context, cancellationToken);
        var current = revisions.FirstOrDefault()?.Settings ?? AgentSettings.None;
        if (current == settings)
        {
            return new BatchCommand([]);
        }

        return new BatchCommand(
        [
            AgentRegistry.Record(new AgentSettingsRevision(
                (revisions.FirstOrDefault()?.Revision ?? 0) + 1,
                settings,
                DateTimeOffset.UtcNow,
                context?.User,
                context?.Comment)),
        ]);
    }
}
