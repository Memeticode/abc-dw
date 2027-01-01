using System.Data.Common;

namespace AbcDw;

/// <summary>
/// The part of an <see cref="ISqlDbController"/> that is the same for every database engine:
/// which code handles which operation, the rules an operation must follow, the checks made
/// before anything is changed, and running several commands as one unit.
/// </summary>
/// <remarks>
/// An engine derives from this class and supplies what differs between engines: how to
/// connect, the SQL text of each statement, and how to read the system catalog. So the engines
/// accept and reject the same operations by construction. The parts of this class are grouped
/// by subject in the folders next to this file.
/// </remarks>
public abstract partial class SqlDbController : ISqlDbController
{
    public abstract string EngineName { get; }

    /// <summary>
    /// The context of the operation the current call is part of, if it was given one. A
    /// connection opened to change the database is told about it.
    /// </summary>
    private readonly AsyncLocal<SqlContext?> _context = new();

    public async Task ExecuteAsync(
        ISqlCommand command, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        // Set in this method's own async flow, so it is gone again when the method returns.
        _context.Value = context;
        await RunCommandAsync(command, cancellationToken);
    }

    public async Task<TResult> QueryAsync<TResult>(
        ISqlQuery<TResult> query, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        _context.Value = context;
        return await AnswerAsync(query, cancellationToken);
    }

    /// <summary>Runs the code that handles a command.</summary>
    private Task RunCommandAsync(ISqlCommand command, CancellationToken cancellationToken) => command switch
    {
        CreateSchemaCommand c => RunAsync(CreateSchemaSql(c.Schema), cancellationToken),
        DropSchemaCommand c => DropSchemaAsync(c.Schema, cancellationToken),
        CreateTableCommand c => CreateTableAsync(c.Table, cancellationToken),
        AlterTableCommand c => AlterTableAsync(c, cancellationToken),
        AddIdentityKeyCommand c => AddIdentityKeyAsync(c, cancellationToken),
        SetTableCommentCommand c => SetTableCommentAsync(c, cancellationToken),
        InsertRowsCommand c => InsertRowsAsync(c, cancellationToken),
        BulkInsertRowsCommand c => BulkInsertRowsAsync(c, cancellationToken),
        UpsertRowsCommand c => UpsertRowsAsync(c, cancellationToken),
        UpdateRowsCommand c => UpdateRowsAsync(c, cancellationToken),
        DeleteRowsCommand c => DeleteRowsAsync(c, cancellationToken),
        DeleteRowsByKeyCommand c => DeleteRowsByKeyAsync(c, cancellationToken),
        CreateIndexCommand c => CreateIndexAsync(c, cancellationToken),
        DropIndexCommand c => DropIndexAsync(c, cancellationToken),
        CreateUniqueConstraintCommand c => CreateUniqueConstraintAsync(c, cancellationToken),
        DropUniqueConstraintCommand c => DropUniqueConstraintAsync(c, cancellationToken),
        CreateForeignKeyCommand c => CreateForeignKeyAsync(c, cancellationToken),
        DropForeignKeyCommand c => DropForeignKeyAsync(c, cancellationToken),
        CreateCheckCommand c => CreateCheckAsync(c, cancellationToken),
        DropCheckCommand c => DropCheckAsync(c, cancellationToken),
        BatchCommand c => ExecuteBatchAsync(c, cancellationToken),
        CreateOrReplaceViewCommand c => CreateOrReplaceViewAsync(c.View, cancellationToken),
        CreateOrReplaceProcedureCommand c => CreateOrReplaceProcedureAsync(c.Procedure, cancellationToken),
        CreateOrReplaceFunctionCommand c => CreateOrReplaceFunctionAsync(c.Function, cancellationToken),
        CreateOrReplaceTriggerCommand c => CreateOrReplaceTriggerAsync(c.Trigger, cancellationToken),
        DropObjectCommand c => DropObjectAsync(c.Name, c.Kind, cancellationToken),
        ExecuteProcedureCommand c => ExecuteProcedureAsync(c.Procedure, cancellationToken),
        ShareLockCommand c => ShareLockAsync(c, cancellationToken),
        EnableLinkKindCommand c => EnableLinkKindAsync(c.Kind, cancellationToken),
        EnableShapesCommand => EnableShapesAsync(cancellationToken),
        EnableSnapshotReadsCommand => EnableSnapshotReadsAsync(cancellationToken),
        CreateLinkCommand c => CreateLinkAsync(c, cancellationToken),
        AlterLinkCommand c => AlterLinkAsync(c, cancellationToken),
        DropLinkCommand c => DropLinkAsync(c.Name, cancellationToken),
        CopyLinkCommand c => CopyLinkAsync(c, cancellationToken),
        CreateLinkedTableCommand c => CreateLinkedTableAsync(c, cancellationToken),
        CreateRoleCommand c => CreateRoleAsync(c.Role, cancellationToken),
        GrantRoleCommand c => GrantRoleAsync(c, cancellationToken),
        GrantSchemaCommand c => GrantSchemaAsync(c, cancellationToken),
        CreateRunAsRoutineCommand c => CreateRunAsRoutineAsync(c.RunAs, cancellationToken),
        DropLinkedTableCommand c => RemoveLinkedTableAsync(c.Name, cancellationToken),
        _ => throw new NotSupportedException(
            $"The {EngineName} engine does not support the command '{command.GetType().Name}'."),
    };

