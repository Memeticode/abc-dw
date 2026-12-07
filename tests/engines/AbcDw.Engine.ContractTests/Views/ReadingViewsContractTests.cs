using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>Finding the views that read a relation.</summary>
public abstract class ReadingViewsContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private async Task<SqlObjectName> CreateOrdersAsync(string? schema = null)
    {
        var table = new SqlObjectName(schema ?? "warehouse", Unique("orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(table)));
        return table;
    }

    private async Task<SqlObjectName> CreateViewAsync(string prefix, string definition)
    {
        var view = new SqlObjectName("transform", Unique(prefix));
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView { Name = view, Definition = definition }));
        return view;
    }

    private Task<IReadOnlyList<SqlObjectName>> ReadersAsync(SqlObjectName relation) =>
        Controller.QueryAsync(new GetReadingViewsQuery(relation));

    [Fact]
    public async Task ViewsThatReadATableAreListedInNameOrder()
    {
        var table = await CreateOrdersAsync();
        var second = await CreateViewAsync("b_orders", $"SELECT order_id FROM {table.Schema}.{table.Name}");
        var first = await CreateViewAsync("a_orders", $"SELECT customer, amount FROM {table.Schema}.{table.Name}");

        Assert.Equal([first, second], await ReadersAsync(table));
    }

    [Fact]
    public async Task AViewThatReadsAnotherViewIsAReaderOfThatViewOnly()
    {
        var table = await CreateOrdersAsync();
        var direct = await CreateViewAsync("v_orders", $"SELECT order_id, amount FROM {table.Schema}.{table.Name}");
        var indirect = await CreateViewAsync("v_totals", $"SELECT order_id FROM {direct.Schema}.{direct.Name}");

        Assert.Equal([direct], await ReadersAsync(table));
        Assert.Equal([indirect], await ReadersAsync(direct));
        Assert.Empty(await ReadersAsync(indirect));
    }

    [Fact]
    public async Task AViewThatNamesNoColumnOfTheTableStillReadsIt()
    {
        var table = await CreateOrdersAsync();
        var counting = await CreateViewAsync("v_count", $"SELECT COUNT(*) AS orders FROM {table.Schema}.{table.Name}");

        Assert.Equal([counting], await ReadersAsync(table));
    }

    [Fact]
    public async Task ATableOfTheSameNameInAnotherSchemaHasItsOwnReaders()
    {
        var schema = Unique("other");
        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));
        var table = await CreateOrdersAsync();
        var twin = new SqlObjectName(schema, table.Name);
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(twin)));
        var view = await CreateViewAsync("v_orders", $"SELECT order_id FROM {table.Schema}.{table.Name}");

        Assert.Equal([view], await ReadersAsync(table));
        Assert.Empty(await ReadersAsync(twin));
    }

    [Fact]
    public async Task NothingReadsATableWithoutViewsOrARelationThatDoesNotExist()
    {
        var table = await CreateOrdersAsync();

        Assert.Empty(await ReadersAsync(table));
        Assert.Empty(await ReadersAsync(new("warehouse", Unique("missing"))));
    }

    [Fact]
    public async Task AViewThatIsDroppedNoLongerReads()
    {
        var table = await CreateOrdersAsync();
        var view = await CreateViewAsync("v_orders", $"SELECT order_id FROM {table.Schema}.{table.Name}");

        await Controller.ExecuteAsync(new DropObjectCommand(view, SqlObjectKind.View));

        Assert.Empty(await ReadersAsync(table));
    }
}
