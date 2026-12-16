using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// The record of what was done to a transformation: an entry when it is registered and for
/// each change to it, each with who did it and why, what the transformation was called from
/// then on, and the revision of its definition it was at.
/// </summary>
/// <remarks>
/// The tests have a database of their own: every one of them changes a transformation, which
/// shares the lock that a refresh run holds, and other classes refresh in the database they share.
/// </remarks>
public abstract class DataTransformationChangeContractTests(SqlEngineFixture engine) : TransformationContractTests(engine), IAsyncLifetime
{
    private static readonly SqlObjectName ChangeTable = new("transformation_registry", "transformation_change");

    private static readonly SqlContext Ada = new() { User = "ada", Comment = "The first of the sales tables" };

    private ISqlDbController? _database;

    protected override ISqlDbController Controller =>
        _database ?? throw new InvalidOperationException("The test has not been initialized.");

    public async ValueTask InitializeAsync() => _database = await Engine.GetOwnDatabaseAsync(GetType().Name);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>A sales transformation that is registered by Ada under the name Sales, with the reason she gave.</summary>
    private async Task<(Orders Orders, DataTransformation Sales)> RegisterNamedSalesAsync()
    {
        var orders = await CreateOrdersAsync();
        var sales = As(Sales(orders), name: "Sales");
        await Transformations.RegisterAsync(sales, Ada);
        return (orders, sales);
    }

    /// <summary>A definition as it is to be after a change: the one given but for what is said.</summary>
    private static DataTransformation As(
        DataTransformation transformation,
        string? name = null,
        string? description = null,
        string? sql = null,
        IReadOnlyList<SqlColumn>? columns = null) => new()
    {
        Id = transformation.Id,
        Name = name ?? transformation.Name,
        Description = description ?? transformation.Description,
        InputSql = sql ?? transformation.InputSql,
        Columns = columns ?? transformation.Columns,
        MergeKeyColumns = transformation.MergeKeyColumns,
    };

    /// <summary>What an entry says was done and by whom: its sequence, its kind, the revision from then on, who, and why.</summary>
    private static (int Sequence, DataTransformationChangeKind Kind, int Revision, string? By, string? Comment) Done(
        DataTransformationChange change) => (change.Sequence, change.Kind, change.Revision, change.ChangedBy, change.Comment);

    /// <summary>What an entry says the transformation was called from then on.</summary>
    private static (string? Name, string? Description) Called(DataTransformationChange change) => (change.Name, change.Description);

    private async Task<long> RecordedAsync(string id) => (await Controller.QueryAsync(
        new GetRowsQuery(ChangeTable, 1)
        {
            Filters = [new SqlFilter(new("transformation_id"), SqlFilterOperator.Equal, id)],
        })).TotalRowCount;

    /// <summary>Makes a transformation one that was registered before changes were kept: what was recorded of its changes is taken away.</summary>
    private Task ForgetChangesAsync(string id) => Controller.ExecuteAsync(
        new DeleteRowsCommand(ChangeTable)
        {
            Filters = [new SqlFilter(new("transformation_id"), SqlFilterOperator.Equal, id)],
        });

    private async Task<string[]> DescribeAsync(BatchCommand plan)
    {
        var preview = await Controller.QueryAsync(new PreviewBatchQuery(plan.Commands));
        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        return preview.Steps.Select(step => step.Description).ToArray();
    }

    // Registering

    [Fact]
    public async Task ATransformationThatIsRegisteredHasOneEntryThatSaysWhoRegisteredItAndWhy()
    {
        var (_, sales) = await RegisterNamedSalesAsync();

        var entry = Assert.Single(await Transformations.GetChangesAsync(sales.Id));

        Assert.Equal((1, DataTransformationChangeKind.Registered, 1, "ada", "The first of the sales tables"), Done(entry));
        Assert.Equal(("Sales", null), Called(entry));
        Assert.Equal(sales.Id, entry.TransformationId);

        // It was registered at the moment its first revision was made.
        var revision = Assert.Single(await Transformations.GetRevisionsAsync(sales.Id));
        Assert.Equal(revision.CreatedAt, entry.ChangedAt);
    }

    // Changing

