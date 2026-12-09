using System.Data.Common;
using Npgsql;

namespace AbcDw.Engine.Postgres;

// Locks on names. PostgreSQL keeps such a lock on a number, so the server works the number out
// from the name, the same way for every session of a database. The locks of one database are
// its own.
public sealed partial class PostgresSqlDbController
{
    /// <summary>The error the statement that shares a lock raises when the lock is held.</summary>
    private const string LockRefusedState = "ZW002";

    protected override async Task<bool> TryTakeLockAsync(
        DbConnection connection, string name, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "SELECT pg_try_advisory_lock(hashtextextended(@name, 0))", (NpgsqlConnection)connection);
        command.Parameters.AddWithValue("name", name);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    protected override async Task ReleaseLockAsync(DbConnection connection, string name)
    {
        await using var command = new NpgsqlCommand(
            "SELECT pg_advisory_unlock(hashtextextended(@name, 0))", (NpgsqlConnection)connection);
        command.Parameters.AddWithValue("name", name);
        await command.ExecuteScalarAsync();
    }

    // The lock is let go when the transaction ends, whichever way it ends.
    protected override string ShareLockSql(string name) =>
        $"DO $$ BEGIN IF NOT pg_try_advisory_xact_lock_shared(hashtextextended('{name}', 0)) THEN " +
        $"RAISE EXCEPTION 'Lock {name} is held.' USING ERRCODE = '{LockRefusedState}'; END IF; END $$";

    protected override bool IsLockRefusal(Exception exception) => IsError(exception, LockRefusedState);
}
