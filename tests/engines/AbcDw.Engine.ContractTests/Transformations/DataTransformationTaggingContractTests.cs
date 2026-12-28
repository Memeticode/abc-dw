using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Transformations marked with tags, as the database keeps it: a transformation is given tags
/// by themselves or with its definition, says which it has, and records in its changes which
/// it was given and which were taken, by the names they had then. A tag that is deleted is
/// taken from what it marked.
/// </summary>
/// <remarks>
/// The tests have a database of their own, since they register transformations. Each test has
/// tags of its own names in it.
/// </remarks>
public abstract class DataTransformationTaggingContractTests(SqlEngineFixture engine) : TransformationContractTests(engine), IAsyncLifetime
{
    private static readonly SqlContext Ada = new() { User = "ada", Comment = "Finance signed it off" };
    private static readonly SqlContext Grace = new() { User = "grace" };

    private ISqlDbController? _database;

    protected override ISqlDbController Controller =>
        _database ?? throw new InvalidOperationException("The test has not been initialized.");

    public async ValueTask InitializeAsync() => _database = await Engine.GetOwnDatabaseAsync(GetType().Name);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private DataTransformationTagController Tags => new(Controller);

    /// <summary>Creates a tag whose name begins with a word and is no other test's.</summary>
    private Task<DataTransformationTag> TagAsync(string word) => Tags.CreateAsync(new DataTransformationTag { Name = Unique(word) });

    /// <summary>A definition as it is to be after a change: the one given, with the tags said, or not said.</summary>
    private static DataTransformation As(
        DataTransformation transformation, IReadOnlyList<int>? tagIds, string? name = null, string? sql = null) => new()
    {
        Id = transformation.Id,
        Name = name ?? transformation.Name,
        Description = transformation.Description,
        InputSql = sql ?? transformation.InputSql,
        Columns = transformation.Columns,
        MergeKeyColumns = transformation.MergeKeyColumns,
        TagIds = tagIds,
    };

    /// <summary>What an entry says was done: its sequence, its kind, the revision from then on, and the tags it gave and took.</summary>
    private static (int Sequence, DataTransformationChangeKind Kind, int Revision, string Added, string Removed) Done(
        DataTransformationChange change) =>
        (change.Sequence, change.Kind, change.Revision, string.Join(",", change.TagsAdded), string.Join(",", change.TagsRemoved));

    [Fact]
    public async Task ATransformationIsGivenTagsAndSaysWhichItHas()
    {
        var (_, sales) = await RegisterSalesAsync();
        var (bronze, gold, silver) = (await TagAsync("bronze"), await TagAsync("gold"), await TagAsync("silver"));

        // It has none to begin with, and is not among those that have any.
        Assert.Empty((await Transformations.GetAsync(sales.Id))!.TagIds!);
        Assert.False((await Transformations.GetTagIdsAsync()).ContainsKey(sales.Id));

        await Transformations.SetTagsAsync(sales.Id, [silver.Id, gold.Id], Ada);

        // It says them in order of their numbers, at the revision it was at.
        var tagged = await Transformations.GetAsync(sales.Id);
        Assert.Equal([gold.Id, silver.Id], tagged!.TagIds);
        Assert.Equal(1, tagged.Revision);
        Assert.Equal([gold.Id, silver.Id], (await Transformations.GetTagIdsAsync())[sales.Id]);

        // That is an entry of its own, which says which it was given, by whom, and why.
        var changes = await Transformations.GetChangesAsync(sales.Id);
        Assert.Equal(
            [(2, DataTransformationChangeKind.TagsChanged, 1, $"{gold.Name},{silver.Name}", ""), (1, DataTransformationChangeKind.Registered, 1, "", "")],
            changes.Select(Done));
        Assert.Equal(("ada", "Finance signed it off"), (changes[0].ChangedBy, changes[0].Comment));

        // It is marked with the tags given and no others: one that is not among them is taken from it.
        await Transformations.SetTagsAsync(sales.Id, [bronze.Id, silver.Id], Grace);
        Assert.Equal([bronze.Id, silver.Id], (await Transformations.GetAsync(sales.Id))!.TagIds);
        Assert.Equal(
            (3, DataTransformationChangeKind.TagsChanged, 1, bronze.Name, gold.Name),
            Done((await Transformations.GetChangesAsync(sales.Id))[0]));

        // Given the tags it has, in whatever order, nothing is changed or recorded.
        Assert.Empty((await Transformations.PlanSetTagsAsync(sales.Id, [silver.Id, bronze.Id])).Commands);
        await Transformations.SetTagsAsync(sales.Id, [silver.Id, bronze.Id], Ada);
        Assert.Equal(3, (await Transformations.GetChangesAsync(sales.Id)).Count);

        // Given none, it has none.
        await Transformations.SetTagsAsync(sales.Id, []);
        Assert.Empty((await Transformations.GetAsync(sales.Id))!.TagIds!);
        Assert.Equal(
            (4, DataTransformationChangeKind.TagsChanged, 1, "", $"{bronze.Name},{silver.Name}"),
            Done((await Transformations.GetChangesAsync(sales.Id))[0]));
    }