    [Fact]
    public async Task EveryChangeIsAnEntryAndOnlyAChangeToTheSqlOrTheColumnsIsARevision()
    {
        var (orders, sales) = await RegisterNamedSalesAsync();
        var withAmount = $"{SalesSql(orders)} WHERE amount IS NOT NULL";
        var withDate = $"SELECT order_id, customer, amount, ordered_on FROM {Dialect.Quote(orders.Dataset)} WHERE amount IS NOT NULL";

        var renamed = As(sales, name: "Sales by order", description: "One row for each order.");
        await Transformations.ChangeAsync(renamed, new SqlContext { User = "grace", Comment = "Said what it is" });
        var narrowed = As(renamed, sql: withAmount);
        await Transformations.ChangeAsync(narrowed, new SqlContext { User = "linus", Comment = "Only orders with an amount" });
        var widened = As(narrowed, sql: withDate, columns: [.. sales.Columns, Column("ordered_on", SqlDataKind.Date)]);
        await Transformations.ChangeAsync(widened);
        var described = As(widened, description: "One row for each order that has an amount.");
        await Transformations.ChangeAsync(described, new SqlContext { User = "grace" });

        var changes = await Transformations.GetChangesAsync(sales.Id);

        // The latest first. The revision counts the versions of the SQL and the columns, so it
        // stays through the change of name and the change of description.
        Assert.Equal(
            [
                (5, DataTransformationChangeKind.Changed, 3, "grace", null),
                (4, DataTransformationChangeKind.Changed, 3, null, null),
                (3, DataTransformationChangeKind.Changed, 2, "linus", "Only orders with an amount"),
                (2, DataTransformationChangeKind.Changed, 1, "grace", "Said what it is"),
                (1, DataTransformationChangeKind.Registered, 1, "ada", "The first of the sales tables"),
            ],
            changes.Select(Done));

        // Each says what the transformation was called from then on, also where that change left it alone.
        Assert.Equal(
            [
                ("Sales by order", "One row for each order that has an amount."),
                ("Sales by order", "One row for each order."),
                ("Sales by order", "One row for each order."),
                ("Sales by order", "One row for each order."),
                ("Sales", null),
            ],
            changes.Select(Called));

        // The SQL and the columns of a revision are with the revision, which was made at the
        // moment the entry that brought it says.
        var revisions = await Transformations.GetRevisionsAsync(sales.Id);
        Assert.Equal([3, 2, 1], revisions.Select(revision => revision.Revision));
        Assert.Equal(revisions[0].CreatedAt, changes[1].ChangedAt);
        Assert.Equal(revisions[1].CreatedAt, changes[2].ChangedAt);
        Assert.Equal(revisions[2].CreatedAt, changes[4].ChangedAt);
        Assert.True(changes.Zip(changes.Skip(1)).All(pair => pair.First.ChangedAt >= pair.Second.ChangedAt));

        // The latest entry is the transformation as it is.
        var now = (await Transformations.GetAsync(sales.Id))!;
        Assert.Equal((now.Name, now.Description, now.Revision), (changes[0].Name, changes[0].Description, changes[0].Revision));
    }

    [Fact]
    public async Task SavingATransformationAsItIsRecordsNothing()
    {
        var (_, sales) = await RegisterNamedSalesAsync();

        // As it is, give or take the spaces around what was typed.
        var same = As(sales, name: " Sales ");
        var steps = await DescribeAsync(await Transformations.PlanChangeAsync(same));
        await Transformations.ChangeAsync(same, new SqlContext { User = "grace", Comment = "Nothing, really" });

        Assert.Equal(2, steps.Length);
        Assert.DoesNotContain(steps, step => step.Contains("transformation_change", StringComparison.Ordinal));
        var only = Assert.Single(await Transformations.GetChangesAsync(sales.Id));
        Assert.Equal((1, DataTransformationChangeKind.Registered, 1, "ada", "The first of the sales tables"), Done(only));
        Assert.Single(await Transformations.GetRevisionsAsync(sales.Id));
    }

