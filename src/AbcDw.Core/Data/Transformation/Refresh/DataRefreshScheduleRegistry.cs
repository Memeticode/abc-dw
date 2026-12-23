using System.Text.Json;
using System.Text.Json.Serialization;

namespace AbcDw;

/// <summary>
/// The tables that record the schedules of refreshes, in the schema of the transformations:
/// the schedules, what was done to each, and what came of each moment one was due. And how a
/// row of each is written and read.
/// </summary>
/// <remarks>
/// The tables are AbcDw's own. They are created when the database is set up, as
/// <see cref="AbcDwDatabase"/> describes, and never on the way to changing what they hold.
/// </remarks>
internal static class DataRefreshScheduleRegistry
{
    public static readonly SqlObjectName Schedules = new(DataTransformationRegistry.Schema, "refresh_schedule");
    public static readonly SqlObjectName Changes = new(DataTransformationRegistry.Schema, "refresh_schedule_change");
    public static readonly SqlObjectName Occurrences = new(DataTransformationRegistry.Schema, "refresh_schedule_occurrence");

    private static readonly SqlColumnName Id = new("id");
    private static readonly SqlColumnName Description = new("description");
    private static readonly SqlColumnName Cron = new("cron");
    private static readonly SqlColumnName TimeZone = new("time_zone");
    private static readonly SqlColumnName Refreshes = new("refreshes");
    private static readonly SqlColumnName IsEnabled = new("is_enabled");
    private static readonly SqlColumnName Owner = new("owner");
    private static readonly SqlColumnName CreatedAt = new("created_at");
    private static readonly SqlColumnName ChangedAt = new("changed_at");
    private static readonly SqlColumnName ScheduleId = new("schedule_id");
    private static readonly SqlColumnName Sequence = new("sequence");
    private static readonly SqlColumnName Kind = new("kind");
    private static readonly SqlColumnName Schedule = new("schedule");
    private static readonly SqlColumnName ChangedBy = new("changed_by");
    private static readonly SqlColumnName Comment = new("comment");
    private static readonly SqlColumnName DueAt = new("due_at");
    private static readonly SqlColumnName Outcome = new("outcome");
    private static readonly SqlColumnName RunId = new("run_id");
    private static readonly SqlColumnName Note = new("note");
    private static readonly SqlColumnName RecordedAt = new("recorded_at");

    /// <summary>The longest name that is kept of what was done to a schedule, and of what came of a moment it was due.</summary>
    private const int MaxWordLength = 20;

