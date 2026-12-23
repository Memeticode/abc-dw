using AbcDw.Semantic;

namespace AbcDw.Core.Tests.Semantic.Mapping;

/// <summary>A small model with the sales orders cut by status and by customer, and a mapping of it to a cubed dataset.</summary>
internal static class CubeFixture
{
    public static readonly SqlObjectName Dataset = new("warehouse", "sales_orders_cube");

    public static SemanticModel Model(PopulationAttributeField? more = null) => new()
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
                AttributeFields =
                [
                    new() { Id = "order-number", Kind = ValueKind.Text },
                    new() { Id = "line-number", Kind = ValueKind.WholeNumber },
                    new() { Id = "amount", Kind = ValueKind.Number },
                ],
                RelationFields = [new() { Id = "customer", Target = "customer" }],
                KeyFields = ["order-number", "line-number"],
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
                    new() { Id = "largest-order", Target = "sales-order" },
                ],
                AttributeFields =
                [
                    new() { Id = "count", Kind = ValueKind.WholeNumber },
                    new() { Id = "total-amount", Kind = ValueKind.Number },
                    new() { Id = "largest-amounts", Kind = ValueKind.Number, Forms = [ValueForm.List] },
                    new() { Id = "average-amount", Kind = ValueKind.Number, Expression = Average },
                    .. more is null ? Array.Empty<PopulationAttributeField>() : [more],
                ],
                RelationFields = [new() { Id = "top-customer", Target = "customer" }],
            },
        ],
    };

    private static readonly Expression Average =
        new FunctionExpression { Function = "average", Arguments = [new FieldExpression { Path = ["amount"] }] };

    /// <summary>The mapping, which passes every rule unless something is given that does not.</summary>
    public static PopulationAggregateDatasetMapping Mapping(
        string population = "sales-orders",
        SqlObjectName? dataset = null,
        IReadOnlyList<SegmentColumn>? segments = null,
        IReadOnlyList<AttributeColumn>? attributes = null) => new()
    {
        Population = population,
        Dataset = dataset ?? Dataset,
        Segments = segments ?? [new("status", new("status"), All: "ALL"), new("customer", new("customer_id"))],
        Attributes = attributes ?? [new("count", new("order_count")), new("total-amount", new("total_amount"))],
    };
}
