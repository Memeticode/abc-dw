using System.Globalization;

namespace AbcDw;

/// <summary>
/// Starts the refreshes that schedules say are due. It is looked through again and again, as a
/// host does: each look finds the moments that have come, records what came of each, and
/// starts a run where one can start.
/// </summary>
/// <remarks>
/// <para>
/// Of the moments a schedule was due at since it was last saved and since its last moment was
/// recorded, only the latest counts. It is recorded as waiting, and started as soon as a
/// refresh can start: at once, or when the refresh that is going on has ended. A moment that
/// still waits when the schedule's next one comes is skipped, and so is one that waits when
/// its schedule is saved: whoever saves a schedule says what it does from then on.
/// </para>
/// <para>
/// A moment that nobody was looking for when it was due, as when no host was up, is started
/// when it is found less than <see cref="MaxLate"/> late, and skipped otherwise. So is one
/// that was waiting when the host that watched it wait went away.
/// </para>
/// <para>
/// A run is started as the schedule's owner, and its comment says which schedule started it.
/// Whether the owner may still refresh is asked then: for one who is no longer a user, may no
/// longer sign in, or has been made a consumer, nothing is started, and the moment says why.
/// </para>
/// <para>
/// What is recorded of a moment and the run that is started for it are written together, and
/// only for a moment that still waits. So two hosts that look at the same time start one run.
/// One run runs at a time in a database, so a look starts one at most.
/// </para>
/// </remarks>
/// <param name="sql">The controller that reaches the deployment's database.</param>
/// <param name="clock">What tells the time, or null for the time it is.</param>
public sealed class DataRefreshScheduler(ISqlDbController sql, TimeProvider? clock = null)
{
    /// <summary>How late a moment that nobody was looking for when it was due can be found and still be started.</summary>
    public static TimeSpan MaxLate { get; } = TimeSpan.FromHours(1);

    /// <summary>How long after it was due a run can start without being called late.</summary>
    public static TimeSpan OnTime { get; } = TimeSpan.FromMinutes(1);

    /// <summary>How many of the moments of a schedule are kept, the latest of them. The runs they started are kept by rules of their own.</summary>
    public const int MomentsKept = 500;

    // The moments this scheduler has found waiting for a refresh to end, by schedule. A moment
    // it has watched wait is not late for want of anyone looking.
    private readonly Dictionary<string, DateTimeOffset> _watched = new(StringComparer.Ordinal);

    private DataRefreshScheduleController Schedules => new(sql, clock);

    /// <summary>
    /// Looks through the schedules once: records what came of the moments that have come, and
    /// starts the run of the first that can start.
    /// </summary>
    /// <returns>
    /// The run that was started, which the caller brings to its end with
    /// <see cref="StartedDataRefresh.CompleteAsync"/> and disposes. Null when none was.
    /// </returns>
    /// <exception cref="DatabaseNotSetUpException">A table that keeps schedules is missing.</exception>
    public async Task<StartedDataRefresh?> LookAsync(CancellationToken cancellationToken = default)
    {
        await DataRefreshScheduleRegistry.RequireAsync(sql, null, cancellationToken);
        var rows = await RegistryRow.ReadAllAsync(
            sql, DataRefreshScheduleRegistry.Schedules, [], DataRefreshScheduleRegistry.ById, null, cancellationToken);
        foreach (var row in rows)
        {
            var schedule = DataRefreshScheduleRegistry.ToSchedule(row);
            var savedAt = DataRefreshScheduleRegistry.SavedAt(row);
            if (await LookAtAsync(schedule, savedAt, cancellationToken) is { } started)
            {
                // The others find this run going on, and are looked at again when it is looked next.
                return started;
            }
        }

        return null;
    }

