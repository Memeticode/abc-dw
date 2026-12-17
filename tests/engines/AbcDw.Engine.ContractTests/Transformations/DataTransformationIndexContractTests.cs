using System.Text.RegularExpressions;
using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// The indexes of a transformation's table: added and dropped one at a time, under a name
/// AbcDw makes up, without a revision, and each time an entry in the transformation's history.
/// </summary>
public abstract class DataTransformationIndexContractTests(SqlEngineFixture engine) : RefreshContractTests(engine)
{
    private static readonly SqlSort[] ByCustomer = [new(new("customer"))];

    private static readonly SqlSort[] ByCustomerThenAmountDown = [new(new("customer")), new(new("amount"), Descending: true)];

    private async Task<IReadOnlyList<SqlIndex>> IndexesOfTableAsync(DataTransformation transformation) =>
        (await Controller.QueryAsync(new GetTableQuery(TableOf(transformation))))!.Indexes;

    // Adding

    [Fact]
    public async Task AnIndexIsAddedToTheTableUnderANameOfItsOwnAndIsAnEntryInTheHistoryThatMakesNoRevision()
    {
        var (_, sales) = await RegisterSalesAsync();
        await Refreshes.RefreshAsync(sales.Id);

        var steps = (await Transformations.PlanAddIndexAsync(sales.Id, ByCustomerThenAmountDown))
            .Commands.Select(SqlCommandDescriptions.Describe).ToArray();
        await Transformations.AddIndexAsync(
            sales.Id, ByCustomerThenAmountDown, new SqlContext { User = "ada", Comment = "Reports look sales up by customer" });

        // It is shown as what it does, and its name, which nobody chose, is in none of it.
        Assert.Equal("Share lock abcdw_refresh until the batch ends", steps[0]);
        Assert.Equal(
            $"Create an index on table warehouse.{sales.Id}, ordered by customer, amount descending", steps[^1]);
        Assert.DoesNotContain(steps, step => step.Contains("ix_", StringComparison.Ordinal));

        // The transformation reports it, by what it is ordered by, and the table has it.
        var index = Assert.Single(await Transformations.GetIndexesAsync(sales.Id));
        Assert.Matches("^ix_[0-9a-f]{32}$", index.Name);
        Assert.Equal(ByCustomerThenAmountDown, index.KeyColumns);
        Assert.Equal("customer, amount descending", index.OrderedBy);
        var inTable = Assert.Single(await IndexesOfTableAsync(sales));
        Assert.Equal((index.Name, false), (inTable.Name, inTable.IsUnique));
        Assert.Equal(ByCustomerThenAmountDown, inTable.KeyColumns);

        // It is no part of what produces the rows: the revision stays, and the history has an entry for it.
        Assert.Equal(1, (await Transformations.GetAsync(sales.Id))!.Revision);
        var changes = await Transformations.GetChangesAsync(sales.Id);
        Assert.Equal(
            [DataTransformationChangeKind.IndexAdded, DataTransformationChangeKind.Registered], changes.Select(change => change.Kind));
        Assert.Equal((2, 1, "ada", "Reports look sales up by customer"), (changes[0].Sequence, changes[0].Revision, changes[0].ChangedBy, changes[0].Comment));
        Assert.Equal(index, changes[0].Index, IndexComparer);
        Assert.Null(changes[1].Index);

        // The table kept its rows, agrees with what is registered, and is refreshed as before.
        Assert.Equal(3, (await PublishedAsync(sales)).Length);
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
        Assert.Equal(DataRefreshStatus.Succeeded, (await Refreshes.RefreshAsync(sales.Id)).Status);
    }

    [Fact]
    public async Task IndexesAreListedInTheOrderTheyWereAddedAndNoTwoHaveTheSameNameAnywhere()
    {
        var orders = await CreateOrdersAsync();
        var keyed = new DataTransformation
        {
            Id = Unique("sales"),
            InputSql = SalesSql(orders),
            Columns = Sales(orders).Columns,
            MergeKeyColumns = [new("order_id")],
            IdentityColumn = new SqlColumnName("sales_key"),
        };
        await Transformations.RegisterAsync(keyed);
        var (_, other) = await RegisterSalesAsync();

        await Transformations.AddIndexAsync(keyed.Id, ByCustomerThenAmountDown);
        await Transformations.AddIndexAsync(keyed.Id, ByCustomer);

        // An index can be ordered by the identity key, which is a column of the table like the others.
        await Transformations.AddIndexAsync(keyed.Id, [new(new("sales_key"), Descending: true), new(new("customer"))]);
        await Transformations.AddIndexAsync(other.Id, ByCustomer);

        var indexes = await Transformations.GetIndexesAsync(keyed.Id);
        Assert.Equal(["customer, amount descending", "customer", "sales_key descending, customer"], indexes.Select(index => index.OrderedBy));
        var names = indexes.Concat(await Transformations.GetIndexesAsync(other.Id)).Select(index => index.Name).ToArray();
        Assert.Equal(4, names.Distinct().Count());
        Assert.All(names, name => Assert.Matches(new Regex("^ix_[0-9a-f]{32}$"), name));
        Assert.Equal(names.Take(3).Order(), (await IndexesOfTableAsync(keyed)).Select(index => index.Name).Order());
        Assert.Empty(await Transformations.GetProblemsAsync(keyed.Id));
        Assert.Empty(await Transformations.GetIndexesAsync(Unique("missing")));
    }