    [Fact]
    public async Task TagsThatAreSaidWithTheDefinitionArePartOfTheEntryThatSaysItWasRegisteredOrChanged()
    {
        var orders = await CreateOrdersAsync();
        var (gold, silver) = (await TagAsync("gold"), await TagAsync("silver"));
        var sales = Sales(orders);

        // Registered with a tag, it has one entry, which says so.
        await Transformations.RegisterAsync(As(sales, [gold.Id]), Ada);
        Assert.Equal([gold.Id], (await Transformations.GetAsync(sales.Id))!.TagIds);
        Assert.Equal(
            [(1, DataTransformationChangeKind.Registered, 1, gold.Name, "")],
            (await Transformations.GetChangesAsync(sales.Id)).Select(Done));

        // A change to its name that says other tags is one entry, with both.
        await Transformations.ChangeAsync(As(sales, [silver.Id], name: "Sales"), Grace);
        Assert.Equal(
            (2, DataTransformationChangeKind.Changed, 1, silver.Name, gold.Name),
            Done((await Transformations.GetChangesAsync(sales.Id))[0]));

        // A change that does not say the tags leaves them as they are.
        await Transformations.ChangeAsync(As(sales, null, name: "Sales orders"), Grace);
        Assert.Equal([silver.Id], (await Transformations.GetAsync(sales.Id))!.TagIds);
        Assert.Equal(
            (3, DataTransformationChangeKind.Changed, 1, "", ""), Done((await Transformations.GetChangesAsync(sales.Id))[0]));

        // A definition that is as it was but for its tags changes those, and says only that.
        await Transformations.ChangeAsync(As(sales, [gold.Id, silver.Id], name: "Sales orders"), Ada);
        Assert.Equal(
            (4, DataTransformationChangeKind.TagsChanged, 1, gold.Name, ""),
            Done((await Transformations.GetChangesAsync(sales.Id))[0]));

        // A change to its SQL makes a revision, and the entry of that says the tags too.
        var narrower = $"{SalesSql(orders)} WHERE amount IS NOT NULL";
        await Transformations.ChangeAsync(As(sales, [], name: "Sales orders", sql: narrower), Ada);
        Assert.Equal(
            (5, DataTransformationChangeKind.Changed, 2, "", $"{gold.Name},{silver.Name}"),
            Done((await Transformations.GetChangesAsync(sales.Id))[0]));
        Assert.Empty((await Transformations.GetAsync(sales.Id))!.TagIds!);

        // What a change would do says the tags among its steps, and makes nothing.
        var plan = await Transformations.PlanChangeAsync(As(sales, [gold.Id], name: "Sales orders", sql: narrower));
        Assert.Contains(
            "Insert 1 row into table transformation_registry.transformation_tag_assignment",
            plan.Commands.Select(SqlCommandDescriptions.Describe));
        Assert.True((await Controller.QueryAsync(new PreviewBatchQuery(plan.Commands))).WouldSucceed);
        Assert.Empty((await Transformations.GetAsync(sales.Id))!.TagIds!);

        // The definition as it is, with the tags it has, changes nothing.
        var same = await Transformations.GetAsync(sales.Id);
        await Transformations.ChangeAsync(same!);
        Assert.Equal(5, (await Transformations.GetChangesAsync(sales.Id)).Count);
    }

