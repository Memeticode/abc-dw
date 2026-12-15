namespace AbcDw;

/// <summary>
/// Reads the comment the database keeps with a relation itself, not with one of its columns,
/// whatever kind of relation it is: a table, a view, or anything else rows can be read from.
/// The answer is null when it has none, when what it has says nothing, or when there is no such
/// relation.
/// </summary>
public sealed record GetRelationCommentQuery(SqlObjectName Relation) : ISqlQuery<string?>;
