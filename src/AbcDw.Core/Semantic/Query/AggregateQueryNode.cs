namespace AbcDw.Semantic;

/// <summary>
/// The part of a query that gives a row for each combination of segment values: the calls by
/// country, with their number in each.
/// </summary>
/// <remarks>
/// <para>
/// The members are told apart by the segments, and each row says what holds for the members
/// under its values. With no segment there is one row, for all the members. A segment that a
/// member has no value for makes a row of its own, which is not the row for all members: that
/// one comes from asking without the segment.
/// </para>
/// <para>
/// What a row says is an attribute of the population, worked out over the members of that
/// row, or a calculation over such attributes.
/// </para>
/// </remarks>
public sealed class AggregateQueryNode : QueryNode
{
    /// <summary>The segments the members are told apart by. None for one row.</summary>
    public IReadOnlyList<QuerySegment> Segments { get; init; } = [];

    /// <summary>The attributes of the population to show, each worked out over the members of the row.</summary>
    public IReadOnlyList<QueryAttribute> Attributes { get; init; } = [];

    /// <summary>What is worked out beside them, from attributes over the members of this row, of the row above, or of all rows.</summary>
    public IReadOnlyList<QueryCalculation> Calculations { get; init; } = [];
}

/// <summary>A segment the rows of a node are told apart by.</summary>
/// <param name="Id">The ID of the output, which no other output of the node has.</param>
/// <param name="Segment">The ID of a segment of the population, its own or inherited.</param>
public sealed record QuerySegment(string Id, string Segment);

/// <summary>An attribute of the population, shown for the members of each row.</summary>
/// <param name="Id">The ID of the output, which no other output of the node has.</param>
/// <param name="Attribute">The ID of an attribute of the population, its own or inherited.</param>
public sealed record QueryAttribute(string Id, string Attribute);
