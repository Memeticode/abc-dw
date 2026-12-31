using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// The comments on the columns of a dataset: the one the source keeps with a column, which is
/// read where the rows are and never written, and the users' own, which is kept in the registry
/// with every revision of it.
/// </summary>
public abstract class DatasetColumnCommentContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private DataSourceController Sources => new(Controller);

    private DatabaseSourceController Databases => new(Controller);

    private static readonly SqlColumnName Amount = new("amount");
    private static readonly SqlColumnName OrderId = new("order_id");

    private static SqlContext By(string user, string? why = null) => new() { User = user, Comment = why };

    /// <summary>
    /// An orders table whose amount has a comment of the source's own, registered as a dataset
    /// with two of its four columns.
    /// </summary>
    private async Task<(DataSource Source, SqlObjectName Orders, SourceDataset Dataset)> RegisterOrdersAsync()
    {
        var source = new DataSource { Id = Unique("erp") };
        await Databases.CreateAsync(source);
        var schema = Unique("landed");
        var orders = new SqlObjectName(schema, "orders");
        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));
        var table = OrdersTable(orders);
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = table.Name,
            Columns = table.Columns
                .Select(column => column.Name == Amount
                    ? new SqlColumn
                    {
                        Name = column.Name,
                        DataKind = column.DataKind,
                        IsNullable = column.IsNullable,
                        Precision = column.Precision,
                        Scale = column.Scale,
                        Comment = "What the order came to, as the till rang it up.",
                    }
                    : column)
                .ToArray(),
            KeyColumns = table.KeyColumns,
        }));
        await Databases.RegisterAsync(source.Id, "orders", orders, [OrderId, Amount]);
        return (source, orders, (await Sources.GetDatasetAsync(source.Id, "orders"))!);
    }

    // The source's comments

    [Fact]
    public async Task TheColumnsBehindADatasetAreReadWithTheSourcesCommentsAndThoseItLeftOut()
    {
        var (source, _, dataset) = await RegisterOrdersAsync();

        var behind = (await Databases.GetRelationColumnsAsync(source, dataset.BackingRelation))!;

        // Every column of the relation, the two the dataset has and the two it left out.
        Assert.Equal(["order_id", "customer", "amount", "ordered_on"], behind.Select(column => column.Name));
        Assert.Equal(
            [null, null, "What the order came to, as the till rang it up.", null], behind.Select(column => column.Comment));

        // The comment is the relation column's, and the column itself is described without it.
        Assert.All(behind, column => Assert.Null(column.Column!.Comment));
    }

    [Fact]
    public async Task TheSourcesCommentsAreReadForAViewAndForAColumnThatCannotBeUsed()
    {
        var schema = Unique("landed");
        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));
        var shapes = new SqlObjectName(schema, "shapes");
        await Engine.CreateTableWithUnsupportedColumnAsync(shapes);
        var outlines = new SqlObjectName(schema, "outlines");
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = outlines,
            Definition = $"SELECT id, outline FROM {Controller.Dialect.Quote(shapes)}",
        }));
        await Engine.CommentOnColumnAsync(shapes, "outline", "The shape's edge, as the drawing office keeps it.");
        await Engine.CommentOnColumnAsync(outlines, "id", "The shape's number.");

        // A comment that says nothing, as another tool could leave, is none.
        await Engine.CommentOnColumnAsync(outlines, "outline", "   ");

        var table = await Databases.GetRelationColumnsAsync(new DataSource { Id = "local" }, shapes);
        var view = await Databases.GetRelationColumnsAsync(new DataSource { Id = "local" }, outlines);

        Assert.Null(table![1].Column);
        Assert.Equal([null, "The shape's edge, as the drawing office keeps it."], table.Select(column => column.Comment));
        Assert.Equal(["The shape's number.", null], view!.Select(column => column.Comment));
    }

    // The users' comments

    [Fact]
    public async Task AColumnIsGivenACommentThatIsChangedAndTakenAwayEachTimeAsARevision()
    {
        var (source, _, _) = await RegisterOrdersAsync();

        await Sources.SetColumnCommentAsync(source.Id, "orders", Amount, "Before tax.", By("ada", "Agreed with finance"));
        await Sources.SetColumnCommentAsync(source.Id, "orders", Amount, "After tax.", By("grace"));
        await Sources.SetColumnCommentAsync(source.Id, "orders", Amount, null, By("ada", "Said by the source now"));

        var revisions = await Sources.GetColumnCommentsAsync(source.Id, "orders");
        Assert.Equal([3, 2, 1], revisions.Select(revision => revision.Revision));
        Assert.Equal([null, "After tax.", "Before tax."], revisions.Select(revision => revision.Text));
        Assert.Equal(["ada", "grace", "ada"], revisions.Select(revision => revision.ChangedBy));
        Assert.Equal(
            ["Said by the source now", null, "Agreed with finance"], revisions.Select(revision => revision.Comment));
        Assert.All(revisions, revision => Assert.Equal((source.Id, "orders", Amount), (revision.SourceId, revision.DatasetId, revision.Column)));
        Assert.True(revisions[0].ChangedAt >= revisions[1].ChangedAt && revisions[1].ChangedAt >= revisions[2].ChangedAt);
        Assert.Empty(SourceDatasetColumnComment.CurrentOf(revisions));

        // A comment can be given again after it was taken away: the revisions go on.
        await Sources.SetColumnCommentAsync(source.Id, "orders", Amount, "Net of discounts.");
        var again = await Sources.GetColumnCommentsAsync(source.Id, "orders");
        Assert.Equal(4, again[0].Revision);
        Assert.Null(again[0].ChangedBy);
        var current = SourceDatasetColumnComment.CurrentOf(again);
        Assert.Equal(["amount"], current.Keys);
        Assert.Equal("Net of discounts.", current["amount"]);
    }

    [Fact]
    public async Task EachColumnHasRevisionsOfItsOwn()
    {
        var (source, _, _) = await RegisterOrdersAsync();

        await Sources.SetColumnCommentAsync(source.Id, "orders", Amount, "Before tax.");
        await Sources.SetColumnCommentAsync(source.Id, "orders", OrderId, "The till's number for the order.");
        await Sources.SetColumnCommentAsync(source.Id, "orders", Amount, "After tax.");

        var revisions = await Sources.GetColumnCommentsAsync(source.Id, "orders");
        Assert.Equal(
            [("amount", 2), ("order_id", 1), ("amount", 1)],
            revisions.Select(revision => (revision.Column.Name, revision.Revision)));
        var current = SourceDatasetColumnComment.CurrentOf(revisions);
        Assert.Equal(2, current.Count);
        Assert.Equal("After tax.", current["amount"]);
        Assert.Equal("The till's number for the order.", current["order_id"]);
    }

    [Fact]
    public async Task GivingAColumnTheCommentItHasAlreadyChangesNothing()
    {
        var (source, _, _) = await RegisterOrdersAsync();

        // Taking away a comment there is none of, and text that says nothing, which is none.
        Assert.Empty((await Sources.PlanSetColumnCommentAsync(source.Id, "orders", Amount, null)).Commands);
        Assert.Empty((await Sources.PlanSetColumnCommentAsync(source.Id, "orders", Amount, " \n ")).Commands);

        await Sources.SetColumnCommentAsync(source.Id, "orders", Amount, "Before tax.");
        Assert.Empty((await Sources.PlanSetColumnCommentAsync(source.Id, "orders", Amount, "Before tax.")).Commands);
        await Sources.SetColumnCommentAsync(source.Id, "orders", Amount, "Before tax.");

        // Capitals and spaces are the comment's own: one that differs in them is another.
        Assert.Single((await Sources.PlanSetColumnCommentAsync(source.Id, "orders", Amount, "before tax.")).Commands);
        Assert.Single(await Sources.GetColumnCommentsAsync(source.Id, "orders"));
    }

    [Fact]
    public async Task ACommentOfTheMostCharactersIsKeptAsItIsWhateverItHolds()
    {
        var (source, _, _) = await RegisterOrdersAsync();
        const string Piece = "It's \"net\"\nof tax: 50% off_1 \\ Grüße. ";
        var longest = string.Concat(Enumerable.Repeat(Piece, SqlColumnRules.MaxCommentLength / Piece.Length + 1))
            [..SqlColumnRules.MaxCommentLength];

        await Sources.SetColumnCommentAsync(source.Id, "orders", Amount, longest);

        Assert.Equal(longest, Assert.Single(await Sources.GetColumnCommentsAsync(source.Id, "orders")).Text);
    }

    [Fact]
    public async Task ACommentIsRefusedForWhatTheDatasetDoesNotHaveAndWhenItCannotBeKept()
    {
        var (source, _, _) = await RegisterOrdersAsync();
        var missing = Unique("missing");

        // The relation has the column, and the dataset left it out.
        var leftOut = await Assert.ThrowsAsync<ArgumentException>(
            () => Sources.SetColumnCommentAsync(source.Id, "orders", new SqlColumnName("customer"), "Who ordered."));
        var noDataset = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Sources.SetColumnCommentAsync(source.Id, missing, Amount, "Before tax."));
        var tooLong = await Assert.ThrowsAsync<ArgumentException>(
            () => Sources.SetColumnCommentAsync(
                source.Id, "orders", Amount, new string('a', SqlColumnRules.MaxCommentLength + 1)));
        var nullCharacter = await Assert.ThrowsAsync<ArgumentException>(
            () => Sources.SetColumnCommentAsync(source.Id, "orders", Amount, "Before\0tax."));

        Assert.Equal($"Dataset 'orders' of data source '{source.Id}' has no column named 'customer'.", leftOut.Message);
        Assert.Equal($"Dataset '{missing}' of data source '{source.Id}' is not registered.", noDataset.Message);
        Assert.Equal(
            $"Column 'amount' of dataset 'orders' of data source '{source.Id}' has a comment of 2001 characters. " +
            "It can have at most 2000.",
            tooLong.Message);
        Assert.Equal(
            $"Column 'amount' of dataset 'orders' of data source '{source.Id}' has a comment that holds a null " +
            "character, which cannot be kept.",
            nullCharacter.Message);
        Assert.Empty(await Sources.GetColumnCommentsAsync(source.Id, "orders"));
    }

    [Fact]
    public async Task GivingACommentCanBePreviewedAndChangesNothing()
    {
        var (source, _, _) = await RegisterOrdersAsync();

        var plan = await Sources.PlanSetColumnCommentAsync(source.Id, "orders", Amount, "Before tax.");
        var preview = await Controller.QueryAsync(new PreviewBatchQuery(plan.Commands));

        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        Assert.Equal(
            ["Insert 1 row into table data_source_registry.dataset_column_comment"],
            preview.Steps.Select(step => step.Description));
        Assert.Empty(await Sources.GetColumnCommentsAsync(source.Id, "orders"));
    }

    [Fact]
    public async Task TwoChangesMadeAtTheSameMomentAreNotBothRecordedAsTheNextRevision()
    {
        var (source, _, _) = await RegisterOrdersAsync();
        var first = await Sources.PlanSetColumnCommentAsync(source.Id, "orders", Amount, "Before tax.");
        var second = await Sources.PlanSetColumnCommentAsync(source.Id, "orders", Amount, "After tax.");

        await Controller.ExecuteAsync(first);
        await Assert.ThrowsAsync<SqlBatchException>(() => Controller.ExecuteAsync(second));

        Assert.Equal("Before tax.", Assert.Single(await Sources.GetColumnCommentsAsync(source.Id, "orders")).Text);
    }

    [Fact]
    public async Task TheUsersCommentLeavesTheSourceAndTheDatasetsViewAsTheyWere()
    {
        var (source, orders, dataset) = await RegisterOrdersAsync();

        await Sources.SetColumnCommentAsync(source.Id, "orders", Amount, "Before tax.");
        await Sources.SetColumnCommentAsync(source.Id, "orders", OrderId, "The till's number for the order.");

        Assert.Equal(
            [null, null, "What the order came to, as the till rang it up.", null],
            (await Databases.GetRelationColumnsAsync(source, orders))!.Select(column => column.Comment));
        Assert.All(
            (await Controller.QueryAsync(new GetRelationColumnsQuery(dataset.Relation)))!,
            column => Assert.Null(column.Comment));
    }

    [Fact]
    public async Task RemovingADatasetRemovesTheCommentsOfItsColumns()
    {
        var (source, orders, _) = await RegisterOrdersAsync();
        await Sources.SetColumnCommentAsync(source.Id, "orders", Amount, "Before tax.");
        await Sources.SetColumnCommentAsync(source.Id, "orders", Amount, "After tax.");

        await Databases.RemoveAsync(source.Id, "orders");

        // A dataset registered again under the ID starts with none.
        Assert.Empty(await Sources.GetColumnCommentsAsync(source.Id, "orders"));
        await Databases.RegisterAsync(source.Id, "orders", orders, [Amount]);
        Assert.Empty(await Sources.GetColumnCommentsAsync(source.Id, "orders"));
        await Sources.SetColumnCommentAsync(source.Id, "orders", Amount, "Net of discounts.");
        Assert.Equal(1, Assert.Single(await Sources.GetColumnCommentsAsync(source.Id, "orders")).Revision);
    }

    [Fact]
    public async Task TheCommentsOfADatasetThatIsNotRegisteredAreNone()
    {
        var (source, _, _) = await RegisterOrdersAsync();

        Assert.Empty(await Sources.GetColumnCommentsAsync(source.Id, Unique("missing")));
    }
}
