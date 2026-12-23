using System.Text.RegularExpressions;

namespace AbcDw;

/// <summary>
/// A schedule of refreshes: what to refresh, and when it is due, again and again, as a cron
/// expression in the time of a time zone.
/// </summary>
/// <remarks>
/// <para>
/// What it refreshes is what a refresh that is asked for by hand can be: every transformation,
/// or the ones it names, with what they read and what reads them where it says so, incrementally
/// or by a reload.
/// </para>
/// <para>
/// A schedule has an owner: whoever saved it last, since they are who agreed to what it does
/// now. A run it starts is started as theirs, and says that it was scheduled. Whether they may
/// still refresh is asked each time it is due, so a schedule of someone who no longer may
/// starts nothing until someone else saves it, and thereby takes it over.
/// </para>
/// <para>
/// <see cref="DataRefreshScheduleController"/> creates, changes, and removes schedules. They
/// are kept in the <c>transformation_registry</c> schema, each with what was done to it.
/// </para>
/// </remarks>
public sealed record DataRefreshSchedule
{
    /// <summary>The longest ID of a schedule allowed, in characters.</summary>
    public const int MaxIdLength = 63;

    /// <summary>The longest cron expression that is kept, in characters.</summary>
    public const int MaxCronLength = 200;

    /// <summary>The longest name of a time zone that is kept, in characters.</summary>
    public const int MaxTimeZoneLength = 64;

    /// <summary>
    /// A stable ID: at most <see cref="MaxIdLength"/> characters, starting with a lower-case
    /// letter or underscore, of lower-case ASCII letters, digits, and underscores.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>What the schedule is for, in plain text, or null when that was not said. It keeps to <see cref="DescriptionRules"/>.</summary>
    public string? Description { get; init; }

    /// <summary>When it is due, as a cron expression that <see cref="CronExpression.Parse"/> reads.</summary>
    public required string Cron { get; init; }

    /// <summary>
    /// The time zone whose time of day and whose days the expression names, by its name in the
    /// tz database, such as <c>Europe/Oslo</c>, or <c>UTC</c>.
    /// </summary>
    public required string TimeZone { get; init; }

    /// <summary>Whether it refreshes every transformation. It does that, or names the ones it refreshes, never both.</summary>
    public bool All { get; init; }

    /// <summary>The transformations it refreshes, when not all of them.</summary>
    public IReadOnlyList<string> TransformationIds { get; init; } = [];

    /// <summary>Whether it refreshes, before the ones it names, every transformation they read.</summary>
    public bool WithUpstream { get; init; }

    /// <summary>Whether it refreshes, after the ones it names, every transformation that reads them.</summary>
    public bool WithDownstream { get; init; }

    /// <summary>
    /// How the runs it starts bring the tables up to date: incrementally, which it does when
    /// nothing is said, as a run does that is asked for by hand, or by a reload. So one schedule
    /// can refresh incrementally through the day and another reload once a night.
    /// </summary>
    public DataRefreshType Type { get; init; } = DataRefreshType.Incremental;

    /// <summary>Whether it is switched on. One that is switched off is kept, and is never due.</summary>
    public bool IsEnabled { get; init; } = true;

    /// <summary>Who saved it last, as whom the runs it starts are started. Null when that is not known.</summary>
    public string? Owner { get; init; }

    /// <summary>The time zone a name stands for.</summary>
    /// <exception cref="ArgumentException">The name is none the tz database has, or none this host knows.</exception>
    public static TimeZoneInfo ZoneOf(string? name)
    {
        if (!string.IsNullOrWhiteSpace(name)
            && TimeZoneInfo.TryFindSystemTimeZoneById(name, out var zone)
            && (zone.HasIanaId || name == "UTC"))
        {
            return zone;
        }

        throw new ArgumentException(
            $"'{name}' is not a time zone. Name it as the tz database does, such as Europe/Oslo or America/New_York, or UTC.");
    }

