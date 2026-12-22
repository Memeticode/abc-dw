namespace AbcDw;

/// <summary>
/// Creates, changes, and removes the schedules of refreshes, and reads them, what was done to
/// each, and what came of the moments each was due.
/// </summary>
/// <remarks>
/// <para>
/// Every change is recorded with who made it, when, and why, with the schedule as it was from
/// then on. Whoever saves a schedule becomes its owner, as whom the runs it starts are
/// started. Saving a schedule as it already is changes nothing, and nobody's ownership.
/// </para>
/// <para>
/// A schedule names transformations that are registered when it is saved. One that is removed
/// afterwards is not kept from being removed: the schedule then starts nothing, and says why,
/// until it is changed.
/// </para>
/// <para>
/// This keeps schedules and starts no run. <see cref="DataRefreshScheduler"/> starts the runs
/// that are due, and records what came of each moment.
/// </para>
/// </remarks>
/// <param name="sql">The controller that reaches the deployment's database.</param>
/// <param name="clock">What tells the time, or null for the time it is.</param>
public sealed class DataRefreshScheduleController(ISqlDbController sql, TimeProvider? clock = null)
{
    private DateTimeOffset Now => (clock ?? TimeProvider.System).GetUtcNow();

    /// <summary>Reads the schedules, in order of their IDs.</summary>
    /// <exception cref="DatabaseNotSetUpException">A table that keeps the schedules is missing.</exception>
    public async Task<IReadOnlyList<DataRefreshSchedule>> ListAsync(
        SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await DataRefreshScheduleRegistry.RequireAsync(sql, context, cancellationToken);
        var rows = await RegistryRow.ReadAllAsync(
            sql, DataRefreshScheduleRegistry.Schedules, [], DataRefreshScheduleRegistry.ById, context, cancellationToken);
        return rows.Select(DataRefreshScheduleRegistry.ToSchedule).ToArray();
    }

