using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Core.Tests.Semantic.Mapping;

/// <summary>The rules a mapping of an entity follows, and how its things are asked for, as far as can be told without a database.</summary>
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

    // Asking for the things

    [Fact]
    public void TheThingsAreAskedForAPageAtATimeInTheOrderOfTheirKey()
    {
        var rows = new EntityFieldValuesQuery { Entity = "sales-order", Limit = 20, Offset = 40 }.ToRowsQuery(Model, Mapping());

        Assert.Equal(Dataset, rows.Source);
        Assert.Equal((20, 40), (rows.Limit, rows.Offset));
        Assert.Equal(
            [new SqlColumnName("order_id"), new SqlColumnName("status"), new SqlColumnName("ordered_on"), new SqlColumnName("customer_id")],
            rows.Columns);
        Assert.Empty(rows.Filters);
        Assert.Equal([new SqlSort(new("order_id"))], rows.Sorts);
    }

    [Fact]
    public void AValueAThingMustHaveIsAskedForAsAValueOfItsField()
    {
        var query = new EntityFieldValuesQuery
        {
            Entity = "sales-order",
            Fields = ["order-number", "status"],
            Where = new Dictionary<string, string> { ["status"] = "open", ["customer"] = "17", ["ordered-on"] = "2026-03-01" },
        };

        var rows = query.ToRowsQuery(Model, Mapping());

        Assert.Equal([new SqlColumnName("order_id"), new SqlColumnName("status")], rows.Columns);
        Assert.Equal(
            [
                new SqlFilter(new("customer_id"), SqlFilterOperator.Equal, 17L),
                new SqlFilter(new("ordered_on"), SqlFilterOperator.Equal, new DateOnly(2026, 3, 1)),
                new SqlFilter(new("status"), SqlFilterOperator.Equal, "open"),
            ],
            rows.Filters);
    }

    [Fact]
    public void TheThingsAreAskedForInAnOrderWithTheKeyAfterItToSettleIt()
    {
        var byStatus = new EntityFieldValuesQuery
        {
            Entity = "sales-order", Sorts = [new("status", Descending: true), new("customer")],
        }.ToRowsQuery(Model, Mapping());
        var byKey = new EntityFieldValuesQuery { Entity = "sales-order", Sorts = [new("order-number", Descending: true)] }
            .ToRowsQuery(Model, Mapping());

        Assert.Equal(
            [new SqlSort(new("status"), Descending: true), new SqlSort(new("customer_id")), new SqlSort(new("order_id"))],
            byStatus.Sorts);
        Assert.Equal([new SqlSort(new("order_id"), Descending: true)], byKey.Sorts);
    }

    [Fact]
    public void AConditionComparesAFieldWithAValueOfItsKind()
    {
        var query = new EntityFieldValuesQuery
        {
            Entity = "sales-order",
            Where = new Dictionary<string, string> { ["status"] = "open" },
            Filters =
            [
                new("ordered-on", SqlFilterOperator.GreaterThanOrEqual, "2026-03-01"),
                new("customer", SqlFilterOperator.NotEqual, "17"),
                new("order-number", SqlFilterOperator.StartsWith, "A-"),
                new("status", SqlFilterOperator.Contains, "12"),
                new("customer", SqlFilterOperator.IsNull),
                new("ordered-on", SqlFilterOperator.IsNotNull, "ignored"),
            ],
        };

        Assert.Equal(
            [
                new SqlFilter(new("status"), SqlFilterOperator.Equal, "open"),
                new SqlFilter(new("ordered_on"), SqlFilterOperator.GreaterThanOrEqual, new DateOnly(2026, 3, 1)),
                new SqlFilter(new("customer_id"), SqlFilterOperator.NotEqual, 17L),
                new SqlFilter(new("order_id"), SqlFilterOperator.StartsWith, "A-"),
                new SqlFilter(new("status"), SqlFilterOperator.Contains, "12"),
                new SqlFilter(new("customer_id"), SqlFilterOperator.IsNull),
                new SqlFilter(new("ordered_on"), SqlFilterOperator.IsNotNull),
            ],
            query.ToRowsQuery(Model, Mapping()).Filters);
    }

    [Fact]
    public void AConditionOrAnOrderThatDoesNotFitItsFieldIsRefusedInTheWordsOfTheField()
    {
        string Refusal(EntityFieldValuesQuery query) => Assert.Throws<ArgumentException>(() => query.ToRowsQuery(Model, Mapping())).Message;

        Assert.Equal(
            "Field 'ordered-on' of entity 'sales-order' cannot be compared with Contains, because it holds Date values.",
            Refusal(new() { Entity = "sales-order", Filters = [new("ordered-on", SqlFilterOperator.Contains, "2026")] }));
        Assert.Equal(
            "Field 'customer' of entity 'sales-order' cannot be compared with StartsWith, because it holds Integer values.",
            Refusal(new() { Entity = "sales-order", Filters = [new("customer", SqlFilterOperator.StartsWith, "1")] }));
        Assert.Equal(
            "The LessThan condition on field 'customer' of entity 'sales-order' needs a value. IsNull and IsNotNull tell " +
            "whether it has one.",
            Refusal(new() { Entity = "sales-order", Filters = [new("customer", SqlFilterOperator.LessThan)] }));
        Assert.Equal(
            "Field 'ordered-on' of entity 'sales-order' cannot take that value. 'March' does not read as a value of kind " +
            "Date. Write a date such as 2026-03-01.",
            Refusal(new() { Entity = "sales-order", Filters = [new("ordered-on", SqlFilterOperator.LessThan, "March")] }));
        Assert.Equal(
            "Field 'tags' of entity 'sales-order' is not read from dataset 'warehouse.sales_orders'.",
            Refusal(new() { Entity = "sales-order", Filters = [new("tags", SqlFilterOperator.IsNull)] }));
        Assert.Equal(
            "Field 'tags' of entity 'sales-order' is not read from dataset 'warehouse.sales_orders'.",
            Refusal(new() { Entity = "sales-order", Sorts = [new("tags")] }));
        Assert.Equal(
            "The things of entity 'sales-order' are ordered by field 'status' more than once.",
            Refusal(new() { Entity = "sales-order", Sorts = [new("status"), new("status", Descending: true)] }));
    }

    [Fact]
    public void WhatIsAskedMustBeReadFromTheDataset()
    {
        string Refusal(EntityFieldValuesQuery query) => Assert.Throws<ArgumentException>(() => query.ToRowsQuery(Model, Mapping())).Message;

        Assert.Equal(
            "Field 'tags' of entity 'sales-order' is not read from dataset 'warehouse.sales_orders'.",
            Refusal(new() { Entity = "sales-order", Fields = ["tags"] }));
        Assert.Equal(
            "Field 'tags' of entity 'sales-order' is not read from dataset 'warehouse.sales_orders'.",
            Refusal(new() { Entity = "sales-order", Where = new Dictionary<string, string> { ["tags"] = "vip" } }));
        Assert.Equal(
            "Field 'customer' of entity 'sales-order' cannot take that value. 'acme' does not read as a value of kind " +
            "Integer. Write an integer such as 42.",
            Refusal(new() { Entity = "sales-order", Where = new Dictionary<string, string> { ["customer"] = "acme" } }));
        Assert.Equal(
            "The query asks about entity 'customer', and the mapping is of entity 'sales-order'.",
            Refusal(new() { Entity = "customer" }));
    }

    [Fact]
    public void EachRowIsReadAsOneThingWithTheValueOfEachFieldByItsId()
    {
        var query = new EntityFieldValuesQuery { Entity = "sales-order", Fields = ["order-number", "customer"] };

        var things = query.Read(Mapping(), new SqlRowSet
        {
            Columns = [],
            Rows = [["A-1", 17], ["A-2", null]],
            TotalRowCount = 2,
        });

        Assert.Equal(2, things.Count);
        Assert.Equal(("A-1", 17), (things[0]["order-number"], things[0]["customer"]));
        Assert.Null(things[1]["customer"]);
    }
}
