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

/// <summary>
/// Transformations and what they read, as a graph: either all of them, or one with the chains
/// it is part of, which is everything it is built on, however many transformations lie
/// between, and every transformation that is built on it.
/// </summary>
/// <param name="Nodes">
/// Of one transformation: itself first, then what it is built on, the nearest first, then what
/// is built on it. Of all: the transformations, then the datasets and references they read.
/// </param>
/// <param name="Edges">
/// Which of them reads which. Of one transformation, what a transformation built on it reads
/// besides is left out.
/// </param>
public sealed record TransformationGraphDto(IReadOnlyList<TransformationReadDto> Nodes, IReadOnlyList<TransformationGraphEdgeDto> Edges)
{
    /// <summary>
    /// Every transformation with everything any of them reads: the transformations first, in
    /// order of their IDs, then the datasets and references, in name order.
    /// </summary>
    public static TransformationGraphDto Of(DataTransformationGraph graph)
    {
        var ids = graph.TransformationIds.Order(StringComparer.Ordinal).ToArray();
        var reads = ids.SelectMany(id => graph.GetUpstream(id).Select(read => (Reader: id, Read: read))).ToArray();
        var outside = reads
            .Select(each => each.Read)
            .Where(read => read.Kind is not DataTransformationDependencyKind.Transformation)
            .DistinctBy(read => read.Relation)
            .OrderBy(read => read.Relation.Schema, StringComparer.Ordinal)
            .ThenBy(read => read.Relation.Name, StringComparer.Ordinal);
        return new(
            ids.Select(id => new DataTransformationDependency(
                    DataTransformationDependencyKind.Transformation, DataTransformationInternalDefinition.OutputTableOf(id)))
                .Concat(outside)
                .Select(TransformationReadDto.From)
                .ToArray(),
            reads
                .Select(each => TransformationGraphEdgeDto.From(
                    each.Read.Relation, DataTransformationInternalDefinition.OutputTableOf(each.Reader)))
                .ToArray());
    }

    /// <summary>One transformation with the chains it is part of.</summary>
    public static TransformationGraphDto From(DataTransformationGraph graph, string id)
    {
        static SqlObjectName TableOf(string transformation) => DataTransformationInternalDefinition.OutputTableOf(transformation);
        static DataTransformationDependency NodeOf(string transformation) =>
            new(DataTransformationDependencyKind.Transformation, TableOf(transformation));

        var upstream = graph.GetUpstream(id, transitive: true);
        var downstream = graph.GetDownstream(id, transitive: true);
        var edges = new List<TransformationGraphEdgeDto>();

        // Everything this transformation and those it is built on read.
        var builtOn = upstream
            .Where(read => read.Kind is DataTransformationDependencyKind.Transformation && graph.Contains(read.Id))
            .Select(read => read.Id);
        foreach (var reader in builtOn.Prepend(id))
        {
            edges.AddRange(graph.GetUpstream(reader).Select(read => TransformationGraphEdgeDto.From(read.Relation, TableOf(reader))));
        }

        // Of what the transformations built on this one read, only what is on the way back to it.
        var onTheWay = downstream.Select(TableOf).Append(TableOf(id)).ToHashSet();
        foreach (var reader in downstream)
        {
            edges.AddRange(graph.GetUpstream(reader)
                .Where(read => onTheWay.Contains(read.Relation))
                .Select(read => TransformationGraphEdgeDto.From(read.Relation, TableOf(reader))));
        }

        return new(
            upstream.Prepend(NodeOf(id)).Concat(downstream.Select(NodeOf)).Select(TransformationReadDto.From).ToArray(),
            edges);
    }
}

/// <summary>One thing reading another.</summary>
/// <param name="Read">The relation that is read.</param>
/// <param name="Reader">The table of the transformation whose input reads it.</param>
public sealed record TransformationGraphEdgeDto(RelationNameDto Read, RelationNameDto Reader)
{
    public static TransformationGraphEdgeDto From(SqlObjectName read, SqlObjectName reader) =>
        new(RelationNameDto.From(read), RelationNameDto.From(reader));
}

/// <summary>
/// One revision of a transformation. <c>Columns</c> is null for a revision that was recorded
/// before the columns of each revision were kept.
/// </summary>
public sealed record TransformationRevisionDto(
    int Revision,
    string Sql,
    DateTimeOffset CreatedAt,
    string? CreatedBy,
    string? Comment,
    IReadOnlyList<ColumnDto>? Columns,
    IReadOnlyList<string> MergeKeyColumns)
{
    public static TransformationRevisionDto From(DataTransformationRevision revision) => new(
        revision.Revision,
        revision.InputSql,
        revision.CreatedAt,
        revision.CreatedBy,
        revision.Comment,
        revision.Columns?.Select(ColumnDto.From).ToArray(),
        revision.MergeKeyColumns.Select(column => column.Name).ToArray());
}

