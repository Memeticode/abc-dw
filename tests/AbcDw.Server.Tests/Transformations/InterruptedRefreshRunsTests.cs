using AbcDw.Engine.Postgres;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>What the host does by itself as it starts with the refresh runs that a host left unfinished.</summary>
public sealed class InterruptedRefreshRunsTests(ApiFixture api) : ApiTests(api)
{
    /// <summary>Records, by hand, a run as a host leaves it that stops in the middle of it.</summary>
    private static async Task<Guid> RecordRunLeftUnfinishedAsync(ISqlDbController database)
    {
        var startedAt = DateTimeOffset.UtcNow.AddMinutes(-5);
        var run = Guid.CreateVersion7(startedAt);
        await database.ExecuteAsync(new InsertRowsCommand(
            new SqlObjectName("transformation_registry", "refresh_run"),
            [new("id"), new("scope"), new("reload"), new("status"), new("started_at")],
            [[run, "All", false, "Running", startedAt]]));
        await database.ExecuteAsync(new InsertRowsCommand(
            new SqlObjectName("transformation_registry", "refresh_execution"),
            [
                new("id"), new("run_id"), new("run_started_at"), new("transformation_id"), new("position"),
                new("requested"), new("revision"), new("status"), new("started_at"),
            ],
            [[Guid.CreateVersion7(startedAt), run, startedAt, "sales", 0, true, 1, "Running", startedAt]]));
        return run;
    }

    /// <summary>Reads a run until the host, which does not wait for what it does as it starts, has recorded how it ended.</summary>
    private static async Task<DataRefreshRun> ReadOnceEndedAsync(ISqlDbController database, Guid id)
    {
        var refreshes = new DataRefreshController(database);
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var run = (await refreshes.GetRunAsync(id))!;
            if (run.Status is not DataRefreshStatus.Running)
            {
                return run;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException($"Run {id} is still recorded as running.");
    }

    [Fact]
    public async Task AHostThatStartsRecordsTheRunsThatWereLeftUnfinishedAsInterrupted()
    {
        var connectionString = await Api.CreateDatabaseAsync();
        await using var database = new PostgresSqlDbController(connectionString);
        await new AbcDwDatabase(database).SetUpAsync();
        var left = await RecordRunLeftUnfinishedAsync(database);

        await using var host = await Api.StartApiAsync(connectionString);
        var run = await ReadOnceEndedAsync(database, left);

        Assert.Equal(DataRefreshStatus.Interrupted, run.Status);
        Assert.NotNull(run.CompletedAt);
        var execution = Assert.Single(run.Executions);
        Assert.Equal(DataRefreshStatus.Interrupted, execution.Status);
        Assert.Equal("The host that ran it stopped before it ended, so it published nothing.", execution.Reason);
    }

    [Fact]
    public async Task AHostStartsAlsoWhenItsDatabaseIsNotSetUpOrCannotBeReached()
    {
        var connectionString = await Api.CreateDatabaseAsync();

        await using var notSetUp = await Api.StartApiAsync(connectionString);
        await using var unreachable = await Api.StartApiAsync(ApiFixture.UnreachableConnectionString);

        // Each answers, and says of its database what is the matter with it.
        Assert.Equal("ok", (await ReadAsync(await notSetUp.Client.GetAsync("/api/health"), System.Net.HttpStatusCode.OK))["database"]!.GetValue<string>());
        await ReadAsync(await unreachable.Client.GetAsync("/api/health"), System.Net.HttpStatusCode.ServiceUnavailable);
    }
}
