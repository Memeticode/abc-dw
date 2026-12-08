namespace AbcDw;

/// <summary>
/// A procedure that loads a table refused the rows it read: one of them has no value in a
/// column that does not allow null, or two of them have the same key. The table is as it was.
/// </summary>
/// <remarks>
/// <para>
/// It is thrown when <see cref="ExecuteProcedureCommand"/> runs a procedure whose body was
/// written by <see cref="ISqlDialect.LoadSql"/>. The message says what was wrong with the
/// rows, in the same words on every database engine, and the inner exception is what the
/// database itself reported.
/// </para>
/// <para>
/// A transaction the procedure was run in cannot go on. Inside a batch, the batch is undone.
/// </para>
/// </remarks>
public sealed class SqlLoadException : InvalidOperationException
{
    public SqlLoadException(SqlObjectName procedure, string reason, Exception innerException)
        : base(reason, innerException)
    {
        Procedure = procedure;
    }

    /// <summary>The procedure that refused.</summary>
    public SqlObjectName Procedure { get; }
}
