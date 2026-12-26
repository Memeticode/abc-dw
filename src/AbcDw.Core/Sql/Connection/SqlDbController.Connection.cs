using System.Data.Common;

namespace AbcDw;

// What the controller connects to, and what the server says about itself.
public abstract partial class SqlDbController
{
    public abstract SqlConnectionInfo Connection { get; }

    /// <summary>The server's version in its own words, without the engine's name.</summary>
    protected abstract Task<string> GetServerVersionAsync(CancellationToken cancellationToken);

    /// <summary>The login the controller is signed in as, and whether the server holds it to no rule.</summary>
    protected abstract Task<SqlLogin> GetLoginAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Whether one statement sees the data as it was at one moment. By default it does, for
    /// an engine where that is no setting.
    /// </summary>
    protected virtual Task<bool> GetSnapshotReadsAsync(CancellationToken cancellationToken) => Task.FromResult(true);

    /// <summary>
    /// The statement that makes each statement see the data as it was at one moment, for an
    /// engine where that is a setting of the database.
    /// </summary>
    protected virtual string SnapshotReadsSql =>
        throw new NotSupportedException($"The {EngineName} engine has no setting for what a statement sees.");

    /// <summary>
    /// Runs <see cref="SnapshotReadsSql"/> outside any transaction, and fails at once with an
    /// <see cref="InvalidOperationException"/> when the database does not take the setting now.
    /// It is called when <see cref="GetSnapshotReadsAsync"/> says the setting is off.
    /// </summary>
    /// <param name="open">
    /// A connection that is open and in no transaction, to run the statement on, or null to
    /// open one. A batch that was kept hands over its own, which would otherwise be another
    /// connection in the way.
    /// </param>
    /// <param name="cancellationToken">Cancels the statement.</param>
    protected virtual Task TurnSnapshotReadsOnAsync(DbConnection? open, CancellationToken cancellationToken) =>
        throw new NotSupportedException($"The {EngineName} engine has no setting for what a statement sees.");

    private async Task EnableSnapshotReadsAsync(CancellationToken cancellationToken)
    {
        if (await GetSnapshotReadsAsync(cancellationToken))
        {
            return;
        }

        if (_session.Value is { } session)
        {
            // A database does not take the setting inside a transaction: it is done once the
            // batch has been kept, and a batch that is only looked at shows the statement.
            session.Statements.Add(SnapshotReadsSql);
            session.WhenKept.Add(() => TurnSnapshotReadsOnAsync(session.Connection, CancellationToken.None));
            return;
        }

        await TurnSnapshotReadsOnAsync(null, cancellationToken);
    }
}
