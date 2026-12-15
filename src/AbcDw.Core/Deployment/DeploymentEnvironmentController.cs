namespace AbcDw;

/// <summary>
/// Reads and changes what a deployment calls itself: its <see cref="DeploymentEnvironment"/>.
/// </summary>
/// <remarks>
/// <para>
/// The environment is kept in the deployment's database, every revision of it with who made
/// it, when, and why, in a table that setting the database up creates. Until then there is
/// nothing to read it from, and it cannot be changed.
/// </para>
/// <para>
/// A change is one <see cref="BatchCommand"/>, which <see cref="PlanSetAsync"/> returns
/// without running it, for use with <see cref="PreviewBatchQuery"/>.
/// </para>
/// </remarks>
public sealed class DeploymentEnvironmentController(ISqlDbController sql)
{
    /// <summary>
    /// Reads what the deployment calls itself now: what its latest revision says, or
    /// <see cref="DeploymentEnvironment.None"/> when it has not been given any.
    /// </summary>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps the environment is missing.</exception>
    public async Task<DeploymentEnvironment> GetAsync(
        SqlContext? context = null, CancellationToken cancellationToken = default) =>
        (await GetRevisionsAsync(context, cancellationToken)).FirstOrDefault()?.Environment ?? DeploymentEnvironment.None;

    /// <summary>
    /// Reads every revision of the environment, the latest first. Empty for a deployment that
    /// has not been given one.
    /// </summary>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps the environment is missing.</exception>
    public async Task<IReadOnlyList<DeploymentEnvironmentRevision>> GetRevisionsAsync(
        SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await DeploymentRegistry.RequireAsync(sql, DeploymentRegistry.Environments, context, cancellationToken);
        var rows = await RegistryRow.ReadAllAsync(
            sql, DeploymentRegistry.Environments, [], DeploymentRegistry.LatestFirst, context, cancellationToken);
        return rows.Select(DeploymentRegistry.ToRevision).ToArray();
    }

    /// <summary>
    /// Gives the deployment another environment in place of the one it has, as its next
    /// revision. Giving it what it says already does nothing, and is no revision.
    /// </summary>
    /// <param name="environment">
    /// What the deployment is to say of itself from now on, all of it: what is left out of it
    /// is taken away.
    /// </param>
    /// <param name="context">Who is making the change and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="ArgumentException">The environment breaks a rule that <see cref="DeploymentEnvironment.Check"/> checks.</exception>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps the environment is missing.</exception>
    /// <exception cref="SqlBatchException">Another change to the environment was recorded since it was read.</exception>
    public async Task SetAsync(
        DeploymentEnvironment environment, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanSetAsync(environment, context, cancellationToken), context, cancellationToken);

    /// <summary>The command that gives the deployment the environment, or none when it says that already.</summary>
    public async Task<BatchCommand> PlanSetAsync(
        DeploymentEnvironment environment, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(environment);
        environment.Check();
        var revisions = await GetRevisionsAsync(context, cancellationToken);
        var current = revisions.FirstOrDefault()?.Environment ?? DeploymentEnvironment.None;
        if (current == environment)
        {
            return new BatchCommand([]);
        }

        return new BatchCommand(
        [
            DeploymentRegistry.Record(new DeploymentEnvironmentRevision(
                (revisions.FirstOrDefault()?.Revision ?? 0) + 1,
                environment,
                DateTimeOffset.UtcNow,
                context?.User,
                context?.Comment)),
        ]);
    }
}
