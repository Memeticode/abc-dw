using AbcDw.Engine.ContractTests;
using Xunit;

namespace AbcDw.Engine.Postgres.Tests;

/// <summary>
/// Behaviour specific to PostgreSQL: a lock is held by a session of the server, and how such a
/// session is found and ended is the server's own.
/// </summary>
public sealed class PostgresEngineLockTests(PostgresFixture postgres)
{
    [Fact]
    public async Task ALockIsLetGoWhenTheConnectionThatHoldsItIsLost()
    {
        var name = SqlEngineFixture.Unique("lock");
        var held = await postgres.Controller.TryLockAsync(name);
        Assert.NotNull(held);
        Assert.Null(await postgres.Controller.TryLockAsync(name));

        // The server ends the session that holds the lock, as it ends when a host stops.
        await postgres.ExecuteAsync(
            $"""
            SELECT pg_terminate_backend(pid) FROM pg_locks
            WHERE locktype = 'advisory' AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
              AND ((classid::bigint << 32) | objid::bigint) = hashtextextended('{name}', 0)
            """);

        // The session is gone a moment after it was told to go.
        ISqlLock? next = null;
        for (var attempt = 0; next is null && attempt < 50; attempt++)
        {
            await Task.Delay(100);
            next = await postgres.Controller.TryLockAsync(name);
        }

        Assert.NotNull(next);
        await next.DisposeAsync();

        // Letting go of the lock that was lost says nothing of it.
        await held.DisposeAsync();
    }
}
