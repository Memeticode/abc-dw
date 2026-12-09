using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Locks on names: one holder can take a lock for itself, any number can share it for as long
/// as their batch lasts, and neither waits for the other.
/// </summary>
public abstract class LockContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private const string Refusal = "Someone is at it. Try again when they are done.";

    private static ShareLockCommand Share(string name) => new(name, Refusal);

    // Taking a lock for oneself

    [Fact]
    public async Task ALockThatIsHeldCannotBeTakenAgainUntilItIsLetGo()
    {
        var name = Unique("lock");

        var held = await Controller.TryLockAsync(name);
        var second = await Controller.TryLockAsync(name);
        await using var other = await Controller.TryLockAsync(Unique("lock"));

        Assert.NotNull(held);
        Assert.Equal(name, held.Name);
        Assert.Null(second);
        Assert.NotNull(other);

        await held.DisposeAsync();
        await using var third = await Controller.TryLockAsync(name);
        Assert.NotNull(third);

        // Letting go a second time does nothing, and does not let go of the lock that was taken since.
        await held.DisposeAsync();
        Assert.Null(await Controller.TryLockAsync(name));
    }

    // Sharing a lock

    [Fact]
    public async Task AShareLastsAsLongAsItsBatchAndKeepsTheLockFromBeingTaken()
    {
        var name = Unique("lock");

        await using (var first = await Controller.BeginBatchAsync())
        await using (var second = await Controller.BeginBatchAsync())
        {
            await first.ExecuteAsync(Share(name));
            await second.ExecuteAsync(Share(name));
            Assert.Null(await Controller.TryLockAsync(name));

            // One of them ends, by being kept. The other still shares the lock.
            await first.CommitAsync();
            Assert.Null(await Controller.TryLockAsync(name));
        }

        // The other was undone, which ends its share too.
        await using var held = await Controller.TryLockAsync(name);
        Assert.NotNull(held);
    }

    [Fact]
    public async Task ALockThatIsHeldCannotBeSharedAndTheRefusalIsWhatTheCommandSays()
    {
        var name = Unique("lock");
        var table = new SqlObjectName("warehouse", Unique("orders"));
        await using var held = await Controller.TryLockAsync(name);
        Assert.NotNull(held);

        await using var batch = await Controller.BeginBatchAsync();
        var inBatch = await Assert.ThrowsAsync<InvalidOperationException>(() => batch.ExecuteAsync(Share(name)));
        var alone = await Assert.ThrowsAsync<InvalidOperationException>(() => Controller.ExecuteAsync(Share(name)));
        var asOne = await Assert.ThrowsAsync<SqlBatchException>(() => Controller.ExecuteAsync(
            new BatchCommand([new CreateTableCommand(OrdersTable(table)), Share(name)])));
        var preview = await Controller.QueryAsync(new PreviewBatchQuery([Share(name)]));

        Assert.Equal(Refusal, inBatch.Message);
        Assert.Equal(Refusal, alone.Message);
        Assert.Equal(Refusal, asOne.Failure.Reason);
        Assert.Equal(1, asOne.Failure.CommandIndex);
        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(table, SqlObjectKind.Table)));
        Assert.False(preview.WouldSucceed);
        Assert.Equal(Refusal, preview.Failure!.Reason);

        // The batch that was refused has ended, as a batch does when one of its commands fails.
        await Assert.ThrowsAsync<InvalidOperationException>(() => batch.ExecuteAsync(Share(Unique("lock"))));
    }

    [Fact]
    public async Task ASharedLockThatIsNotInABatchIsLetGoAtOnce()
    {
        var name = Unique("lock");

        await Controller.ExecuteAsync(Share(name));
        var preview = await Controller.QueryAsync(new PreviewBatchQuery([Share(name)]));

        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        var step = Assert.Single(preview.Steps);
        Assert.Equal($"Share lock {name} until the batch ends", step.Description);
        Assert.Contains(name, Assert.Single(step.Statements));
        await using var held = await Controller.TryLockAsync(name);
        Assert.NotNull(held);
    }

    // Names

    [Theory]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("semi;colon")]
    [InlineData("quo'te")]
    [InlineData("1starts_with_a_digit")]
    public async Task ANameThatIsNotWrittenLikeAnIdentifierIsRefused(string name)
    {
        var taking = await Assert.ThrowsAsync<ArgumentException>(() => Controller.TryLockAsync(name));
        var sharing = await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(Share(name)));

        Assert.StartsWith("The name of a lock must be at most 128 characters", taking.Message);
        Assert.Equal(taking.Message, sharing.Message);
    }

    [Fact]
    public async Task ANameThatIsTooLongIsRefused()
    {
        var name = new string('a', SqlIdentifier.MaxLength + 1);

        await Assert.ThrowsAsync<ArgumentException>(() => Controller.TryLockAsync(name));
        await using var held = await Controller.TryLockAsync(name[1..]);
        Assert.NotNull(held);
    }
}
