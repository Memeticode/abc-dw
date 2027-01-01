namespace AbcDw.Semantic;

/// <summary>
/// What narrows the members of a query from outside it: what holds wherever the query is
/// shown, and what the person looking at it has filtered for the moment.
/// </summary>
/// <remarks>
/// <para>
/// None of it is part of the query, which is saved and stays the same. It is given beside
/// the query each time it is described or asked.
/// </para>
/// <para>
/// <see cref="Restrictions"/> and <see cref="Filters"/> narrow the members the root starts
/// from, and so everything below it: a total is the total of what is left. Each is about the
/// entity of the root.
/// </para>
/// <para>
/// <see cref="PathFilters"/> narrow what a member of the root leads to: the members of a
/// field that leads to many entities, or of such a field of those members in turn. Each says
/// by which fields, so that whoever shows the query decides what a selection narrows: the
/// orders of a customer and everything that is made of them, or only the open ones.
/// </para>
/// </remarks>
public sealed class QueryContext
{
    /// <summary>What holds wherever the query is shown, such as a page that is about one country.</summary>
    public IReadOnlyList<QueryCondition> Restrictions { get; init; } = [];

    /// <summary>What the person looking at the answer has filtered, such as a period.</summary>
    public IReadOnlyList<QueryCondition> Filters { get; init; } = [];

    /// <summary>What the person looking at the answer has chosen of what the members lead to, each with the fields it is followed by.</summary>
    public IReadOnlyList<QueryPathFilter> PathFilters { get; init; } = [];
}

/// <summary>One thing that narrows the members of a query from outside it.</summary>
/// <param name="Id">A stable ID, which nothing else in the context has.</param>
/// <param name="Entity">The singular ID of the population whose entities it is about.</param>
/// <param name="Condition">Which of them are taken: an expression about one of them that is true or false.</param>
public sealed record QueryCondition(string Id, string Entity, Expression Condition);

/// <summary>
/// One thing that narrows what the members of a query lead to, from outside it: a condition on
/// the members of a collection, with the way to that collection from an entity of the root.
/// </summary>
/// <remarks>
/// <para>
/// The way is named and never found: <c>orders</c>, <c>lines</c> narrows the lines of the
/// orders of a customer, and nothing that reaches lines by another field. Each step is a
/// field that leads to many entities, of the entity the step before leads to. A field that
/// an expression works out is a step like any other, and is narrowed by what narrows the
/// field it starts from as well: what is said of <c>orders</c> holds for the open orders,
/// and what is said of the open orders holds for them alone.
/// </para>
/// <para>
/// The members of a collection that are left are those that meet the condition, and of a
/// collection on the way those that still lead to one that is left: an order with no line
/// left is no order of its customer any more. Whether the entity of the root needs one left
/// to be a member of the query is said by <paramref name="RequireMatch"/>.
/// </para>
/// </remarks>
/// <param name="Id">A stable ID, which nothing else in the context has.</param>
/// <param name="Through">
/// The IDs of the fields that are followed, in order, from an entity of the population the
/// root of the query asks. At least one. Each leads to many entities.
/// </param>
/// <param name="Condition">
/// Which members of the last collection are taken: an expression about one of them that is
/// true or false. It can read what that member has and what the member leads to one of, as
/// <c>product.code</c> does, and no other collection.
/// </param>
/// <param name="RequireMatch">
/// Whether an entity of the root is a member of the query only when the first collection has
/// a member left. Without it the collections are narrowed all the same, and an entity that
/// is left with none keeps its row.
/// </param>
public sealed record QueryPathFilter(string Id, IReadOnlyList<string> Through, Expression Condition, bool RequireMatch = true);
