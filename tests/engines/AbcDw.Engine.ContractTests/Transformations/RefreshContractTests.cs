using System.Collections.Concurrent;
using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// What the contract tests of refreshing share: a database of their own, what an outside
/// system does to its orders between one refresh and the next, and what a run recorded.
/// </summary>
/// <remarks>
/// <para>
/// One run at a time holds for a whole database, and so does a refresh of everything that is
/// registered. So the tests of a class that refreshes have a database of their own, and the
/// few that refresh everything have one each.
/// </para>
/// <para>
/// The database of a class has one transformation that no test refreshes. Several
/// transformations that a run names, and that are all there are, make a run of everything,
/// and with that one there the ones a test names never are all there are, whichever test of
/// the class runs first. A test that is about a run of everything uses a database of its own.
/// </para>
/// </remarks>
public abstract class RefreshContractTests(SqlEngineFixture engine) : TransformationContractTests(engine), IAsyncLifetime
{
    private ISqlDbController? _database;
    private ISqlDbController? _emptyDatabase;

    protected override ISqlDbController Controller =>
        _database ?? throw new InvalidOperationException("The test has not been initialized.");

    /// <summary>The registration of the transformation no test refreshes, once for each database of a class.</summary>
    private static readonly ConcurrentDictionary<ISqlDbController, Lazy<Task>> Bystanders = new();

    public async ValueTask InitializeAsync()
    {
        _database = await Engine.GetOwnDatabaseAsync(GetType().Name);
        await Bystanders.GetOrAdd(_database, database => new Lazy<Task>(() => RegisterBystanderAsync(database))).Value;
    }

    private static Task RegisterBystanderAsync(ISqlDbController database) =>
        new DataTransformationController(database).RegisterAsync(new DataTransformation
        {
            Id = "bystander",
            InputSql = "SELECT 1 AS n",
            Columns = [Column("n", SqlDataKind.Int32, isNullable: false)],
            MergeKeyColumns = [new("n")],
        });

    public async ValueTask DisposeAsync()
    {
        if (_emptyDatabase is IAsyncDisposable disposable)
        {
            await disposable.DisposeAsync();
        }
    }

    /// <summary>
    /// For a test that refreshes everything that is registered: the rest of the test uses a
    /// database that has been set up and holds nothing that another test registered.
    /// </summary>
    protected async Task UseDatabaseWithNothingRegisteredAsync()
    {
        _emptyDatabase = await Engine.CreateSetUpDatabaseAsync();
        _database = _emptyDatabase;
    }

    protected DataRefreshController Refreshes => new(Controller);

    protected static SqlObjectName TableOf(DataTransformation transformation) =>
        DataTransformationInternalDefinition.OutputTableOf(transformation.Id);

    /// <summary>The rows the table of a sales transformation holds, in the order of their IDs.</summary>
    protected async Task<object?[][]> PublishedAsync(DataTransformation sales)
    {
        var rows = await Controller.QueryAsync(new GetRowsQuery(TableOf(sales), GetRowsQuery.MaxLimit)
        {
            Columns = [new("order_id"), new("customer"), new("amount")],
            Sorts = [new SqlSort(new("order_id"))],
        });
        return rows.Rows.Select(row => row.ToArray()).ToArray();
    }

    protected static SqlFilter[] Order(long id) => [new SqlFilter(new("order_id"), SqlFilterOperator.Equal, id)];

    // What the outside system does to its orders between one refresh and the next.

    protected Task SetAmountAsync(Orders orders, long id, decimal? amount) => Controller.ExecuteAsync(
        new UpdateRowsCommand(orders.Table, [new SqlColumnValue(new("amount"), amount)]) { Filters = Order(id) });

    protected Task AddOrderAsync(Orders orders, long id, string customer, decimal? amount) => InsertRowsAsync(
        orders.Table, ["order_id", "customer", "amount"], [id, customer, amount]);

    protected Task RemoveOrderAsync(Orders orders, long id) =>
        Controller.ExecuteAsync(new DeleteRowsCommand(orders.Table) { Filters = Order(id) });

    /// <summary>The execution of the one transformation a run of one refreshed.</summary>
    protected static DataRefreshExecution ExecutionOf(DataRefreshRun run) => Assert.Single(run.Executions);

    protected static (long?, long?, long?) Counts(DataRefreshRun run) =>
        (ExecutionOf(run).RowsRead, ExecutionOf(run).RowsAdded, ExecutionOf(run).RowsChanged);

    /// <summary>How many rows the one execution of a run deleted, because the input no longer returned them.</summary>
    protected static long? Deleted(DataRefreshRun run) => ExecutionOf(run).RowsDeleted;

    /// <summary>What an execution says its table held before and after.</summary>
    protected static (long?, long?) Table(DataRefreshExecution execution) => (execution.RowsBefore, execution.RowsAfter);

    /// <summary>The same of the one execution of a run of one.</summary>
    protected static (long?, long?) Table(DataRefreshRun run) => Table(ExecutionOf(run));

    /// <summary>A sales transformation whose every row must have an amount, which the orders have to begin with.</summary>
    protected async Task<(Orders Orders, DataTransformation Sales)> RegisterSalesThatNeedAnAmountAsync()
    {
        var orders = await CreateOrdersAsync();
        await SetAmountAsync(orders, 3, 30m);
        var plain = Sales(orders);
        var sales = new DataTransformation
        {
            Id = plain.Id,
            InputSql = plain.InputSql,
            Columns = [plain.Columns[0], plain.Columns[1], Column("amount", SqlDataKind.Decimal, isNullable: false, precision: 12, scale: 2)],
            MergeKeyColumns = plain.MergeKeyColumns,
        };
        await Transformations.RegisterAsync(sales);
        return (orders, sales);
    }

    protected async Task<long> RecordedExecutionsOfAsync(string transformationId) => (await Controller.QueryAsync(
        new GetRowsQuery(new SqlObjectName("transformation_registry", "refresh_execution"), 1)
        {
            Filters = [new SqlFilter(new("transformation_id"), SqlFilterOperator.Equal, transformationId)],
        })).TotalRowCount;
}
