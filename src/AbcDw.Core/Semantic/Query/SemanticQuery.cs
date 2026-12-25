namespace AbcDw.Semantic;

/// <summary>
/// A question to the semantic layer, in its own terms: which populations are asked, what is
/// shown of them, and how a row of one part opens into the rows of the next.
/// </summary>
/// <remarks>
/// <para>
/// A query is a tree of nodes with one root. A node asks one population, and gives either a
/// row for each member or a row for each combination of segment values. A child of a node is
/// asked again for each row of that node, about the members of that row or about the things
/// that row leads to.
/// </para>
/// <para>
/// A query names entities, populations, and fields, never tables or columns, and holds no
/// SQL. <see cref="Describe"/> checks it against a model and tells what its answer will look
/// like: the rows of each node, what tells one row from another, and each column with its
/// kind. Nothing is read from a database for that, and a query that is described is not
/// thereby one a database can answer: that takes mappings, and is another step.
/// </para>
/// <para>
/// What changes while a person looks at an answer is no part of the query: which rows are
/// opened, which page is shown, and what was filtered for the moment. The last is given
/// beside the query, as a <see cref="QueryContext"/>.
/// </para>
/// </remarks>
public sealed class SemanticQuery
{
    /// <summary>The node the query starts from. It has no parent, so it starts from all the members of its population.</summary>
    public required QueryNode Root { get; init; }

    /// <summary>Checks the query against a model and describes its answer.</summary>
    /// <param name="model">The model whose entities, populations, and fields the query names.</param>
    /// <param name="context">What narrows the members from outside the query, or null when nothing does.</param>
    /// <returns>
    /// The description of every node, or everything that was found wrong with the query, each
    /// with a code that stays the same, where in the query it is, and why.
    /// </returns>
    public QueryDescription Describe(SemanticModel model, QueryContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        return new QueryDescriber(model, context).Describe(this);
    }
}
