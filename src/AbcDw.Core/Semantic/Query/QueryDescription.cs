namespace AbcDw.Semantic;

/// <summary>
/// What the answer to a query will look like, or what is wrong with the query: the one or
/// the other.
/// </summary>
/// <remarks>
/// A description is worked out from the query and the model alone. It promises the shape of
/// the answer and not that the answer can be had: where each column comes from is said with
/// it, and whether a database can supply that is for what reads the mappings to tell.
/// </remarks>
public sealed class QueryDescription
{
    /// <summary>The description of the root node, with those of its children inside it. Null when the query is wrong.</summary>
    public QueryNodeDescription? Root { get; init; }

    /// <summary>Everything that was found wrong with the query. None when it is described.</summary>
    public IReadOnlyList<QueryError> Errors { get; init; } = [];

    /// <summary>Whether the query was described.</summary>
    public bool IsValid => Errors.Count == 0;
}

/// <summary>What the rows of one node will be.</summary>
public sealed class QueryNodeDescription
{
    /// <summary>The ID of the node.</summary>
    public required string Id { get; init; }

    /// <summary>Whether the node gives members or aggregates.</summary>
    public required QueryNodeKind Kind { get; init; }

    /// <summary>The population the node asks.</summary>
    public required PopulationRef Source { get; init; }

    /// <summary>The ID of the population whose entities the members are.</summary>
    public required string Entity { get; init; }

    /// <summary>What there is one row for.</summary>
    public required QueryRows Rows { get; init; }

    /// <summary>
    /// The IDs of the nodes a row is under, from the root down to this node. A row is told
    /// from every other row of the answer by the <see cref="Identity"/> of the row of each of
    /// them, never by this node's alone: two states of the same name under two countries are
    /// two rows.
    /// </summary>
    public required IReadOnlyList<string> RowPath { get; init; }

    /// <summary>
    /// What tells one row of the node from another under the same row above: the segment
    /// values of an aggregate row, and the key of the entity for a member, shown or not.
    /// None for a node that gives one row.
    /// </summary>
    public required IReadOnlyList<QueryIdentity> Identity { get; init; }

    /// <summary>The members the rows are made from, before the node tells them apart by its segments.</summary>
    public required QueryMembers Members { get; init; }

    /// <summary>The columns, in the order they were asked for: segments, then attributes, then calculations, or the fields of a member.</summary>
    public required IReadOnlyList<QueryColumn> Columns { get; init; }

    /// <summary>How the rows are ordered. Rows that are equal by all of it are ordered by their identity.</summary>
    public IReadOnlyList<QuerySort> Sorts { get; init; } = [];

    /// <summary>What each row opens into.</summary>
    public IReadOnlyList<QueryChildDescription> Children { get; init; } = [];
}

/// <summary>The kind of a node.</summary>
public enum QueryNodeKind
{
    /// <summary>A row for each member.</summary>
    Members,

    /// <summary>A row for each combination of segment values, or one row.</summary>
    Aggregate,
}

/// <summary>What a node gives one row for.</summary>
public enum QueryRows
{
    /// <summary>Each member.</summary>
    EachMember,

    /// <summary>Each combination of segment values that has members.</summary>
    EachCombination,

    /// <summary>All the members together: exactly one row, also when there are no members.</summary>
    One,
}

/// <summary>One of the things that together tell a row of a node from another.</summary>
/// <param name="Output">The ID of the output that shows it, or null when it is not shown.</param>
/// <param name="Segment">The ID of the segment, for a row of an aggregate node.</param>
/// <param name="Field">The ID of the key field of the entity, for a row of a member.</param>
/// <param name="Kind">The kind of the value, when it is a value.</param>
/// <param name="Entity">The ID of the entity, when it is an entity: it is then told apart by that entity's key.</param>
public sealed record QueryIdentity(string? Output, string? Segment, string? Field, ValueKind? Kind, string? Entity);

/// <summary>What a row of a node opens into.</summary>
/// <param name="Scope">Where the members of the child start from.</param>
/// <param name="Through">The field that is followed from the row, for <see cref="QueryChildScope.Related"/>.</param>
/// <param name="Node">The description of the child.</param>
public sealed record QueryChildDescription(QueryChildScope Scope, string? Through, QueryNodeDescription Node);

/// <summary>One column of the rows of a node.</summary>
public sealed class QueryColumn
{
    /// <summary>The ID of the output. With the ID of the node it names the column.</summary>
    public required string Id { get; init; }

    /// <summary>The kind of the value, when the column holds values.</summary>
    public ValueKind? Kind { get; init; }

    /// <summary>The ID of the entity, when the column holds entities, each told by that entity's key.</summary>
    public string? Entity { get; init; }

    /// <summary>The forms the value is held in, the outermost first. None for one value.</summary>
    public IReadOnlyList<ValueForm> Forms { get; init; } = [];

    /// <summary>
    /// Whether a row can have nothing here. False only where the model tells that it cannot:
    /// a key field of the member itself, and a count, of the members of a row or of the
    /// members the member itself leads to. Everything else may be empty, a field because the
    /// model does not say that it is always filled.
    /// </summary>
    public required bool Nullable { get; init; }

    /// <summary>The way to the field, when the column is a field of a member.</summary>
    public string? Path { get; init; }

    /// <summary>
    /// What the field comes to, when it is what a population says of the members the member
    /// itself leads to: the way goes through a field that leads to a population, or the
    /// field is one an expression works out as such a way. Null for any other field.
    /// </summary>
    public QueryRelatedDescription? Related { get; init; }

    /// <summary>The segment, when the column is one.</summary>
    public QuerySegmentDescription? Segment { get; init; }

