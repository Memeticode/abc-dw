using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// The tags transformations can be marked with, as the database keeps them: a tag is created
/// under a number of its own, listed, given another name, and deleted, and no two tags have
/// names that count as the same.
/// </summary>
/// <remarks>
/// The tests share a database of their own, and each begins with no tags in it.
/// </remarks>
public abstract class DataTransformationTagContractTests(SqlEngineFixture engine) : IAsyncLifetime
{
    private static readonly SqlObjectName Table = new("transformation_registry", "transformation_tag");

    private static readonly SqlContext Ada = new() { User = "ada" };
    private static readonly SqlContext Grace = new() { User = "grace" };

    private static readonly DataTransformationTag Gold = new()
    {
        Name = "gold", Description = "Ready for reports.", Color = DataTransformationTagColor.Yellow,
    };

    private ISqlDbController? _database;

    private ISqlDbController Database => _database ?? throw new InvalidOperationException("The test has not been initialized.");

    private DataTransformationTagController Tags => new(Database);

    public async ValueTask InitializeAsync()
    {
        _database = await engine.GetOwnDatabaseAsync(GetType().Name);
        await _database.ExecuteAsync(new DeleteRowsCommand(Table) { AllRows = true });
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>What a tag says, without which tag it is and when and by whom it was saved.</summary>
    private static (string Name, string? Description, DataTransformationTagColor? Color) Said(DataTransformationTag tag) =>
        (tag.Name, tag.Description, tag.Color);

    [Fact]
    public async Task ATagIsCreatedUnderANumberOfItsOwnAndTheTagsAreListedByName()
    {
        var before = DateTimeOffset.UtcNow.AddSeconds(-5);
        Assert.Empty(await Tags.ListAsync());

        // The number a new tag says it has is not looked at: it is given the next.
        var gold = await Tags.CreateAsync(Gold with { Id = 40, ChangedBy = "someone else" }, Ada);
        var silver = await Tags.CreateAsync(new DataTransformationTag { Name = "Silver" }, Grace);
        var bronze = await Tags.CreateAsync(new DataTransformationTag { Name = "bronze", Color = DataTransformationTagColor.Orange });

        Assert.Equal(new[] { 1, 2, 3 }, new[] { gold.Id, silver.Id, bronze.Id });
        Assert.Equal((Said(Gold), "ada"), (Said(gold), gold.ChangedBy));

        // Listed by name, whatever their capitals and the order they were created in.
        var listed = await Tags.ListAsync();
        Assert.Equal(["bronze", "gold", "Silver"], listed.Select(tag => tag.Name));
        Assert.Equal([3, 1, 2], listed.Select(tag => tag.Id));
        Assert.Equal(new string?[] { "ada", "grace", null }, listed.OrderBy(tag => tag.Id).Select(tag => tag.ChangedBy));
        Assert.All(listed, tag => Assert.InRange(tag.ChangedAt!.Value, before, DateTimeOffset.UtcNow.AddSeconds(5)));

        // Read back one by one, each is what was created.
        var read = await Tags.FindAsync(gold.Id);
        Assert.Equal((1, Said(Gold), "ada"), (read!.Id, Said(read), read.ChangedBy));
        Assert.Equal(("Silver", null, null), Said((await Tags.FindAsync(silver.Id))!));
        Assert.Null(await Tags.FindAsync(99));
    }

    [Fact]
    public async Task ATagCanBeGivenAnotherNameAndStaysTheSameTag()
    {
        var gold = await Tags.CreateAsync(Gold, Ada);
        var renamed = gold with { Name = "Gold layer", Description = null, Color = DataTransformationTagColor.Orange };

        await Tags.ChangeAsync(renamed, Grace);

        // It is the same tag: one tag, under the number it had, saved last by whoever changed it.
        var kept = Assert.Single(await Tags.ListAsync());
        Assert.Equal((gold.Id, Said(renamed), "grace"), (kept.Id, Said(kept), kept.ChangedBy));
        Assert.True(kept.ChangedAt >= gold.ChangedAt);

        // The name it had is free again, and a name that differs from its own only in its capitals is one it can take.
        await Tags.ChangeAsync(renamed with { Name = "GOLD LAYER" }, Grace);
        var other = await Tags.CreateAsync(Gold, Ada);
        Assert.Equal(
            [(other.Id, "gold"), (gold.Id, "GOLD LAYER")],
            (await Tags.ListAsync()).Select(tag => (tag.Id, tag.Name)));
    }

    [Fact]
    public async Task ATagThatIsGivenWhatItSaysAlreadyIsNotChanged()
    {
        var gold = (await Tags.FindAsync((await Tags.CreateAsync(Gold, Ada)).Id))!;

        Assert.Empty((await Tags.PlanChangeAsync(gold with { ChangedBy = null }, Grace)).Commands);
        await Tags.ChangeAsync(gold with { }, Grace);

        // Nobody saved it since it was created.
        var kept = await Tags.FindAsync(gold.Id);
        Assert.Equal(("ada", gold.ChangedAt), (kept!.ChangedBy, kept.ChangedAt));
    }

    [Fact]
    public async Task NoTwoTagsHaveNamesThatCountAsTheSame()
    {
        var gold = await Tags.CreateAsync(Gold);
        var silver = await Tags.CreateAsync(new DataTransformationTag { Name = "silver" });

        var same = await Assert.ThrowsAsync<InvalidOperationException>(() => Tags.CreateAsync(new DataTransformationTag { Name = "gold" }));
        var capitals = await Assert.ThrowsAsync<InvalidOperationException>(() => Tags.CreateAsync(new DataTransformationTag { Name = "GOLD" }));
        var renamed = await Assert.ThrowsAsync<InvalidOperationException>(() => Tags.ChangeAsync(silver with { Name = "Gold" }));

        Assert.Equal("There is a tag 'gold' already.", same.Message);
        Assert.Equal(
            "There is a tag 'gold' already. Names that differ only in their capitals count as the same.", capitals.Message);
        Assert.Equal(capitals.Message, renamed.Message);

        // A new tag that says it has the number of the one whose name it takes is refused all the same.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Tags.CreateAsync(Gold with { Id = gold.Id }));
        Assert.Equal(["gold", "silver"], (await Tags.ListAsync()).Select(tag => tag.Name));
    }

    [Fact]
    public async Task ATagThatBreaksARuleIsNotKept()
    {
        var gold = await Tags.CreateAsync(Gold);

        await Assert.ThrowsAsync<ArgumentException>(() => Tags.CreateAsync(new DataTransformationTag { Name = " silver" }));
        var refusal = await Assert.ThrowsAsync<ArgumentException>(() => Tags.ChangeAsync(gold with { Name = "" }));

        Assert.Equal("A tag needs a name.", refusal.Message);
        Assert.Equal(Said(Gold), Said(Assert.Single(await Tags.ListAsync())));
    }

    [Fact]
    public async Task ADeletedTagIsGoneAndWhatIsNoTagIsRefused()
    {
        var gold = await Tags.CreateAsync(Gold);
        var silver = await Tags.CreateAsync(new DataTransformationTag { Name = "silver" });

        await Tags.DeleteAsync(gold.Id);

        Assert.Equal(["silver"], (await Tags.ListAsync()).Select(tag => tag.Name));
        Assert.Null(await Tags.FindAsync(gold.Id));
        var deleting = await Assert.ThrowsAsync<InvalidOperationException>(() => Tags.DeleteAsync(gold.Id));
        var changing = await Assert.ThrowsAsync<InvalidOperationException>(() => Tags.ChangeAsync(gold with { Name = "Gold" }));
        Assert.Equal($"There is no tag with the number {gold.Id}.", deleting.Message);
        Assert.Equal(deleting.Message, changing.Message);

        // Its name is free again, and the tag that takes it is another tag.
        var again = await Tags.CreateAsync(Gold);
        Assert.NotEqual(silver.Id, again.Id);
    }

    [Fact]
    public async Task EachChangeIsOneStepThatAPreviewShowsAndDoesNotMake()
    {
        var create = await Tags.PlanCreateAsync(Gold);
        Assert.Equal(
            "Insert 1 row into table transformation_registry.transformation_tag",
            SqlCommandDescriptions.Describe(Assert.Single(create.Commands)));
        var preview = await Database.QueryAsync(new PreviewBatchQuery(create.Commands));
        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        Assert.Empty(await Tags.ListAsync());

        var gold = await Tags.CreateAsync(Gold);
        var change = await Tags.PlanChangeAsync(gold with { Name = "Gold" });
        var delete = await Tags.PlanDeleteAsync(gold.Id);
        Assert.Single(change.Commands);
        Assert.Single(delete.Commands);
        Assert.True((await Database.QueryAsync(new PreviewBatchQuery(change.Commands))).WouldSucceed);
        Assert.True((await Database.QueryAsync(new PreviewBatchQuery(delete.Commands))).WouldSucceed);
        Assert.Equal("gold", Assert.Single(await Tags.ListAsync()).Name);
    }

    [Fact]
    public async Task TwoTagsThatAreSavedAtTheSameMomentDoNotBothGetTheSameNameOrNumber()
    {
        var silver = await Tags.CreateAsync(new DataTransformationTag { Name = "silver" });

        // Two that were planned before either was created would both be the next tag.
        var one = await Tags.PlanCreateAsync(Gold);
        var other = await Tags.PlanCreateAsync(new DataTransformationTag { Name = "bronze" });
        await Database.ExecuteAsync(one);
        await Assert.ThrowsAsync<SqlBatchException>(() => Database.ExecuteAsync(other));

        // A tag that takes a name while another is created under it: both were planned while the name was free.
        var taking = await Tags.PlanChangeAsync(silver with { Name = "Platinum" });
        var creating = await Tags.PlanCreateAsync(new DataTransformationTag { Name = "platinum" });
        await Database.ExecuteAsync(creating);
        await Assert.ThrowsAsync<SqlBatchException>(() => Database.ExecuteAsync(taking));

        Assert.Equal(["gold", "platinum", "silver"], (await Tags.ListAsync()).Select(tag => tag.Name));
    }

    [Fact]
    public async Task AColourThisVersionDoesNotKnowIsReadAsNone()
    {
        var now = DateTimeOffset.UtcNow;
        await Database.ExecuteAsync(new InsertRowsCommand(
            Table,
            [new("id"), new("name"), new("name_key"), new("color"), new("created_at"), new("changed_at")],
            [[1, "gold", "gold", "Magenta", now, now]]));

        var gold = Assert.Single(await Tags.ListAsync());
        Assert.Equal(("gold", null, null), Said(gold));

        // And one it knows is read whatever was kept beside it.
        await Tags.ChangeAsync(gold with { Color = DataTransformationTagColor.Teal });
        Assert.Equal(DataTransformationTagColor.Teal, (await Tags.FindAsync(gold.Id))!.Color);
    }

    [Fact]
    public async Task ADatabaseThatIsNotSetUpHasNoTagsToReadOrChange()
    {
        var empty = await engine.CreateEmptyDatabaseAsync();
        await using var disposal = empty as IAsyncDisposable;
        var tags = new DataTransformationTagController(empty);

        var reading = await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => tags.ListAsync());
        await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => tags.FindAsync(1));
        await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => tags.CreateAsync(Gold));
        await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => tags.DeleteAsync(1));
        Assert.Contains("transformation_registry.transformation_tag", reading.Message);

        // Setting the database up is what it takes.
        await new AbcDwDatabase(empty).SetUpAsync();
        Assert.Equal(1, (await tags.CreateAsync(Gold)).Id);
    }
}
