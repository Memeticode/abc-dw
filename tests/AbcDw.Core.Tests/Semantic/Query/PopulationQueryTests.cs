using AbcDw.Semantic;
using AbcDw.Core.Tests.Semantic.Mapping;
using Xunit;

namespace AbcDw.Core.Tests.Semantic.Query;

/// <summary>How the two questions asked of a population become the reading of rows the core has, and how its rows are read back.</summary>
public sealed class PopulationQueryTests
{
    private static readonly SemanticModel Model = CubeFixture.Model();

    private static PopulationAttributeValuesQuery Values(
        IReadOnlyList<string>? attributes = null, params (string Segment, string Value)[] segments) => new()
    {
        Population = "sales-orders",
        Attributes = attributes ?? [],
        Segments = segments.ToDictionary(pair => pair.Segment, pair => pair.Value),
    };

    private static SqlRowSet Rows(params object?[][] rows) => new()
    {
        Columns = [],
        Rows = rows,
        TotalRowCount = rows.Length,
    };

    // The values of attributes

    [Fact]
    public void ASegmentThatIsLeftOutStandsForAllMembersAsTheMappingMarksThem()
    {
        var rows = Values().ToRowsQuery(Model, CubeFixture.Mapping());

        Assert.Equal(CubeFixture.Dataset, rows.Source);
        Assert.Equal(2, rows.Limit);
        Assert.Equal([new SqlColumnName("order_count"), new SqlColumnName("total_amount")], rows.Columns);
        Assert.Equal(
            [
                new SqlFilter(new("status"), SqlFilterOperator.Equal, "ALL"),
                new SqlFilter(new("customer_id"), SqlFilterOperator.IsNull),
            ],
            rows.Filters);
    }

    [Fact]
    public void ASegmentValueIsAskedForAsAValueOfItsKind()
    {
        var rows = Values(["total-amount"], ("status", "open"), ("customer", "17")).ToRowsQuery(Model, CubeFixture.Mapping());

        Assert.Equal([new SqlColumnName("total_amount")], rows.Columns);
        Assert.Equal(
            [
                new SqlFilter(new("status"), SqlFilterOperator.Equal, "open"),
                new SqlFilter(new("customer_id"), SqlFilterOperator.Equal, 17L),
            ],
            rows.Filters);

        var byDay = CubeFixture.Mapping(segments: [new("ordered-on", new("ordered_on"))]);
        Assert.Equal(
            [new SqlFilter(new("ordered_on"), SqlFilterOperator.Equal, new DateOnly(2026, 3, 1))],
            Values(null, ("ordered-on", "2026-03-01")).ToRowsQuery(Model, byDay).Filters);
    }

    [Fact]
    public void WhatIsAskedMustBeReadFromTheDataset()
    {
        string Refusal(PopulationAttributeValuesQuery query, PopulationAggregateDatasetMapping? mapping = null) =>
            Assert.Throws<ArgumentException>(() => query.ToRowsQuery(Model, mapping ?? CubeFixture.Mapping())).Message;

        Assert.Equal(
            "Field 'largest-amounts' of population 'sales-orders' is not read from dataset 'warehouse.sales_orders_cube'.",
            Refusal(Values(["largest-amounts"])));
        Assert.Equal(
            "Segment 'ordered-on' of population 'sales-orders' is not read from dataset 'warehouse.sales_orders_cube'.",
            Refusal(Values(null, ("ordered-on", "2026-03-01"))));
        Assert.Equal(
            "Segment 'customer' of population 'sales-orders' cannot take that value. 'acme' does not read as a value of " +
            "kind WholeNumber. Write a whole number such as 42.",
            Refusal(Values(null, ("customer", "acme"))));
        Assert.Equal(
            "The query asks about population 'open-orders', and the mapping is of population 'sales-orders'.",
            Refusal(new PopulationAttributeValuesQuery { Population = "open-orders" }));
        Assert.StartsWith(
            "The mapping of population 'sales-orders' reads no attribute field",
            Refusal(Values(), CubeFixture.Mapping(attributes: [])));
    }