    /// <summary>Reads one schedule, or null when there is none of that ID.</summary>
    /// <exception cref="DatabaseNotSetUpException">A table that keeps the schedules is missing.</exception>
    public async Task<DataRefreshSchedule?> FindAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await DataRefreshScheduleRegistry.RequireAsync(sql, context, cancellationToken);
        var rows = await RegistryRow.ReadAllAsync(
            sql, DataRefreshScheduleRegistry.Schedules, DataRefreshScheduleRegistry.ScheduleIs(id ?? ""), [], context, cancellationToken);
        return rows.Select(DataRefreshScheduleRegistry.ToSchedule).FirstOrDefault();
    }

    /// <summary>Reads what was done to a schedule, the latest first. Empty when there is no schedule of that ID.</summary>
    /// <exception cref="DatabaseNotSetUpException">A table that keeps the schedules is missing.</exception>
    public async Task<IReadOnlyList<DataRefreshScheduleChange>> GetChangesAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await DataRefreshScheduleRegistry.RequireAsync(sql, context, cancellationToken);
        var rows = await RegistryRow.ReadAllAsync(
            sql,
            DataRefreshScheduleRegistry.Changes,
            DataRefreshScheduleRegistry.Of(id ?? ""),
            DataRefreshScheduleRegistry.LatestFirst,
            context,
            cancellationToken);
        return rows.Select(DataRefreshScheduleRegistry.ToChange).ToArray();
    }

    /// <summary>
    /// Creates a schedule, which whoever creates it owns from then on.
    /// </summary>
    /// <param name="schedule">The schedule. Who it says owns it is not looked at.</param>
    /// <param name="context">Who is creating it and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="ArgumentException">The schedule breaks a rule that <see cref="DataRefreshSchedule.Check"/> checks.</exception>
    /// <exception cref="InvalidOperationException">There is a schedule of that ID already, or it names a transformation that is not registered.</exception>
    /// <exception cref="DatabaseNotSetUpException">A table that keeps the schedules is missing.</exception>
    public async Task CreateAsync(
        DataRefreshSchedule schedule, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanCreateAsync(schedule, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that create the schedule.</summary>
    public async Task<BatchCommand> PlanCreateAsync(
        DataRefreshSchedule schedule, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var owned = AsKept(schedule) with { Owner = context?.User };
        if (await FindAsync(owned.Id, context, cancellationToken) is not null)
        {
            throw new InvalidOperationException($"Schedule '{owned.Id}' already exists.");
        }

        await RequireTransformationsAsync(owned, context, cancellationToken);
        var now = Now;
        return new BatchCommand(
        [
            DataRefreshScheduleRegistry.Create(owned, now),
            DataRefreshScheduleRegistry.Record(new DataRefreshScheduleChange(
                1, DataRefreshScheduleChangeKind.Created, owned, now, context?.User, context?.Comment)),
        ]);
    }

    /// <summary>
    /// Changes a schedule: it becomes what is given, whole, and whoever changes it owns it from
    /// then on. Given as it already is, nothing is changed, and it keeps its owner.
    /// </summary>
    /// <param name="schedule">What the schedule of that ID is to be. Who it says owns it is not looked at.</param>
    /// <param name="context">Who is changing it and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="ArgumentException">The schedule breaks a rule that <see cref="DataRefreshSchedule.Check"/> checks.</exception>
    /// <exception cref="InvalidOperationException">There is no schedule of that ID, or it names a transformation that is not registered.</exception>
    /// <exception cref="DatabaseNotSetUpException">A table that keeps the schedules is missing.</exception>
    /// <exception cref="SqlBatchException">Another change to the schedule was recorded since it was read.</exception>
    public async Task ChangeAsync(
        DataRefreshSchedule schedule, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanChangeAsync(schedule, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that change the schedule, or none when it is that already.</summary>
    public async Task<BatchCommand> PlanChangeAsync(
        DataRefreshSchedule schedule, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var owned = AsKept(schedule) with { Owner = context?.User };
        var current = await FindAsync(owned.Id, context, cancellationToken)
            ?? throw new InvalidOperationException($"There is no schedule '{owned.Id}'.");
        if (current.SaysWhat(owned))
        {
            return new BatchCommand([]);
        }

        await RequireTransformationsAsync(owned, context, cancellationToken);
        var changes = await GetChangesAsync(owned.Id, context, cancellationToken);
        var now = Now;
        return new BatchCommand(
        [
            DataRefreshScheduleRegistry.Change(owned, now),
            DataRefreshScheduleRegistry.Record(new DataRefreshScheduleChange(
                (changes.FirstOrDefault()?.Sequence ?? 0) + 1,
                DataRefreshScheduleChangeKind.Changed,
                owned,
                now,
                context?.User,
                context?.Comment)),
        ]);
    }

    /// <summary>
    /// Removes a schedule, with the record of what was done to it and of the moments it was
    /// due. The runs it started stay, and keep saying that they were scheduled.
    /// </summary>
    /// <exception cref="InvalidOperationException">There is no schedule of that ID.</exception>
    /// <exception cref="DatabaseNotSetUpException">A table that keeps the schedules is missing.</exception>
    public async Task RemoveAsync(string id, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanRemoveAsync(id, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that remove the schedule.</summary>
    public async Task<BatchCommand> PlanRemoveAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        if (await FindAsync(id, context, cancellationToken) is null)
        {
            throw new InvalidOperationException($"There is no schedule '{id}'.");
        }

        return new BatchCommand([DataRefreshScheduleRegistry.Remove(id)]);
    }

    /// <summary>
    /// Reads what came of the moments a schedule was due, the latest first, at most so many of
    /// them. Empty when there is no schedule of that ID, or none of its moments has come.
    /// </summary>
    /// <exception cref="DatabaseNotSetUpException">A table that keeps the schedules is missing.</exception>
    public async Task<IReadOnlyList<DataRefreshScheduleOccurrence>> ListOccurrencesAsync(
        string id, int limit = 50, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await DataRefreshScheduleRegistry.RequireAsync(sql, context, cancellationToken);
        var page = await sql.QueryAsync(
            new GetRowsQuery(DataRefreshScheduleRegistry.Occurrences, limit, 0)
            {
                Filters = DataRefreshScheduleRegistry.Of(id ?? ""),
                Sorts = DataRefreshScheduleRegistry.LatestDueFirst,
            },
            context,
            cancellationToken);
        return page.Rows.Select(row => DataRefreshScheduleRegistry.ToOccurrence(new RegistryRow(page.Columns, row))).ToArray();
    }

    /// <summary>
    /// Records what came of a moment a schedule was due. A moment is recorded once: recording
    /// one that is recorded already fails, and changes nothing.
    /// </summary>
    /// <exception cref="DatabaseNotSetUpException">A table that keeps the schedules is missing.</exception>
    public async Task RecordAsync(
        DataRefreshScheduleOccurrence occurrence, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(occurrence);
        await DataRefreshScheduleRegistry.RequireAsync(sql, context, cancellationToken);
        await sql.ExecuteAsync(DataRefreshScheduleRegistry.Record(occurrence), context, cancellationToken);
    }

    /// <summary>
    /// Makes what is recorded of a moment that waits what came of it since, such as that it was
    /// skipped because its next moment came. A moment that is recorded as anything else stays that.
    /// </summary>
    /// <exception cref="InvalidOperationException">The moment is not recorded, or no longer waits.</exception>
    /// <exception cref="DatabaseNotSetUpException">A table that keeps the schedules is missing.</exception>
    public async Task ChangeAsync(
        DataRefreshScheduleOccurrence occurrence, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(occurrence);
        await DataRefreshScheduleRegistry.RequireAsync(sql, context, cancellationToken);
        await sql.ExecuteAsync(DataRefreshScheduleRegistry.Change(occurrence), context, cancellationToken);
    }

    /// <summary>
    /// The schedule as it is kept, once it is found to keep its rules: its cron expression
    /// with one space between its fields.
    /// </summary>
    private static DataRefreshSchedule AsKept(DataRefreshSchedule schedule)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        schedule.Check();
        return schedule with
        {
            Cron = CronExpression.Parse(schedule.Cron).Text,
            TransformationIds = schedule.TransformationIds.ToArray(),
        };
    }

    private async Task RequireTransformationsAsync(
        DataRefreshSchedule schedule, SqlContext? context, CancellationToken cancellationToken)
    {
        var transformations = new DataTransformationController(sql);
        foreach (var id in schedule.TransformationIds)
        {
            if (await transformations.GetAsync(id, context, cancellationToken) is null)
            {
                throw new InvalidOperationException($"There is no transformation '{id}'.");
            }
        }
    }
}
