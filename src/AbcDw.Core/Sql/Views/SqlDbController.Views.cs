namespace AbcDw;

// Creating and reading views, and describing queries.
public abstract partial class SqlDbController
{
    /// <summary>
    /// Creates the view, or replaces its definition when it already exists, also when its
    /// columns have changed.
    /// </summary>
    protected abstract Task CreateOrReplaceViewAsync(SqlView view, CancellationToken cancellationToken);

    /// <summary>Reads a view, or null when it does not exist.</summary>
    protected abstract Task<SqlView?> GetViewAsync(SqlObjectName name, CancellationToken cancellationToken);

    /// <summary>The tables, views, and functions a view reads from directly, in name order.</summary>
    protected abstract Task<List<SqlObjectName>> GetViewDependenciesAsync(
        SqlObjectName view, CancellationToken cancellationToken);

    /// <summary>
    /// The views that read a relation directly, in any order. Empty when none does, and when
    /// there is no such relation.
    /// </summary>
    protected abstract Task<List<SqlObjectName>> GetReadingViewsAsync(
        SqlObjectName relation, CancellationToken cancellationToken);

    /// <summary>The columns a SELECT statement returns, without running it.</summary>
    /// <exception cref="InvalidOperationException">The statement is not valid.</exception>
    protected abstract Task<IReadOnlyList<SqlColumn>> GetQueryColumnsAsync(
        string sql, CancellationToken cancellationToken);
}
