namespace AbcDw;

/// <summary>
/// Lists everything rows can be read from in the database at the other end of a link: its
/// tables and views, and what else its engine has of the kind.
/// </summary>
/// <param name="Link">The link's name.</param>
/// <remarks>
/// The answer is in order of schema, then name, and leaves out the other engine's own
/// schemas. A relation whose schema or name has characters that <see cref="SqlIdentifier"/>
/// does not allow is left out as well. A relation is listed whether or not the link's login
/// may read it. The query fails with <see cref="InvalidOperationException"/> when there is no
/// link of that name, or when the other server cannot be reached, with the reason.
/// </remarks>
public sealed record GetLinkRelationsQuery(string Link) : ISqlQuery<IReadOnlyList<SqlRelation>>;
