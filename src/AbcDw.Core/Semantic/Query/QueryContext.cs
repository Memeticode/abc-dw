namespace AbcDw.Semantic;

/// <summary>
/// What narrows the members of a query from outside it: what holds wherever the query is
/// shown, and what the person looking at it has filtered for the moment.
/// </summary>
/// <remarks>
/// <para>
/// Neither is part of the query, which is saved and stays the same. They are given beside it
/// each time it is described or asked.
/// </para>
/// <para>
/// Both narrow the members the root starts from, and so everything below it: a total is the
/// total of what is left. For now each is about the entity of the root.
/// </para>
/// </remarks>
public sealed class QueryContext
{
    /// <summary>What holds wherever the query is shown, such as a page that is about one country.</summary>
    public IReadOnlyList<QueryCondition> Restrictions { get; init; } = [];

    /// <summary>What the person looking at the answer has filtered, such as a period.</summary>
    public IReadOnlyList<QueryCondition> Filters { get; init; } = [];
}

/// <summary>One thing that narrows the members of a query from outside it.</summary>
/// <param name="Id">A stable ID, which nothing else in the context has.</param>
/// <param name="Entity">The singular ID of the population whose entities it is about.</param>
/// <param name="Condition">Which of them are taken: an expression about one of them that is true or false.</param>
public sealed record QueryCondition(string Id, string Entity, Expression Condition);
