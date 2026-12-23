namespace AbcDw.Server;

// The JSON documents the endpoints for the schedules of refreshes take and return. When a
// schedule is due is said three ways: as its cron expression, in words, and as moments.

/// <summary>
/// A schedule of refreshes: what it refreshes, when it is due, who owns it, and what came of
/// the latest moment it was due.
/// </summary>
/// <param name="Id">The schedule's ID.</param>
/// <param name="Description">What it is for, or null when that was not said.</param>
/// <param name="Cron">When it is due, as a cron expression of five fields.</param>
/// <param name="TimeZone">The time zone whose time of day and days the expression names, as the tz database calls it, or <c>UTC</c>.</param>
/// <param name="Says">When it is due, in words, such as <c>Monday to Friday at 06:00 (Europe/Oslo)</c>. Null when this host cannot read it.</param>
/// <param name="Problem">Why this host cannot read when it is due, such as a time zone it does not know. Null when it can.</param>
/// <param name="All">Whether it refreshes every transformation.</param>
/// <param name="TransformationIds">The transformations it refreshes, when not all of them.</param>
/// <param name="WithUpstream">Whether it refreshes, before the ones it names, every transformation they read.</param>
/// <param name="WithDownstream">Whether it refreshes, after the ones it names, every transformation that reads them.</param>
/// <param name="IsEnabled">Whether it is switched on. One that is switched off is never due.</param>
/// <param name="Owner">Who saved it last, as whom the runs it starts are started.</param>
/// <param name="NextDueAt">When it is next due. Null for one that is switched off, or that this host cannot read.</param>
/// <param name="LatestMoment">What came of the latest moment it was due, or null when none has come.</param>
public sealed record RefreshScheduleDto(
    string Id,
    string? Description,
    string Cron,
    string TimeZone,
    string? Says,
    string? Problem,
    bool All,
    IReadOnlyList<string> TransformationIds,
    bool WithUpstream,
    bool WithDownstream,
    bool IsEnabled,
    string? Owner,
    DateTimeOffset? NextDueAt,
    RefreshScheduleMomentDto? LatestMoment,
    DataRefreshType Type)
{
    public static RefreshScheduleDto From(DataRefreshSchedule schedule, DateTimeOffset now, DataRefreshScheduleOccurrence? latest)
    {
        string? says = null;
        string? problem = null;
        DateTimeOffset? next = null;
        try
        {
            says = schedule.Describe();
            next = schedule.IsEnabled ? schedule.NextAfter(now) : null;
        }
        catch (ArgumentException unreadable)
        {
            problem = unreadable.Message;
        }

        return new(
            schedule.Id,
            schedule.Description,
            schedule.Cron,
            schedule.TimeZone,
            says,
            problem,
            schedule.All,
            schedule.TransformationIds,
            schedule.WithUpstream,
            schedule.WithDownstream,
            schedule.IsEnabled,
            schedule.Owner,
            next,
            RefreshScheduleMomentDto.From(latest),
            schedule.Type);
    }
}

/// <summary>What came of one moment at which a schedule was due.</summary>
/// <param name="DueAt">The moment.</param>
/// <param name="Outcome">What came of it: <c>Waiting</c>, <c>Started</c>, <c>StartedLate</c>, <c>Skipped</c>, or <c>NotStarted</c>.</param>
/// <param name="RunId">The refresh run that was started for it, when one was.</param>
/// <param name="Note">Why no run was started, or why one was started late, in words.</param>
/// <param name="RecordedAt">When this was recorded, or last became what it says.</param>
public sealed record RefreshScheduleMomentDto(
    DateTimeOffset DueAt, DataRefreshScheduleOutcome Outcome, Guid? RunId, string? Note, DateTimeOffset RecordedAt)
{
    public static RefreshScheduleMomentDto? From(DataRefreshScheduleOccurrence? moment) => moment is null
        ? null
        : new(moment.DueAt, moment.Outcome, moment.RunId, moment.Note, moment.RecordedAt);
}

/// <summary>The schedules there are, and whether this host starts the runs they say are due.</summary>
/// <param name="HostStartsSchedules">False for a host that was told to start none, as one over a copy of another deployment's database is.</param>
/// <param name="Schedules">The schedules, in order of their IDs.</param>
public sealed record RefreshScheduleListDto(bool HostStartsSchedules, IReadOnlyList<RefreshScheduleDto> Schedules);