    /// <summary>The tables, each after the ones its foreign keys refer to.</summary>
    public static IReadOnlyList<SqlTable> Tables { get; } =
    [
        // The schedules as they are now. What one refreshes is kept as one document, so that
        // another way to say what to refresh needs no other column.
        new SqlTable
        {
            Name = Schedules,
            Columns =
            [
                Text(Id, DataRefreshSchedule.MaxIdLength),
                Text(Description, DescriptionRules.MaxLength, isNullable: true),
                Text(Cron, DataRefreshSchedule.MaxCronLength),
                Text(TimeZone, DataRefreshSchedule.MaxTimeZoneLength),
                new SqlColumn { Name = Refreshes, DataKind = SqlDataKind.String, IsNullable = false },
                new SqlColumn { Name = IsEnabled, DataKind = SqlDataKind.Boolean, IsNullable = false },
                Text(Owner, SqlContext.MaxUserLength, isNullable: true),
                new SqlColumn { Name = CreatedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                new SqlColumn { Name = ChangedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
            ],
            KeyColumns = [Id],
        },

        // What was done to each schedule, numbered in order, with the schedule as it was from
        // then on as one document. It goes when the schedule does.
        new SqlTable
        {
            Name = Changes,
            Columns =
            [
                Text(ScheduleId, DataRefreshSchedule.MaxIdLength),
                new SqlColumn { Name = Sequence, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(Kind, MaxWordLength),
                new SqlColumn { Name = Schedule, DataKind = SqlDataKind.String, IsNullable = false },
                new SqlColumn { Name = ChangedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(ChangedBy, SqlContext.MaxUserLength, isNullable: true),
                Text(Comment, SqlContext.MaxCommentLength, isNullable: true),
            ],
            KeyColumns = [ScheduleId, Sequence],
            ForeignKeys = [ToSchedule("fk_refresh_schedule_change_schedule")],
        },

        // What came of each moment a schedule was due. A moment is recorded once, which is what
        // keeps two hosts from both starting a run for it. It goes when the schedule does. The
        // run that was started is named and not referred to: runs are kept by rules of their own.
        new SqlTable
        {
            Name = Occurrences,
            Columns =
            [
                Text(ScheduleId, DataRefreshSchedule.MaxIdLength),
                new SqlColumn { Name = DueAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(Outcome, MaxWordLength),
                new SqlColumn { Name = RunId, DataKind = SqlDataKind.Uuid, IsNullable = true },
                new SqlColumn { Name = Note, DataKind = SqlDataKind.String, IsNullable = true },
                new SqlColumn { Name = RecordedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
            ],
            KeyColumns = [ScheduleId, DueAt],
            ForeignKeys = [ToSchedule("fk_refresh_schedule_occurrence_schedule")],
        },
    ];

    private static SqlColumn Text(SqlColumnName name, int maxLength, bool isNullable = false) =>
        new() { Name = name, DataKind = SqlDataKind.String, MaxLength = maxLength, IsNullable = isNullable };

    private static SqlForeignKey ToSchedule(string name) => new()
    {
        Name = name,
        Columns = [ScheduleId],
        ReferencedTable = Schedules,
        ReferencedColumns = [Id],
        OnDelete = SqlForeignKeyAction.Cascade,
    };

    /// <summary>Checks that the database has the registry's tables, which setting it up creates.</summary>
    /// <exception cref="DatabaseNotSetUpException">A table is missing.</exception>
    public static Task RequireAsync(ISqlDbController sql, SqlContext? context, CancellationToken cancellationToken) =>
        AbcDwDatabase.RequireTablesAsync(sql, Tables.Select(table => table.Name).ToArray(), context, cancellationToken);

    // The schedules

    /// <summary>The command that records a schedule that is new. It fails when there is one of that ID already.</summary>
    public static InsertRowsCommand Create(DataRefreshSchedule schedule, DateTimeOffset at) => new(
        Schedules,
        [Id, Description, Cron, TimeZone, Refreshes, IsEnabled, Owner, CreatedAt, ChangedAt],
        [[
            schedule.Id, schedule.Description, schedule.Cron, schedule.TimeZone, RefreshesOf(schedule), schedule.IsEnabled,
            schedule.Owner, at, at,
        ]]);

    /// <summary>The command that makes a schedule what it is said to be now.</summary>
    public static UpdateRowsCommand Change(DataRefreshSchedule schedule, DateTimeOffset at) => new(
        Schedules,
        [
            new(Description, schedule.Description), new(Cron, schedule.Cron), new(TimeZone, schedule.TimeZone),
            new(Refreshes, RefreshesOf(schedule)), new(IsEnabled, schedule.IsEnabled), new(Owner, schedule.Owner), new(ChangedAt, at),
        ])
    {
        Filters = ScheduleIs(schedule.Id),
        ExpectedRowCount = 1,
    };

    /// <summary>The command that takes a schedule away, and with it what was done to it and what came of the moments it was due.</summary>
    public static DeleteRowsCommand Remove(string id) => new(Schedules) { Filters = ScheduleIs(id), ExpectedRowCount = 1 };

    /// <summary>The filter that finds one schedule.</summary>
    public static SqlFilter[] ScheduleIs(string id) => [new(Id, SqlFilterOperator.Equal, id)];

    /// <summary>The order the schedules are listed in: that of their IDs.</summary>
    public static SqlSort[] ById { get; } = [new(Id)];

    /// <summary>When the schedule a row of the table records was last saved: created, or changed.</summary>
    public static DateTimeOffset SavedAt(RegistryRow row) => (DateTimeOffset)row[ChangedAt]!;

    /// <summary>The schedule a row of the table records.</summary>
    /// <exception cref="InvalidOperationException">What the row says it refreshes cannot be read by this version.</exception>
    public static DataRefreshSchedule ToSchedule(RegistryRow row)
    {
        var id = row.Text(Id);
        var refreshes = Read<RefreshesDocument>(row.Text(Refreshes), $"What schedule '{id}' refreshes");
        return new DataRefreshSchedule
        {
            Id = id,
            Description = (string?)row[Description],
            Cron = row.Text(Cron),
            TimeZone = row.Text(TimeZone),
            All = refreshes.All,
            TransformationIds = refreshes.TransformationIds ?? [],
            WithUpstream = refreshes.WithUpstream,
            WithDownstream = refreshes.WithDownstream,
            Type = TypeOf(refreshes.Type),
            IsEnabled = (bool)row[IsEnabled]!,
            Owner = (string?)row[Owner],
        };
    }

    // What was done to them

    /// <summary>
    /// The command that records what was done to a schedule. It fails when the schedule has an
    /// entry of that number already, which is what keeps two changes that are made at the same
    /// moment from both being recorded as the next.
    /// </summary>
    public static InsertRowsCommand Record(DataRefreshScheduleChange change) => new(
        Changes,
        [ScheduleId, Sequence, Kind, Schedule, ChangedAt, ChangedBy, Comment],
        [[
            change.Schedule.Id,
            change.Sequence,
            change.Kind.ToString(),
            JsonSerializer.Serialize(
                new ScheduleDocument
                {
                    Description = change.Schedule.Description,
                    Cron = change.Schedule.Cron,
                    TimeZone = change.Schedule.TimeZone,
                    All = change.Schedule.All,
                    TransformationIds = change.Schedule.TransformationIds,
                    WithUpstream = change.Schedule.WithUpstream,
                    WithDownstream = change.Schedule.WithDownstream,
                    Type = change.Schedule.Type.ToString(),
                    IsEnabled = change.Schedule.IsEnabled,
                    Owner = change.Schedule.Owner,
                },
                DocumentFormat),
            change.ChangedAt,
            change.ChangedBy,
            change.Comment,
        ]]);

    /// <summary>The filter that finds what was done to a schedule, and what came of the moments it was due.</summary>
    public static SqlFilter[] Of(string scheduleId) => [new(ScheduleId, SqlFilterOperator.Equal, scheduleId)];

    /// <summary>The order the entries of a schedule are listed in: the latest first.</summary>
    public static SqlSort[] LatestFirst { get; } = [new(Sequence, Descending: true)];

    /// <summary>The entry a row of the table records.</summary>
    /// <exception cref="InvalidOperationException">What the row says of the schedule cannot be read by this version.</exception>
    public static DataRefreshScheduleChange ToChange(RegistryRow row)
    {
        var id = row.Text(ScheduleId);
        var sequence = (int)row[Sequence]!;
        var was = Read<ScheduleDocument>(row.Text(Schedule), $"Entry {sequence} of schedule '{id}'");
        return new DataRefreshScheduleChange(
            sequence,
            Enum.TryParse<DataRefreshScheduleChangeKind>(row.Text(Kind), out var kind) ? kind : DataRefreshScheduleChangeKind.Changed,
            new DataRefreshSchedule
            {
                Id = id,
                Description = was.Description,
                Cron = was.Cron ?? "",
                TimeZone = was.TimeZone ?? "",
                All = was.All,
                TransformationIds = was.TransformationIds ?? [],
                WithUpstream = was.WithUpstream,
                WithDownstream = was.WithDownstream,
                Type = TypeOf(was.Type),
                IsEnabled = was.IsEnabled,
                Owner = was.Owner,
            },
            (DateTimeOffset)row[ChangedAt]!,
            (string?)row[ChangedBy],
            (string?)row[Comment]);
    }

    // What came of the moments they were due

    /// <summary>
    /// The command that records what came of a moment a schedule was due. It fails when that
    /// moment is recorded already, which is what lets one host, and no other, take it.
    /// </summary>
    public static InsertRowsCommand Record(DataRefreshScheduleOccurrence occurrence) => new(
        Occurrences,
        [ScheduleId, DueAt, Outcome, RunId, Note, RecordedAt],
        [[
            occurrence.ScheduleId, occurrence.DueAt, occurrence.Outcome.ToString(), occurrence.RunId, occurrence.Note,
            occurrence.RecordedAt,
        ]]);

    /// <summary>
    /// The command that makes what is recorded of a moment that waits what came of it since. It
    /// fails when the moment no longer waits, which is what keeps two hosts from both starting
    /// a run for it, and one from undoing what the other made of it.
    /// </summary>
    public static UpdateRowsCommand Change(DataRefreshScheduleOccurrence occurrence) => new(
        Occurrences,
        [
            new(Outcome, occurrence.Outcome.ToString()), new(RunId, occurrence.RunId), new(Note, occurrence.Note),
            new(RecordedAt, occurrence.RecordedAt),
        ])
    {
        Filters =
        [
            .. Of(occurrence.ScheduleId),
            new(DueAt, SqlFilterOperator.Equal, occurrence.DueAt),
            new(Outcome, SqlFilterOperator.Equal, DataRefreshScheduleOutcome.Waiting.ToString()),
        ],
        ExpectedRowCount = 1,
    };

    /// <summary>The command that forgets the moments of a schedule that were due at or before one of them.</summary>
    public static DeleteRowsCommand Forget(string scheduleId, DateTimeOffset upTo) => new(Occurrences)
    {
        Filters = [.. Of(scheduleId), new(DueAt, SqlFilterOperator.LessThanOrEqual, upTo)],
    };

    /// <summary>The order the moments of a schedule are listed in: the latest first.</summary>
    public static SqlSort[] LatestDueFirst { get; } = [new(DueAt, Descending: true)];

    /// <summary>What a row of the table records.</summary>
    public static DataRefreshScheduleOccurrence ToOccurrence(RegistryRow row) => new(
        row.Text(ScheduleId),
        (DateTimeOffset)row[DueAt]!,
        Enum.TryParse<DataRefreshScheduleOutcome>(row.Text(Outcome), out var outcome) ? outcome : DataRefreshScheduleOutcome.NotStarted,
        (Guid?)row[RunId],
        (string?)row[Note],
        (DateTimeOffset)row[RecordedAt]!);

    private static string RefreshesOf(DataRefreshSchedule schedule) => JsonSerializer.Serialize(
        new RefreshesDocument
        {
            All = schedule.All,
            TransformationIds = schedule.TransformationIds,
            WithUpstream = schedule.WithUpstream,
            WithDownstream = schedule.WithDownstream,
            Type = schedule.Type.ToString(),
        },
        DocumentFormat);

    /// <summary>
    /// The type of refresh a document names. One that names none was kept before schedules said
    /// which, and starts what a run starts that is not told: an incremental refresh.
    /// </summary>
    private static DataRefreshType TypeOf(string? named) =>
        Enum.TryParse<DataRefreshType>(named, out var type) && Enum.IsDefined(type) ? type : DataRefreshType.Incremental;

    private static T Read<T>(string document, string what)
        where T : new()
    {
        try
        {
            return JsonSerializer.Deserialize<T>(document, DocumentFormat) ?? new T();
        }
        catch (JsonException unreadable)
        {
            throw new InvalidOperationException($"{what} cannot be read by this version: {unreadable.Message}", unreadable);
        }
    }

    private static readonly JsonSerializerOptions DocumentFormat = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>What a schedule refreshes, as it is kept.</summary>
    private sealed class RefreshesDocument
    {
        public bool All { get; set; }

        public IReadOnlyList<string>? TransformationIds { get; set; }

        public bool WithUpstream { get; set; }

        public bool WithDownstream { get; set; }

        public string? Type { get; set; }
    }

    /// <summary>A schedule as it was after something was done to it, as it is kept with that.</summary>
    private sealed class ScheduleDocument
    {
        public string? Description { get; set; }

        public string? Cron { get; set; }

        public string? TimeZone { get; set; }

        public bool All { get; set; }

        public IReadOnlyList<string>? TransformationIds { get; set; }

        public bool WithUpstream { get; set; }

        public bool WithDownstream { get; set; }

        public string? Type { get; set; }

        public bool IsEnabled { get; set; }

        public string? Owner { get; set; }
    }
}