    private async Task<StartedDataRefresh?> LookAtAsync(
        DataRefreshSchedule schedule, DateTimeOffset savedAt, CancellationToken cancellationToken)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var latest = (await Schedules.ListOccurrencesAsync(schedule.Id, 1, null, cancellationToken)).FirstOrDefault();
        if (latest is { Outcome: DataRefreshScheduleOutcome.Waiting } && savedAt > latest.DueAt)
        {
            latest = await EndAsync(
                latest, DataRefreshScheduleOutcome.Skipped, "The schedule was saved while it waited.", now, cancellationToken);
        }

        if (!schedule.IsEnabled)
        {
            return null;
        }

        DateTimeOffset? due;
        try
        {
            due = schedule.LastAtOrBefore(now);
        }
        catch (ArgumentException)
        {
            // Its expression or its time zone is none this host can read. It says so where it is shown.
            return null;
        }

        var since = latest is null || savedAt > latest.DueAt ? savedAt : latest.DueAt;
        if (due > since)
        {
            if (latest is { Outcome: DataRefreshScheduleOutcome.Waiting })
            {
                await EndAsync(
                    latest,
                    DataRefreshScheduleOutcome.Skipped,
                    "Its next moment came while it waited for another refresh to end.",
                    now,
                    cancellationToken);
            }

            latest = now - due.Value >= MaxLate
                ? new DataRefreshScheduleOccurrence(
                    schedule.Id, due.Value, DataRefreshScheduleOutcome.Skipped, null, FoundLate(now - due.Value), now)
                : new DataRefreshScheduleOccurrence(schedule.Id, due.Value, DataRefreshScheduleOutcome.Waiting, null, null, now);
            try
            {
                await sql.ExecuteAsync(new BatchCommand([DataRefreshScheduleRegistry.Record(latest)]), null, cancellationToken);
            }
            catch (SqlBatchException)
            {
                // Another host recorded the moment first, and it is that host's.
                return null;
            }

            await ForgetOldMomentsAsync(schedule.Id, cancellationToken);
        }

        if (latest is not { Outcome: DataRefreshScheduleOutcome.Waiting } waiting)
        {
            _watched.Remove(schedule.Id);
            return null;
        }

        var late = now - waiting.DueAt;
        var watched = _watched.TryGetValue(schedule.Id, out var moment) && moment == waiting.DueAt;
        if (late >= MaxLate && !watched)
        {
            var found = waiting.Note is null
                ? FoundLate(late)
                : $"It was found {InWords(late)} late: the host that watched it wait for another refresh had gone.";
            await EndAsync(waiting, DataRefreshScheduleOutcome.Skipped, found, now, cancellationToken);
            return null;
        }

        if (await WhyOwnerMayNotRefreshAsync(schedule, cancellationToken) is { } why)
        {
            await EndAsync(waiting, DataRefreshScheduleOutcome.NotStarted, why, now, cancellationToken);
            return null;
        }

        // A moment that has a note waited for a refresh. One that has none was found when someone looked.
        var isLate = late > OnTime;
        var lateness = isLate
            ? $"Started {InWords(late)} late: {(waiting.Note is null ? "no host was looking when it was due" : "it waited for another refresh to end")}."
            : null;
        var local = TimeZoneInfo.ConvertTime(waiting.DueAt, DataRefreshSchedule.ZoneOf(schedule.TimeZone));
        var context = new SqlContext
        {
            User = schedule.Owner,
            Comment = string.Create(
                CultureInfo.InvariantCulture,
                $"Started by schedule '{schedule.Id}', due at {local:HH:mm} on {local:yyyy-MM-dd} ({schedule.TimeZone}).{(isLate ? $" {lateness}" : "")}"),
        };
        StartedDataRefresh? started;
        try
        {
            started = await new DataRefreshController(sql).TryStartAsync(
                schedule.All ? DataRefreshScope.All : DataRefreshController.ScopeOf(schedule.WithUpstream, schedule.WithDownstream),
                schedule.TransformationIds,

                // A schedule does not say yet which, so it refreshes as a run does that is not told.
                DataRefreshType.Incremental,
                DataRefreshController.DefaultStatementTimeout,
                context,
                run => DataRefreshScheduleRegistry.Change(waiting with
                {
                    Outcome = isLate ? DataRefreshScheduleOutcome.StartedLate : DataRefreshScheduleOutcome.Started,
                    RunId = run.Id,
                    Note = lateness,
                    RecordedAt = now,
                }),
                cancellationToken);
        }
        catch (InvalidOperationException cannot) when (cannot is not DatabaseNotSetUpException)
        {
            // What it names is no longer there, or cannot be put in an order to refresh in.
            await EndAsync(waiting, DataRefreshScheduleOutcome.NotStarted, cannot.Message, now, cancellationToken);
            return null;
        }
        catch (SqlBatchException)
        {
            // The moment no longer waited: another host started it, or made of it what it is now.
            return null;
        }

