using System.Data.Common;

namespace AbcDw;

// Running several commands as one unit and previewing them.
public abstract partial class SqlDbController
{
    private const string AttemptSavepoint = "abcdw_attempt";

    /// <summary>
    /// The connection and transaction a batch runs on, the SQL statements it has run so far,
    /// and how many seconds it gives one statement, when that is not the usual time.
    /// </summary>
    private sealed class Session(DbConnection connection, DbTransaction transaction, int? statementSeconds = null)
    {
        public DbConnection Connection { get; } = connection;
        public DbTransaction Transaction { get; } = transaction;
        public List<string> Statements { get; } = [];
        public int? StatementSeconds { get; } = statementSeconds;

        /// <summary>What is to be done outside the transaction once it has been kept, in order.</summary>
        public List<Func<Task>> WhenKept { get; } = [];

        /// <summary>What is to be undone outside the transaction once it has been rolled back, the last first.</summary>
        public List<Func<Task>> WhenUndone { get; } = [];

        /// <summary>
        /// Does what was to be done once the transaction was kept, and forgets what was to be
        /// undone. The first failure is passed on, after the rest has been tried.
        /// </summary>
        public async Task KeptAsync()
        {
            WhenUndone.Clear();
            var work = WhenKept.ToArray();
            WhenKept.Clear();
            Exception? first = null;
            foreach (var step in work)
            {
                try
                {
                    await step();
                }
                catch (Exception failure)
                {
                    first ??= failure;
                }
            }

            if (first is not null)
            {
                throw first;
            }
        }

        /// <summary>
        /// Undoes, the last first, what was done outside the transaction before it was rolled
        /// back, and forgets what was to be done once it was kept. What cannot be undone is
        /// left as it is: the transaction is gone either way.
        /// </summary>
        public async Task UndoneAsync()
        {
            WhenKept.Clear();
            var work = WhenUndone.ToArray();
            WhenUndone.Clear();
            foreach (var step in work.Reverse())
            {
                try
                {
                    await step();
                }
                catch (Exception)
                {
                    // Nothing more can be done about it here. What it left behind is the
                    // engine's to report when it is next asked.
                }
            }
        }
    }

    /// <summary>
    /// Has work done outside the current batch's transaction once that transaction has been
    /// kept, for what a database does not let a transaction do. Outside a batch it is done at once.
    /// </summary>
    /// <remarks>
    /// A preview is never kept, so what is handed to this is not done for one. The work is
    /// done in the order it was handed over.
    /// </remarks>
    protected async Task WhenKeptAsync(Func<Task> work)
    {
        if (_session.Value is { } session)
        {
            session.WhenKept.Add(work);
            return;
        }

        await work();
    }

    /// <summary>
    /// Has work that was done outside the current batch's transaction undone when that
    /// transaction is rolled back, a preview's included. Outside a batch nothing is to be undone.
    /// </summary>
    protected void WhenUndone(Func<Task> undo) => _session.Value?.WhenUndone.Add(undo);

    /// <summary>
    /// Lists a statement that was run outside the current batch's transaction among the
    /// statements of the batch, as what a preview shows of it. It never holds a secret.
    /// </summary>
    protected void Record(string statement) => _session.Value?.Statements.Add(statement);

    /// <summary>
    /// The batch the current call is part of, if any. While it is set, every statement the
    /// controller runs goes through the batch's connection and transaction, so each command
    /// sees the changes of the commands before it.
    /// </summary>
    private readonly AsyncLocal<Session?> _session = new();

    /// <summary>The connection of the batch the current call is part of, or null outside a batch.</summary>
    protected DbConnection? BatchConnection => _session.Value?.Connection;

    /// <summary>The transaction of the batch the current call is part of, or null outside a batch.</summary>
    protected DbTransaction? BatchTransaction => _session.Value?.Transaction;

