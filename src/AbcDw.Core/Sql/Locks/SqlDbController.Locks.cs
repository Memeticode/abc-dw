using System.Data.Common;
using System.Text.RegularExpressions;

namespace AbcDw;

// Locks on names, for work that only one may do at a time.
public abstract partial class SqlDbController
{
    public async Task<ISqlLock?> TryLockAsync(string name, CancellationToken cancellationToken = default)
    {
        CheckLockName(name);
        var connection = await OpenConnectionAsync(cancellationToken);
        try
        {
            if (await TryTakeLockAsync(connection, name, cancellationToken))
            {
                return new HeldLock(this, connection, name);
            }
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }

        await connection.DisposeAsync();
        return null;
    }

    private async Task ShareLockAsync(ShareLockCommand command, CancellationToken cancellationToken)
    {
        CheckLockName(command.Name);
        try
        {
            // A share is held by a transaction, so outside a batch the command gets one of its own.
            await InTransactionAsync(() => RunAsync(ShareLockSql(command.Name), cancellationToken), cancellationToken);
        }
        catch (Exception refused) when (IsLockRefusal(refused))
        {
            throw new InvalidOperationException(command.Refusal, refused);
        }
    }

    /// <summary>
    /// Takes the lock on a name for the session of a connection alone, without waiting.
    /// </summary>
    /// <returns>False when someone holds the lock, alone or shared.</returns>
    protected abstract Task<bool> TryTakeLockAsync(
        DbConnection connection, string name, CancellationToken cancellationToken);

    /// <summary>Lets go of a lock that <see cref="TryTakeLockAsync"/> took on a connection.</summary>
    protected abstract Task ReleaseLockAsync(DbConnection connection, string name);

    /// <summary>
    /// The statement that shares the lock on a name for the rest of the transaction it runs
    /// in, without waiting, and fails with the error <see cref="IsLockRefusal"/> tells of
    /// when someone holds the lock for themselves. The name has passed the rules for lock names.
    /// </summary>
    protected abstract string ShareLockSql(string name);

    /// <summary>Whether an exception is the statement of <see cref="ShareLockSql"/> finding the lock held.</summary>
    protected abstract bool IsLockRefusal(Exception exception);

    /// <summary>Checks that a lock's name is written like an identifier, so that it can be part of a statement.</summary>
    private static void CheckLockName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length > SqlIdentifier.MaxLength || !Regex.IsMatch(name, SqlIdentifier.Pattern))
        {
            throw new ArgumentException(
                $"The name of a lock must be at most {SqlIdentifier.MaxLength} characters, start with a letter or " +
                $"underscore, and contain only ASCII letters, digits, and underscores. '{name}' does not.");
        }
    }

    /// <summary>A lock that is held, with the connection it is held on.</summary>
    private sealed class HeldLock(SqlDbController controller, DbConnection connection, string name) : ISqlLock
    {
        private bool _released;

        public string Name => name;

        public async ValueTask DisposeAsync()
        {
            if (_released)
            {
                return;
            }

            _released = true;
            try
            {
                await controller.ReleaseLockAsync(connection, name);
            }
            catch (Exception lost) when (lost is DbException or IOException or InvalidOperationException)
            {
                // A connection that was lost took the lock with it.
            }
            finally
            {
                await connection.DisposeAsync();
            }
        }
    }
}
