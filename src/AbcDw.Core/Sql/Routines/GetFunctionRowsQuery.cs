namespace AbcDw;

/// <summary>Calls a function that takes no parameters and returns rows, and reads the rows it returns.</summary>
/// <remarks>
/// <para>
/// The answer has the function's return columns, the first rows it returns, in whatever order
/// it returns them, and the number of rows it returns in all. Run through an
/// <see cref="ISqlBatch"/>, the function sees the database as the batch has left it.
/// </para>
/// <para>
/// The query fails with <see cref="InvalidOperationException"/> when there is no such
/// function, and with <see cref="ArgumentException"/> when the function takes parameters or
/// returns a single value.
/// </para>
/// </remarks>
public sealed record GetFunctionRowsQuery : ISqlQuery<SqlRowSet>
{
    /// <param name="function">The function to call.</param>
    /// <param name="limit">The most rows to return, from 1 to <see cref="GetRowsQuery.MaxLimit"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException">The limit is out of range.</exception>
    public GetFunctionRowsQuery(SqlObjectName function, int limit = GetRowsQuery.MaxLimit)
    {
        Function = function;
        Limit = limit;
    }

    /// <summary>The function to call.</summary>
    public SqlObjectName Function { get; init; }

    /// <summary>The most rows to return, from 1 to <see cref="GetRowsQuery.MaxLimit"/>.</summary>
    public int Limit
    {
        get;
        init => field = value is >= 1 and <= GetRowsQuery.MaxLimit
            ? value
            : throw new ArgumentOutOfRangeException(
                nameof(Limit), value, $"The limit must be between 1 and {GetRowsQuery.MaxLimit}.");
    }
}
