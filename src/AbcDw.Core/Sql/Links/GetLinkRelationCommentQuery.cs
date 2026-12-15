namespace AbcDw;

/// <summary>
/// Reads the comment the database at the other end of a link keeps with a relation itself, as
/// <see cref="GetRelationCommentQuery"/> reads one of this database. The answer is null when it
/// has none, when what it has says nothing, or when there is no such relation there.
/// </summary>
/// <param name="Link">The link's name.</param>
/// <param name="Relation">The schema and name of the relation in the other database.</param>
/// <remarks>
/// The query fails with <see cref="InvalidOperationException"/> when there is no link of that
/// name, or when the other server cannot be reached, with the reason.
/// </remarks>
public sealed record GetLinkRelationCommentQuery(string Link, SqlObjectName Relation) : ISqlQuery<string?>;
