namespace AbcDw;

/// <summary>Reads one page of rows from a table or view, with optional filtering and sorting.</summary>
/// <remarks>
/// The answer also carries the total number of rows that match the filters. The page and
/// the total are read from the same snapshot of the data, so they agree with each other.
/// The query fails when the table or view does not exist or a named column is not in it.
/// Run through an <see cref="ISqlBatch"/>, the query sees the rows as the batch has left them.
/// </remarks>
public sealed record GetRowsQuery : ISqlQuery<SqlRowSet>
{
    /// <summary>The most rows one query can return.</summary>
    public const int MaxLimit = 1000;

    /// <param name="source">The table or view to read.</param>
    /// <param name="limit">The most rows to return, from 1 to <see cref="MaxLimit"/>.</param>
    /// <param name="offset">How many matching rows to skip before the first one returned.</param>
    /// <exception cref="ArgumentOutOfRangeException">The limit or offset is out of range.</exception>
    public GetRowsQuery(SqlObjectName source, int limit, int offset = 0)
    {
        Source = source;
        Limit = limit;
        Offset = offset;
    }

    /// <summary>The table or view to read.</summary>
    public SqlObjectName Source { get; init; }

    /// <summary>The most rows to return, from 1 to <see cref="MaxLimit"/>.</summary>
    public int Limit
    {
        get;
        init => field = value is >= 1 and <= MaxLimit
            ? value
            : throw new ArgumentOutOfRangeException(
                nameof(Limit), value, $"The limit must be between 1 and {MaxLimit}.");
    }

    /// <summary>How many matching rows to skip before the first one returned.</summary>
    public int Offset
    {
        get;
        init => field = value >= 0
            ? value
            : throw new ArgumentOutOfRangeException(nameof(Offset), value, "The offset cannot be negative.");
    }

    /// <summary>The columns to return, in order. Empty returns every column in table order.</summary>
    public IReadOnlyList<SqlColumnName> Columns { get; init; } = [];

    /// <summary>Conditions a row must meet. A row is returned only when it meets all of them.</summary>
    public IReadOnlyList<SqlFilter> Filters { get; init; } = [];

    /// <summary>
    /// The sort order, most significant column first. A table's key columns are added as
    /// tie-breakers, so paging through a table is stable. A view has no key: page through it
    /// with a sort that is unique per row, or the same row can appear on two pages.
    /// </summary>
    public IReadOnlyList<SqlSort> Sorts { get; init; } = [];

    /// <summary>
    /// The role the rows are read as, with no rights but the role's, or null to read them as
    /// the login the controller connects with.
    /// </summary>
    /// <remarks>
    /// A view runs what its SQL calls with the rights of whoever reads the view, whoever
    /// owns it. So a view that holds SQL someone wrote, who is held to a role, belongs to
    /// that role (see <see cref="SqlView.Owner"/>) and is read as that role, never as a
    /// login that may do more. An engine whose <see cref="ISqlDialect.RunsAsRoles"/> is
    /// false reads the rows as the login.
    /// </remarks>
    public SqlRunAs? RunAs { get; init; }
}