    /// <summary>The measure, when the column is an attribute or a calculation of one measure.</summary>
    public QueryMeasureDescription? Measure { get; init; }

    /// <summary>The measure that is divided and the one it is divided by, when the column is a division.</summary>
    public IReadOnlyList<QueryMeasureDescription>? Divide { get; init; }

    /// <summary>The subset, when the column is how many of the members of the row a subset holds.</summary>
    public QuerySubsetDescription? Subset { get; init; }
}

/// <summary>Where a segment of a column comes from.</summary>
/// <param name="Segment">The ID of the segment.</param>
/// <param name="DeclaredBy">The population that declares it: the one the node asks.</param>
/// <param name="IsWorkedOut">Whether it has an expression that works it out. One with none has nothing to be read from.</param>
public sealed record QuerySegmentDescription(string Segment, PopulationRef DeclaredBy, bool IsWorkedOut);

/// <summary>How many of the members of a row a subset of the population holds.</summary>
/// <param name="Subset">The ID of the subset.</param>
/// <param name="DeclaredBy">The population that declares the subset.</param>
/// <param name="Members">The members it is counted among: those of the row.</param>
public sealed record QuerySubsetDescription(string Subset, PopulationRef DeclaredBy, QueryMembers Members);

/// <summary>An attribute as a column reads it: which one, where it is declared, and over which members.</summary>
public sealed class QueryMeasureDescription
{
    /// <summary>The ID of the attribute.</summary>
    public required string Attribute { get; init; }

    /// <summary>Which members it was asked over.</summary>
    public required QueryMeasureScope Scope { get; init; }

    /// <summary>The condition a member of the scope meets to be counted, when the measure states one, or null.</summary>
    public Expression? Filter { get; init; }

    /// <summary>
    /// The population that declares the attribute. It is where the attribute is defined, not
    /// whose members it is worked out over: a count that all calls declare is, over the hot
    /// calls of a state, the number of those.
    /// </summary>
    public required PopulationRef DeclaredBy { get; init; }

    /// <summary>Whether the attribute has an expression that works it out. One with none has nothing to be read from.</summary>
    public required bool IsWorkedOut { get; init; }

    /// <summary>The members it is worked out over, before <see cref="Filter"/> narrows them.</summary>
    public required QueryMembers Members { get; init; }
}

/// <summary>
/// What is said of the members one member leads to, as a column of that member reads it:
/// which field leads to them, which attribute, where it is declared, and over which members
/// it is worked out.
/// </summary>
/// <remarks>
/// The members are the entities the field leads to: all that lead back to the member, or
/// those of them the expression of the field takes. Nothing else narrows them: not the
/// filter of the node, and not what narrows the query from outside, all of which say which
/// members the node has rows for.
/// </remarks>
public sealed class QueryRelatedDescription
{
    /// <summary>The ID of the field of the member's entity that leads to them.</summary>
    public required string Through { get; init; }

    /// <summary>The ID of the attribute, which the population of the entities the field leads to says of all of them.</summary>
    public required string Attribute { get; init; }

    /// <summary>The population that declares the attribute: that population.</summary>
    public required PopulationRef DeclaredBy { get; init; }

    /// <summary>Whether the attribute has an expression that works it out. One with none has nothing to be read from.</summary>
    public required bool IsWorkedOut { get; init; }

    /// <summary>The members it is worked out over: they start from the row of the node, through the field.</summary>
    public required QueryMembers Members { get; init; }
}

/// <summary>
/// Which entities of a population something is made from: where they start, and everything that
/// narrows them. All of it holds together: an entity is among them when it passes every part.
/// </summary>
public sealed class QueryMembers
{
    /// <summary>The ID of the population whose entities they are.</summary>
    public required string Entity { get; init; }

    /// <summary>
    /// The row they start from, when they are the entities a row of another population leads to:
    /// those the field leads to. Null when they start from every entity of the population that
    /// the person asking may see.
    /// </summary>
    public QueryStart? Start { get; init; }

    /// <summary>The IDs of the restrictions and filters of the context that narrow them.</summary>
    public IReadOnlyList<string> Context { get; init; } = [];

    /// <summary>The IDs of the nodes whose own filters narrow them.</summary>
    public IReadOnlyList<string> Filters { get; init; } = [];

    /// <summary>
    /// The rows they are within, from the outermost in: for each, the members are those
    /// under that row's value of each segment, or the one member that row is.
    /// </summary>
    public IReadOnlyList<QueryWithin> Within { get; init; } = [];

    internal QueryMembers WithFilterOf(string node) => Copy(filters: [.. Filters, node]);

    internal QueryMembers WithinRowOf(string node, IReadOnlyList<string> segments, bool isMember) =>
        Copy(within: [.. Within, new(node, segments, isMember)]);

    internal QueryMembers WithoutRows() => Copy(within: []);

    private QueryMembers Copy(IReadOnlyList<string>? filters = null, IReadOnlyList<QueryWithin>? within = null) =>
        new()
        {
            Entity = Entity,
            Start = Start,
            Context = Context,
            Filters = filters ?? Filters,
            Within = within ?? Within,
        };
}

/// <summary>The row that the members of a branch start from: they are what it leads to through one field.</summary>
/// <param name="Node">The ID of the node whose row it is.</param>
/// <param name="Through">The ID of the field of that row's entity that is followed.</param>
public sealed record QueryStart(string Node, string Through);

/// <summary>A row that members are within.</summary>
/// <param name="Node">The ID of the node whose row it is.</param>
/// <param name="Segments">The IDs of the segments whose values of that row the members have. None when the row is one member.</param>
/// <param name="IsMember">Whether the row is one member, which the members then are.</param>
public sealed record QueryWithin(string Node, IReadOnlyList<string> Segments, bool IsMember);
