namespace AbcDw;

// Creating, running, and reading procedures and functions.
public abstract partial class SqlDbController
{
    /// <summary>Creates the procedure, or replaces its definition when it already exists.</summary>
    protected abstract Task CreateOrReplaceProcedureAsync(SqlProcedure procedure, CancellationToken cancellationToken);

    /// <summary>
    /// Creates the function, or replaces its definition when it already exists, also when what
    /// it returns has changed. The function has a return kind or return columns.
    /// </summary>
    protected abstract Task CreateOrReplaceFunctionCoreAsync(SqlFunction function, CancellationToken cancellationToken);

    /// <summary>The statement that runs a procedure that takes no parameters.</summary>
    protected abstract string ExecuteProcedureSql(SqlObjectName procedure);

    /// <summary>
    /// Reads from an exception that statements written by <see cref="ISqlDialect.LoadSql"/>
    /// refused the rows they read, or that a row could not be read because of what it holds,
    /// and returns what was said to be wrong, in plain words. Null when the exception says
    /// something else.
    /// </summary>
    protected abstract string? LoadRefusalOf(Exception exception);

    /// <summary>
    /// Reads what the procedure that loaded a table last on the current connection said it
    /// did, and forgets it. Null when no procedure has said anything there.
    /// </summary>
    protected abstract Task<SqlLoadCounts?> TakeLoadCountsAsync(CancellationToken cancellationToken);

    /// <summary>Reads a procedure, or null when it does not exist.</summary>
    protected abstract Task<SqlProcedure?> GetProcedureAsync(SqlObjectName name, CancellationToken cancellationToken);

    /// <summary>Reads a function, or null when it does not exist. A trigger is not a function.</summary>
    protected abstract Task<SqlFunction?> GetFunctionAsync(SqlObjectName name, CancellationToken cancellationToken);

    private Task CreateOrReplaceFunctionAsync(SqlFunction function, CancellationToken cancellationToken)
    {
        if (function.ReturnColumns.Count == 0 && function.ReturnKind is null)
        {
            throw new ArgumentException($"Function {Label(function.Name)} needs a return kind or return columns.");
        }

        return CreateOrReplaceFunctionCoreAsync(function, cancellationToken);
    }

    private async Task<SqlRowSet> GetFunctionRowsAsync(GetFunctionRowsQuery query, CancellationToken cancellationToken)
    {
        var label = Label(query.Function);
        var function = await GetFunctionAsync(query.Function, cancellationToken)
            ?? throw new InvalidOperationException($"Cannot read rows because function {label} does not exist.");
        if (function.Parameters.Count > 0)
        {
            throw new ArgumentException($"Function {label} takes parameters, so its rows cannot be read without them.");
        }

        if (function.ReturnColumns.Count == 0)
        {
            throw new ArgumentException($"Function {label} returns a single value, not rows.");
        }

        // What a function returns has no key and was asked for in no order.
        return await ReadRowsAsync(
            new SqlRowsRead(query.Function, function.ReturnColumns, "", [], [], query.Limit, 0) { IsFunction = true },
            cancellationToken);
    }

    /// <summary>
    /// Runs the statement that runs a procedure, as <see cref="RunAsync(string, CancellationToken)"/>
    /// runs any statement. An engine that hears more of why a procedure failed than the
    /// failure itself says, such as what another server said meanwhile, listens here.
    /// </summary>
    protected virtual Task RunProcedureAsync(string sql, CancellationToken cancellationToken) =>
        RunAsync(sql, cancellationToken);

    private async Task ExecuteProcedureAsync(SqlObjectName procedure, CancellationToken cancellationToken)
    {
        try
        {
            await RunProcedureAsync(ExecuteProcedureSql(procedure), cancellationToken);
        }
        catch (Exception error) when (LoadRefusalOf(error) is { } reason)
        {
            throw new SqlLoadException(procedure, reason, error);
        }
    }
}