    public async Task<ISqlBatch> BeginBatchAsync(
        SqlContext? context = null, TimeSpan? statementTimeout = null, CancellationToken cancellationToken = default)
    {
        // A command counts its time in whole seconds.
        if (statementTimeout is { } given && (given <= TimeSpan.Zero || given.TotalSeconds > int.MaxValue))
        {
            throw new ArgumentOutOfRangeException(
                nameof(statementTimeout), given, "The time a batch gives a statement must be more than nothing.");
        }

        int? seconds = statementTimeout is { } time ? (int)Math.Ceiling(time.TotalSeconds) : null;
        var connection = await OpenChangeConnectionAsync(context, cancellationToken);
        try
        {
            var transaction = await connection.BeginTransactionAsync(cancellationToken);
            return new OpenBatch(this, new Session(connection, transaction, seconds));
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    /// <summary>A batch whose commands and queries arrive one at a time.</summary>
    private sealed class OpenBatch(SqlDbController controller, Session session) : ISqlBatch
    {
        /// <summary>Why the batch can no longer be used, or null while it is open.</summary>
        private string? _ended;

        public async Task ExecuteAsync(ISqlCommand command, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(command);
            await RunAsync(() => controller.RunCommandAsync(command, cancellationToken));
        }

        public async Task<TResult> QueryAsync<TResult>(
            ISqlQuery<TResult> query, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(query);
            if (query is PreviewBatchQuery)
            {
                throw new InvalidOperationException("A batch cannot be previewed inside an open batch.");
            }

            TResult result = default!;
            await RunAsync(async () => result = await controller.AnswerAsync(query, cancellationToken));
            return result;
        }

        public async Task CommitAsync(CancellationToken cancellationToken = default)
        {
            CheckOpen();
            _ended = "it has been committed";
            await session.Transaction.CommitAsync(cancellationToken);
            await session.KeptAsync();
        }

        public async ValueTask DisposeAsync()
        {
            if (_ended is null)
            {
                _ended = "it has been disposed";
                await RollBackAsync();
            }

            await session.Transaction.DisposeAsync();
            await session.Connection.DisposeAsync();
        }

        /// <summary>
        /// Runs one operation of the controller on the batch's transaction, and undoes the
        /// batch when the operation fails.
        /// </summary>
        private async Task RunAsync(Func<Task> operation)
        {
            CheckOpen();

            // The session is set in this method's own async flow, so it is gone again when
            // the method returns and the caller's other work is not affected.
            controller._session.Value = session;
            try
            {
                await operation();
            }
            catch (Exception error)
            {
                // Engines disagree on whether a transaction can go on after an error, so it
                // never does.
                _ended = "one of its operations failed and it was undone";
                await RollBackAsync();

                // The batch was told how long a statement may take, so it says so when one
                // took longer, in the same words whichever engine gave up on it.
                if (session.StatementSeconds is { } seconds && controller.IsTimeout(error))
                {
                    throw new TimeoutException(
                        $"A statement ran longer than the {(seconds == 1 ? "1 second" : $"{seconds} seconds")} it was given.",
                        error);
                }

                throw;
            }
            finally
            {
                controller._session.Value = null;
            }
        }

        private void CheckOpen()
        {
            if (_ended is not null)
            {
                throw new InvalidOperationException($"The batch cannot be used because {_ended}.");
            }
        }

        private async Task RollBackAsync()
        {
            try
            {
                await session.Transaction.RollbackAsync(CancellationToken.None);
            }
            catch (Exception gone) when (gone is InvalidOperationException or DbException or IOException)
            {
                // Some engines roll the transaction back themselves after a severe error, and
                // a connection that was lost took its transaction with it.
            }

            await session.UndoneAsync();
        }
    }

    /// <summary>
    /// Runs work that needs a transaction: as part of the current batch when there is one,
    /// and otherwise in a transaction of its own, which is kept when the work succeeds and
    /// undone when it fails. Inside the work, every statement and every read of the
    /// controller goes through that transaction.
    /// </summary>
    private async Task InTransactionAsync(Func<Task> work, CancellationToken cancellationToken)
    {
        if (_session.Value is not null)
        {
            await work();
            return;
        }

        await using var connection = await OpenChangeConnectionAsync(cancellationToken);

        // Disposing a transaction that was not committed undoes it.
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var session = new Session(connection, transaction);
        _session.Value = session;
        var kept = false;
        try
        {
            await work();
            await transaction.CommitAsync(cancellationToken);
            kept = true;
        }
        finally
        {
            _session.Value = null;
            if (!kept)
            {
                await session.UndoneAsync();
            }
        }

        await session.KeptAsync();
    }

    private async Task ExecuteBatchAsync(BatchCommand batch, CancellationToken cancellationToken)
    {
        var (preview, error) = await RunBatchAsync(batch.Commands, commit: true, cancellationToken);
        if (preview.Failure is { } failure)
        {
            throw new SqlBatchException(failure, batch.Flatten().Count, error!);
        }
    }

    /// <summary>
    /// Runs the commands in one transaction, then commits it or rolls it back. The transaction
    /// is always rolled back when a command fails.
    /// </summary>
    private async Task<(SqlBatchPreview Preview, Exception? Error)> RunBatchAsync(
        IReadOnlyList<ISqlCommand> commands, bool commit, CancellationToken cancellationToken)
    {
        var flat = new BatchCommand(commands).Flatten();
        if (_session.Value is { } open)
        {
            // Inside an open batch the commands join it. When one fails, the open batch is
            // the one that undoes everything.
            return await RunCommandsAsync(flat, open, cancellationToken);
        }

        await using var connection = await OpenChangeConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var session = new Session(connection, transaction);
        _session.Value = session;

        var kept = false;
        (SqlBatchPreview Preview, Exception? Error) result;
        try
        {
            result = await RunCommandsAsync(flat, session, cancellationToken);
            if (result.Preview.Failure is null && commit)
            {
                await transaction.CommitAsync(cancellationToken);
                kept = true;
            }
            else
            {
                try
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                }
                catch (Exception gone) when (gone is InvalidOperationException or DbException)
                {
                    // Some engines roll the transaction back themselves after a severe error.
                }
            }
        }
        finally
        {
            _session.Value = null;
            if (!kept)
            {
                await session.UndoneAsync();
            }
        }

        await session.KeptAsync();
        return result;
    }

    /// <summary>
    /// Runs the commands in order on a session's transaction and stops at the first one that
    /// fails. The transaction is left open.
    /// </summary>
    private async Task<(SqlBatchPreview Preview, Exception? Error)> RunCommandsAsync(
        IReadOnlyList<ISqlCommand> flat, Session session, CancellationToken cancellationToken)
    {
        var steps = new List<SqlBatchStep>();
        SqlBatchFailure? failure = null;
        Exception? error = null;
        for (var i = 0; i < flat.Count && failure is null; i++)
        {
            var firstStatement = session.Statements.Count;
            try
            {
                await RunCommandAsync(flat[i], cancellationToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                error = e;
                failure = new SqlBatchFailure(i, flat[i], e.Message);
            }

            steps.Add(new SqlBatchStep(
                flat[i],
                SqlCommandDescriptions.Describe(flat[i]),
                session.Statements.Skip(firstStatement).ToArray()));
        }

        return (new SqlBatchPreview { Steps = steps, Failure = failure }, error);
    }

    /// <summary>
    /// Runs a statement that is allowed to fail with one specific database error.
    /// </summary>
    /// <param name="sql">The statement to run.</param>
    /// <param name="isAllowedError">Tells whether an exception is the error that is allowed.</param>
    /// <param name="cancellationToken">Cancels the statement.</param>
    /// <returns>False when the statement failed with that error; any other failure is thrown.</returns>
    /// <remarks>
    /// Inside a batch the attempt is wrapped in a savepoint that can be rolled back on its own,
    /// so a failed attempt leaves nothing behind and the batch can go on.
    /// </remarks>
    protected async Task<bool> TryRunAsync(
        string sql, Func<Exception, bool> isAllowedError, CancellationToken cancellationToken)
    {
        var session = _session.Value;
        if (session is null)
        {
            try
            {
                await RunAsync(sql, cancellationToken);
                return true;
            }
            catch (Exception e) when (isAllowedError(e))
            {
                return false;
            }
        }

        await SaveAsync(session.Transaction, AttemptSavepoint, cancellationToken);
        var logged = session.Statements.Count;
        try
        {
            await RunAsync(sql, cancellationToken);
            await ReleaseAsync(session.Transaction, AttemptSavepoint, cancellationToken);
            return true;
        }
        catch (Exception e) when (isAllowedError(e))
        {
            await RollbackToAsync(session.Transaction, AttemptSavepoint, cancellationToken);

            // The attempt did not happen as far as the batch is concerned, so it is not listed.
            session.Statements.RemoveRange(logged, session.Statements.Count - logged);
            return false;
        }
    }

    /// <summary>Marks a point in a transaction that it can be rolled back to.</summary>
    protected abstract Task SaveAsync(DbTransaction transaction, string savepoint, CancellationToken cancellationToken);

    /// <summary>Undoes what a transaction did since a savepoint, and keeps the transaction open.</summary>
    protected abstract Task RollbackToAsync(
        DbTransaction transaction, string savepoint, CancellationToken cancellationToken);

    /// <summary>Forgets a savepoint that is no longer needed. Engines without such a step do nothing.</summary>
    protected virtual Task ReleaseAsync(DbTransaction transaction, string savepoint, CancellationToken cancellationToken) =>
        Task.CompletedTask;
}