    [Fact]
    public void TheAnswerIsTheOneRowOfTheAddress()
    {
        var mapping = CubeFixture.Mapping();

        var all = Values().Read(mapping, Rows([120L, 4567.5m]));
        Assert.Equal(120L, all["count"]);
        Assert.Equal(4567.5m, all["total-amount"]);

        var one = Values(["total-amount"], ("status", "open")).Read(mapping, Rows([new object?[] { null }]));
        Assert.Equal(["total-amount"], one.Keys);
        Assert.Null(one["total-amount"]);
    }

    [Fact]
    public void ADatasetAnswersOnlyForTheCombinationsItHoldsAndWithOneRowEach()
    {
        var mapping = CubeFixture.Mapping();

        Assert.Equal(
            "Dataset 'warehouse.sales_orders_cube' holds no row for population 'sales-orders' at customer '17', status " +
            "'open'. A dataset answers only for the combinations of segment values it holds.",
            Assert.Throws<ArgumentException>(() => Values(null, ("status", "open"), ("customer", "17")).Read(mapping, Rows())).Message);
        Assert.Equal(
            "Dataset 'warehouse.sales_orders_cube' holds 2 rows for population 'sales-orders' at all its members, where it " +
            "should hold one. Check how the mapping says each segment is marked for all members.",
            Assert.Throws<ArgumentException>(() => Values().Read(mapping, Rows([1L, 1m], [2L, 2m]))).Message);
    }

    // The values of a segment

    [Fact]
    public void TheValuesOfASegmentAreItsRowsForAllMembersWhateverTheOtherSegments()
    {
        var query = new PopulationSegmentValuesQuery { Population = "sales-orders", Segment = "customer", Limit = 50, Offset = 100 };

        var rows = query.ToRowsQuery(Model, CubeFixture.Mapping());

        Assert.Equal(CubeFixture.Dataset, rows.Source);
        Assert.Equal(50, rows.Limit);
        Assert.Equal(100, rows.Offset);
        Assert.Equal([new SqlColumnName("customer_id")], rows.Columns);
        Assert.Equal([new SqlSort(new("customer_id"))], rows.Sorts);
        Assert.Equal(
            [
                new SqlFilter(new("status"), SqlFilterOperator.Equal, "ALL"),
                new SqlFilter(new("customer_id"), SqlFilterOperator.IsNotNull),
            ],
            rows.Filters);
        Assert.Equal([17L, 18L], query.Read(Rows([17L], [18L])));
    }

    [Fact]
    public void ASegmentMarkedWithAValueIsAskedForEveryOtherValue()
    {
        var rows = new PopulationSegmentValuesQuery { Population = "sales-orders", Segment = "status" }
            .ToRowsQuery(Model, CubeFixture.Mapping());

        Assert.Equal(PopulationSegmentValuesQuery.MaxLimit, rows.Limit);
        Assert.Equal(
            [
                new SqlFilter(new("status"), SqlFilterOperator.NotEqual, "ALL"),
                new SqlFilter(new("customer_id"), SqlFilterOperator.IsNull),
            ],
            rows.Filters);
    }

    [Fact]
    public void TheSegmentAskedAboutMustBeReadFromTheDataset()
    {
        var refusal = Assert.Throws<ArgumentException>(() =>
            new PopulationSegmentValuesQuery { Population = "sales-orders", Segment = "ordered-on" }
                .ToRowsQuery(Model, CubeFixture.Mapping()));

        Assert.Equal(
            "Segment 'ordered-on' of population 'sales-orders' is not read from dataset 'warehouse.sales_orders_cube'.",
            refusal.Message);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new PopulationSegmentValuesQuery { Population = "sales-orders", Segment = "status", Limit = 0 }
                .ToRowsQuery(Model, CubeFixture.Mapping()));
    }
}
