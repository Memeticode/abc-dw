namespace AbcDw.Semantic;

/// <summary>
/// The part of a query that gives a row for each member: the calls themselves, with what is
/// shown of each.
/// </summary>
/// <remarks>
/// A row is one thing of the entity, and is told from another by the entity's key, whether
/// the key is shown or not. Each field gives one value for the row. Something a member has
/// many of is not shown in its row, where it would repeat the row: it is asked in a child.
/// </remarks>
public sealed class MemberQueryNode : QueryNode
{
    /// <summary>What is shown of each member. At least one.</summary>
    public IReadOnlyList<QueryField> Fields { get; init; } = [];
}

/// <summary>Something shown of each member: a field of the entity, or the way to one.</summary>
/// <param name="Id">The ID of the output, which no other output of the node has.</param>
/// <param name="Path">
/// The field, as an expression writes one: its ID, or the way to it with a dot between the
/// steps, such as <c>person.name</c>. It leads to one value or one thing.
/// </param>
public sealed record QueryField(string Id, string Path);