    /// <summary>Runs the code that answers a query.</summary>
    private async Task<TResult> AnswerAsync<TResult>(ISqlQuery<TResult> query, CancellationToken cancellationToken)
    {
        object? result = query switch
        {
            GetServerVersionQuery => await GetServerVersionAsync(cancellationToken),
            GetLoginQuery => await GetLoginAsync(cancellationToken),
            GetSnapshotReadsQuery => await GetSnapshotReadsAsync(cancellationToken),
            SchemaExistsQuery q => await SchemaExistsAsync(q.Schema, cancellationToken),
            RoleExistsQuery q => await RoleExistsAsync(q.Role, cancellationToken),
            RunAsRoutineExistsQuery q => await RunAsRoutineExistsAsync(q.RunAs, cancellationToken),
            GetReadRefusalQuery q => await GetReadRefusalAsync(q.Source, q.RunAs, cancellationToken),
            ObjectExistsQuery q => await ObjectExistsAsync(q.Name, q.Kind, cancellationToken),
            GetTableQuery q => await GetTableAsync(q.Name, cancellationToken),
            GetColumnChangeConflictsQuery q => await GetColumnChangeConflictsAsync(q, cancellationToken),
            GetTablesQuery q => (await GetTableNamesAsync(q.Schema, cancellationToken))
                .OrderBy(name => name.Name, StringComparer.Ordinal)
                .ToArray(),
            GetTableCommentsQuery q => await GetCommentsAsync(q.Schema, null, cancellationToken),
            GetIndexQuery q => (await GetIndexesAsync(q.Table, cancellationToken))
                .FirstOrDefault(index => index.Name == q.Index),
            GetForeignKeyQuery q => (await GetForeignKeysAsync(q.Table, cancellationToken))
                .FirstOrDefault(foreignKey => foreignKey.Name == q.ForeignKey),
            GetReferencingForeignKeysQuery q => await GetReferencingForeignKeysAsync(q.Table, cancellationToken),
            GetViewQuery q => await GetViewAsync(q.Name, cancellationToken),
            GetProcedureQuery q => await GetProcedureAsync(q.Name, cancellationToken),
            GetFunctionQuery q => await GetFunctionAsync(q.Name, cancellationToken),
            GetFunctionRowsQuery q => await GetFunctionRowsAsync(q, cancellationToken),
            GetLoadCountsQuery => await TakeLoadCountsAsync(cancellationToken),
            GetTriggerQuery q => await GetTriggerAsync(q.Name, cancellationToken),
            GetViewDependenciesQuery q => (await GetViewDependenciesAsync(q.View, cancellationToken))
                .OrderBy(name => name.Schema, StringComparer.Ordinal)
                .ThenBy(name => name.Name, StringComparer.Ordinal)
                .ToArray(),
            GetReadingViewsQuery q => (await GetReadingViewsAsync(q.Relation, cancellationToken))
                .OrderBy(view => view.Schema, StringComparer.Ordinal)
                .ThenBy(view => view.Name, StringComparer.Ordinal)
                .ToArray(),
            GetViewColumnReadsQuery q => (await GetViewColumnReadsAsync(q.Relation, cancellationToken))
                .Distinct()
                .OrderBy(read => read.View.Schema, StringComparer.Ordinal)
                .ThenBy(read => read.View.Name, StringComparer.Ordinal)
                .ThenBy(read => read.Column.Name, StringComparer.Ordinal)
                .ToArray(),
            GetRelationsQuery => await GetRelationsAsync(cancellationToken),
            GetRelationColumnsQuery q => await GetRelationColumnsAsync(q.Relation, q.WithComments, cancellationToken),
            GetRelationCommentQuery q => await GetRelationCommentAsync(q.Relation, cancellationToken),
            GetRelationConstraintsQuery q => await GetRelationConstraintsAsync(q.Relation, q.KeysOnly, cancellationToken),
            GetRelationIndexesQuery q => await GetRelationIndexesAsync(q.Relation, cancellationToken),
            GetRelationKeysQuery q => await GetRelationKeysAsync(q.Relations, cancellationToken),
            GetRowsQuery q => await GetRowsAsync(q, cancellationToken),
            ReadQuery q => await ReadPageAsync(q, cancellationToken),
            GetReadStatementQuery q => ReadStatement(q.Read) is var written
                ? new SqlReadStatementText(written.Sql, written.Values.Select(value => value.Kind).ToArray())
                : null,
            GetRowsByKeyQuery q => await GetRowsByKeyAsync(q, cancellationToken),
            GetQueryColumnsQuery q => await GetQueryColumnsAsync(q.Sql, cancellationToken),
            GetLinkKindsQuery => await GetLinkKindsAsync(cancellationToken),
            GetShapeSupportQuery => await GetShapeSupportAsync(cancellationToken),
            GetLinkQuery q => await GetLinkAsync(q.Name, cancellationToken),
            TestLinkQuery q => await TestLinkAsync(q.Name, cancellationToken),
            GetLinkRelationsQuery q => await GetLinkRelationsAsync(q.Link, cancellationToken),
            GetLinkRelationColumnsQuery q => await GetLinkRelationColumnsAsync(q, cancellationToken),
            GetLinkRelationCommentQuery q => await GetLinkRelationCommentAsync(q, cancellationToken),
            GetLinkRelationConstraintsQuery q => await GetLinkRelationConstraintsAsync(q, cancellationToken),
            GetLinkRelationIndexesQuery q => await GetLinkRelationIndexesAsync(q, cancellationToken),
            GetLinkRelationKeysQuery q => await GetLinkRelationKeysAsync(q, cancellationToken),
            GetLinkRowsQuery q => await GetLinkRowsAsync(q, cancellationToken),
            PreviewBatchQuery q => (await RunBatchAsync(q.Commands, commit: false, cancellationToken)).Preview,
            _ => throw new NotSupportedException(
                $"The {EngineName} engine does not support the query '{query.GetType().Name}'."),
        };

        return (TResult)result!;
    }

