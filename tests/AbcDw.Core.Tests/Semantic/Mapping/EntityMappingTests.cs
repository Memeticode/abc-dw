using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Core.Tests.Semantic.Mapping;

/// <summary>The rules a mapping of an entity follows, as far as can be told without a database.</summary>
public sealed class EntityMappingTests
{
    private static readonly SqlObjectName Dataset = new("warehouse", "sales_orders");

    private static readonly SemanticModel Model = new()
    {
        Entities =
        [
            new()
            {
                Id = "customer",
                AttributeFields = [new() { Id = "customer-number", Kind = ValueKind.Integer }],
                KeyFields = ["customer-number"],
            },
            new()
            {
                Id = "sales-order",
                AttributeFields =
                [
                    new() { Id = "order-number", Kind = ValueKind.Text },
                    new() { Id = "status", Kind = ValueKind.Text },
                    new() { Id = "ordered-on", Kind = ValueKind.Date },
                    new() { Id = "tags", Kind = ValueKind.Text, Forms = [ValueForm.List] },
                ],
                RelationFields =
                [
                    new() { Id = "customer", Target = "customer" },
                    new() { Id = "first-line", Target = "sales-order-line" },
                ],
                PopulationFields = [new() { Id = "lines", Target = "sales-order-lines", Relation = "order" }],
                KeyFields = ["order-number"],
            },
            new()
            {
                Id = "sales-order-line",
                AttributeFields = [new() { Id = "line-number", Kind = ValueKind.Integer }],
                RelationFields = [new() { Id = "order", Target = "sales-order" }],
                KeyFields = ["order", "line-number"],
            },
        ],
        Populations = [new() { Id = "sales-order-lines", ComprisedOf = "sales-order-line" }],
    };

    private static EntityMapping Mapping(string entity = "sales-order", SqlObjectName? dataset = null, params FieldColumn[] fields) => new()
    {
        Entity = entity,
        Core = new()
        {
            Dataset = dataset ?? Dataset,
            Fields = fields.Length > 0
                ? fields
                :
                [
                    new("order-number", new("order_id")),
                    new("status", new("status")),
                    new("ordered-on", new("ordered_on")),
                    new("customer", new("customer_id")),
                ],
        },
    };

    private static string Refusal(EntityMapping mapping) => Assert.Throws<ArgumentException>(() => mapping.Check(Model)).Message;

    private const string Label = "The mapping of entity 'sales-order' ";

    [Fact]
    public void AMappingThatFollowsTheRulesPasses()
    {
        Model.Check();

        Mapping().Check(Model);
        Mapping(fields: [new("order-number", new("order_id"))]).Check(Model);
        Mapping("sales-order-line", null, new("order", new("order_id")), new("line-number", new("line_number"))).Check(Model);
    }

    [Fact]
    public void AMappingIsOfAnEntityOfTheModelAndNamesADatasetAndColumns()
    {
        Assert.Equal("A mapping names entity 'order', which the model does not have.", Refusal(Mapping("order")));
        Assert.Equal(
            Label + "names a dataset, 'warehouse.sales orders', whose name cannot be one.",
            Refusal(Mapping(dataset: new SqlObjectName("warehouse", "sales orders"))));
        Assert.Equal(
            Label + "names dataset 'access_registry.user_password', which is in a schema AbcDw keeps for itself. Only data " +
            "of the warehouse and of its sources is mapped.",
            Refusal(Mapping(dataset: new SqlObjectName("access_registry", "user_password"))));
        Mapping(dataset: new SqlObjectName("reference", "currencies")).Check(Model);
        Assert.Equal(
            Label + "reads field 'order-number' from a column, 'order id', whose name cannot be one.",
            Refusal(Mapping(fields: [new("order-number", new("order id"))])));
    }

    [Fact]
    public void AFieldIsAFieldOfTheEntityThatCanBeReadAndIsMappedOnce()
    {
        var key = new FieldColumn("order-number", new("order_id"));

        Assert.Equal(Label + "names field 'state', which the entity does not have.", Refusal(Mapping(fields: [key, new("state", new("state"))])));
        Assert.Equal(Label + "names field 'status' more than once.", Refusal(Mapping(fields: [key, new("status", new("a")), new("status", new("b"))])));
        Assert.Equal(
            Label + "names field 'tags', which holds a list or a map. Only fields that hold one value can be read from a dataset yet.",
            Refusal(Mapping(fields: [key, new("tags", new("tags"))])));
        Assert.Equal(
            Label + "names field 'lines', which leads to a population. It follows from the relation field on the other side " +
            "and is never read from a dataset.",
            Refusal(Mapping(fields: [key, new("lines", new("lines"))])));
        Assert.Equal(
            Label + "names field 'first-line', which leads to entity 'sales-order-line', which is not told apart by one " +
            "value alone. Such a field cannot be read from a dataset yet.",
            Refusal(Mapping(fields: [key, new("first-line", new("first_line"))])));
    }

    [Fact]
    public void EveryKeyFieldIsMapped()
    {
        Assert.Equal(
            Label + "does not read key field 'order-number'. Every key field is read, since the key is what tells one row from another.",
            Refusal(Mapping(fields: [new("status", new("status"))])));
    }
}
