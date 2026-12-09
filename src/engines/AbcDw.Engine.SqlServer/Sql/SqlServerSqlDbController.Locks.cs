using System.Data;
using System.Data.Common;
using Microsoft.Data.SqlClient;

namespace AbcDw.Engine.SqlServer;

// Locks on names, which SQL Server calls application locks. The locks of one database are
// its own.
public sealed partial class SqlServerSqlDbController
{
    /// <summary>The number of the error the statement that shares a lock raises when the lock is held.</summary>
    private const int LockRefusedNumber = 51002;

    protected override async Task<bool> TryTakeLockAsync(
        DbConnection connection, string name, CancellationToken cancellationToken)
    {
        // The session owns the lock, so it is held until it is let go or the connection ends.
        await using var command = new SqlCommand(
            "DECLARE @result int;\n" +
            "EXEC @result = sys.sp_getapplock @Resource = @name, @LockMode = N'Exclusive', @LockOwner = N'Session', " +
            "@LockTimeout = 0;\n" +
            "SELECT @result;",
            (SqlConnection)connection);
        command.Parameters.Add(new SqlParameter("@name", SqlDbType.NVarChar, 255) { Value = name });

        // Zero and above say the lock was given, and -1 that waiting for it would take longer than no time.
        return (int)(await command.ExecuteScalarAsync(cancellationToken))! switch
        {
            >= 0 => true,
            -1 => false,
            var result => throw new InvalidOperationException(
                $"Lock {name} could not be asked for: the database answered {result}."),
        };
    }

    protected override async Task ReleaseLockAsync(DbConnection connection, string name)
    {
        await using var command = new SqlCommand(
            "EXEC sys.sp_releaseapplock @Resource = @name, @LockOwner = N'Session';", (SqlConnection)connection);
        command.Parameters.Add(new SqlParameter("@name", SqlDbType.NVarChar, 255) { Value = name });
        await command.ExecuteNonQueryAsync();
    }

    // The transaction owns the share, so it is let go when the transaction ends, whichever way it ends.
    protected override string ShareLockSql(string name) =>
        "DECLARE @result int;\n" +
        $"EXEC @result = sys.sp_getapplock @Resource = N'{name}', @LockMode = N'Shared', @LockOwner = N'Transaction', " +
        "@LockTimeout = 0;\n" +
        $"IF @result < 0 THROW {LockRefusedNumber}, N'Lock {name} is held.', 1;";

    protected override bool IsLockRefusal(Exception exception) => exception is SqlException { Number: LockRefusedNumber };
}
