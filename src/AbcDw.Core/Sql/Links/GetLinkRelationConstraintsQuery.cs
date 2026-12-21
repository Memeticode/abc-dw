namespace AbcDw;

/// <summary>
/// Reads the constraints of a relation in the database at the other end of a link, as that
/// database has them, in order of their names. The answer is null when there is no such
/// relation there, and empty when it has none.
/// </summary>
/// <param name="Link">The link's name.</param>
/// <param name="Relation">The schema and name of the relation in the other database.</param>
/// <remarks>
/// <para>
/// The constraints are described as <see cref="GetRelationConstraintsQuery"/> describes those
/// of a relation in this database. Nothing in this database holds them: a linked table has
/// its columns and nothing else of the relation it stands for. So the other database is asked
/// each time, in its own SQL, and what it writes of a rule comes back as it wrote it.
/// </para>
/// <para>
/// Asking can need more of this database than making a link does, as
/// <see cref="SqlLinkKindState.Definitions"/> tells. The query fails with
/// <see cref="InvalidOperationException"/> when that is missing, with the reason given there,
/// when there is no link of that name, and when the other server cannot be reached or
/// refuses, with the reason.
/// </para>
/// </remarks>
public sealed record GetLinkRelationConstraintsQuery(string Link, SqlObjectName Relation)
    : ISqlQuery<IReadOnlyList<SqlRelationConstraint>?>;
