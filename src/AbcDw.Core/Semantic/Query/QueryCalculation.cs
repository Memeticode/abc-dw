namespace AbcDw.Semantic;

/// <summary>
/// Something a row of an aggregate node says that takes more than its own members to work
/// out: a share of the row above, a rate among all rows.
/// </summary>
/// <remarks>
/// <para>
/// It is one measure, or one measure divided by another. It says exactly one of the two. A
/// measure is an attribute with the members it is worked out over, so a rate is two counts
/// that are each counted where they are said to be, never an average of the rates below.
/// </para>
/// <para>
/// A division gives a number that may have a fraction, such as 0.25 for a quarter, and gives
/// nothing when what it divides by is nothing or zero, or when what is divided is nothing.
/// </para>
/// </remarks>
public sealed class QueryCalculation
{
    /// <summary>The ID of the output, which no other output of the node has.</summary>
    public required string Id { get; init; }

    /// <summary>The measure, when the calculation is one measure.</summary>
    public QueryMeasure? Measure { get; init; }

    /// <summary>The measure that is divided and the measure it is divided by, when the calculation is a division.</summary>
    public IReadOnlyList<QueryMeasure>? Divide { get; init; }
}

/// <summary>An attribute, with the members it is worked out over.</summary>
/// <param name="Attribute">
/// The ID of an attribute: of the population named here, when one is, and of the population
/// the node asks otherwise.
/// </param>
/// <param name="Scope">Which members it is worked out over.</param>
/// <param name="Population">
/// The ID of a named population of the same entity, to count only its members among those of
/// the scope: the hot leads among the calls of a row. It narrows and never widens. Null for
/// all members of the scope.
/// </param>
public sealed record QueryMeasure(string Attribute, QueryMeasureScope Scope = QueryMeasureScope.Current, string? Population = null);

/// <summary>Which members a measure is worked out over.</summary>
public enum QueryMeasureScope
{
    /// <summary>The members of the row itself.</summary>
    Current,

    /// <summary>
    /// The members of the row above that this row was opened from, as that row has them:
    /// without the population, the filter, and the segments of this node.
    /// </summary>
    Parent,

    /// <summary>
    /// The members of the row with every grouping taken away, of this node and of the rows
    /// above it: everything that could have been in any row. Populations and filters stay.
    /// </summary>
    Total,
}
