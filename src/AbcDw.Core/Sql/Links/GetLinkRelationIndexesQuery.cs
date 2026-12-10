namespace AbcDw;

/// <summary>
/// Reads the indexes of a relation in the database at the other end of a link, as that
/// database has them, in order of their names. The answer is null when there is no such
/// relation there, and empty when it has none.
/// </summary>
/// <param name="Link">The link's name.</param>
/// <param name="Relation">The schema and name of the relation in the other database.</param>
/// <remarks>
/// The indexes are described as <see cref="GetRelationIndexesQuery"/> describes those of a
/// relation in this database, and the other database is asked for them each time, as
/// <see cref="GetLinkRelationConstraintsQuery"/> tells. A linked table has no index: what makes
/// a read through it fast is an index of the relation it stands for. The query fails as that
/// one does.
/// </remarks>
public sealed record GetLinkRelationIndexesQuery(string Link, SqlObjectName Relation)
    : ISqlQuery<IReadOnlyList<SqlRelationIndex>?>;
