using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// The descriptions of data sources and of datasets: the users' own, kept in the registry with
/// every revision of each, and, for a dataset, the comment the source keeps with the relation
/// behind it, which is read where the rows are and never written.
/// </summary>
public abstract class DataSourceDescriptionContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private DataSourceController Sources => new(Controller);

    private DatabaseSourceController Databases => new(Controller);

    private static readonly SqlColumnName OrderId = new("order_id");
    private static readonly SqlColumnName Amount = new("amount");

    private static SqlContext By(string user, string? why = null) => new() { User = user, Comment = why };

    private async Task<SqlObjectName> CreateOrdersAsync()
    {
        var schema = Unique("landed");
        var orders = new SqlObjectName(schema, "orders");
        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(orders)));
        return orders;
    }

    /// <summary>A table of amounts beside the orders.</summary>
    private async Task<SqlObjectName> CreateAmountsAsync(SqlObjectName orders)
    {
        var amounts = new SqlObjectName(orders.Schema, "amounts");
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(amounts)));
        return amounts;
    }

    /// <summary>A source without a description, with an orders table registered as a dataset without one.</summary>
    private async Task<(DataSource Source, SqlObjectName Orders)> RegisterOrdersAsync()
    {
        var source = new DataSource { Id = Unique("erp") };
        await Databases.CreateAsync(source);
        var orders = await CreateOrdersAsync();
        await Databases.RegisterAsync(source.Id, "orders", orders, [OrderId, Amount]);
        return (source, orders);
    }

    // Data sources

    [Fact]
    public async Task ASourceIsCreatedWithADescriptionWhichIsItsFirstRevision()
    {
        var described = new DataSource { Id = Unique("erp"), Description = "The tills of every shop.\nRead nightly." };
        var plain = new DataSource { Id = Unique("crm") };

        await Databases.CreateAsync(described, By("ada", "A new system"));
        await Databases.CreateAsync(plain);

        Assert.Equal("The tills of every shop.\nRead nightly.", (await Sources.GetAsync(described.Id))!.Description);
        Assert.Null((await Sources.GetAsync(plain.Id))!.Description);
        var listed = (await Sources.ListAsync()).Where(source => source.Id == described.Id || source.Id == plain.Id);
        Assert.Equal(["The tills of every shop.\nRead nightly.", null], listed.OrderBy(source => source.Id == plain.Id).Select(source => source.Description));

        var revision = Assert.Single(await Sources.GetDescriptionsAsync(described.Id));
        Assert.Equal(
            (described.Id, (string?)null, 1, (string?)"The tills of every shop.\nRead nightly.", (string?)"ada", (string?)"A new system"),
            (revision.SourceId, revision.DatasetId, revision.Revision, revision.Description, revision.ChangedBy, revision.Comment));
        Assert.Empty(await Sources.GetDescriptionsAsync(plain.Id));
    }

    [Fact]
    public async Task ASourcesDescriptionIsGivenChangedAndTakenAwayEachTimeAsARevision()
    {
        var (source, _) = await RegisterOrdersAsync();

        await Sources.SetDescriptionAsync(source.Id, "The tills.", By("ada", "Say what it is"));
        await Sources.SetDescriptionAsync(source.Id, "The tills of every shop.", By("grace"));
        await Sources.SetDescriptionAsync(source.Id, null, By("ada", "Said elsewhere now"));

        var revisions = await Sources.GetDescriptionsAsync(source.Id);
        Assert.Equal([3, 2, 1], revisions.Select(revision => revision.Revision));
        Assert.Equal([null, "The tills of every shop.", "The tills."], revisions.Select(revision => revision.Description));
        Assert.Equal(["ada", "grace", "ada"], revisions.Select(revision => revision.ChangedBy));
        Assert.Equal(["Said elsewhere now", null, "Say what it is"], revisions.Select(revision => revision.Comment));
        Assert.True(revisions[0].ChangedAt >= revisions[1].ChangedAt && revisions[1].ChangedAt >= revisions[2].ChangedAt);
        Assert.Null((await Sources.GetAsync(source.Id))!.Description);

        // It can be given again after it was taken away: the revisions go on.
        await Sources.SetDescriptionAsync(source.Id, "The tills, again.");
        Assert.Equal(4, (await Sources.GetDescriptionsAsync(source.Id))[0].Revision);
        Assert.Equal("The tills, again.", (await Sources.GetAsync(source.Id))!.Description);

        // The dataset's description is its own.
        Assert.Null((await Sources.GetDatasetAsync(source.Id, "orders"))!.Description);
        Assert.Empty(await Sources.GetDatasetDescriptionsAsync(source.Id, "orders"));
    }

    [Fact]
    public async Task DroppingASourceRemovesTheRevisionsOfItsDescription()
    {
        var source = new DataSource { Id = Unique("erp"), Description = "The tills." };
        await Databases.CreateAsync(source);
        await Sources.SetDescriptionAsync(source.Id, "The tills of every shop.");

        await Databases.DropAsync(source.Id);

        // A source created again under the ID starts with none.
        Assert.Empty(await Sources.GetDescriptionsAsync(source.Id));
        await Databases.CreateAsync(new DataSource { Id = source.Id });
        Assert.Null((await Sources.GetAsync(source.Id))!.Description);
    }

    // Datasets

    [Fact]
    public async Task ADatasetIsRegisteredWithADescriptionWhichIsListedWithIt()
    {
        var source = new DataSource { Id = Unique("erp") };
        await Databases.CreateAsync(source);
        var orders = await CreateOrdersAsync();

        await Databases.RegisterAsync(source.Id, "orders", orders, [OrderId], "Every order rung up.", context: By("ada"));
        await Databases.RegisterAsync(source.Id, "amounts", await CreateAmountsAsync(orders), [Amount]);

        Assert.Equal("Every order rung up.", (await Sources.GetDatasetAsync(source.Id, "orders"))!.Description);
        Assert.Equal(
            [("amounts", null), ("orders", "Every order rung up.")],
            (await Sources.ListDatasetsAsync(source.Id)).Select(dataset => (dataset.Id, dataset.Description)));
        Assert.Equal(
            [("amounts", null), ("orders", "Every order rung up.")],
            (await Sources.ListDatasetNamesAsync())[source.Id].Select(dataset => (dataset.Id, dataset.Description)));
        var revision = Assert.Single(await Sources.GetDatasetDescriptionsAsync(source.Id, "orders"));
        Assert.Equal((source.Id, "orders", 1, "ada"), (revision.SourceId, revision.DatasetId!, revision.Revision, revision.ChangedBy!));
        Assert.Null((await Sources.GetAsync(source.Id))!.Description);
    }

    [Fact]
    public async Task ADatasetsDescriptionIsGivenChangedAndTakenAwayAndEachDatasetHasRevisionsOfItsOwn()
    {
        var (source, orders) = await RegisterOrdersAsync();
        await Databases.RegisterAsync(source.Id, "amounts", await CreateAmountsAsync(orders), [Amount]);

        await Sources.SetDatasetDescriptionAsync(source.Id, "orders", "Orders.", By("ada", "Say what it holds"));
        await Sources.SetDatasetDescriptionAsync(source.Id, "amounts", "What orders came to.");
        await Sources.SetDatasetDescriptionAsync(source.Id, "orders", "Every order rung up.", By("grace"));
        await Sources.SetDatasetDescriptionAsync(source.Id, "orders", null);

        var revisions = await Sources.GetDatasetDescriptionsAsync(source.Id, "orders");
        Assert.Equal([3, 2, 1], revisions.Select(revision => revision.Revision));
        Assert.Equal([null, "Every order rung up.", "Orders."], revisions.Select(revision => revision.Description));
        Assert.Equal([null, "grace", "ada"], revisions.Select(revision => revision.ChangedBy));
        Assert.Equal("Say what it holds", revisions[2].Comment);
        Assert.Null((await Sources.GetDatasetAsync(source.Id, "orders"))!.Description);
        Assert.Equal("What orders came to.", (await Sources.GetDatasetAsync(source.Id, "amounts"))!.Description);
        Assert.Equal(1, Assert.Single(await Sources.GetDatasetDescriptionsAsync(source.Id, "amounts")).Revision);
        Assert.Empty(await Sources.GetDescriptionsAsync(source.Id));
    }

    [Fact]
    public async Task RemovingADatasetRemovesTheRevisionsOfItsDescription()
    {
        var (source, orders) = await RegisterOrdersAsync();
        await Sources.SetDatasetDescriptionAsync(source.Id, "orders", "Orders.");
        await Sources.SetDatasetDescriptionAsync(source.Id, "orders", "Every order rung up.");

        await Databases.RemoveAsync(source.Id, "orders");

        // A dataset registered again under the ID starts with none.
        Assert.Empty(await Sources.GetDatasetDescriptionsAsync(source.Id, "orders"));
        await Databases.RegisterAsync(source.Id, "orders", orders, [OrderId], "Orders, again.");
        Assert.Equal(1, Assert.Single(await Sources.GetDatasetDescriptionsAsync(source.Id, "orders")).Revision);
    }

    // Both

    [Fact]
    public async Task GivingTheDescriptionThereIsAlreadyChangesNothing()
    {
        var (source, _) = await RegisterOrdersAsync();

        // Text that says nothing is none, which is what each has.
        Assert.Empty((await Sources.PlanSetDescriptionAsync(source.Id, null)).Commands);
        Assert.Empty((await Sources.PlanSetDescriptionAsync(source.Id, " \n ")).Commands);
        Assert.Empty((await Sources.PlanSetDatasetDescriptionAsync(source.Id, "orders", "")).Commands);

        await Sources.SetDescriptionAsync(source.Id, "The tills.");
        await Sources.SetDatasetDescriptionAsync(source.Id, "orders", "Orders.");
        Assert.Empty((await Sources.PlanSetDescriptionAsync(source.Id, "The tills.")).Commands);
        Assert.Empty((await Sources.PlanSetDatasetDescriptionAsync(source.Id, "orders", "Orders.")).Commands);

        // A difference of capitals is a difference.
        Assert.Single((await Sources.PlanSetDescriptionAsync(source.Id, "the tills.")).Commands);
    }

    [Fact]
    public async Task ADescriptionOfTheMostCharactersIsKeptAsItIsWhateverItHolds()
    {
        var (source, _) = await RegisterOrdersAsync();
        var longest = string.Concat(Enumerable.Repeat("😀", DescriptionRules.MaxLength / 2));

        await Sources.SetDescriptionAsync(source.Id, longest);
        await Sources.SetDatasetDescriptionAsync(source.Id, "orders", "  Spaces, quotes ' \" and\r\nlines  ");

        Assert.Equal(longest, (await Sources.GetAsync(source.Id))!.Description);
        Assert.Equal(
            "  Spaces, quotes ' \" and\r\nlines  ", (await Sources.GetDatasetAsync(source.Id, "orders"))!.Description);
    }

    [Fact]
    public async Task ADescriptionIsRefusedWhenItCannotBeKeptAndForWhatIsNotThere()
    {
        var (source, orders) = await RegisterOrdersAsync();
        var amounts = await CreateAmountsAsync(orders);
        var missing = Unique("missing");

        var tooLong = await Assert.ThrowsAsync<ArgumentException>(
            () => Sources.SetDescriptionAsync(source.Id, new string('x', DescriptionRules.MaxLength + 1)));
        var nullCharacter = await Assert.ThrowsAsync<ArgumentException>(
            () => Sources.SetDatasetDescriptionAsync(source.Id, "orders", "Orders\0."));
        var saysNothing = await Assert.ThrowsAsync<ArgumentException>(
            () => Databases.CreateAsync(new DataSource { Id = Unique("crm"), Description = "  " }));
        var registeredSayingNothing = await Assert.ThrowsAsync<ArgumentException>(
            () => Databases.RegisterAsync(source.Id, "amounts", amounts, [Amount], "\n"));
        var noSource = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Sources.SetDescriptionAsync(missing, "Gone."));
        var noDataset = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Sources.SetDatasetDescriptionAsync(source.Id, missing, "Gone."));

        Assert.Equal(
            $"The description of data source '{source.Id}' has 2001 characters. The most allowed is 2000.", tooLong.Message);
        Assert.Equal(
            $"The description of dataset 'orders' of data source '{source.Id}' holds a null character, which cannot be kept.",
            nullCharacter.Message);
        Assert.EndsWith("says nothing. Leave it out instead.", saysNothing.Message);
        Assert.Equal(
            $"The description of dataset 'amounts' of data source '{source.Id}' says nothing. Leave it out instead.",
            registeredSayingNothing.Message);
        Assert.Equal($"Data source '{missing}' does not exist.", noSource.Message);
        Assert.Equal($"Dataset '{missing}' of data source '{source.Id}' is not registered.", noDataset.Message);
        Assert.Empty(await Sources.GetDescriptionsAsync(source.Id));
        Assert.Empty(await Sources.GetDatasetDescriptionsAsync(source.Id, "orders"));
        Assert.Null(await Sources.GetDatasetAsync(source.Id, "amounts"));
    }

    [Fact]
    public async Task GivingADescriptionCanBePreviewedAndChangesNothing()
    {
        var (source, _) = await RegisterOrdersAsync();

        var ofSource = await Controller.QueryAsync(
            new PreviewBatchQuery((await Sources.PlanSetDescriptionAsync(source.Id, "The tills.")).Commands));
        var ofDataset = await Controller.QueryAsync(
            new PreviewBatchQuery((await Sources.PlanSetDatasetDescriptionAsync(source.Id, "orders", "Orders.")).Commands));

        Assert.True(ofSource.WouldSucceed, ofSource.Failure?.Reason);
        Assert.True(ofDataset.WouldSucceed, ofDataset.Failure?.Reason);
        Assert.Equal(
            ["Insert 1 row into table data_source_registry.data_source_description"],
            ofSource.Steps.Select(step => step.Description));
        Assert.Equal(
            ["Insert 1 row into table data_source_registry.dataset_description"],
            ofDataset.Steps.Select(step => step.Description));
        Assert.Empty(await Sources.GetDescriptionsAsync(source.Id));
        Assert.Empty(await Sources.GetDatasetDescriptionsAsync(source.Id, "orders"));
    }

    [Fact]
    public async Task TwoChangesMadeAtTheSameMomentAreNotBothRecordedAsTheNextRevision()
    {
        var (source, _) = await RegisterOrdersAsync();
        var first = await Sources.PlanSetDatasetDescriptionAsync(source.Id, "orders", "Orders.");
        var second = await Sources.PlanSetDatasetDescriptionAsync(source.Id, "orders", "Every order.");

        await Controller.ExecuteAsync(first);
        await Assert.ThrowsAsync<SqlBatchException>(() => Controller.ExecuteAsync(second));

        Assert.Equal("Orders.", Assert.Single(await Sources.GetDatasetDescriptionsAsync(source.Id, "orders")).Description);
    }

    // The source's own comment

    [Fact]
    public async Task TheCommentTheSourceKeepsWithATableOrAViewIsReadAsItIs()
    {
        var (source, orders) = await RegisterOrdersAsync();
        var schema = orders.Schema;
        var bare = new SqlObjectName(schema, "bare");
        var blank = new SqlObjectName(schema, "blank");
        var summary = new SqlObjectName(schema, "order_summary");
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(bare)));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(blank)));
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = summary,
            Definition = $"SELECT order_id FROM {Controller.Dialect.Quote(orders)}",
        }));
        await Engine.CommentOnRelationAsync(orders, "Every order the tills rang up.\nOne row each.");
        await Engine.CommentOnRelationAsync(summary, "The orders, by number.");
        await Engine.CommentOnRelationAsync(blank, "   ");
        await Engine.CommentOnColumnAsync(bare, "amount", "A column's, not the table's.");

        Assert.Equal("Every order the tills rang up.\nOne row each.", await Databases.GetRelationCommentAsync(source, orders));
        Assert.Equal("The orders, by number.", await Databases.GetRelationCommentAsync(source, summary));
        Assert.Null(await Databases.GetRelationCommentAsync(source, bare));
        Assert.Null(await Databases.GetRelationCommentAsync(source, blank));
        Assert.Null(await Databases.GetRelationCommentAsync(source, new SqlObjectName(schema, "missing")));

        // The dataset's own view has none, and the users' description changes nothing there.
        await Sources.SetDatasetDescriptionAsync(source.Id, "orders", "Orders.");
        Assert.Equal("Every order the tills rang up.\nOne row each.", await Databases.GetRelationCommentAsync(source, orders));
        Assert.Null(await Controller.QueryAsync(new GetRelationCommentQuery(SourceDataset.RelationOf(source.Id, "orders"))));
    }

    [Fact]
    public async Task TheCommentOfARelationInASchemaAbcDwKeepsIsNotReadForASource()
    {
        var (source, _) = await RegisterOrdersAsync();

        await Assert.ThrowsAsync<ArgumentException>(
            () => Databases.GetRelationCommentAsync(source, SourceDataset.RelationOf(source.Id, "orders")));
    }
}