    [Fact]
    public async Task WhatIsNoTagOrIsListedTwiceIsRefused()
    {
        var (orders, sales) = await RegisterSalesAsync();
        var gold = await TagAsync("gold");

        var none = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.SetTagsAsync(sales.Id, [gold.Id, 9999]));
        var twice = await Assert.ThrowsAsync<ArgumentException>(() => Transformations.SetTagsAsync(sales.Id, [gold.Id, gold.Id]));
        var unknown = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.SetTagsAsync(Unique("nothing"), [gold.Id]));
        var registering = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Transformations.RegisterAsync(As(Sales(orders), [9999])));
        var changing = await Assert.ThrowsAsync<ArgumentException>(
            () => Transformations.ChangeAsync(As(sales, [gold.Id, gold.Id])));

        Assert.Equal("There is no tag with the number 9999.", none.Message);
        Assert.Equal($"Transformation '{sales.Id}' lists the tag with the number {gold.Id} more than once.", twice.Message);
        Assert.EndsWith("is not registered.", unknown.Message);
        Assert.Equal(none.Message, registering.Message);
        Assert.Equal(twice.Message, changing.Message);
        Assert.Empty((await Transformations.GetAsync(sales.Id))!.TagIds!);
        Assert.Single(await Transformations.GetChangesAsync(sales.Id));
    }

    [Fact]
    public async Task AnEntryKeepsTheNamesTheTagsHadAndADeletedTagIsTakenFromWhatItMarked()
    {
        var (_, sales) = await RegisterSalesAsync();
        var activity = await RegisterActivityAsync(sales);
        var (gold, silver) = (await TagAsync("gold"), await TagAsync("silver"));
        await Transformations.SetTagsAsync(sales.Id, [gold.Id, silver.Id], Ada);
        await Transformations.SetTagsAsync(activity.Id, [gold.Id], Ada);

        // How many transformations each tag marks.
        var counts = await Tags.CountTransformationsAsync();
        Assert.Equal((2, 1), (counts[gold.Id], counts[silver.Id]));

        // Given another name, the tag stays on what it marks, and what was recorded says the name it had.
        var renamed = gold with { Name = Unique("trusted") };
        await Tags.ChangeAsync(renamed, Grace);
        Assert.Equal([gold.Id, silver.Id], (await Transformations.GetAsync(sales.Id))!.TagIds);
        Assert.Equal($"{gold.Name},{silver.Name}", Done((await Transformations.GetChangesAsync(sales.Id))[0]).Added);

        // Deleting it says first what that does: it is taken from each of the two, with an entry for each.
        var plan = await Tags.PlanDeleteAsync(gold.Id, Grace);
        Assert.True((await Controller.QueryAsync(new PreviewBatchQuery(plan.Commands))).WouldSucceed);
        Assert.Equal(2, (await Tags.CountTransformationsAsync())[gold.Id]);

        await Tags.DeleteAsync(gold.Id, Grace);

        Assert.Null(await Tags.FindAsync(gold.Id));
        Assert.Equal([silver.Id], (await Transformations.GetAsync(sales.Id))!.TagIds);
        Assert.Empty((await Transformations.GetAsync(activity.Id))!.TagIds!);
        Assert.False((await Tags.CountTransformationsAsync()).ContainsKey(gold.Id));
        var ofSales = await Transformations.GetChangesAsync(sales.Id);
        var ofActivity = await Transformations.GetChangesAsync(activity.Id);
        Assert.Equal((3, DataTransformationChangeKind.TagsChanged, 1, "", renamed.Name), Done(ofSales[0]));
        Assert.Equal((3, DataTransformationChangeKind.TagsChanged, 1, "", renamed.Name), Done(ofActivity[0]));
        Assert.Equal(("grace", "grace"), (ofSales[0].ChangedBy, ofActivity[0].ChangedBy));

        // What was recorded before still says the name it had then.
        Assert.Equal(gold.Name, Done(ofActivity[1]).Added);
    }

    [Fact]
    public async Task ARemovedTransformationLeavesItsTagsBehindUnmarked()
    {
        var (_, sales) = await RegisterSalesAsync();
        var gold = await TagAsync("gold");
        await Transformations.SetTagsAsync(sales.Id, [gold.Id], Ada);

        await Transformations.RemoveAsync(sales.Id);

        Assert.Null(await Transformations.GetAsync(sales.Id));
        Assert.NotNull(await Tags.FindAsync(gold.Id));
        Assert.False((await Tags.CountTransformationsAsync()).ContainsKey(gold.Id));
        Assert.False((await Transformations.GetTagIdsAsync()).ContainsKey(sales.Id));
    }

    [Fact]
    public async Task TwoChangesToItsTagsThatWerePlannedTogetherAreNotBothMade()
    {
        var (_, sales) = await RegisterSalesAsync();
        var (gold, silver) = (await TagAsync("gold"), await TagAsync("silver"));

        var one = await Transformations.PlanSetTagsAsync(sales.Id, [gold.Id]);
        var other = await Transformations.PlanSetTagsAsync(sales.Id, [silver.Id]);
        await Controller.ExecuteAsync(one);
        await Assert.ThrowsAsync<SqlBatchException>(() => Controller.ExecuteAsync(other));

        Assert.Equal([gold.Id], (await Transformations.GetAsync(sales.Id))!.TagIds);
        Assert.Equal(2, (await Transformations.GetChangesAsync(sales.Id)).Count);
    }
}
