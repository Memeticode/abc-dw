using System.Text.Json.Serialization;

namespace AbcDw.Server;

// The JSON documents of the transformation and refresh endpoints.

/// <summary>The SQL to look at before it is registered.</summary>
/// <param name="Sql">The SQL, which may hold the tags of incremental SQL.</param>
/// <param name="Incremental">
/// Its incremental SQL, one piece for each tag, when the two queries that come of it are
/// wanted. Left out, the SQL is looked at as its full query and its tags are not asked after.
/// </param>
/// <param name="Id">
/// The ID of the transformation the SQL is of, which refusals name, and whose table the
/// incremental query is run against when its rows are asked for.
/// </param>
/// <param name="IncrementalQuery">For the rows: true for the rows of the incremental query, not of the full one.</param>
public sealed record InspectTransformationRequest(
    string? Sql,
    IReadOnlyList<IncrementalFragmentDto>? Incremental = null,
    string? Id = null,
    bool? IncrementalQuery = null)
{
    /// <summary>The incremental SQL the request gives, which is none when it gives none.</summary>
    public IReadOnlyList<DataTransformationIncrementalFragment> Fragments() =>
        (Incremental ?? []).Select(fragment => fragment.ToFragment()).ToArray();
}

/// <summary>
/// What the database says a SELECT statement returns and reads. <c>FullSql</c> is the full
/// query, which is the SQL with every tag of incremental SQL left out and is what was looked
/// at. <c>IncrementalSql</c> is the incremental query, the SQL with each tag replaced by its
/// piece, or null when no incremental SQL was given. It is not looked at here: registering or
/// changing the transformation does that, with its table as it is to be.
/// </summary>
public sealed record TransformationInspectionDto(
    IReadOnlyList<ColumnDto> Columns, IReadOnlyList<TransformationReadDto> Reads, string FullSql, string? IncrementalSql)
{
    public static TransformationInspectionDto From(
        DataTransformationInspection inspection, string sql, IReadOnlyList<DataTransformationIncrementalFragment> fragments) => new(
        inspection.Columns.Select(ColumnDto.From).ToArray(),
        inspection.Dependencies.Select(TransformationReadDto.From).ToArray(),
        DataTransformationIncrementalFragment.FullSqlOf(sql),
        fragments.Count == 0 ? null : DataTransformationIncrementalFragment.IncrementalSqlOf(sql, fragments).Trim());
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
/// between, and every transformation that is built on it, or a dataset, the datasets of a
/// data source, or a reference, with every transformation that is built on them.
/// </summary>
/// <param name="Nodes">
/// Of one transformation: itself first, then what it is built on, the nearest first, then what
/// is built on it. Of a dataset: itself first, then what is built on it, the nearest first.
/// Of a data source: its datasets that a transformation reads, in name order, then the
/// transformations that read one of them, then those built on these. Of a reference: its
/// table first, then the table that records its changes when a transformation reads that,
/// then what is built on them.
/// Of all: the transformations, then the datasets and references they read.
/// </param>
/// <param name="Edges">
/// Which of them reads which. Of one transformation, one dataset, one data source, or one
/// reference, what a transformation built on it reads besides is left out.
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

        edges.AddRange(BackTo(graph, [TableOf(id)], downstream));
        return new(
            upstream.Prepend(NodeOf(id)).Concat(downstream.Select(NodeOf)).Select(TransformationReadDto.From).ToArray(),
            edges);
    }

    /// <summary>
    /// Things that are only read, datasets as it is, with every transformation built on them:
    /// those that read one of them, in order of their IDs, then those that read these, and so on.
    /// </summary>
    /// <param name="graph">The transformations and what they read.</param>
    /// <param name="reads">What is read, which comes first in the answer, in the order given, whether anything reads it or not.</param>
    public static TransformationGraphDto Below(DataTransformationGraph graph, IReadOnlyList<DataTransformationDependency> reads)
    {
        var downstream = reads
            .SelectMany(read => graph.GetDownstream(read.Relation))
            .Order(StringComparer.Ordinal)
            .Concat(reads.SelectMany(read => graph.GetDownstream(read.Relation, transitive: true)))
            .Distinct()
            .ToArray();
        return new(
            reads
                .Concat(downstream.Select(id => new DataTransformationDependency(
                    DataTransformationDependencyKind.Transformation, DataTransformationInternalDefinition.OutputTableOf(id))))
                .Select(TransformationReadDto.From)
                .ToArray(),
            BackTo(graph, reads.Select(read => read.Relation), downstream));
    }

    /// <summary>
    /// The datasets of a data source that a transformation reads, in name order, with every
    /// transformation built on them. A dataset nothing reads is not part of it.
    /// </summary>
    public static TransformationGraphDto BelowSource(DataTransformationGraph graph, string sourceId) =>
        Below(
            graph,
            graph.TransformationIds
                .SelectMany(id => graph.GetUpstream(id))
                .Where(read => read.Kind is DataTransformationDependencyKind.SourceDataset && read.SourceId == sourceId)
                .Distinct()
                .OrderBy(read => read.Relation.Name, StringComparer.Ordinal)
                .ToArray());

    /// <summary>
    /// A reference with every transformation built on it: its table, whether anything reads
    /// it or not, then the table that records its changes when a transformation reads that.
    /// A transformation whose foreign key refers to the reference counts as reading it.
    /// </summary>
    public static TransformationGraphDto BelowReference(DataTransformationGraph graph, string id)
    {
        var changes = ReferenceData.AuditTableOf(id);
        return Below(
            graph,
            new[] { ReferenceData.TableOf(id) }
                .Concat(graph.GetDownstream(changes).Count > 0 ? [changes] : Array.Empty<SqlObjectName>())
                .Select(table => new DataTransformationDependency(DataTransformationDependencyKind.Reference, table))
                .ToArray());
    }

    /// <summary>Of what the transformations built on some relations read, only what is on the way back to those.</summary>
    private static List<TransformationGraphEdgeDto> BackTo(
        DataTransformationGraph graph, IEnumerable<SqlObjectName> relations, IReadOnlyList<string> downstream)
    {
        var onTheWay = downstream.Select(DataTransformationInternalDefinition.OutputTableOf).Concat(relations).ToHashSet();
        return downstream
            .SelectMany(reader => graph.GetUpstream(reader)
                .Where(read => onTheWay.Contains(read.Relation))
                .Select(read => TransformationGraphEdgeDto.From(
                    read.Relation, DataTransformationInternalDefinition.OutputTableOf(reader))))
            .ToList();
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
/// before the columns of each revision were kept. <c>IdentityColumn</c> is the name of the
/// identity key the table had from the revision on, or null when it had none.
/// <c>Incremental</c> is the incremental SQL the revision had, one piece for each tag of its
/// SQL, and empty for a revision that was not refreshed incrementally.
/// </summary>
public sealed record TransformationRevisionDto(
    int Revision,
    string Sql,
    DateTimeOffset CreatedAt,
    string? CreatedBy,
    string? Comment,
    IReadOnlyList<ColumnDto>? Columns,
    IReadOnlyList<string> MergeKeyColumns,
    string? IdentityColumn,
    IReadOnlyList<IncrementalFragmentDto> Incremental)
{
    public static TransformationRevisionDto From(DataTransformationRevision revision) => new(
        revision.Revision,
        revision.InputSql,
        revision.CreatedAt,
        revision.CreatedBy,
        revision.Comment,
        revision.Columns?.Select(ColumnDto.From).ToArray(),
        revision.MergeKeyColumns.Select(column => column.Name).ToArray(),
        revision.IdentityColumn?.Name,
        revision.IncrementalFragments.Select(IncrementalFragmentDto.From).ToArray());
}

/// <summary>
/// A piece of incremental SQL: what stands where a tag of a transformation's SQL is when the
/// transformation is refreshed incrementally.
/// </summary>
/// <param name="Name">
/// The name of the tag the piece stands for, as in <c>{incremental:name}</c>. Null, or left
/// out, for the tag without a name, <c>{incremental}</c>.
/// </param>
/// <param name="Sql">The piece, with the word that joins it to what stands before the tag, such as WHERE or AND.</param>
public sealed record IncrementalFragmentDto(string? Name, string? Sql)
{
    public static IncrementalFragmentDto From(DataTransformationIncrementalFragment fragment) =>
        new(fragment.Name.Length == 0 ? null : fragment.Name, fragment.Sql);

    public DataTransformationIncrementalFragment ToFragment() => new(Name ?? "", Sql ?? "");
}

/// <summary>
/// One entry in the record of what was done to a transformation, with what it was called and
/// which revision it was at from then on. What a change did is told by setting its entry
/// against the one before it.
/// </summary>
/// <param name="Sequence">Which entry of the transformation it is: 1 for its first.</param>
/// <param name="Kind">
/// Registered or Changed, IndexAdded or IndexDropped for an index of its table, which
/// <paramref name="Index"/> then tells, or ConstraintAdded or ConstraintDropped for a constraint
/// of it, which <paramref name="Constraint"/> then tells. Existing for the first entry of a transformation that was there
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
/// <param name="Index">
/// The index an entry of the kind IndexAdded or IndexDropped is about, also once the index is
/// gone. Null for an entry of another kind.
/// </param>
/// <param name="Constraint">
/// The constraint an entry of the kind ConstraintAdded or ConstraintDropped is about, also once
/// the constraint is gone. Null for an entry of another kind.
/// </param>
/// <param name="ClearedTables">
/// The transformations whose tables a change cleared, its own first, for a change its table
/// could not take with its rows in it. Empty otherwise.
/// </param>
/// <param name="TagsAdded">
/// The tags the transformation was given by what the entry says was done, by the names they
/// had then. An entry of the kind TagsChanged did nothing but give and take tags, and one that
/// says the transformation was registered or changed can have done so as well. Empty otherwise.
/// </param>
/// <param name="TagsRemoved">The tags that were taken from it, by the names they had then. Empty otherwise.</param>
public sealed record TransformationChangeDto(
    int Sequence,
    DataTransformationChangeKind Kind,
    string? Name,
    string? Description,
    int Revision,
    DateTimeOffset ChangedAt,
    string? ChangedBy,
    string? Comment,
    TransformationIndexDto? Index,
    TransformationConstraintDto? Constraint,
    IReadOnlyList<string> ClearedTables,
    IReadOnlyList<string> TagsAdded,
    IReadOnlyList<string> TagsRemoved)
{
    /// <param name="change">The entry.</param>
    /// <param name="columns">The columns of the transformation's table, which say how the values of a check are written.</param>
    public static TransformationChangeDto From(DataTransformationChange change, IReadOnlyList<SqlColumn> columns) => new(
        change.Sequence,
        change.Kind,
        change.Name,
        change.Description,
        change.Revision,
        change.ChangedAt,
        change.ChangedBy,
        change.Comment,
        change.Index is { } index ? TransformationIndexDto.From(index) : null,
        change.Constraint is { } constraint ? TransformationConstraintDto.From(constraint, columns) : null,
        change.ClearedTables,
        change.TagsAdded,
        change.TagsRemoved);
}

/// <summary>A constraint of a transformation's table: a rule its rows keep, which a refresh that would break it fails on.</summary>
/// <param name="Name">
/// The name the constraint has in the database, which AbcDw made up so that no two constraints
/// have the same one. It says nothing of the constraint: it is what the constraint is dropped by.
/// </param>
/// <param name="Kind">
/// <c>Unique</c>, when no two rows may hold the same values in its columns, <c>Check</c>, when
/// every row meets a condition, or <c>ForeignKey</c>, when every row refers to a row of a
/// reference or of another transformation.
/// </param>
/// <param name="Columns">The columns that are unique together, the ones a check reads, or the ones that refer to another table.</param>
/// <param name="Description">
/// What the constraint asks, in words, such as <c>customer is unique</c>, <c>amount is at least 0</c>,
/// or <c>customer_id refers to customer_id of transformation 'customers'</c>.
/// </param>
/// <param name="Condition">What a check asks of every row. Null for the other kinds.</param>
/// <param name="Target">What a foreign key refers to. Null for the other kinds.</param>
public sealed record TransformationConstraintDto(
    string Name,
    DataTransformationConstraintKind Kind,
    IReadOnlyList<string> Columns,
    string Description,
    ReferenceCheckConditionDto? Condition,
    TransformationForeignKeyTargetDto? Target)
{
    public static TransformationConstraintDto From(DataTransformationConstraint constraint, IReadOnlyList<SqlColumn> columns) => new(
        constraint.Name,
        constraint.Kind,
        constraint.Columns.Select(column => column.Name).ToArray(),
        constraint.Describe(columns),
        constraint.Condition is null ? null : ReferenceCheckConditionDto.From(constraint.Condition),
        constraint.Target is { } target
            ? new TransformationForeignKeyTargetDto(
                target.Kind, target.Id, target.Columns.Select(column => column.Name).ToArray(), RelationNameDto.From(target.Table))
            : null);
}

/// <summary>What a foreign key of a transformation's table refers to.</summary>
/// <param name="Kind"><c>Reference</c> or <c>Transformation</c>.</param>
/// <param name="Id">The ID of the reference, or of the transformation.</param>
/// <param name="Columns">
/// The columns of its key, paired in order with the columns of the foreign key: the key of a
/// reference, or of a transformation its merge key or its identity key.
/// </param>
/// <param name="Table">The table of the reference or of the transformation.</param>
public sealed record TransformationForeignKeyTargetDto(
    DataTransformationDependencyKind Kind, string Id, IReadOnlyList<string> Columns, RelationNameDto Table);

/// <summary>What a foreign key that is asked for is to refer to.</summary>
/// <param name="Kind"><c>Reference</c> or <c>Transformation</c>.</param>
/// <param name="Id">The ID of the reference, or of the transformation.</param>
/// <param name="Columns">
/// The columns of the key to refer to, paired in order with the columns of the foreign key: the
/// key of a reference, or of a transformation its merge key or its identity key. Left out, the
/// key of the reference, or the key of the transformation's table.
/// </param>
public sealed record TransformationForeignKeyTargetRequest(
    [property: JsonRequired] DataTransformationDependencyKind Kind,
    [property: JsonRequired] string Id,
    IReadOnlyList<string>? Columns = null);

/// <summary>The request to give the table of a transformation a constraint. The constraint gets its name from AbcDw.</summary>
/// <param name="Kind"><c>Unique</c>, <c>Check</c>, or <c>ForeignKey</c>.</param>
/// <param name="Columns">The columns that are to be unique together, for <c>Unique</c>, or that are to refer to another table, for <c>ForeignKey</c>.</param>
/// <param name="Condition">What every row is to meet, for <c>Check</c>.</param>
/// <param name="Target">What the columns are to refer to, for <c>ForeignKey</c>.</param>
/// <param name="Comment">Why it is added, which the history of the transformation keeps.</param>
public sealed record AddTransformationConstraintRequest(
    [property: JsonRequired] DataTransformationConstraintKind Kind,
    IReadOnlyList<string>? Columns = null,
    ReferenceCheckConditionDto? Condition = null,
    TransformationForeignKeyTargetRequest? Target = null,
    string? Comment = null);

/// <summary>An index of a transformation's table.</summary>
/// <param name="Name">
/// The name the index has in the database, which AbcDw made up so that no two indexes have the
/// same one. It says nothing of the index: it is what the index is dropped by.
/// </param>
/// <param name="Columns">What the index is ordered by, most significant first.</param>
public sealed record TransformationIndexDto(string Name, IReadOnlyList<TransformationIndexColumnDto> Columns)
{
    public static TransformationIndexDto From(DataTransformationIndex index) => new(
        index.Name,
        index.KeyColumns.Select(key => new TransformationIndexColumnDto(key.Column.Name, key.Descending)).ToArray());
}

/// <summary>One of the columns an index is ordered by.</summary>
/// <param name="Name">The column.</param>
/// <param name="IsDescending">Whether the index runs from the largest value to the smallest in this column.</param>
public sealed record TransformationIndexColumnDto([property: JsonRequired] string Name, bool IsDescending = false);

/// <summary>The request to give the table of a transformation an index. The index gets its name from AbcDw.</summary>
/// <param name="Columns">The columns the index is to be ordered by, most significant first.</param>
/// <param name="Comment">Why it is added, which the history of the transformation keeps.</param>
public sealed record AddTransformationIndexRequest(IReadOnlyList<TransformationIndexColumnDto>? Columns, string? Comment = null);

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
/// <param name="Id">The ID to register it under.</param>
/// <param name="Name">What it is called where it is shown to people, when that is not its ID.</param>
/// <param name="Description">What it is for.</param>
/// <param name="Sql">
/// One SELECT statement that returns its rows. It may hold the tags of incremental SQL,
/// <c>{incremental}</c> or <c>{incremental:name}</c>, each of which <paramref name="Incremental"/>
/// then has a piece for.
/// </param>
/// <param name="Columns">The columns the SQL returns, as the table is to have them.</param>
/// <param name="MergeKeyColumns">The columns a refresh matches the rows of the input with the rows of the table on.</param>
/// <param name="Comment">Why it is registered or changed.</param>
/// <param name="IdentityColumn">
/// The name of the identity key the table is to have: a column the database numbers, which is
/// the table's primary key and which the SQL does not return. Null or empty for none. A
/// transformation that has one keeps it, unless a change that clears its table takes it away or renames it.
/// </param>
/// <param name="ClearTable">
/// For a change, whether its table may be cleared: a change that its table cannot take with its
/// rows in it is refused without it. A preview tells, in its warnings, what such a change clears.
/// </param>
/// <param name="Incremental">
/// The incremental SQL: one piece for each tag of the SQL, which stands where the tag is when
/// the transformation is refreshed incrementally. Null or empty for a transformation that is
/// not, whose SQL then has no tags. A change that leaves it out takes the incremental SQL away.
/// </param>
/// <param name="TagIds">
/// The tags it is marked with, by their numbers, which are no tags of incremental SQL. Empty
/// for none. Left out, a transformation that is registered has none, and one that is changed
/// keeps the ones it has.
/// </param>
public sealed record TransformationRequest(
    string? Id,
    string? Name,
    string? Description,
    string? Sql,
    IReadOnlyList<ColumnDto>? Columns,
    IReadOnlyList<string>? MergeKeyColumns,
    string? Comment,
    string? IdentityColumn = null,
    bool? ClearTable = null,
    IReadOnlyList<IncrementalFragmentDto>? Incremental = null,
    IReadOnlyList<int>? TagIds = null)
{
    public DataTransformation ToTransformation(string? id = null) => new()
    {
        TagIds = TagIds,
        Id = id ?? Id ?? "",
        Name = Name,
        Description = Description,
        InputSql = Sql ?? "",
        IncrementalFragments = (Incremental ?? []).Select(fragment => fragment.ToFragment()).ToArray(),
        Columns = (Columns ?? []).Select(column => column.ToColumn()).ToArray(),
        MergeKeyColumns = (MergeKeyColumns ?? []).Select(name => new SqlColumnName(name)).ToArray(),
        IdentityColumn = string.IsNullOrEmpty(IdentityColumn) ? null : new SqlColumnName(IdentityColumn),
    };
}

/// <summary>One entry in the list of transformations, with how it stands and how its validations do.</summary>
/// <remarks>
/// <c>Cleared</c> says that a change cleared its table and that it has not been refreshed since,
/// whatever <c>LatestExecution</c> says. Null otherwise. <c>Tags</c> are the tags it is marked
/// with, in order of their names.
/// </remarks>
public sealed record TransformationSummaryDto(
    string Id,
    string? Name,
    string? Description,
    int Revision,
    PublicationDto? Publication,
    RefreshExecutionDto? LatestExecution,
    ValidationSummaryDto Validations,
    TableClearedDto? Cleared,
    IReadOnlyList<TransformationMarkDto> Tags);

/// <summary>A tag a transformation is marked with, as it is said with the transformation.</summary>
/// <param name="Id">The number that stands for the tag.</param>
/// <param name="Name">What the tag is called now.</param>
/// <param name="Description">What it means, or null when that was not said.</param>
/// <param name="Color">The colour it is shown in, by its name, or null when it has none.</param>
public sealed record TransformationMarkDto(int Id, string Name, string? Description, DataTransformationTagColor? Color)
{
    /// <summary>The tags of the numbers given, in the order the tags are listed in: by name.</summary>
    /// <param name="tags">The tags there are, in order of their names.</param>
    /// <param name="ids">The numbers of the tags a transformation is marked with.</param>
    public static IReadOnlyList<TransformationMarkDto> Of(IReadOnlyList<DataTransformationTag> tags, IReadOnlyList<int> ids) => tags
        .Where(tag => ids.Contains(tag.Id))
        .Select(tag => new TransformationMarkDto(tag.Id, tag.Name, tag.Description, tag.Color))
        .ToArray();
}

/// <summary>The request to mark a transformation with tags, and with no others.</summary>
/// <param name="TagIds">The tags it is to be marked with, by their numbers. Empty, or left out, for none.</param>
/// <param name="Comment">Why, which is kept with the entry of the transformation's changes.</param>
public sealed record SetTransformationTagsRequest(IReadOnlyList<int>? TagIds, string? Comment = null);

/// <summary>That a change cleared the table of a transformation, which has not been refreshed since.</summary>
/// <param name="ByTransformationId">The transformation that was changed: this one, or one whose rows its rows referred to.</param>
/// <param name="At">When.</param>
/// <param name="By">Who made the change, when that is known.</param>
public sealed record TableClearedDto(string ByTransformationId, DateTimeOffset At, string? By)
{
    public static TableClearedDto? From(DataTransformationTableCleared? cleared) =>
        cleared is null ? null : new(cleared.ByTransformationId, cleared.At, cleared.By);
}

/// <summary>
/// A registered transformation: its definition, what it reads and what reads it, how it
/// stands, how its validations stand, and what no longer agrees with the database.
/// <c>IdentityColumn</c> is the name of its identity key, the column the database numbers and
/// that is the table's primary key, or null when it has none. It is not among <c>Columns</c>,
/// which are the ones the SQL returns, and it is the first column of its rows. <c>Indexes</c> are the
/// indexes its table was given, and <c>Constraints</c> the constraints, each in the order they were added. <c>Cleared</c> says that a change cleared its table and that it has not been refreshed since.
/// <c>Incremental</c> is its incremental SQL, one piece for each tag of <c>Sql</c> in the order
/// the tags first stand there, and empty for a transformation that is not refreshed
/// incrementally. <c>IncrementalSql</c> is its incremental query, which is <c>Sql</c> with each
/// tag replaced by its piece, or null when it has none. <c>FullSql</c> is its full query,
/// which is <c>Sql</c> with every tag left out. <c>Tags</c> are the tags it is marked with, in
/// order of their names, which are no tags of incremental SQL. The tags that name an
/// environment variable, <c>{env:name}</c>, stand in <c>Sql</c>, <c>FullSql</c>, and
/// <c>IncrementalSql</c> as they were written: what the database is given has the variable's
/// value there. <c>EarlierValues</c> says which of those variables were given another value
/// since its table was last loaded whole, each with the value the rows were loaded with:
/// empty when the table holds what the present values produce.
/// </summary>
public sealed record TransformationDto(
    string Id,
    string? Name,
    string? Description,
    string Sql,
    IReadOnlyList<ColumnDto> Columns,
    IReadOnlyList<string> MergeKeyColumns,
    string? IdentityColumn,
    IReadOnlyList<TransformationIndexDto> Indexes,
    IReadOnlyList<TransformationConstraintDto> Constraints,
    int Revision,
    RelationNameDto Table,
    IReadOnlyList<TransformationReadDto> Reads,
    IReadOnlyList<string> ReadBy,
    PublicationDto? Publication,
    RefreshExecutionDto? LatestExecution,
    ValidationSummaryDto Validations,
    IReadOnlyList<string> Problems,
    TableClearedDto? Cleared,
    IReadOnlyList<IncrementalFragmentDto> Incremental,
    string? IncrementalSql,
    string FullSql,
    IReadOnlyList<TransformationMarkDto> Tags,
    IReadOnlyList<EarlierValueDto> EarlierValues);

/// <summary>An earlier value of an environment variable that the table of a transformation still holds rows of.</summary>
/// <param name="Variable">The name of the variable.</param>
/// <param name="Kind">The kind of value it held: <c>Text</c>, <c>Integer</c>, <c>Decimal</c>, <c>Date</c>, or <c>Boolean</c>.</param>
/// <param name="Value">The value it had when the table was last loaded whole, as it is written.</param>
/// <param name="ChangedAt">When it was given another value.</param>
public sealed record EarlierValueDto(string Variable, EnvironmentVariableKind Kind, string Value, DateTimeOffset ChangedAt)
{
    public static EarlierValueDto From(DataTransformationEarlierValue earlier) =>
        new(earlier.Variable, earlier.Kind, earlier.Value, earlier.ChangedAt);
}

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
/// <param name="Comment">Why the refresh is asked for.</param>
/// <param name="Type">
/// <c>Incremental</c>, which it is when left out, or <c>Reload</c>. An incremental refresh adds
/// and changes the rows the incremental query of a transformation returns and deletes none, and
/// reloads every transformation that cannot take one. A reload brings each table to exactly
/// what its SQL returns, and deletes the rows that left.
/// </param>
public sealed record StartRefreshRequest(
    bool? All,
    IReadOnlyList<string>? TransformationIds,
    bool? WithUpstream,
    bool? WithDownstream,
    string? Comment,
    DataRefreshType? Type = null);

/// <summary>
/// A refresh run with its executions: what was asked, and what came of it for each
/// transformation the run covered, with a summary of that for whoever wants to know how the
/// run went without reading every execution.
/// </summary>
/// <remarks>
/// <c>Type</c> is how the run was asked to refresh, <c>Reload</c> or <c>Incremental</c>: what
/// each transformation did is its execution's <c>load</c>. <c>Coverage</c> is how many of the
/// transformations the run covers: <c>All</c>, <c>Some</c>, or <c>Single</c>.
/// </remarks>
public sealed record RefreshRunDto(
    Guid Id,
    DataRefreshType Type,
    DataRefreshCoverage Coverage,
    DataRefreshScope Scope,
    string? RequestedBy,
    string? Comment,
    DataRefreshStatus Status,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset? CancelRequestedAt,
    RefreshSummaryDto Summary,
    IReadOnlyList<RefreshExecutionDto> Executions)
{
    public static RefreshRunDto From(DataRefreshRun run) => new(
        run.Id,
        run.Type,
        run.Coverage,
        run.Scope,
        run.RequestedBy,
        run.Comment,
        run.Status,
        run.StartedAt,
        run.CompletedAt,
        run.CancelRequestedAt,
        RefreshSummaryDto.From(run.Summary),
        run.Executions.Select(execution => RefreshExecutionDto.From(execution)!).ToArray());
}

/// <summary>
/// What a refresh run came to, at a glance. Whether everything was loaded is the run's own
/// status. Whether what was loaded is what it should be is told here: a validation that did
/// not pass leaves the run succeeded and is counted under <c>validations</c>. Of a run that is
/// still running, it is what has come of it so far.
/// </summary>
/// <param name="Transformations">How many of the run's transformations ended in which way. <c>waiting</c> are the ones that have not ended.</param>
/// <param name="Validations">
/// How the validations of what the run published went, taken together: how many were checked,
/// passed, and did not pass as warnings and as errors, what that comes to, and how many
/// transformations published without all their validations having been checked.
/// </param>
/// <param name="NotPublished">The transformations that ended without publishing, in the order of the run, each with how it ended and why.</param>
/// <param name="ValidationProblems">The transformations that published rows that a validation did not pass, each with how many warnings and errors.</param>
public sealed record RefreshSummaryDto(
    DataRefreshTransformationCounts Transformations,
    DataRefreshValidationCounts Validations,
    IReadOnlyList<RefreshNotPublishedDto> NotPublished,
    IReadOnlyList<RefreshValidationProblemDto> ValidationProblems)
{
    public static RefreshSummaryDto From(DataRefreshSummary summary) => new(
        summary.Transformations,
        summary.Validations,
        summary.NotPublished
            .Select(execution => new RefreshNotPublishedDto(execution.TransformationId, execution.Status, execution.Reason))
            .ToArray(),
        summary.ValidationProblems
            .Select(execution => new RefreshValidationProblemDto(
                execution.TransformationId, execution.ValidationWarnings ?? 0, execution.ValidationErrors ?? 0))
            .ToArray());
}

/// <summary>A transformation that ended a refresh run without publishing: how it ended, and why.</summary>
public sealed record RefreshNotPublishedDto(string TransformationId, DataRefreshStatus Status, string? Reason);

/// <summary>A transformation that published rows in a refresh run that a validation did not pass, with how many of each severity did not.</summary>
public sealed record RefreshValidationProblemDto(string TransformationId, int Warnings, int Errors);

/// <summary>
/// What one transformation did in a refresh run. The rows its table held before and after
/// are there for an execution that got as far as counting them, and how many rows it read,
/// added, changed, and deleted for one that published. How its validations went is there once every one of
/// them has been checked against what it published: how many there were, how many warnings
/// and errors did not pass, and what that comes to. <c>Load</c> is which load it ran,
/// <c>Reload</c> or <c>Incremental</c>, or null when it did not get as far as choosing or was
/// recorded before the two were told apart. <c>ReloadReason</c> says why it reloaded in a run
/// that was asked to refresh incrementally: <c>NoIncrementalSql</c>, <c>EmptyTable</c>, or
/// <c>DefinitionChanged</c>, and null when it did what its run was asked.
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
    long? RowsDeleted,
    long? RowsBefore,
    long? RowsAfter,
    int? Validations,
    int? ValidationWarnings,
    int? ValidationErrors,
    DataValidationStatus? ValidationStatus,
    DataRefreshType? Load,
    DataRefreshReloadReason? ReloadReason)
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
            execution.RowsDeleted,
            execution.RowsBefore,
            execution.RowsAfter,
            execution.Validations,
            execution.ValidationWarnings,
            execution.ValidationErrors,
            execution.ValidationStatus,
            execution.Load,
            execution.ReloadReason);
}

/// <summary>One page of runs, of executions, or of the checks of a validation, the newest first.</summary>
public sealed record RefreshPageDto<T>(IReadOnlyList<T> Items, long TotalCount);