    /// <summary>Checks that the schedule keeps its rules.</summary>
    /// <exception cref="ArgumentException">
    /// The ID or the description breaks a rule, the cron expression cannot be read, the time
    /// zone is none, what to refresh is not said as it is to be: everything, or
    /// transformations by their IDs, each once, or its type is neither a reload nor incremental.
    /// </exception>
    public void Check()
    {
        if (string.IsNullOrEmpty(Id) || Id.Length > MaxIdLength || !Regex.IsMatch(Id, DataSource.IdPattern))
        {
            throw new ArgumentException(
                $"The schedule ID '{Id}' must be 1 to {MaxIdLength} characters, start with a lower-case letter or underscore, " +
                "and contain only lower-case ASCII letters, digits, and underscores.");
        }

        DescriptionRules.Check($"schedule '{Id}'", Description);
        if ((Cron ?? "").Length > MaxCronLength)
        {
            throw new ArgumentException($"The cron expression has {Cron!.Length} characters. The most allowed is {MaxCronLength}.");
        }

        CronExpression.Parse(Cron);
        if ((TimeZone ?? "").Length > MaxTimeZoneLength)
        {
            throw new ArgumentException($"'{TimeZone}' is not a time zone.");
        }

        ZoneOf(TimeZone);
        if (All == TransformationIds.Count > 0)
        {
            throw new ArgumentException(All
                ? "The schedule says to refresh everything and also names transformations. It has to say one of the two."
                : "The schedule names no transformation and does not say to refresh everything. It has to say one of the two.");
        }

        if (All && (WithUpstream || WithDownstream))
        {
            throw new ArgumentException(
                "A schedule that refreshes everything has nothing more to take along: what the transformations read and what reads them is among it.");
        }

        foreach (var id in TransformationIds)
        {
            DataTransformation.CheckId(id);
        }

        if (TransformationIds.GroupBy(id => id).FirstOrDefault(group => group.Count() > 1) is { } twice)
        {
            throw new ArgumentException($"The schedule names transformation '{twice.Key}' twice.");
        }

        if (!Enum.IsDefined(Type))
        {
            throw new ArgumentException("A schedule refreshes incrementally or by a reload, and this one says neither.");
        }
    }

    /// <summary>When it is due, in words, such as <c>Monday to Friday at 06:00 (Europe/Oslo)</c>.</summary>
    public string Describe() => $"{CronExpression.Parse(Cron).Describe()} ({TimeZone})";

    /// <summary>
    /// The first moment after another at which it is due, whether or not it is switched on.
    /// Null when its expression is not due again within years.
    /// </summary>
    public DateTimeOffset? NextAfter(DateTimeOffset after) => CronExpression.Parse(Cron).NextAfter(after, ZoneOf(TimeZone));

    /// <summary>
    /// The last moment at or before another at which it was due, whether or not it is switched
    /// on. Null when its expression was not due within years before.
    /// </summary>
    public DateTimeOffset? LastAtOrBefore(DateTimeOffset moment) =>
        CronExpression.Parse(Cron).LastAtOrBefore(moment, ZoneOf(TimeZone));

    /// <summary>Whether another says the same as this one, whoever owns either.</summary>
    public bool SaysWhat(DataRefreshSchedule other) =>
        other is not null
        && this with { Owner = null, TransformationIds = NoIds } == other with { Owner = null, TransformationIds = NoIds }
        && TransformationIds.SequenceEqual(other.TransformationIds);

    // One list for both sides of the comparison, which compares lists by which they are and not by what they hold.
    private static readonly string[] NoIds = [];
}

/// <summary>One entry in the record of what was done to a schedule, with the schedule as it was from then on.</summary>
/// <param name="Sequence">Which entry of the schedule it is: 1 for its first.</param>
/// <param name="Kind">What was done.</param>
/// <param name="Schedule">The schedule from then on, with who owned it.</param>
/// <param name="ChangedAt">When it was done.</param>
/// <param name="ChangedBy">Who did it, when that is known.</param>
/// <param name="Comment">Why, when whoever did it said so.</param>
public sealed record DataRefreshScheduleChange(
    int Sequence,
    DataRefreshScheduleChangeKind Kind,
    DataRefreshSchedule Schedule,
    DateTimeOffset ChangedAt,
    string? ChangedBy,
    string? Comment);

/// <summary>What was done to a schedule.</summary>
public enum DataRefreshScheduleChangeKind
{
    /// <summary>It was created.</summary>
    Created,

    /// <summary>It was changed: what it refreshes and how, when it is due, whether it is switched on, or what it is said to be for.</summary>
    Changed,
}

/// <summary>What came of one moment at which a schedule was due.</summary>
/// <param name="ScheduleId">The schedule.</param>
/// <param name="DueAt">The moment it was due.</param>
/// <param name="Outcome">What came of it.</param>
/// <param name="RunId">The refresh run that was started for it, when one was.</param>
/// <param name="Note">Why no run was started, or what there is to say of one that was, in words. Null when there is nothing to say.</param>
/// <param name="RecordedAt">When this was recorded, or last became what it says.</param>
public sealed record DataRefreshScheduleOccurrence(
    string ScheduleId,
    DateTimeOffset DueAt,
    DataRefreshScheduleOutcome Outcome,
    Guid? RunId,
    string? Note,
    DateTimeOffset RecordedAt);

/// <summary>What came of a moment at which a schedule was due.</summary>
public enum DataRefreshScheduleOutcome
{
    /// <summary>It waits for a refresh that is going on to end, and starts then.</summary>
    Waiting,

    /// <summary>A run was started when it was due.</summary>
    Started,

    /// <summary>A run was started later than it was due: after waiting, or because no host was up at the time.</summary>
    StartedLate,

    /// <summary>No run was started, because the time for it passed: its next moment came, or it was found too late.</summary>
    Skipped,

    /// <summary>No run was started, because it could not be: its owner may no longer refresh, or what it names is not there.</summary>
    NotStarted,
}
