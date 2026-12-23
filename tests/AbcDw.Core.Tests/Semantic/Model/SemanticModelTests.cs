using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Core.Tests.Semantic.Model;

/// <summary>What the entities and the populations of a model must be to each other.</summary>
public sealed class SemanticModelTests
{
    private static Entity Customer(IReadOnlyList<EntityPopulationField>? populationFields = null) => new()
    {
        Id = "customer",
        AttributeFields =
        [
            new() { Id = "customer-number", Kind = ValueKind.Text },
            new() { Id = "country", Kind = ValueKind.Text },
        ],
        PopulationFields = populationFields ?? [new() { Id = "orders", Target = "sales-orders", Relation = "customer" }],
        KeyFields = ["customer-number"],
    };

    private static Entity SalesOrder(IReadOnlyList<EntityRelationField>? relationFields = null) => new()
    {
        Id = "sales-order",
        AttributeFields =
        [
            new() { Id = "order-number", Kind = ValueKind.Text },
            new() { Id = "status", Kind = ValueKind.Text },
        ],
        RelationFields = relationFields ?? [new() { Id = "customer", Target = "customer" }],
        KeyFields = ["order-number"],
    };

    private static Population SalesOrders(
        string id = "sales-orders",
        string comprisedOf = "sales-order",
        IReadOnlyList<PopulationSegmentField>? segmentFields = null,
        IReadOnlyList<PopulationRelationField>? relationFields = null) => new()
    {
        Id = id,
        ComprisedOf = comprisedOf,
        SegmentFields = segmentFields
            ?? [new() { Id = "status", Kind = ValueKind.Text }, new() { Id = "customer", Target = "customer" }],
        AttributeFields = [new() { Id = "total-amount", Kind = ValueKind.Number }],
        RelationFields = relationFields ?? [new() { Id = "largest", Target = "sales-order" }],
    };

    private static SemanticModel Model(
        IReadOnlyList<Entity>? entities = null, IReadOnlyList<Population>? populations = null) => new()
    {
        Entities = entities ?? [Customer(), SalesOrder()],
        Populations = populations ?? [SalesOrders()],
    };

    private static string Refusal(SemanticModel model) => Assert.Throws<ArgumentException>(model.Check).Message;

    [Fact]
    public void AModelWhoseDefinitionsAgreePasses()
    {
        var model = Model();

        model.Check();

        Assert.Equal("customer", model.FindEntity("customer")?.Id);
        Assert.Equal("sales-orders", model.FindPopulation("sales-orders")?.Id);
        Assert.Null(model.FindEntity("sales-orders"));
        Assert.Null(model.FindPopulation("customer"));
    }

    [Fact]
    public void AModelWithNothingInItPasses()
    {
        new SemanticModel().Check();
    }

    [Fact]
    public void EveryEntityAndPopulationIsCheckedByItsOwnRules()
    {
        var noKey = new Entity { Id = "product", KeyFields = [] };
        Assert.StartsWith("Entity 'product' needs at least one key field", Refusal(Model(entities: [Customer(), SalesOrder(), noKey])));

        var twice = SalesOrders(segmentFields: [new() { Id = "status", Kind = ValueKind.Text }, new() { Id = "status", Kind = ValueKind.Text }]);
        Assert.StartsWith("Population 'sales-orders' has more than one field with the ID 'status'", Refusal(Model(populations: [twice])));
    }

    [Fact]
    public void AnIdNamesOneEntityOrPopulation()
    {
        const string twice = "The model has more than one entity or population with the ID ";

        Assert.StartsWith(twice + "'customer'.", Refusal(Model(entities: [Customer(), SalesOrder(), Customer()])));
        Assert.StartsWith(twice + "'sales-orders'.", Refusal(Model(populations: [SalesOrders(), SalesOrders()])));
        Assert.StartsWith(twice + "'customer'.", Refusal(Model(populations: [SalesOrders(), SalesOrders(id: "customer")])));
    }

    // What a population says of entities

    [Fact]
    public void APopulationIsComprisedOfAnEntityOfTheModel()
    {
        Assert.Equal(
            "Population 'open-orders' is comprised of entity 'order', which the model does not have.",
            Refusal(Model(populations: [SalesOrders(), SalesOrders(id: "open-orders", comprisedOf: "order")])));
    }

    [Fact]
    public void AFieldOfAPopulationLeadsToAnEntityOfTheModel()
    {
        Assert.Equal(
            "Field 'product' of population 'sales-orders' leads to entity 'product', which the model does not have.",
            Refusal(Model(populations: [SalesOrders(segmentFields: [new() { Id = "product", Target = "product" }])])));
        Assert.Equal(
            "Field 'top-salesperson' of population 'sales-orders' leads to entity 'salesperson', which the model does not have.",
            Refusal(Model(populations:
                [SalesOrders(relationFields: [new() { Id = "top-salesperson", Target = "salesperson" }])])));
    }

    // What an entity says of other entities and of populations

    [Fact]
    public void ARelationFieldLeadsToAnEntityOfTheModel()
    {
        Assert.Equal(
            "Field 'product' of entity 'sales-order' leads to entity 'product', which the model does not have.",
            Refusal(Model(entities:
            [
                Customer(),
                SalesOrder(relationFields:
                    [new() { Id = "customer", Target = "customer" }, new() { Id = "product", Target = "product" }]),
            ])));
    }

    [Fact]
    public void AFieldThatLeadsToAPopulationLeadsToOneOfTheModel()
    {
        Assert.Equal(
            "Field 'orders' of entity 'customer' leads to population 'open-orders', which the model does not have.",
            Refusal(Model(entities:
            [
                Customer(populationFields: [new() { Id = "orders", Target = "open-orders", Relation = "customer" }]),
                SalesOrder(),
            ])));
    }

    [Fact]
    public void AFieldThatLeadsToAPopulationNamesARelationFieldOfThatPopulationsEntity()
    {
        Assert.Equal(
            "Field 'orders' of entity 'customer' names relation field 'buyer', which entity 'sales-order', the one " +
            "population 'sales-orders' is comprised of, does not have.",
            Refusal(Model(entities:
            [
                Customer(populationFields: [new() { Id = "orders", Target = "sales-orders", Relation = "buyer" }]),
                SalesOrder(),
            ])));
    }

    [Fact]
    public void TheRelationFieldItNamesLeadsBackToItsOwnEntity()
    {
        var product = new Entity
        {
            Id = "product",
            AttributeFields = [new() { Id = "sku", Kind = ValueKind.Text }],
            PopulationFields = [new() { Id = "orders", Target = "sales-orders", Relation = "customer" }],
            KeyFields = ["sku"],
        };

        Assert.Equal(
            "Field 'orders' of entity 'product' names relation field 'customer' of entity 'sales-order', which leads " +
            "to entity 'customer' and not back to entity 'product'.",
            Refusal(Model(entities: [Customer(), SalesOrder(), product])));
    }

    [Fact]
    public void AnEntityCanLeadToAPopulationOfItsOwnThings()
    {
        var employee = new Entity
        {
            Id = "employee",
            AttributeFields = [new() { Id = "employee-number", Kind = ValueKind.Text }],
            RelationFields = [new() { Id = "manager", Target = "employee" }],
            PopulationFields = [new() { Id = "reports", Target = "employees", Relation = "manager" }],
            KeyFields = ["employee-number"],
        };

        new SemanticModel
        {
            Entities = [employee],
            Populations = [new() { Id = "employees", ComprisedOf = "employee" }],
        }.Check();
    }
}
