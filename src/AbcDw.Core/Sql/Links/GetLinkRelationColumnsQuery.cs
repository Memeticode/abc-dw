namespace AbcDw;

/// <summary>
/// Reads the columns of a relation in the database at the other end of a link, in order,
/// including the columns that the model cannot use. The answer is null when there is no such
/// relation there.
/// </summary>
/// <param name="Link">The link's name.</param>
/// <param name="Relation">The schema and name of the relation in the other database.</param>
/// <remarks>
/// The columns are described as <see cref="GetRelationColumnsQuery"/> describes those of a
/// relation in this database. The query fails with <see cref="InvalidOperationException"/>
/// when there is no link of that name, or when the other server cannot be reached, with the
/// reason.
/// </remarks>
public sealed record GetLinkRelationColumnsQuery(string Link, SqlObjectName Relation)
    : ISqlQuery<IReadOnlyList<SqlRelationColumn>?>;