    // Names

    /// <summary>The engine's quoting and expressions, which this class uses to build its own SQL.</summary>
    public abstract ISqlDialect Dialect { get; }

    protected string Quote(string identifier) => Dialect.Quote(identifier);

    protected string Quote(SqlObjectName name) => Dialect.Quote(name);

    protected string Quote(SqlColumnName name) => Dialect.Quote(name);

    /// <summary>The name as it appears in messages.</summary>
    protected static string Label(SqlObjectName name) => $"{name.Schema}.{name.Name}";

    // Database access

    /// <summary>Opens a new connection to the database. The caller disposes it.</summary>
    /// <remarks>
    /// A connection that is used again later must not remember the context it was told about:
    /// the engine makes sure a connection it hands out starts with none.
    /// </remarks>
    protected abstract Task<DbConnection> OpenConnectionAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Opens a new connection for changing the database and tells it about the context of the
    /// current operation, so that triggers can read it. The caller disposes it.
    /// </summary>
    private Task<DbConnection> OpenChangeConnectionAsync(CancellationToken cancellationToken) =>
        OpenChangeConnectionAsync(_context.Value, cancellationToken);

    private async Task<DbConnection> OpenChangeConnectionAsync(SqlContext? context, CancellationToken cancellationToken)
    {
        var connection = await OpenConnectionAsync(cancellationToken);
        if (context is null || context.IsEmpty)
        {
            return connection;
        }

        try
        {
            await SetContextAsync(connection, context, cancellationToken);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Tells a connection about a context, for as long as the connection is in use, so that
    /// <see cref="ISqlDialect.ContextUser"/> and <see cref="ISqlDialect.ContextComment"/> read it back.
    /// </summary>
    protected abstract Task SetContextAsync(
        DbConnection connection, SqlContext context, CancellationToken cancellationToken);

    /// <summary>A value waiting to be attached to a command as a typed parameter.</summary>
    /// <param name="Name">The parameter's name, without a prefix.</param>
    /// <param name="Kind">The kind of value the parameter holds, which decides its database type.</param>
    /// <param name="Value">The value, or <see cref="DBNull.Value"/> for null.</param>
    protected sealed record SqlParameterValue(string Name, SqlDataKind Kind, object Value);

    /// <summary>Creates a parameter of the database type the engine uses for the kind of value.</summary>
    protected abstract DbParameter CreateParameter(SqlParameterValue value);

    protected void AddParameters(DbCommand command, IEnumerable<SqlParameterValue> values)
    {
        foreach (var value in values)
        {
            command.Parameters.Add(CreateParameter(value));
        }
    }

    /// <summary>
    /// Creates a command on a connection. The caller disposes it. A command on the connection
    /// of the batch the current call is part of is given the time that batch gives a statement.
    /// </summary>
    protected DbCommand CreateCommand(DbConnection connection, DbTransaction? transaction, string sql)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        if (_session.Value is { StatementSeconds: { } seconds } session && ReferenceEquals(session.Connection, connection))
        {
            command.CommandTimeout = seconds;
        }

        return command;
    }

    /// <summary>
    /// Whether an exception is the database driver giving up on a statement because it took
    /// longer than the command was given.
    /// </summary>
    protected abstract bool IsTimeout(Exception exception);

    /// <summary>Runs one statement, as part of the current batch when there is one.</summary>
    protected Task RunAsync(string sql, CancellationToken cancellationToken) => RunAsync(sql, [], cancellationToken);

    /// <summary>
    /// Runs one statement whose values are sent apart from its text, as part of the current
    /// batch when there is one. What a batch records of the statement is its text, never the
    /// values, so a value that must stay secret can be sent this way.
    /// </summary>
    /// <param name="sql">The statement to run. It refers to a value as <c>@name</c>.</param>
    /// <param name="values">The values, by name without the prefix.</param>
    /// <param name="cancellationToken">Cancels the statement.</param>
    protected async Task RunAsync(
        string sql, IReadOnlyList<SqlParameterValue> values, CancellationToken cancellationToken)
    {
        if (_session.Value is { } session)
        {
            session.Statements.Add(sql);
            await using var batched = CreateCommand(session.Connection, session.Transaction, sql);
            AddParameters(batched, values);
            await batched.ExecuteNonQueryAsync(cancellationToken);
            return;
        }

        await using var connection = await OpenChangeConnectionAsync(cancellationToken);
        await using var command = CreateCommand(connection, null, sql);
        AddParameters(command, values);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>
    /// Runs several statements so that either all of them are applied or none is, as part of
    /// the current batch when there is one.
    /// </summary>
    protected async Task RunInTransactionAsync(IReadOnlyList<string> statements, CancellationToken cancellationToken)
    {
        if (_session.Value is not null)
        {
            // A batch already runs in a transaction.
            foreach (var sql in statements)
            {
                await RunAsync(sql, cancellationToken);
            }

            return;
        }

        await using var connection = await OpenChangeConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        foreach (var sql in statements)
        {
            await using var command = CreateCommand(connection, transaction, sql);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>Reads rows from the system catalog and maps each to a value.</summary>
    /// <param name="sql">The statement to run. It refers to a parameter as <c>@name</c>.</param>
    /// <param name="map">Turns the current row of the reader into a value.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <param name="parameters">The statement's parameters, by name without the prefix.</param>
    /// <remarks>
    /// The database can stop a read to break a deadlock with a change that another connection
    /// is making to the system catalog. Outside a batch the read holds nothing that would be
    /// lost, so it is tried again. Inside a batch the database has undone the batch, and the
    /// error is passed on.
    /// </remarks>
    protected async Task<List<T>> ReadAsync<T>(
        string sql,
        Func<DbDataReader, T> map,
        CancellationToken cancellationToken,
        params (string Name, object Value)[] parameters)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await ReadOnceAsync(sql, map, parameters, cancellationToken);
            }
            catch (Exception e) when (_session.Value is null && attempt < MaxReadAttempts && IsDeadlock(e))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50 * attempt), cancellationToken);
            }
        }
    }

    /// <summary>How often a catalog read is tried before a deadlock is passed on.</summary>
    private const int MaxReadAttempts = 4;

    /// <summary>Whether an exception is the database stopping a statement to break a deadlock.</summary>
    protected abstract bool IsDeadlock(Exception exception);

    private async Task<List<T>> ReadOnceAsync<T>(
        string sql,
        Func<DbDataReader, T> map,
        (string Name, object Value)[] parameters,
        CancellationToken cancellationToken)
    {
        // Inside a batch, reads use the batch's transaction so they see its uncommitted changes.
        var session = _session.Value;
        await using var connection = session is null ? await OpenConnectionAsync(cancellationToken) : null;
        await using var command = CreateCommand(session?.Connection ?? connection!, session?.Transaction, sql);
        foreach (var (name, value) in parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = $"@{name}";
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<T>();
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(map(reader));
        }

        return rows;
    }
}
