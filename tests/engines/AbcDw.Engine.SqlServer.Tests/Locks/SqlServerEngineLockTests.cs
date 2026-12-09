using AbcDw.Engine.ContractTests;
using Xunit;

namespace AbcDw.Engine.SqlServer.Tests;

/// <summary>
/// Behaviour specific to SQL Server: a lock is held by a session of the server, and how such a
/// session is found and ended is the server's own.
/// </summary>
public sealed class SqlServerEngineLockTests(SqlServerFixture sqlServer)
{
    [Fact]
    public async Task ALockIsLetGoWhenTheConnectionThatHoldsItIsLost()
    {
        var name = SqlEngineFixture.Unique("lock");
        var held = await sqlServer.Controller.TryLockAsync(name);
        Assert.NotNull(held);
        Assert.Null(await sqlServer.Controller.TryLockAsync(name));

        // The server ends the session that holds the lock, as it ends when a host stops. It
        // lists such a lock with the start of its name.
        await sqlServer.ExecuteAsync(
            $"""
            DECLARE @session int = (
                SELECT TOP (1) request_session_id FROM sys.dm_tran_locks
                WHERE resource_type = 'APPLICATION' AND request_owner_type = 'SESSION'
                  AND resource_description LIKE '%{name[..30]}%');
            DECLARE @end nvarchar(40) = N'KILL ' + CAST(@session AS nvarchar(10));
            EXEC (@end);
            """);

        // The session is gone a moment after it was told to go.
        ISqlLock? next = null;
        for (var attempt = 0; next is null && attempt < 50; attempt++)
        {
            await Task.Delay(100);
            next = await sqlServer.Controller.TryLockAsync(name);
        }

        Assert.NotNull(next);
        await next.DisposeAsync();

        // Letting go of the lock that was lost says nothing of it.
        await held.DisposeAsync();
    }
}