        if (started is null)
        {
            _watched[schedule.Id] = waiting.DueAt;
            if (waiting.Note is null)
            {
                await EndAsync(
                    waiting, DataRefreshScheduleOutcome.Waiting, "It waits for another refresh to end.", now, cancellationToken);
            }

            return null;
        }

        _watched.Remove(schedule.Id);
        return started;
    }

    /// <summary>
    /// Makes a moment that waits what came of it, and returns it as it is then. When it no
    /// longer waits, another host has made of it what it is, and that stands.
    /// </summary>
    private async Task<DataRefreshScheduleOccurrence> EndAsync(
        DataRefreshScheduleOccurrence waiting,
        DataRefreshScheduleOutcome outcome,
        string note,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var ended = waiting with { Outcome = outcome, Note = note, RecordedAt = now };
        try
        {
            await Schedules.ChangeAsync(ended, null, cancellationToken);
        }
        catch (InvalidOperationException gone) when (gone is not DatabaseNotSetUpException)
        {
        }

        return ended;
    }

    /// <summary>Why a run is not started for a schedule's owner, or null when they may refresh.</summary>
    private async Task<string?> WhyOwnerMayNotRefreshAsync(DataRefreshSchedule schedule, CancellationToken cancellationToken)
    {
        const string takeOver = "Whoever saves the schedule takes it over.";
        if (schedule.Owner is not { } owner)
        {
            return $"It has no owner to start a run as. {takeOver}";
        }

        return await new UserController(sql).FindAsync(owner, null, cancellationToken) switch
        {
            null => $"Its owner, {owner}, is no longer a user. {takeOver}",
            { IsEnabled: false } => $"Its owner, {owner}, may no longer sign in. {takeOver}",
            { Role: < UserRole.Engineer } => $"Its owner, {owner}, may no longer refresh. {takeOver}",
            _ => null,
        };
    }

    /// <summary>Forgets the moments of a schedule beyond the <see cref="MomentsKept"/> latest.</summary>
    private async Task ForgetOldMomentsAsync(string scheduleId, CancellationToken cancellationToken)
    {
        var beyond = await sql.QueryAsync(
            new GetRowsQuery(DataRefreshScheduleRegistry.Occurrences, 1, MomentsKept)
            {
                Filters = DataRefreshScheduleRegistry.Of(scheduleId),
                Sorts = DataRefreshScheduleRegistry.LatestDueFirst,
            },
            null,
            cancellationToken);
        if (beyond.Rows.Count > 0)
        {
            var oldest = DataRefreshScheduleRegistry.ToOccurrence(new RegistryRow(beyond.Columns, beyond.Rows[0])).DueAt;
            await sql.ExecuteAsync(DataRefreshScheduleRegistry.Forget(scheduleId, oldest), null, cancellationToken);
        }
    }

    private static string FoundLate(TimeSpan late) =>
        $"It was found {InWords(late)} late: no host was looking when it was due.";

    private static string InWords(TimeSpan late) => late.TotalMinutes < 120
        ? (int)late.TotalMinutes == 1 ? "1 minute" : $"{(int)late.TotalMinutes} minutes"
        : late.TotalHours < 48 ? $"{(int)late.TotalHours} hours" : $"{(int)late.TotalDays} days";
}
