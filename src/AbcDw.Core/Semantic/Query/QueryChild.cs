namespace AbcDw.Semantic;

/// <summary>What a row of a node opens into: another node, and where its members start from.</summary>
/// <remarks>
/// Each child of a node starts from the same row and from nothing a sibling did: what one
/// child filters or groups by is nothing to the next.
/// </remarks>
public sealed class QueryChild
{
    /// <summary>Where the members of the child start from.</summary>
    public required QueryChildScope Scope { get; init; }

    /// <summary>
    /// For <see cref="QueryChildScope.Related"/>, the ID of the field to follow from the row:
    /// a field of the entity of the row that leads to one entity of another population, or to a
    /// population. One field, never a path, so nothing is joined that was not stated. Null
    /// for <see cref="QueryChildScope.ParentMembers"/>.
    /// </summary>
    public string? Through { get; init; }

    /// <summary>The node that is asked for each row.</summary>
    public required QueryNode Node { get; init; }
}

/// <summary>Where the members of a child start from.</summary>
public enum QueryChildScope
{
    /// <summary>
    /// From the members of the row: those under its segment values, or the one member it is.
    /// The child asks the population of the same entity, and narrows them with its own filter.
    /// </summary>
    ParentMembers,

    /// <summary>
    /// From the entities the row leads to through one field: the orders of the customer the row
    /// is. The row is of one member.
    /// </summary>
    Related,
}