/// <summary>One schedule with the moments it is next due at, what came of the latest ones, and what was done to it.</summary>
/// <param name="Schedule">The schedule.</param>
/// <param name="NextDueAt">The next moments it is due at, the soonest first. None for one that is switched off.</param>
/// <param name="Moments">What came of the latest moments it was due, the latest first.</param>
/// <param name="Changes">What was done to it, the latest first, each with the schedule as it was from then on.</param>
public sealed record RefreshScheduleDetailDto(
    RefreshScheduleDto Schedule,
    IReadOnlyList<DateTimeOffset> NextDueAt,
    IReadOnlyList<RefreshScheduleMomentDto> Moments,
    IReadOnlyList<RefreshScheduleChangeDto> Changes);

/// <summary>One entry in the record of what was done to a schedule.</summary>
/// <param name="Sequence">Which entry of the schedule it is: 1 for its first.</param>
/// <param name="Kind">What was done: <c>Created</c> or <c>Changed</c>.</param>
/// <param name="ChangedAt">When.</param>
/// <param name="ChangedBy">Who did it, who owned the schedule from then on.</param>
/// <param name="Comment">Why, when whoever did it said so.</param>
/// <param name="Schedule">The schedule as it was from then on. What came of its moments is not part of it.</param>
public sealed record RefreshScheduleChangeDto(
    int Sequence,
    DataRefreshScheduleChangeKind Kind,
    DateTimeOffset ChangedAt,
    string? ChangedBy,
    string? Comment,
    RefreshScheduleDto Schedule)
{
    public static RefreshScheduleChangeDto From(DataRefreshScheduleChange change) => new(
        change.Sequence,
        change.Kind,
        change.ChangedAt,
        change.ChangedBy,
        change.Comment,

        // As it was then: when it would have been due next from now says nothing of then.
        RefreshScheduleDto.From(change.Schedule, change.ChangedAt, null) with { NextDueAt = null });
}

/// <summary>A cron expression in the time of a time zone, said in words and as the next moments it is due at.</summary>
/// <param name="Cron">The expression, with one space between its fields.</param>
/// <param name="TimeZone">The time zone.</param>
/// <param name="Says">When it is due, in words, with the time zone.</param>
/// <param name="NextDueAt">The next moments it is due at, the soonest first.</param>
public sealed record RefreshScheduleTimesDto(string Cron, string TimeZone, string Says, IReadOnlyList<DateTimeOffset> NextDueAt);

/// <summary>
/// The request to create or change a schedule: it becomes what is given, whole. It refreshes
/// everything, with <c>all</c>, or the transformations it names, never both.
/// </summary>
/// <param name="Id">The ID of a schedule that is created. A schedule that is changed is named by the address.</param>
/// <param name="Description">What it is for, or left out.</param>
/// <param name="Cron">When it is due, as a cron expression of five fields.</param>
/// <param name="TimeZone">The time zone, as the tz database calls it, or <c>UTC</c>. Left out, <c>UTC</c>.</param>
/// <param name="All">True to refresh every transformation.</param>
/// <param name="TransformationIds">The transformations to refresh, when not all of them.</param>
/// <param name="WithUpstream">True to refresh, before the ones named, every transformation they read.</param>
/// <param name="WithDownstream">True to refresh, after the ones named, every transformation that reads them.</param>
/// <param name="IsEnabled">False for a schedule that is kept and switched off. Left out, it is switched on.</param>
/// <param name="Comment">Why the schedule is created or changed, which is kept with what was done to it.</param>
public sealed record RefreshScheduleRequest(
    string? Id,
    string? Description,
    string? Cron,
    string? TimeZone,
    bool? All,
    IReadOnlyList<string>? TransformationIds,
    bool? WithUpstream,
    bool? WithDownstream,
    bool? IsEnabled,
    string? Comment,
    DataRefreshType? Type = null)
{
    public DataRefreshSchedule ToSchedule(string? id = null) => new()
    {
        // A schedule that does not say refreshes as a run does that is not told.
        Type = Type ?? DataRefreshType.Incremental,
        Id = id ?? Id ?? "",
        Description = string.IsNullOrWhiteSpace(Description) ? null : Description,
        Cron = Cron ?? "",
        TimeZone = string.IsNullOrWhiteSpace(TimeZone) ? "UTC" : TimeZone.Trim(),
        All = All == true,
        TransformationIds = TransformationIds ?? [],
        WithUpstream = WithUpstream == true,
        WithDownstream = WithDownstream == true,
        IsEnabled = IsEnabled != false,
    };
}
