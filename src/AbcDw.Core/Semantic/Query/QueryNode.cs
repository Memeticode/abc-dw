namespace AbcDw.Semantic;

/// <summary>
/// One part of a query: a population that is asked, which of its members are taken, how the
/// rows are ordered, and what each row opens into.
/// </summary>
/// <remarks>
/// A node is one of two kinds. A <see cref="MemberQueryNode"/> gives a row for each member,
/// and an <see cref="AggregateQueryNode"/> a row for each combination of segment values.
/// Which population is asked and which kind of rows is given are two separate things: the
/// calls that are hot leads and their count by state are asked of the same population, the
/// calls, with the same filter.
/// </remarks>
public abstract class QueryNode
{
    private protected QueryNode()
    {
    }

    /// <summary>
    /// A stable ID, which no other node of the query has. With the ID of an output it names
    /// one column of the answer, whatever the column is called where it is shown. It follows
    /// <see cref="DefinitionRules.IdPattern"/>.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>The population that is asked: every thing of an entity.</summary>
    public required PopulationRef Source { get; init; }

    /// <summary>
    /// Which members are taken, of those the rows above leave: an expression about one member
    /// that is true or false, which is how some of the things of an entity are asked for, such
    /// as the open orders. Null for all of them. It narrows and never widens.
    /// </summary>
    public Expression? Filter { get; init; }

    /// <summary>How the rows are ordered: by the first, and among equals by the next.</summary>
    public IReadOnlyList<QuerySort> Sorts { get; init; } = [];

    /// <summary>What each row opens into, each asked again for every row of this node.</summary>
    public IReadOnlyList<QueryChild> Children { get; init; } = [];
}

/// <summary>What a row is ordered by: one of the outputs of its node, and which way.</summary>
/// <param name="Output">The ID of an output of the node.</param>
/// <param name="Direction">Whether the smallest or the largest comes first.</param>
public sealed record QuerySort(string Output, QuerySortDirection Direction = QuerySortDirection.Ascending);

/// <summary>Which way rows are ordered.</summary>
public enum QuerySortDirection
{
    /// <summary>The smallest or earliest first.</summary>
    Ascending,

    /// <summary>The largest or latest first.</summary>
    Descending,
}
