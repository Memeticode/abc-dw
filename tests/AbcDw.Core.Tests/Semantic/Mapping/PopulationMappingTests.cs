using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Core.Tests.Semantic.Mapping;

/// <summary>The rules a mapping of a population follows, as far as can be told without a database.</summary>
public sealed class PopulationMappingTests
{
    private static readonly SqlObjectName Dataset = new("warehouse", "sales_orders");

    private static readonly SemanticModel Model = new()
    {
        Populations =
        [
            new()
            {
                SingularId = "customer",
                PluralId = "customers",
                EntityAttributeFields = [new() { Id = "customer-number", Kind = ValueKind.Integer }],
                KeyFields = ["customer-number"],
            },
            new()
            {
                SingularId = "sales-order",
                PluralId = "sales-orders",
                EntityAttributeFields =
                [
                    new() { Id = "order-number", Kind = ValueKind.Text },
                    new() { Id = "status", Kind = ValueKind.Text },
                    new() { Id = "ordered-on", Kind = ValueKind.Date },
                    new() { Id = "tags", Kind = ValueKind.Text, Forms = [ValueForm.List] },
                ],
                EntityRelationFields =
                [
                    new() { Id = "customer", Target = "customer" },
                    new() { Id = "first-line", Target = "sales-order-line" },
                ],
                EntityPopulationFields = [new() { Id = "lines", Target = "sales-order-lines", Relation = "order" }],
                KeyFields = ["order-number"],
            },
            new()
            {
                SingularId = "sales-order-line",
                PluralId = "sales-order-lines",
                EntityAttributeFields = [new() { Id = "line-number", Kind = ValueKind.Integer }],
                EntityRelationFields = [new() { Id = "order", Target = "sales-order" }],
                KeyFields = ["order", "line-number"],
            },
        ],
    };

    private static PopulationMapping Mapping(string population = "sales-orders", SqlObjectName? dataset = null, params FieldColumn[] fields) => new()
    {
        Population = population,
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

    private static string Refusal(PopulationMapping mapping) => Assert.Throws<ArgumentException>(() => mapping.Check(Model)).Message;

    private const string Label = "The mapping of population 'sales-orders' ";

    [Fact]
    public void AMappingThatFollowsTheRulesPasses()
    {
        Model.Check();

        Mapping().Check(Model);
        Mapping(fields: [new("order-number", new("order_id"))]).Check(Model);
        Mapping("sales-order-lines", null, new("order", new("order_id")), new("line-number", new("line_number"))).Check(Model);
    }

    [Fact]
    public void AMappingIsOfAPopulationOfTheModelByItsPluralIdAndNamesADatasetAndColumns()
    {
        Assert.Equal("A mapping names population 'orders', which the model does not have.", Refusal(Mapping("orders")));

        // The singular ID names one sales order, and no population to map.
        Assert.Equal("A mapping names population 'sales-order', which the model does not have.", Refusal(Mapping("sales-order")));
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
            Label + "names field 'lines', which leads to many. It follows from the relation field on the other side " +
            "and is never read from a dataset.",
            Refusal(Mapping(fields: [key, new("lines", new("lines"))])));
        Assert.Equal(
            Label + "names field 'first-line', which leads to entity 'sales-order-line', which is not told apart by one " +
            "value alone. Such a field cannot be read from a dataset yet.",
            Refusal(Mapping(fields: [key, new("first-line", new("first_line"))])));
    }

    [Fact]
    public void APopulationHasAtMostOneMapping()
    {
        new SemanticLayer { Model = Model, PopulationMappings = [Mapping()] }.Check();

        Assert.Equal(
            "Population 'sales-orders' has more than one mapping.",
            Assert.Throws<ArgumentException>(new SemanticLayer { Model = Model, PopulationMappings = [Mapping(), Mapping()] }.Check).Message);
    }

    [Fact]
    public void EveryKeyFieldIsMapped()
    {
        Assert.Equal(
            Label + "does not read key field 'order-number'. Every key field is read, since the key is what tells one row from another.",
            Refusal(Mapping(fields: [new("status", new("status"))])));
    }
}
