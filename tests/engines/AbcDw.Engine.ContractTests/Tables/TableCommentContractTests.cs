using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// A table can have a comment, which the database keeps with the table: given when the table
/// is created, given another or taken away with <see cref="SetTableCommentCommand"/>, and read
/// back with the table, or with those of every table of its schema.
/// </summary>
public abstract class TableCommentContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    /// <summary>A comment that holds what a statement could otherwise take for its own: quotes, a backslash, a line break, and more.</summary>
    private const string AwkwardComment = "It's the \"items\" table, C:\\stock\\n; DROP TABLE x; --\nsecond line, 😀 ünïcode";

    private static SqlTable Items(SqlObjectName name, string? comment = null) => new()
    {
        Name = name,
        Columns =
        [
            new SqlColumn { Name = new("item_id"), DataKind = SqlDataKind.Int64, IsNullable = false },
            new SqlColumn { Name = new("label"), DataKind = SqlDataKind.String, Comment = "What the shelf says." },
        ],
        KeyColumns = [new("item_id")],
        Comment = comment,
    };

    private async Task<SqlObjectName> CreateItemsAsync(string? comment = null)
    {
        var name = new SqlObjectName("warehouse", Unique("items"));
        await Controller.ExecuteAsync(new CreateTableCommand(Items(name, comment)));
        return name;
    }

    private async Task<string?> CommentOfAsync(SqlObjectName table) =>
        (await Controller.QueryAsync(new GetTableQuery(table)))!.Comment;

    [Fact]
    public async Task TableCreatedWithACommentReadsItBackAsItWasWrittenAndOneCreatedWithoutHasNone()
    {
        var commented = await CreateItemsAsync(AwkwardComment);
        var plain = await CreateItemsAsync();

        Assert.Equal(AwkwardComment, await CommentOfAsync(commented));
        Assert.Null(await CommentOfAsync(plain));

        // The comments of the columns are their own.
        Assert.Equal(
            new[] { null, "What the shelf says." },
            (await Controller.QueryAsync(new GetTableQuery(commented)))!.Columns.Select(column => column.Comment));
    }

    [Fact]
    public async Task CommentIsGivenAnotherAndTakenAwayWithoutTouchingTheRowsOrTheCommentsOfTheColumns()
    {
        var items = await CreateItemsAsync();
        await Engine.InsertRowsAsync(items, ["item_id", "label"], [1, "Bolt"]);
        var longest = string.Concat(Enumerable.Repeat("😀", SqlColumnRules.MaxCommentLength / 2));

        await Controller.ExecuteAsync(new SetTableCommentCommand(items, "What is on the shelves."));
        Assert.Equal("What is on the shelves.", await CommentOfAsync(items));

        // A second comment takes the place of the first, and none takes it away.
        await Controller.ExecuteAsync(new SetTableCommentCommand(items, longest));
        Assert.Equal(longest, await CommentOfAsync(items));
        await Controller.ExecuteAsync(new SetTableCommentCommand(items, null));
        Assert.Null(await CommentOfAsync(items));

        // Taking away a comment that is not there does nothing.
        await Controller.ExecuteAsync(new SetTableCommentCommand(items, null));
        Assert.Null(await CommentOfAsync(items));

        Assert.Equal("What the shelf says.", (await Controller.QueryAsync(new GetTableQuery(items)))!.Columns[1].Comment);
        Assert.Equal(new object?[][] { [1L, "Bolt"] }, await RowsAsync(items, "item_id", "label"));
    }

    [Fact]
    public async Task TheCommentsOfTheTablesOfASchemaAreReadTogetherByTheNameOfEachTable()
    {
        var first = await CreateItemsAsync("The first.");
        var second = await CreateItemsAsync(AwkwardComment);
        var plain = await CreateItemsAsync();
        var elsewhere = new SqlObjectName("transform", Unique("items"));
        await Controller.ExecuteAsync(new CreateTableCommand(Items(elsewhere, "Elsewhere.")));

        var comments = await Controller.QueryAsync(new GetTableCommentsQuery("warehouse"));

        Assert.Equal("The first.", comments[first.Name]);
        Assert.Equal(AwkwardComment, comments[second.Name]);
        Assert.False(comments.ContainsKey(plain.Name));
        Assert.False(comments.ContainsKey(elsewhere.Name));
        Assert.Empty(await Controller.QueryAsync(new GetTableCommentsQuery(Unique("no_schema"))));
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("with a \0 in it")]
    public async Task CommentThatCannotBeKeptIsRefusedBeforeAnythingIsChanged(string comment)
    {
        var items = await CreateItemsAsync("Kept.");
        var refused = new SqlObjectName("warehouse", Unique("refused"));

        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(new SetTableCommentCommand(items, comment)));
        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(
            new SetTableCommentCommand(items, new string('x', SqlColumnRules.MaxCommentLength + 1))));
        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(new CreateTableCommand(Items(refused, comment))));

        Assert.Equal("Kept.", await CommentOfAsync(items));
        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(refused, SqlObjectKind.Table)));
    }

    [Fact]
    public async Task TableThatIsNotThereCannotBeGivenAComment()
    {
        var missing = new SqlObjectName("warehouse", Unique("missing"));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new SetTableCommentCommand(missing, "Nothing to say.")));

        Assert.Contains(missing.Name, refused.Message);
        Assert.EndsWith("a comment because it does not exist.", refused.Message);
    }

    [Fact]
    public async Task CommentGivenInABatchThatFailsIsNotKept()
    {
        var items = await CreateItemsAsync("Kept.");
        await Engine.InsertRowsAsync(items, ["item_id", "label"], [1, "Bolt"]);

        // The second step adds a row whose key is there already.
        await Assert.ThrowsAsync<SqlBatchException>(() => Controller.ExecuteAsync(new BatchCommand(
        [
            new SetTableCommentCommand(items, "Not kept."),
            new InsertRowsCommand(items, [new("item_id"), new("label")], [[1, "Nut"]]),
        ])));

        Assert.Equal("Kept.", await CommentOfAsync(items));
    }
}