/// <summary>
/// One entry in the record of what was done to a transformation, with what it was called and
/// which revision it was at from then on. What a change did is told by setting its entry
/// against the one before it.
/// </summary>
/// <param name="Sequence">Which entry of the transformation it is: 1 for its first.</param>
/// <param name="Kind">
/// Registered or Changed. Existing for the first entry of a transformation that was there
/// before changes were kept: it says what the transformation was then, and nothing was done.
/// </param>
/// <param name="Name">What the transformation was called from then on. Null when it had no name but its ID.</param>
/// <param name="Description">What it was said to be for from then on.</param>
/// <param name="Revision">
/// The revision its definition was at from then on, whose SQL and columns the revisions give.
/// It is higher than in the entry before when the SQL or the columns were changed, and the
/// same when they were not.
/// </param>
/// <param name="ChangedAt">When it was done.</param>
/// <param name="ChangedBy">Who did it.</param>
/// <param name="Comment">Why, when whoever did it said so.</param>
public sealed record TransformationChangeDto(
    int Sequence,
    DataTransformationChangeKind Kind,
    string? Name,
    string? Description,
    int Revision,
    DateTimeOffset ChangedAt,
    string? ChangedBy,
    string? Comment)
{
    public static TransformationChangeDto From(DataTransformationChange change) => new(
        change.Sequence,
        change.Kind,
        change.Name,
        change.Description,
        change.Revision,
        change.ChangedAt,
        change.ChangedBy,
        change.Comment);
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
    IReadOnlyList<string>? MergeKeyColumns,
    string? Comment)
{
    public DataTransformation ToTransformation(string? id = null) => new()
    {
        Id = id ?? Id ?? "",
        Name = Name,
        Description = Description,
        InputSql = Sql ?? "",
        Columns = (Columns ?? []).Select(column => column.ToColumn()).ToArray(),
        MergeKeyColumns = (MergeKeyColumns ?? []).Select(name => new SqlColumnName(name)).ToArray(),
    };
}

/// <summary>One entry in the list of transformations, with how it stands and how its validations do.</summary>
public sealed record TransformationSummaryDto(
    string Id,
    string? Name,
    string? Description,
    int Revision,
    PublicationDto? Publication,
    RefreshExecutionDto? LatestExecution,
    ValidationSummaryDto Validations);

/// <summary>
/// A registered transformation: its definition, what it reads and what reads it, how it
/// stands, how its validations stand, and what no longer agrees with the database.
/// </summary>
public sealed record TransformationDto(
    string Id,
    string? Name,
    string? Description,
    string Sql,
    IReadOnlyList<ColumnDto> Columns,
    IReadOnlyList<string> MergeKeyColumns,
    int Revision,
    RelationNameDto Table,
    IReadOnlyList<TransformationReadDto> Reads,
    IReadOnlyList<string> ReadBy,
    PublicationDto? Publication,
    RefreshExecutionDto? LatestExecution,
    ValidationSummaryDto Validations,
    IReadOnlyList<string> Problems);

/// <summary>What the table of a transformation holds: the outcome of the last refresh of it that succeeded.</summary>
public sealed record PublicationDto(int Revision, Guid ExecutionId, DateTimeOffset PublishedAt, long RowCount)
{
    public static PublicationDto? From(DataTransformationPublication? publication) => publication is null
        ? null
        : new(publication.Revision, publication.ExecutionId, publication.PublishedAt, publication.RowCount);
}

/// <summary>
/// What to refresh: either everything, or the transformations that are named. A request has
/// to say one of the two, so that one that names nothing by mistake refreshes nothing.
/// </summary>
/// <param name="All">True to refresh every registered transformation.</param>
/// <param name="TransformationIds">The transformations to refresh, when not all of them.</param>
/// <param name="WithUpstream">True to refresh, before the ones that are named, every transformation they read.</param>
/// <param name="WithDownstream">True to refresh, after the ones that are named, every transformation that reads them.</param>
/// <param name="Reload">True to empty each table before it is loaded.</param>
/// <param name="Comment">Why the refresh is asked for.</param>
public sealed record StartRefreshRequest(
    bool? All,
    IReadOnlyList<string>? TransformationIds,
    bool? WithUpstream,
    bool? WithDownstream,
    bool? Reload,
    string? Comment);

/// <summary>
/// A refresh run with its executions: what was asked, and what came of it for each
/// transformation the run covered.
/// </summary>
public sealed record RefreshRunDto(
    Guid Id,
    DataRefreshType Type,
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
        run.Type,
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

/// <summary>
/// What one transformation did in a refresh run. The rows its table held before and after
/// are there for an execution that got as far as counting them, and whether the table was
/// emptied first for one that published. How its validations went is there once every one of
/// them has been checked against what it published: how many there were, how many warnings
/// and errors did not pass, and what that comes to.
/// </summary>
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
    long? RowsChanged,
    long? RowsBefore,
    long? RowsAfter,
    bool? Reloaded,
    int? Validations,
    int? ValidationWarnings,
    int? ValidationErrors,
    DataValidationStatus? ValidationStatus)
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
            execution.RowsChanged,
            execution.RowsBefore,
            execution.RowsAfter,
            execution.Reloaded,
            execution.Validations,
            execution.ValidationWarnings,
            execution.ValidationErrors,
            execution.ValidationStatus);
}

/// <summary>One page of runs, of executions, or of the checks of a validation, the newest first.</summary>
public sealed record RefreshPageDto<T>(IReadOnlyList<T> Items, long TotalCount);
