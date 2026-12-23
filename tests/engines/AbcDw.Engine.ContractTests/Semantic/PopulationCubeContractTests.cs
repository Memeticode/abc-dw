using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// What a population says of its members, read from a cubed table through the two queries of
/// the semantic layer. The semantic layer holds no SQL: each query becomes a
/// <see cref="GetRowsQuery"/>, so these tests are what shows that the engine answers it as meant.
/// </summary>
public abstract class PopulationCubeContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private static readonly SemanticModel Model = new()
    {
        Entities =
        [
            new()
            {
                Id = "customer",
                AttributeFields = [new() { Id = "customer-number", Kind = ValueKind.WholeNumber }],
                KeyFields = ["customer-number"],
            },
            new()
            {
                Id = "sales-order",
                AttributeFields = [new() { Id = "order-number", Kind = ValueKind.Text }],
                RelationFields = [new() { Id = "customer", Target = "customer" }],
                KeyFields = ["order-number"],
            },
        ],
        Populations =
        [
            new()
            {
                Id = "sales-orders",
                ComprisedOf = "sales-order",
                SegmentFields =
                [
                    new() { Id = "status", Kind = ValueKind.Text },
                    new() { Id = "customer", Target = "customer" },
                    new() { Id = "ordered-on", Kind = ValueKind.Date },
                    new() { Id = "is-returned", Kind = ValueKind.Boolean },
                ],
                AttributeFields =
                [
                    new() { Id = "count", Kind = ValueKind.WholeNumber },
                    new() { Id = "total-amount", Kind = ValueKind.Number },
                ],
            },
        ],
    };

    /// <summary>
    /// Creates a table that holds the sales orders cut by status and by customer, one row for
    /// each combination: six orders, four open and two shipped, three of each customer. A row
    /// for all members says <c>ALL</c> for the status and leaves the customer empty.
    /// </summary>
    private async Task<PopulationAggregateDatasetMapping> CreateCubeAsync()
    {
        var name = new SqlObjectName("warehouse", Unique("sales_orders_cube"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = name,
            Columns =
            [
                new SqlColumn { Name = new("cell_id"), DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = new("status"), DataKind = SqlDataKind.String, MaxLength = 20 },
                new SqlColumn { Name = new("customer_id"), DataKind = SqlDataKind.Int32 },
                new SqlColumn { Name = new("order_count"), DataKind = SqlDataKind.Int64 },
                new SqlColumn { Name = new("total_amount"), DataKind = SqlDataKind.Decimal, Precision = 12, Scale = 2 },
            ],
            KeyColumns = [new("cell_id")],
        }));
        await Engine.InsertRowsAsync(
            name,
            ["cell_id", "status", "customer_id", "order_count", "total_amount"],
            [1, "ALL", null, 6L, 600.00m],
            [2, "open", null, 4L, 400.00m],
            [3, "shipped", null, 2L, 200.00m],
            [4, "ALL", 17, 3L, 350.00m],
            [5, "ALL", 18, 3L, 250.00m],
            [6, "open", 17, 2L, 300.00m],
            [7, "open", 18, 2L, 100.00m],
            [8, "shipped", 17, 1L, 50.00m],
            [9, "shipped", 18, 1L, 150.00m]);

        return new()
        {
            Population = "sales-orders",
            Dataset = name,
            Segments = [new("status", new("status"), All: "ALL"), new("customer", new("customer_id"))],
            Attributes = [new("count", new("order_count")), new("total-amount", new("total_amount"))],
        };
    }

    private async Task<IReadOnlyDictionary<string, object?>> ValuesAsync(
        PopulationAggregateDatasetMapping mapping, params (string Segment, string Value)[] segments)
    {
        var query = new PopulationAttributeValuesQuery
        {
            Population = "sales-orders",
            Segments = segments.ToDictionary(pair => pair.Segment, pair => pair.Value),
        };
        return query.Read(mapping, await Controller.QueryAsync(query.ToRowsQuery(Model, mapping)));
    }

    private async Task<IReadOnlyList<object?>> SegmentValuesAsync(
        PopulationAggregateDatasetMapping mapping, string segment, int limit = PopulationSegmentValuesQuery.MaxLimit, int offset = 0)
    {
        var query = new PopulationSegmentValuesQuery { Population = "sales-orders", Segment = segment, Limit = limit, Offset = offset };
        return query.Read(await Controller.QueryAsync(query.ToRowsQuery(Model, mapping)));
    }

    [Fact]
    public async Task WithNoSegmentValueTheAnswerIsTheRowForAllMembers()
    {
        Model.Check();
        var cube = await CreateCubeAsync();

        var all = await ValuesAsync(cube);

        Assert.Equal(6L, all["count"]);
        Assert.Equal(600.00m, all["total-amount"]);
    }

    [Fact]
    public async Task ASegmentValueNarrowsTheAnswerToItsRowAndLeavesTheOtherSegmentsAtAllMembers()
    {
        var cube = await CreateCubeAsync();

        var open = await ValuesAsync(cube, ("status", "open"));
        var ofCustomer = await ValuesAsync(cube, ("customer", "17"));
        var both = await ValuesAsync(cube, ("status", "shipped"), ("customer", "18"));

        Assert.Equal((4L, 400.00m), (open["count"], open["total-amount"]));
        Assert.Equal((3L, 350.00m), (ofCustomer["count"], ofCustomer["total-amount"]));
        Assert.Equal((1L, 150.00m), (both["count"], both["total-amount"]));
    }

    [Fact]
    public async Task ACombinationTheTableDoesNotHoldHasNoAnswer()
    {
        var cube = await CreateCubeAsync();

        var refusal = await Assert.ThrowsAsync<ArgumentException>(() => ValuesAsync(cube, ("status", "cancelled")));

        Assert.Contains("holds no row for population 'sales-orders' at status 'cancelled'", refusal.Message);
    }

    [Fact]
    public async Task AMappingThatLeavesASegmentOfTheTableOutFindsSeveralRowsAndSaysSo()
    {
        var cube = await CreateCubeAsync();
        var withoutStatus = new PopulationAggregateDatasetMapping
        {
            Population = cube.Population,
            Dataset = cube.Dataset,
            Segments = [new("customer", new("customer_id"))],
            Attributes = cube.Attributes,
        };

        var refusal = await Assert.ThrowsAsync<ArgumentException>(() => ValuesAsync(withoutStatus));

        Assert.Contains("holds 3 rows for population 'sales-orders' at all its members, where it should hold one", refusal.Message);
    }

    [Fact]
    public async Task TheValuesOfASegmentAreThoseItHasARowForInOrder()
    {
        var cube = await CreateCubeAsync();

        Assert.Equal(new object?[] { 17, 18 }, await SegmentValuesAsync(cube, "customer"));
        Assert.Equal(new object?[] { "open", "shipped" }, await SegmentValuesAsync(cube, "status"));
        Assert.Equal(new object?[] { 18 }, await SegmentValuesAsync(cube, "customer", limit: 1, offset: 1));
    }

    // The mapping against the table

    [Fact]
    public async Task AMappingWhoseColumnsAreThereAndHoldWhatTheirFieldsAreAgreesWithTheTable()
    {
        var cube = await CreateCubeAsync();

        await cube.CheckAgainstDatasetAsync(Model, Controller);
    }

    [Fact]
    public async Task AMappingIsRefusedWhenTheTableOrAColumnIsNotThere()
    {
        var cube = await CreateCubeAsync();
        var missing = new SqlObjectName("warehouse", Unique("missing"));

        var noTable = await Assert.ThrowsAsync<ArgumentException>(() => new PopulationAggregateDatasetMapping
        {
            Population = cube.Population,
            Dataset = missing,
            Attributes = cube.Attributes,
        }.CheckAgainstDatasetAsync(Model, Controller));
        var noColumn = await Assert.ThrowsAsync<ArgumentException>(() => new PopulationAggregateDatasetMapping
        {
            Population = cube.Population,
            Dataset = cube.Dataset,
            Segments = cube.Segments,
            Attributes = [new("count", new("orders"))],
        }.CheckAgainstDatasetAsync(Model, Controller));

        Assert.Equal(
            $"The mapping of population 'sales-orders' names dataset 'warehouse.{missing.Name}', which the database does not have.",
            noTable.Message);
        Assert.Equal(
            $"The mapping of population 'sales-orders' reads field 'count' from column 'orders', which dataset " +
            $"'warehouse.{cube.Dataset.Name}' does not have.",
            noColumn.Message);
    }

    [Fact]
    public async Task AMappingIsRefusedWhenAColumnHoldsAnotherKindOfValueThanItsField()
    {
        var cube = await CreateCubeAsync();

        var textForANumber = await Assert.ThrowsAsync<ArgumentException>(() => new PopulationAggregateDatasetMapping
        {
            Population = cube.Population,
            Dataset = cube.Dataset,
            Attributes = [new("total-amount", new("status"))],
        }.CheckAgainstDatasetAsync(Model, Controller));
        var aNumberForText = await Assert.ThrowsAsync<ArgumentException>(() => new PopulationAggregateDatasetMapping
        {
            Population = cube.Population,
            Dataset = cube.Dataset,
            Segments = [new("status", new("customer_id"))],
            Attributes = cube.Attributes,
        }.CheckAgainstDatasetAsync(Model, Controller));
        var aFractionForAWholeNumber = await Assert.ThrowsAsync<ArgumentException>(() => new PopulationAggregateDatasetMapping
        {
            Population = cube.Population,
            Dataset = cube.Dataset,
            Attributes = [new("count", new("total_amount"))],
        }.CheckAgainstDatasetAsync(Model, Controller));

        Assert.EndsWith("reads field 'total-amount', which is Number, from column 'status' of dataset " +
            $"'warehouse.{cube.Dataset.Name}', which holds String values.", textForANumber.Message);
        Assert.EndsWith("reads field 'status', which is Text, from column 'customer_id' of dataset " +
            $"'warehouse.{cube.Dataset.Name}', which holds Int32 values.", aNumberForText.Message);
        Assert.EndsWith("reads field 'count', which is WholeNumber, from column 'total_amount' of dataset " +
            $"'warehouse.{cube.Dataset.Name}', which holds Decimal values.", aFractionForAWholeNumber.Message);
    }

    [Fact]
    public async Task ASegmentOfDatesOrOfTrueAndFalseIsAskedForAsAValueOfItsKind()
    {
        var name = new SqlObjectName("warehouse", Unique("sales_orders_by_day"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = name,
            Columns =
            [
                new SqlColumn { Name = new("cell_id"), DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = new("ordered_on"), DataKind = SqlDataKind.Date },
                new SqlColumn { Name = new("is_returned"), DataKind = SqlDataKind.Boolean },
                new SqlColumn { Name = new("order_count"), DataKind = SqlDataKind.Int32 },
            ],
            KeyColumns = [new("cell_id")],
        }));
        await Engine.InsertRowsAsync(
            name,
            ["cell_id", "ordered_on", "is_returned", "order_count"],
            [1, null, null, 6],
            [2, new DateOnly(2026, 3, 1), null, 4],
            [3, new DateOnly(2026, 3, 2), null, 2],
            [4, null, true, 1],
            [5, null, false, 5],
            [6, new DateOnly(2026, 3, 1), true, 1]);
        var byDay = new PopulationAggregateDatasetMapping
        {
            Population = "sales-orders",
            Dataset = name,
            Segments = [new("ordered-on", new("ordered_on")), new("is-returned", new("is_returned"))],
            Attributes = [new("count", new("order_count"))],
        };

        Assert.Equal(6, (await ValuesAsync(byDay))["count"]);
        Assert.Equal(4, (await ValuesAsync(byDay, ("ordered-on", "2026-03-01")))["count"]);
        Assert.Equal(5, (await ValuesAsync(byDay, ("is-returned", "false")))["count"]);
        Assert.Equal(1, (await ValuesAsync(byDay, ("ordered-on", "2026-03-01"), ("is-returned", "true")))["count"]);
        Assert.Equal(
            new object?[] { new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 2) }, await SegmentValuesAsync(byDay, "ordered-on"));
    }
}
