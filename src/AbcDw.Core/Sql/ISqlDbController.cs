using System.Threading;
using System.Threading.Tasks;

namespace AbcDw;

/// <summary>
/// Runs commands and queries against one SQL database.
/// Each database engine provides its own implementation, which turns an operation into that engine's SQL.
/// </summary>
/// <remarks>
/// The controller knows about SQL objects only. It has no knowledge of transformations,
/// the enterprise model, or mappings.
/// </remarks>
public interface ISqlDbController
{
    /// <summary>The engine's name as people know it, for example <c>PostgreSQL</c>.</summary>
    string EngineName { get; }

    /// <summary>Where this controller connects, as its settings say. It holds nothing secret.</summary>
    SqlConnectionInfo Connection { get; }

    /// <summary>The pieces of SQL text that are particular to this controller's database engine.</summary>
    ISqlDialect Dialect { get; }

    /// <summary>Applies a change to the database.</summary>
    /// <param name="command">The change to apply.</param>
    /// <param name="context">Who is making the change and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="System.NotSupportedException">The engine does not support this command.</exception>
    Task ExecuteAsync(
        ISqlCommand command, SqlContext? context = null, CancellationToken cancellationToken = default);

    /// <summary>Reads from the database without changing it.</summary>
    /// <param name="query">What to read.</param>
    /// <param name="context">Who is reading and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="System.NotSupportedException">The engine does not support this query.</exception>
    Task<TResult> QueryAsync<TResult>(
        ISqlQuery<TResult> query, SqlContext? context = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts a unit of work that commands and queries are run through one at a time. Nothing
    /// is kept until the batch is committed. The caller disposes it.
    /// </summary>
    /// <param name="context">Who is running the batch and why, for every command in it, or null when that is not known.</param>
    /// <param name="statementTimeout">
    /// How long the database is given for one statement of the batch, or null for the usual
    /// half a minute. A statement that takes longer fails with <see cref="System.TimeoutException"/>
    /// and the batch is undone. Give a batch that does work of unknown length, such as loading
    /// a table, the time that work may take.
    /// </param>
    /// <param name="cancellationToken">Cancels starting the batch.</param>
    /// <exception cref="System.ArgumentOutOfRangeException">The time given for a statement is not more than nothing.</exception>
    Task<ISqlBatch> BeginBatchAsync(
        SqlContext? context = null, TimeSpan? statementTimeout = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Takes the lock on a name for the caller alone, for work that only one may do at a time
    /// in this database, and returns it. The caller disposes it to let it go.
    /// </summary>
    /// <param name="name">The lock's name: letters, digits, and underscores, as in an identifier.</param>
    /// <param name="cancellationToken">Cancels asking for the lock.</param>
    /// <returns>
    /// The lock, or null when it cannot be had at this moment because someone holds it, alone
    /// or shared with a <see cref="ShareLockCommand"/>. Nothing waits for it.
    /// </returns>
    /// <exception cref="System.ArgumentException">The name is not written like an identifier.</exception>
    /// <remarks>
    /// The lock is the database's own and is held on a connection of its own. So it holds
    /// against every host that uses the database, and the database lets it go when the
    /// connection is lost, as when the host that took it stops.
    /// </remarks>
    Task<ISqlLock?> TryLockAsync(string name, CancellationToken cancellationToken = default);
}
