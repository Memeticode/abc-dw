namespace AbcDw;

/// <summary>
/// Lists the views that read from a table, view, or other relation directly, in name order,
/// according to database metadata. It is <see cref="GetViewDependenciesQuery"/> the other way round.
/// </summary>
/// <remarks>
/// A view that reads the relation only through another view is not listed. The list is empty
/// when nothing reads the relation, and when the relation does not exist.
/// </remarks>
public sealed record GetReadingViewsQuery(SqlObjectName Relation) : ISqlQuery<IReadOnlyList<SqlObjectName>>;
