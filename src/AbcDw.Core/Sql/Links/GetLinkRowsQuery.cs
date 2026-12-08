namespace AbcDw;

/// <summary>
/// Reads one page of rows from a relation in the database at the other end of a link, without
/// anything being kept in this database: no linked table is left behind.
/// </summary>
/// <remarks>
/// The answer has the columns of the relation that the model can use, as
/// <see cref="GetLinkRelationColumnsQuery"/> tells, and is null when there is no such relation
/// there. The query fails with <see cref="InvalidOperationException"/> when there is no link
/// of that name, when the relation has no column that can be used, and when the other server
/// cannot be reached or refuses, with the reason.
/// </remarks>
public sealed record GetLinkRowsQuery : ISqlQuery<SqlRowSet?>
{
    /// <param name="link">The link's name.</param>
    /// <param name="relation">The schema and name of the relation in the other database.</param>
    /// <param name="limit">The most rows to return, from 1 to <see cref="GetRowsQuery.MaxLimit"/>.</param>
    /// <param name="offset">How many rows to skip before the first one returned.</param>
    /// <exception cref="ArgumentOutOfRangeException">The limit or offset is out of range.</exception>
    public GetLinkRowsQuery(string link, SqlObjectName relation, int limit, int offset = 0)
    {
        // The same rules as for the rows of a relation in this database.
        _ = new GetRowsQuery(relation, limit, offset);
        Link = link;
        Relation = relation;
        Limit = limit;
        Offset = offset;
    }

    /// <summary>The link's name.</summary>
    public string Link { get; }

    /// <summary>The schema and name of the relation in the other database.</summary>
    public SqlObjectName Relation { get; }

    /// <summary>The most rows to return.</summary>
    public int Limit { get; }

    /// <summary>How many rows to skip before the first one returned.</summary>
    public int Offset { get; }

    /// <summary>
    /// The order of the rows. When none is given they are ordered by the first column that
    /// can be sorted by.
    /// </summary>
    public IReadOnlyList<SqlSort> Sorts { get; init; } = [];
}
