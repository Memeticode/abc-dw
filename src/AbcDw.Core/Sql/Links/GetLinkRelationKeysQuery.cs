namespace AbcDw;

/// <summary>
/// Reads the primary keys and the foreign keys of several relations in the database at the
/// other end of a link, as that database has them, as <see cref="GetRelationKeysQuery"/>
/// reads those of relations in this database.
/// </summary>
/// <param name="Link">The link's name.</param>
/// <param name="Relations">The schemas and names of the relations in the other database.</param>
/// <remarks>
/// The other database is asked once, however many relations there are. Asking needs what
/// <see cref="GetLinkRelationConstraintsQuery"/> needs, and the query fails as that one does:
/// with <see cref="InvalidOperationException"/> when this database lacks it, when there is no
/// link of that name, and when the other server cannot be reached or refuses, with the reason.
/// </remarks>
public sealed record GetLinkRelationKeysQuery(string Link, IReadOnlyList<SqlObjectName> Relations)
    : ISqlQuery<IReadOnlyList<SqlRelationKeys>>;
