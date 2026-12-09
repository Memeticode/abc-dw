using System.Text.Json.Serialization;

namespace AbcDw.Server;

// The JSON documents of the transformation and refresh endpoints.

/// <summary>The SQL to look at before it is registered.</summary>
public sealed record InspectTransformationRequest(string? Sql);

/// <summary>What the database says a SELECT statement returns and reads.</summary>
public sealed record TransformationInspectionDto(IReadOnlyList<ColumnDto> Columns, IReadOnlyList<TransformationReadDto> Reads)
{
    public static TransformationInspectionDto From(DataTransformationInspection inspection) => new(
        inspection.Columns.Select(ColumnDto.From).ToArray(), inspection.Dependencies.Select(TransformationReadDto.From).ToArray());
}

/// <summary>Something an input reads: a dataset of a source, a reference, or another transformation.</summary>
/// <param name="Kind">What it is.</param>
/// <param name="Id">The ID of the dataset, the reference, or the transformation.</param>
/// <param name="SourceId">The data source of a dataset. Null for the other kinds.</param>
/// <param name="Relation">The relation the SQL names.</param>
public sealed record TransformationReadDto(
    DataTransformationDependencyKind Kind, string Id, string? SourceId, RelationNameDto Relation)
{
    public static TransformationReadDto From(DataTransformationDependency read) =>
        new(read.Kind, read.Id, read.SourceId, RelationNameDto.From(read.Relation));
}

/// <summary>Something an input may read, with the columns it has: what is offered while SQL is written.</summary>
public sealed record TransformationReadableDto(
    DataTransformationDependencyKind Kind, string Id, string? SourceId, RelationNameDto Relation, IReadOnlyList<ColumnDto> Columns)
{
    public static TransformationReadableDto From(DataTransformationReadable readable) => new(
        readable.Dependency.Kind,
        readable.Dependency.Id,
        readable.Dependency.SourceId,
        RelationNameDto.From(readable.Dependency.Relation),
        readable.Columns.Select(ColumnDto.From).ToArray());
}

/// <summary>A definition to register, or what a registered one is to become. The ID of a change is the one in the path.</summary>
public sealed record TransformationRequest(
    string? Id,
    string? Name,
    string? Description,
    string? Sql,
    IReadOnlyList<ColumnDto>? Columns,
    IReadOnlyList<string>? IdColumns,
    string? Comment)
{
    public DataTransformation ToTransformation(string? id = null) => new()
    {
        Id = id ?? Id ?? "",
        Name = Name,
        Description = Description,
        InputSql = Sql ?? "",
        Columns = (Columns ?? []).Select(column => column.ToColumn()).ToArray(),
        IdColumns = (IdColumns ?? []).Select(name => new SqlColumnName(name)).ToArray(),
    };
}

/// <summary>One entry in the list of transformations, with how it stands.</summary>
public sealed record TransformationSummaryDto(
    string Id, string? Name, string? Description, int Revision, PublicationDto? Publication, RefreshExecutionDto? LatestExecution);

/// <summary>A registered transformation: its definition, what it reads and what reads it, how it stands, and what no longer agrees with the database.</summary>
public sealed record TransformationDto(
    string Id,
    string? Name,
    string? Description,
    string Sql,
    IReadOnlyList<ColumnDto> Columns,
    IReadOnlyList<string> IdColumns,
    int Revision,
    RelationNameDto Table,
    IReadOnlyList<TransformationReadDto> Reads,
    IReadOnlyList<string> ReadBy,
    PublicationDto? Publication,
    RefreshExecutionDto? LatestExecution,
    IReadOnlyList<string> Problems);

/// <summary>What the table of a transformation holds: the outcome of the last refresh of it that succeeded.</summary>
public sealed record PublicationDto(int Revision, Guid ExecutionId, DateTimeOffset PublishedAt, long RowCount)
{
    public static PublicationDto? From(DataTransformationPublication? publication) => publication is null
        ? null
        : new(publication.Revision, publication.ExecutionId, publication.PublishedAt, publication.RowCount);
}

/// <summary>What to refresh. Without an ID, every registered transformation.</summary>
/// <param name="TransformationId">The transformation to refresh, or null for all.</param>
/// <param name="WithUpstream">True to refresh, before it, every transformation it reads.</param>
/// <param name="Reload">True to empty each table before it is loaded.</param>
/// <param name="Comment">Why the refresh is asked for.</param>
public sealed record StartRefreshRequest(string? TransformationId, bool? WithUpstream, bool? Reload, string? Comment);

/// <summary>A refresh run with its executions.</summary>
public sealed record RefreshRunDto(
    Guid Id,
    DataRefreshScope Scope,
    bool Reload,
    string? RequestedBy,
    string? Comment,
    DataRefreshStatus Status,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset? CancelRequestedAt,
    IReadOnlyList<RefreshExecutionDto> Executions)
{
    public static RefreshRunDto From(DataRefreshRun run) => new(
        run.Id,
        run.Scope,
        run.Reload,
        run.RequestedBy,
        run.Comment,
        run.Status,
        run.StartedAt,
        run.CompletedAt,
        run.CancelRequestedAt,
        run.Executions.Select(execution => RefreshExecutionDto.From(execution)!).ToArray());
}

/// <summary>What one transformation did in a refresh run.</summary>
public sealed record RefreshExecutionDto(
    Guid Id,
    Guid RunId,
    DateTimeOffset RunStartedAt,
    string TransformationId,
    int Position,
    bool Requested,
    int Revision,
    DataRefreshStatus Status,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    string? Reason,
    long? RowsRead,
    long? RowsAdded,
    long? RowsChanged)
{
    public static RefreshExecutionDto? From(DataRefreshExecution? execution) => execution is null
        ? null
        : new(
            execution.Id,
            execution.RunId,
            execution.RunStartedAt,
            execution.TransformationId,
            execution.Position,
            execution.Requested,
            execution.Revision,
            execution.Status,
            execution.StartedAt,
            execution.CompletedAt,
            execution.Reason,
            execution.RowsRead,
            execution.RowsAdded,
            execution.RowsChanged);
}

/// <summary>One page of runs or executions, the newest first.</summary>
public sealed record RefreshPageDto<T>(IReadOnlyList<T> Items, long TotalCount);