    [Fact]
    public async Task AnIndexThatCannotBeIsRefusedInTheWordsOfTheTransformation()
    {
        var orders = await CreateOrdersAsync();
        var notes = new DataTransformation
        {
            Id = Unique("notes"),
            InputSql = $"SELECT order_id, customer AS note FROM {Dialect.Quote(orders.Dataset)}",
            Columns = [Column("order_id", SqlDataKind.Int64), Column("note", SqlDataKind.String)],
            MergeKeyColumns = [new("order_id")],
        };
        await Transformations.RegisterAsync(notes);
        var id = notes.Id;
        await Transformations.AddIndexAsync(id, [new(new("order_id"), Descending: true)]);

        var none = await Assert.ThrowsAsync<ArgumentException>(() => Transformations.AddIndexAsync(id, []));
        var unknown = await Assert.ThrowsAsync<ArgumentException>(() => Transformations.AddIndexAsync(id, [new(new("amount"))]));
        var twice = await Assert.ThrowsAsync<ArgumentException>(
            () => Transformations.AddIndexAsync(id, [new(new("order_id")), new(new("order_id"), Descending: true)]));
        var unbounded = await Assert.ThrowsAsync<ArgumentException>(() => Transformations.PlanAddIndexAsync(id, [new(new("note"))]));
        var same = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Transformations.AddIndexAsync(id, [new(new("order_id"), Descending: true)]));
        var missing = Unique("missing");
        var noTransformation = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Transformations.AddIndexAsync(missing, [new(new("order_id"))]));

        Assert.Equal($"An index of transformation '{id}' needs at least one column to be ordered by.", none.Message);
        Assert.Equal($"The table of transformation '{id}' has no column named 'amount' to order an index by.", unknown.Message);
        Assert.Equal($"An index of transformation '{id}' cannot be ordered by column 'order_id' more than once.", twice.Message);
        Assert.Equal(
            $"An index of transformation '{id}' cannot be ordered by column 'note': it holds text of any length. A column " +
            "that an index is ordered by holds at most 450 characters, and a column of a transformation keeps the size it " +
            "was registered with.",
            unbounded.Message);
        Assert.Equal($"The table of transformation '{id}' already has an index ordered by order_id descending.", same.Message);
        Assert.Equal($"Transformation '{missing}' is not registered.", noTransformation.Message);

        // Nothing came of any of them: one index, one entry for it.
        Assert.Single(await Transformations.GetIndexesAsync(id));
        Assert.Equal(2, (await Transformations.GetChangesAsync(id)).Count);
    }

    [Fact]
    public async Task NoIndexIsAddedOrDroppedWhileARefreshRuns()
    {
        var (_, sales) = await RegisterSalesAsync();
        await Transformations.AddIndexAsync(sales.Id, ByCustomer);
        var index = Assert.Single(await Transformations.GetIndexesAsync(sales.Id));
        const string busy = "A refresh is running. No transformation can be registered, changed, or removed until it has ended.";

        await using (var held = await Controller.TryLockAsync("abcdw_refresh"))
        {
            Assert.NotNull(held);
            var adding = await Assert.ThrowsAsync<SqlBatchException>(
                () => Transformations.AddIndexAsync(sales.Id, ByCustomerThenAmountDown));
            var dropping = await Assert.ThrowsAsync<SqlBatchException>(() => Transformations.DropIndexAsync(sales.Id, index.Name));
            Assert.Equal((busy, busy), (adding.Failure.Reason, dropping.Failure.Reason));
        }

        Assert.Equal([index.Name], (await Transformations.GetIndexesAsync(sales.Id)).Select(each => each.Name));
        Assert.Single(await IndexesOfTableAsync(sales));
    }

    // Dropping

    [Fact]
    public async Task ADroppedIndexIsGoneFromTheTableAndTheHistoryStillSaysWhatItWas()
    {
        var (_, sales) = await RegisterSalesAsync();
        await Transformations.AddIndexAsync(sales.Id, ByCustomer, new SqlContext { User = "ada" });
        await Transformations.AddIndexAsync(sales.Id, ByCustomerThenAmountDown);
        var indexes = await Transformations.GetIndexesAsync(sales.Id);

        var steps = (await Transformations.PlanDropIndexAsync(sales.Id, indexes[0].Name))
            .Commands.Select(SqlCommandDescriptions.Describe).ToArray();
        await Transformations.DropIndexAsync(sales.Id, indexes[0].Name, new SqlContext { User = "grace", Comment = "Nothing reads it" });

        Assert.Equal($"Drop an index from table warehouse.{sales.Id} if it exists", steps[^1]);
        Assert.Equal([indexes[1].Name], (await Transformations.GetIndexesAsync(sales.Id)).Select(index => index.Name));
        Assert.Equal([indexes[1].Name], (await IndexesOfTableAsync(sales)).Select(index => index.Name));
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));

        // Each entry says which index it was about, also the one that is gone.
        var changes = await Transformations.GetChangesAsync(sales.Id);
        Assert.Equal(
            [
                (DataTransformationChangeKind.IndexDropped, "customer"),
                (DataTransformationChangeKind.IndexAdded, "customer, amount descending"),
                (DataTransformationChangeKind.IndexAdded, "customer"),
            ],
            changes.Take(3).Select(change => (change.Kind, change.Index!.OrderedBy)));
        Assert.Equal(("grace", "Nothing reads it", 1), (changes[0].ChangedBy, changes[0].Comment, changes[0].Revision));

        // An index in the same order can be added again, and is another index.
        await Transformations.AddIndexAsync(sales.Id, ByCustomer);
        Assert.NotEqual(indexes[0].Name, (await Transformations.GetIndexesAsync(sales.Id))[1].Name);

        var unknown = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Transformations.DropIndexAsync(sales.Id, indexes[0].Name));
        Assert.Equal($"The table of transformation '{sales.Id}' has no index named '{indexes[0].Name}'.", unknown.Message);
    }

    // With the rest of the transformation

    [Fact]
    public async Task AnIndexThatIsGoneFromTheTableIsReportedByWhatItWasOrderedBy()
    {
        var (_, sales) = await RegisterSalesAsync();
        await Transformations.AddIndexAsync(sales.Id, ByCustomerThenAmountDown);
        var index = Assert.Single(await Transformations.GetIndexesAsync(sales.Id));

        // Someone drops the index behind AbcDw's back.
        await Controller.ExecuteAsync(new DropIndexCommand(TableOf(sales), index.Name));

        var problems = await Transformations.GetProblemsAsync(sales.Id);
        var failed = await Refreshes.RefreshAsync(sales.Id);

        Assert.Equal(
            [$"Its table, warehouse.{sales.Id}, no longer has its index ordered by customer, amount descending."], problems);
        Assert.Equal(DataRefreshStatus.Failed, failed.Status);
        Assert.EndsWith(problems[0], ExecutionOf(failed).Reason);

        // Dropping it here puts the record right, whether the table still has it or not.
        await Transformations.DropIndexAsync(sales.Id, index.Name);
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
    }

    [Fact]
    public async Task ATransformationWithIndexesIsChangedAndRemovedLikeAnyOther()
    {
        var (orders, sales) = await RegisterSalesAsync();
        await Transformations.AddIndexAsync(sales.Id, ByCustomer);
        await Refreshes.RefreshAsync(sales.Id);

        // A change to the SQL is a revision, which leaves the index where it is.
        await Transformations.ChangeAsync(Changed(sales, sql: SalesSql(orders) + " WHERE order_id <> 2"));
        Assert.Single(await Transformations.GetIndexesAsync(sales.Id));
        Assert.Single(await IndexesOfTableAsync(sales));
        Assert.Equal(
            [DataTransformationChangeKind.Changed, DataTransformationChangeKind.IndexAdded, DataTransformationChangeKind.Registered],
            (await Transformations.GetChangesAsync(sales.Id)).Select(change => change.Kind));
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));

        var steps = (await Transformations.PlanRemoveAsync(sales.Id)).Commands.Select(SqlCommandDescriptions.Describe).ToArray();
        await Transformations.RemoveAsync(sales.Id);

        Assert.Contains("Delete the rows filtered on transformation_id of table transformation_registry.transformation_index_column", steps);
        Assert.Contains("Delete the rows filtered on transformation_id of table transformation_registry.transformation_index", steps);
        Assert.Null(await Transformations.GetAsync(sales.Id));
        Assert.Empty(await Transformations.GetIndexesAsync(sales.Id));
    }

    /// <summary>Tells two indexes to be the same by their names and what they are ordered by, in order.</summary>
    private static readonly IEqualityComparer<DataTransformationIndex?> IndexComparer =
        EqualityComparer<DataTransformationIndex?>.Create(
            (one, other) => one is not null && other is not null && one.Name == other.Name
                && one.KeyColumns.SequenceEqual(other.KeyColumns) && one.IncludedColumns.SequenceEqual(other.IncludedColumns),
            index => index?.Name.GetHashCode() ?? 0);
}