    [Fact]
    public async Task AChangeThatIsRefusedRecordsNothing()
    {
        var (_, sales) = await RegisterNamedSalesAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.ChangeAsync(new DataTransformation
        {
            Id = sales.Id,
            Name = "Another name",
            InputSql = sales.InputSql,
            Columns = sales.Columns,
            MergeKeyColumns = [new("order_id"), new("customer")],
        }));

        Assert.Equal(DataTransformationChangeKind.Registered, Assert.Single(await Transformations.GetChangesAsync(sales.Id)).Kind);
        Assert.Equal("Sales", (await Transformations.GetAsync(sales.Id))!.Name);
    }

    // Removing

    [Fact]
    public async Task TheChangesOfATransformationGoWithIt()
    {
        var (_, sales) = await RegisterNamedSalesAsync();
        var (_, other) = await RegisterNamedSalesAsync();
        await Transformations.ChangeAsync(As(sales, name: "Sales by order"));
        Assert.Equal(2, await RecordedAsync(sales.Id));

        var steps = await DescribeAsync(await Transformations.PlanRemoveAsync(sales.Id));
        await Transformations.RemoveAsync(sales.Id);

        // Before the transformation itself, which they are recorded under.
        var entries = Array.IndexOf(
            steps, "Delete the rows filtered on transformation_id of table transformation_registry.transformation_change");
        var itself = Array.IndexOf(steps, "Delete the rows filtered on id of table transformation_registry.transformation");
        Assert.InRange(entries, 0, itself - 1);
        Assert.Equal(0, await RecordedAsync(sales.Id));
        Assert.Empty(await Transformations.GetChangesAsync(sales.Id));
        Assert.Equal(1, await RecordedAsync(other.Id));
    }

    // Transformations that were there before changes were kept

    [Fact]
    public async Task ATransformationFromBeforeChangesWereKeptSaysWhatItIsAndGetsThatAsItsFirstEntryWhenItIsChanged()
    {
        var (orders, sales) = await RegisterNamedSalesAsync();
        var narrowed = As(sales, sql: $"{SalesSql(orders)} WHERE amount IS NOT NULL");
        await Transformations.ChangeAsync(narrowed, new SqlContext { User = "linus", Comment = "Only orders with an amount" });
        await ForgetChangesAsync(sales.Id);
        var revisions = await Transformations.GetRevisionsAsync(sales.Id);

        // Nothing is recorded, so what is told is what the transformation itself knows: what it
        // is called, and the revision it is at, with who made that, when, and why. Reading it
        // writes nothing.
        var known = Assert.Single(await Transformations.GetChangesAsync(sales.Id));
        Assert.Equal((1, DataTransformationChangeKind.Existing, 2, "linus", "Only orders with an amount"), Done(known));
        Assert.Equal(("Sales", null), Called(known));
        Assert.Equal(revisions[0].CreatedAt, known.ChangedAt);
        Assert.Equal(0, await RecordedAsync(sales.Id));

        // The first change that is made puts it on record before itself, so that what the change did can be told.
        await Transformations.ChangeAsync(
            As(narrowed, name: "Sales by order"), new SqlContext { User = "grace", Comment = "Said what it is" });

        var changes = await Transformations.GetChangesAsync(sales.Id);
        Assert.Equal(
            [
                (2, DataTransformationChangeKind.Changed, 2, "grace", "Said what it is"),
                (1, DataTransformationChangeKind.Existing, 2, "linus", "Only orders with an amount"),
            ],
            changes.Select(Done));
        Assert.Equal([("Sales by order", null), ("Sales", null)], changes.Select(Called));
        Assert.Equal(revisions[0].CreatedAt, changes[1].ChangedAt);
        Assert.Equal(2, await RecordedAsync(sales.Id));

        // The revision from before that is kept as it was, and is older than the first entry says.
        Assert.Equal([2, 1], (await Transformations.GetRevisionsAsync(sales.Id)).Select(revision => revision.Revision));
    }

    // What there is none of

    [Fact]
    public async Task ATransformationThatIsNotThereHasNoChanges()
    {
        Assert.Empty(await Transformations.GetChangesAsync(Unique("gone")));
        await Assert.ThrowsAsync<ArgumentException>(() => Transformations.GetChangesAsync("not a name"));
    }
}
