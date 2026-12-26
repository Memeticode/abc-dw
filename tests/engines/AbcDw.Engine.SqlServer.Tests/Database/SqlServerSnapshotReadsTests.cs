using AbcDw.Engine.ContractTests;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AbcDw.Engine.SqlServer.Tests;

/// <summary>
/// Whether a database gives each statement one view of the data, which on SQL Server is a
/// setting of the database: a database new to AbcDw is set to it, one that was set up before
/// is left as it is until its administrator says so, and no connection is ended for it.
/// </summary>
/// <remarks>Each test has a database of its own, since the setting is the whole database's.</remarks>
public sealed class SqlServerSnapshotReadsTests(SqlServerFixture sqlServer)
{
    private static string NameOf(ISqlDbController database) => database.Connection.Database!;

    /// <summary>What the server itself says of the database, asked from another database so that the asking is no connection to it.</summary>
    private async Task<bool> IsOnAsync(ISqlDbController database) =>
        (await sqlServer.ReadAsync($"SELECT is_read_committed_snapshot_on FROM sys.databases WHERE name = N'{NameOf(database)}'"))[0] == "True";

    /// <summary>Turns the setting off as an administrator of the server would, which a database that was set up before has it as.</summary>
    private async Task TurnOffAsync(ISqlDbController database)
    {
        await sqlServer.ExecuteAsync($"ALTER DATABASE [{NameOf(database)}] SET READ_COMMITTED_SNAPSHOT OFF WITH ROLLBACK IMMEDIATE");

        // That ended the connections that waited to be used again, which the next to take one would find out.
        SqlConnection.ClearAllPools();
    }

    [Fact]
    public async Task ADatabaseThatIsNewToAbcDwIsSetToGiveEachStatementOneViewOfTheData()
    {
        var empty = await sqlServer.CreateEmptyDatabaseAsync();
        await using var disposal = empty as IAsyncDisposable;
        var database = new AbcDwDatabase(empty);
        Assert.False((await database.GetStateAsync()).SnapshotReads);
        Assert.False(await IsOnAsync(empty));

        await database.SetUpAsync();

        var state = await database.GetStateAsync();
        Assert.True(state.SnapshotReads);
        Assert.True(state.IsSetUp);
        Assert.True(await IsOnAsync(empty));
    }

    [Fact]
    public async Task ADatabaseThatWasSetUpWithoutItIsLeftAsItIsUntilItIsToldTo()
    {
        var existing = await sqlServer.CreateSetUpDatabaseAsync();
        await using var disposal = existing as IAsyncDisposable;
        var database = new AbcDwDatabase(existing);
        await TurnOffAsync(existing);

        // It lacks nothing that setting up makes, and setting it up again changes no setting of it.
        var before = await database.GetStateAsync();
        Assert.False(before.SnapshotReads);
        Assert.True(before.IsSetUp);
        Assert.Empty((await database.PlanSetUpAsync()).Commands);
        await database.SetUpAsync();
        Assert.False(await IsOnAsync(existing));

        // What reads the same rows twice in one statement is not answered while they could be of two moments.
        var table = new SqlObjectName("warehouse", SqlEngineFixture.Unique("orders"));
        await existing.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = table,
            Columns = [new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.Int64, IsNullable = false }],
            KeyColumns = [new("order_id")],
        }));
        var read = new ReadQuery
        {
            Read = new() { From = new(table, "t0"), Outputs = [new SqlReadColumn("t0", new("order_id"), SqlDataKind.Int64)] },
            Limit = 10,
            RunAs = AbcDwRoles.ConsumerReads,
        };
        var refusal = await Assert.ThrowsAsync<SnapshotReadsRequiredException>(() => existing.QueryAsync(read));
        Assert.Contains("does not give a statement one view of the data", refusal.Message);

        // What turning it on would do is shown first, and showing it changes nothing.
        var preview = await existing.QueryAsync(new PreviewBatchQuery([new EnableSnapshotReadsCommand()]));
        Assert.True(preview.WouldSucceed);
        var step = Assert.Single(preview.Steps);
        Assert.Equal("Make each statement see the data as it was at one moment, once the rest has been done", step.Description);
        Assert.Equal(["ALTER DATABASE CURRENT SET READ_COMMITTED_SNAPSHOT ON WITH NO_WAIT"], step.Statements);
        Assert.False(await IsOnAsync(existing));

        await database.EnableSnapshotReadsAsync();

        Assert.True(await IsOnAsync(existing));
        Assert.True((await database.GetStateAsync()).SnapshotReads);

        Assert.Empty((await existing.QueryAsync(read)).Rows);

        // Once it is on there is nothing to do, and nothing to show.
        await database.EnableSnapshotReadsAsync();
        Assert.Empty((await existing.QueryAsync(new PreviewBatchQuery([new EnableSnapshotReadsCommand()]))).Steps.SelectMany(each => each.Statements));
    }

    [Fact]
    public async Task NoConnectionIsEndedToTurnItOnAndTheRefusalSaysWhatToDo()
    {
        var existing = await sqlServer.CreateSetUpDatabaseAsync();
        await using var disposal = existing as IAsyncDisposable;
        var database = new AbcDwDatabase(existing);
        await TurnOffAsync(existing);
        var schema = SqlEngineFixture.Unique("made");

        // Something is at work in the database: a batch that has not ended.
        await using (var busy = await existing.BeginBatchAsync())
        {
            await busy.ExecuteAsync(new CreateSchemaCommand(schema));

            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => database.EnableSnapshotReadsAsync());

            Assert.Contains($"Database {NameOf(existing)} is in use by another connection", refusal.Message);
            Assert.Contains("AbcDw ends no connection, so nothing was changed.", refusal.Message);
            Assert.Contains($"ALTER DATABASE [{NameOf(existing)}] SET READ_COMMITTED_SNAPSHOT ON", refusal.Message);
            Assert.False(await IsOnAsync(existing));

            // What was at work goes on, and ends as it would have.
            Assert.True(await busy.QueryAsync(new SchemaExistsQuery(schema)));
            await busy.CommitAsync();
        }

        Assert.True(await existing.QueryAsync(new SchemaExistsQuery(schema)));

        // A connection of another program that is merely open, with nothing under way, is in the way as well.
        // The database would wait for it to go for as long as that takes: the wait is ended, and it is said to be in use.
        Assert.Equal(["1"], await sqlServer.ReadAsync("SELECT 1", NameOf(existing)));
        var started = System.Diagnostics.Stopwatch.StartNew();
        var idle = await Assert.ThrowsAsync<InvalidOperationException>(() => database.EnableSnapshotReadsAsync());
        Assert.Contains($"Database {NameOf(existing)} is in use by another connection", idle.Message);
        Assert.InRange(started.Elapsed, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(15));
        Assert.False(await IsOnAsync(existing));

        // Setting the database up again is not held up by it either, and leaves the setting alone.
        await database.SetUpAsync();
        SqlConnection.ClearAllPools();

        // With nothing else at work it is taken, also as the last step of a batch that is kept.
        var also = SqlEngineFixture.Unique("made");
        await existing.ExecuteAsync(new BatchCommand([new CreateSchemaCommand(also), new EnableSnapshotReadsCommand()]));
        Assert.True(await existing.QueryAsync(new SchemaExistsQuery(also)));
        Assert.True(await IsOnAsync(existing));
    }
}
